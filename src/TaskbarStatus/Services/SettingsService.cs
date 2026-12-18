using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Win32;

namespace TaskbarStatus.Services;

/// <summary>
/// Values can't be changed after creation.
/// to update one, replace the whole object with a new copy.
/// </summary>
public record UserSettings
{
    public RightModule RightFrameModule { get; init; } = RightModule.RamVram;
    public ThemeStyle ThemeStyle { get; init; } = ThemeStyle.Win11;
    public GraphStyle GraphStyle { get; init; } = GraphStyle.AreaLine;
    public CpuGpu<bool> ShowUsage { get; init; } = new(true, true);
    public CpuGpu<bool> ShowTemp { get; init; } = new(true, true);
    public CpuGpu<int> WarningTempC { get; init; } = new(90, 90);
    public bool ShowMiniGraphs { get; init; } = true;
    public int RefreshMs { get; init; } = 1000;
    public bool StartWithWindows { get; init; } = false;
    public ColorSettings Colors { get; init; } = new(Text: null, GraphCpu: null, GraphGpu: null, Warning: "#DC2626");
    public ImageGifSettings ImageGif { get; init; } = new(FilePath: null, ImageFitMode.Fit);
    public LavaLampSettings LavaLamp { get; init; } = new(
        MotionSource.CpuUsage,
        UseRamForBlobSize: true,
        Intensity: 1.0,
        Fps: 30);

    // Lava lamp: color bar, variation, size, music
    public LavaColorSource LavaColorSource { get; init; } = LavaColorSource.MaxTemp;
    public double LavaColorMin { get; init; } = 35;
    public double LavaColorMax { get; init; } = 90;
    public IReadOnlyList<LavaColorStop> LavaColorStops { get; init; } =
    [
        new(0.0, "#7FD4FF"),
        new(1.0, "#FF5A2A")
    ];
    public double LavaSizeSpread { get; init; } = 0.15;
    public double LavaChangeMeanSeconds { get; init; } = 0.5;
    public double LavaChangeAlpha { get; init; } = 1.25;
    public double LavaChangeBeta { get; init; } = 1.5;
    public double LavaBubbleScale { get; init; } = 1.0;
    public bool LavaFollowMusic { get; init; } = true;

    // SMTC (Now playing)
    public bool MediaShowCover { get; init; } = true;
    public bool MediaLampBackground { get; init; } = true;
    public double MediaLampOpacity { get; init; } = 0.45;
    public double MediaTitleScrollSpeed { get; init; } = 30;
    public double MediaTitleScrollPauseSeconds { get; init; } = 2;
    public bool MediaShowButtons { get; init; } = true;
}

public record CpuGpu<T>(T Cpu, T Gpu);
public record ColorSettings(string? Text, string? GraphCpu, string? GraphGpu, string Warning);
public record ImageGifSettings(string? FilePath, ImageFitMode FitMode);
public record LavaLampSettings(MotionSource MotionSource, bool UseRamForBlobSize, double Intensity, int Fps);
public record LavaColorStop(
    [property: JsonPropertyName("pos")] double Position,
    [property: JsonPropertyName("color")] string Color);

public enum RightModule { RamVram, Smtc, LavaLamp, ImageGif }
public enum ThemeStyle { Win11, Win10 }
public enum GraphStyle { AreaLine, Line, Bars }
public enum MotionSource { CpuUsage, GpuUsage }
public enum LavaColorSource { MaxTemp, CpuTemp, GpuTemp, CpuUsage, GpuUsage, RamUsage, Volume }
public enum ImageFitMode { Fit, Fill }

