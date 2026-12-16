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
    public CpuGpu<bool> ShowUsage { get; init; } = new(true, true);
    public CpuGpu<bool> ShowTemp { get; init; } = new(true, true);
    public CpuGpu<int> WarningTempC { get; init; } = new(90, 90);
    public bool ShowMiniGraphs { get; init; } = true;
    public int RefreshMs { get; init; } = 1000;
    public bool StartWithWindows { get; init; } = false;
    public ColorSettings Colors { get; init; } = new(Text: null, Graph: "#0078D4", Warning: "#DC2626");
    public ImageGifSettings ImageGif { get; init; } = new(FilePath: null, ImageFitMode.Fit);
    public LavaLampSettings LavaLamp { get; init; } = new(
        MotionSource.CpuUsage,
        TemperatureSource.CpuTemperature,
        new Palette(Cold: "#2563EB", Hot: "#F97316"),
        UseRamForBlobSize: true,
        Intensity: 1.0,
        Fps: 30);
}

public record CpuGpu<T>(T Cpu, T Gpu);
public record ColorSettings(string? Text, string Graph, string Warning);  
public record ImageGifSettings(string? FilePath, ImageFitMode FitMode);
public record Palette(string Cold, string Hot);
public record LavaLampSettings(MotionSource MotionSource, TemperatureSource TemperatureSource, Palette Palette,
                               bool UseRamForBlobSize, double Intensity, int Fps);

public enum RightModule { RamVram, Smtc, LavaLamp, ImageGif }
public enum MotionSource { CpuUsage, GpuUsage }
public enum TemperatureSource { CpuTemperature, GpuTemperature }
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
        var palette = lava.Palette ?? d.LavaLamp.Palette;
        var image = s.ImageGif ?? d.ImageGif;

        return s with
        {
            RightFrameModule = Enum.IsDefined(s.RightFrameModule) ? s.RightFrameModule : d.RightFrameModule,
            ShowUsage = usage,
            ShowTemp = temp,
            WarningTempC = new CpuGpu<int>(Math.Clamp(warn.Cpu, 30, 120), Math.Clamp(warn.Gpu, 30, 120)),
            RefreshMs = Math.Clamp(s.RefreshMs, 250, 60_000),
            Colors = new ColorSettings(
                Text: string.IsNullOrWhiteSpace(colors.Text) ? null : colors.Text,
                Graph: OrDefault(colors.Graph, d.Colors.Graph),
                Warning: OrDefault(colors.Warning, d.Colors.Warning)),
            LavaLamp = new LavaLampSettings(
                MotionSource: Enum.IsDefined(lava.MotionSource) ? lava.MotionSource : d.LavaLamp.MotionSource,
                TemperatureSource: Enum.IsDefined(lava.TemperatureSource) ? lava.TemperatureSource : d.LavaLamp.TemperatureSource,
                Palette: new Palette(
                    Cold: OrDefault(palette.Cold, d.LavaLamp.Palette.Cold),
                    Hot: OrDefault(palette.Hot, d.LavaLamp.Palette.Hot)),
                UseRamForBlobSize: lava.UseRamForBlobSize,
                Intensity: double.IsFinite(lava.Intensity) ? Math.Clamp(lava.Intensity, 0.0, 2.0) : d.LavaLamp.Intensity,
                Fps: Math.Clamp(lava.Fps, 5, 60)),
            ImageGif = new ImageGifSettings(
                FilePath: string.IsNullOrWhiteSpace(image.FilePath) ? null : image.FilePath,
                FitMode: Enum.IsDefined(image.FitMode) ? image.FitMode : d.ImageGif.FitMode)
        };
    }

    private static string OrDefault(string? value, string fallback) =>
        string.IsNullOrWhiteSpace(value) ? fallback : value;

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