// ───────── Service ─────────
/// <summary>Loads/saves %LocalAppData%\TaskbarStatus\settings.json. Falls back to the bundled Assets\UserConfig.json.</summary>
public sealed class SettingsService
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValueName = "WinTaskStat";

    public static string DataDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TaskbarStatus");
    public static string SettingsPath => Path.Combine(DataDir, "settings.json");
    public static string MediaDir => Path.Combine(DataDir, "Media");

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Converters = { new JsonStringEnumConverter() }
    };

    /// <summary>
    /// The settings in effect. UserSettings is immutable, so this is a safe snapshot to hold on to:
    /// Save() never changes it, it replaces it. To edit: <c>service.Current with { RefreshMs = 2000 }</c>.
    /// </summary>
    public UserSettings Current { get; private set; } = new();

    /// <summary>Raised after Save. May fire on the WinForms thread; marshal to the WinUI DispatcherQueue yourself.</summary>
    public event Action<UserSettings>? Changed;

    public void Load()
    {
        var bundled = Path.Combine(AppContext.BaseDirectory, "Assets", "UserConfig.json");
        foreach (var path in new[] { SettingsPath, bundled })
        {
            try
            {
                if (!File.Exists(path)) continue;
                var loaded = JsonSerializer.Deserialize<UserSettings>(File.ReadAllText(path), JsonOptions);
                if (loaded is null) continue;
                Current = Normalize(loaded);
                return;
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
            {
                // corrupted file: try the next source, finally defaults
            }
        }
        Current = new UserSettings();
    }

    /// <summary>
    /// Returns a safe copy of <paramref name="input"/>: JSON "null"/missing sub-objects become defaults,
    /// out-of-range numbers are clamped, undefined enum values and blank colors are reset. Idempotent.
    /// </summary>
    internal static UserSettings Normalize(UserSettings? input)
    {
        var d = new UserSettings();            // defaults
        var s = input ?? d;

        var usage = s.ShowUsage ?? d.ShowUsage;
        var temp = s.ShowTemp ?? d.ShowTemp;
        var warn = s.WarningTempC ?? d.WarningTempC;
        var colors = s.Colors ?? d.Colors;
        var lava = s.LavaLamp ?? d.LavaLamp;
        var image = s.ImageGif ?? d.ImageGif;

        var colorSource = Enum.IsDefined(s.LavaColorSource) ? s.LavaColorSource : d.LavaColorSource;
        bool isTempSource = colorSource is LavaColorSource.MaxTemp or LavaColorSource.CpuTemp or LavaColorSource.GpuTemp;
        double rangeMin = isTempSource ? -20.0 : 0.0;
        double rangeMax = isTempSource ? 150.0 : 100.0;
        double defaultMin = isTempSource ? d.LavaColorMin : 0.0;
        double defaultMax = isTempSource ? d.LavaColorMax : 100.0;

        double colorMin = ClampFinite(s.LavaColorMin, rangeMin, rangeMax, defaultMin);
        double colorMax = ClampFinite(s.LavaColorMax, rangeMin, rangeMax, defaultMax);
        if (colorMin >= colorMax)
        {
            colorMin = defaultMin;
            colorMax = defaultMax;
        }

        return s with
        {
            RightFrameModule = Enum.IsDefined(s.RightFrameModule) ? s.RightFrameModule : d.RightFrameModule,
            ThemeStyle = Enum.IsDefined(s.ThemeStyle) ? s.ThemeStyle : d.ThemeStyle,
            GraphStyle = Enum.IsDefined(s.GraphStyle) ? s.GraphStyle : d.GraphStyle,
            ShowUsage = usage,
            ShowTemp = temp,
            WarningTempC = new CpuGpu<int>(Math.Clamp(warn.Cpu, 40, 120), Math.Clamp(warn.Gpu, 40, 120)),
            RefreshMs = Math.Clamp(s.RefreshMs, 250, 5000),
            Colors = new ColorSettings(
                Text: OrNull(colors.Text),
                GraphCpu: OrNull(colors.GraphCpu),
                GraphGpu: OrNull(colors.GraphGpu),
                Warning: OrDefault(colors.Warning, d.Colors.Warning)),
            LavaLamp = new LavaLampSettings(
                MotionSource: Enum.IsDefined(lava.MotionSource) ? lava.MotionSource : d.LavaLamp.MotionSource,
                UseRamForBlobSize: lava.UseRamForBlobSize,
                Intensity: ClampFinite(lava.Intensity, 0.2, 2.0, d.LavaLamp.Intensity),
                Fps: Math.Clamp(lava.Fps, 15, 60)),
            ImageGif = new ImageGifSettings(
                FilePath: OrNull(image.FilePath),
                FitMode: Enum.IsDefined(image.FitMode) ? image.FitMode : d.ImageGif.FitMode),
            LavaColorSource = colorSource,
            LavaColorMin = colorMin,
            LavaColorMax = colorMax,
            LavaColorStops = NormalizeStops(s.LavaColorStops, d.LavaColorStops),
            LavaSizeSpread = ClampFinite(s.LavaSizeSpread, 0.0, 1.0, d.LavaSizeSpread),
            LavaChangeMeanSeconds = ClampFinite(s.LavaChangeMeanSeconds, 0.2, 5.0, d.LavaChangeMeanSeconds),
            LavaChangeAlpha = ClampFinite(s.LavaChangeAlpha, 0.05, 5.0, d.LavaChangeAlpha),
            LavaChangeBeta = ClampFinite(s.LavaChangeBeta, 0.5, 5.0, d.LavaChangeBeta),
            LavaBubbleScale = ClampFinite(s.LavaBubbleScale, 0.5, 2.0, d.LavaBubbleScale),
            MediaLampOpacity = ClampFinite(s.MediaLampOpacity, 0.1, 1.0, d.MediaLampOpacity),
            MediaTitleScrollSpeed = ClampFinite(s.MediaTitleScrollSpeed, 10.0, 100.0, d.MediaTitleScrollSpeed),
            MediaTitleScrollPauseSeconds = ClampFinite(s.MediaTitleScrollPauseSeconds, 0.0, 5.0, d.MediaTitleScrollPauseSeconds)
        };
    }

    private static IReadOnlyList<LavaColorStop> NormalizeStops(
        IReadOnlyList<LavaColorStop>? stops,
        IReadOnlyList<LavaColorStop> fallback)
    {
        if (stops is null) return fallback;

        var valid = stops
            .Where(st => st is not null && double.IsFinite(st.Position) && IsHexRgb(st.Color))
            .Select(st => new LavaColorStop(Math.Clamp(st.Position, 0.0, 1.0), st.Color.Trim()))
            .OrderBy(st => st.Position)
            .Take(8)
            .ToArray();

        return valid.Length >= 2 ? valid : fallback;
    }

    private static bool IsHexRgb(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        var span = value.AsSpan().Trim();
        if (span.Length != 7 || span[0] != '#') return false;
        for (int i = 1; i < span.Length; i++)
        {
            if (!Uri.IsHexDigit(span[i])) return false;
        }
        return true;
    }

    private static double ClampFinite(double value, double min, double max, double fallback) =>
        double.IsFinite(value) ? Math.Clamp(value, min, max) : fallback;

    private static string? OrNull(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string OrDefault(string? value, string fallback) =>
        string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();

    public void Save(UserSettings settings)
    {
        var s = Normalize(settings);

        // Write to a temp file, then move over the target, so a crash mid-write cannot leave a truncated settings.json.
        Directory.CreateDirectory(DataDir);
        var tmp = SettingsPath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(s, JsonOptions));
        File.Move(tmp, SettingsPath, overwrite: true);

        Current = s;
        ApplyStartup(s.StartWithWindows);
        RaiseChanged(Current);
    }

    /// <summary>One faulty subscriber must not break Save or the other subscribers.</summary>
    private void RaiseChanged(UserSettings settings)
    {
        var handlers = Changed;
        if (handlers is null) return;
        foreach (var handler in handlers.GetInvocationList().Cast<Action<UserSettings>>())
        {
            try { handler(settings); }
            catch (Exception ex) { Debug.WriteLine($"SettingsService.Changed subscriber failed: {ex}"); }
        }
    }

    /// <summary>
    /// Copies a user-picked image into %LocalAppData%\TaskbarStatus\Media and returns the copy's path.
    /// The copy is named after a hash of its content, so a different image never overwrites another one
    /// and a file that is currently being displayed is never rewritten.
    /// </summary>
    public string ImportImage(string sourcePath)
    {
        Directory.CreateDirectory(MediaDir);
        var full = Path.GetFullPath(sourcePath);

        // Trailing separator avoids treating ...\Media2\x.png as being inside ...\Media.
        var mediaPrefix = Path.TrimEndingDirectorySeparator(Path.GetFullPath(MediaDir)) + Path.DirectorySeparatorChar;
        if (full.StartsWith(mediaPrefix, StringComparison.OrdinalIgnoreCase)) return full; // already imported

        string hash;
        using (var fs = File.OpenRead(full))
            hash = Convert.ToHexString(SHA256.HashData(fs))[..16];

        var dest = Path.Combine(MediaDir, hash + Path.GetExtension(full).ToLowerInvariant());
        if (!File.Exists(dest)) File.Copy(full, dest);
        return dest;
    }

    private static void ApplyStartup(bool enable)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            if (key is null) return;
            if (enable && Environment.ProcessPath is { } exe)
                key.SetValue(RunValueName, $"\"{exe}\"");
            else
                key.DeleteValue(RunValueName, throwOnMissingValue: false);
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            // Settings are already saved; failing to register autostart must not turn Save into a failure.
            Debug.WriteLine($"ApplyStartup failed: {ex.Message}");
        }
    }
}
