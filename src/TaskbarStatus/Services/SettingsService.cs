<<<<<<< HEAD
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Win32;

namespace TaskbarStatus.Services;

// ───────── Enums (serialized by name, matching Assets/UserConfig.json) ─────────
=======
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

>>>>>>> 5a326abe9f8e0f7f30ee684c6d30434770aadb38
public enum RightModule { RamVram, Smtc, LavaLamp, ImageGif }
public enum MotionSource { CpuUsage, GpuUsage }
public enum TemperatureSource { CpuTemperature, GpuTemperature }
public enum ImageFitMode { Fit, Fill }
<<<<<<< HEAD

// ───────── Model (property names == JSON keys) ─────────
public sealed class Pair<T>
{
    public T Cpu { get; set; } = default!;
    public T Gpu { get; set; } = default!;
    public Pair() { }
    public Pair(T cpu, T gpu) { Cpu = cpu; Gpu = gpu; }
}

public sealed class ColorSettings
{
    public string? Text { get; set; }              // null = theme default
    public string Graph { get; set; } = "#0078D4";
    public string Warning { get; set; } = "#DC2626";
}

public sealed class PaletteSettings
{
    public string Cold { get; set; } = "#2563EB";
    public string Hot { get; set; } = "#F97316";
}

public sealed class LavaLampSettings
{
    public MotionSource MotionSource { get; set; } = MotionSource.CpuUsage;
    public TemperatureSource TemperatureSource { get; set; } = TemperatureSource.CpuTemperature;
    public PaletteSettings Palette { get; set; } = new();
    public bool UseRamForBlobSize { get; set; } = true;
    public double Intensity { get; set; } = 1.0;
    public int Fps { get; set; } = 30;
}

public sealed class ImageGifSettings
{
    public string? FilePath { get; set; }
    public ImageFitMode FitMode { get; set; } = ImageFitMode.Fit;
}

public sealed class UserSettings
{
    public RightModule RightFrameModule { get; set; } = RightModule.RamVram;
    public Pair<bool> ShowUsage { get; set; } = new(true, true);
    public Pair<bool> ShowTemp { get; set; } = new(true, true);
    public bool ShowMiniGraphs { get; set; } = true;
    public ColorSettings Colors { get; set; } = new();
    public Pair<int> WarningTempC { get; set; } = new(90, 90);
    public int RefreshMs { get; set; } = 1000;
    public bool StartWithWindows { get; set; }
    public LavaLampSettings LavaLamp { get; set; } = new();
    public ImageGifSettings ImageGif { get; set; } = new();

    public UserSettings Clone()
    {
        var copy = JsonSerializer.Deserialize<UserSettings>(
            JsonSerializer.Serialize(this, SettingsService.JsonOptions), SettingsService.JsonOptions) ?? new();
        copy.Normalize();
        return copy;
    }

    /// <summary>
    /// Makes the object safe to use after deserialization: JSON "null"/missing sub-objects become defaults,
    /// out-of-range numbers are clamped, undefined enum values reset. Idempotent.
    /// </summary>
    public void Normalize()
    {
        if (!Enum.IsDefined(RightFrameModule)) RightFrameModule = RightModule.RamVram;

        ShowUsage ??= new(true, true);
        ShowTemp ??= new(true, true);
        WarningTempC ??= new(90, 90);
        WarningTempC.Cpu = Math.Clamp(WarningTempC.Cpu, 30, 120);
        WarningTempC.Gpu = Math.Clamp(WarningTempC.Gpu, 30, 120);

        Colors ??= new();
        if (string.IsNullOrWhiteSpace(Colors.Graph)) Colors.Graph = "#0078D4";
        if (string.IsNullOrWhiteSpace(Colors.Warning)) Colors.Warning = "#DC2626";
        if (string.IsNullOrWhiteSpace(Colors.Text)) Colors.Text = null;

        RefreshMs = Math.Clamp(RefreshMs, 250, 60_000);

        LavaLamp ??= new();
        LavaLamp.Palette ??= new();
        if (string.IsNullOrWhiteSpace(LavaLamp.Palette.Cold)) LavaLamp.Palette.Cold = "#2563EB";
        if (string.IsNullOrWhiteSpace(LavaLamp.Palette.Hot)) LavaLamp.Palette.Hot = "#F97316";
        if (!Enum.IsDefined(LavaLamp.MotionSource)) LavaLamp.MotionSource = MotionSource.CpuUsage;
        if (!Enum.IsDefined(LavaLamp.TemperatureSource)) LavaLamp.TemperatureSource = TemperatureSource.CpuTemperature;
        LavaLamp.Intensity = double.IsFinite(LavaLamp.Intensity) ? Math.Clamp(LavaLamp.Intensity, 0.0, 2.0) : 1.0;
        LavaLamp.Fps = Math.Clamp(LavaLamp.Fps, 5, 60);

        ImageGif ??= new();
        if (string.IsNullOrWhiteSpace(ImageGif.FilePath)) ImageGif.FilePath = null;
        if (!Enum.IsDefined(ImageGif.FitMode)) ImageGif.FitMode = ImageFitMode.Fit;
    }
}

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

    internal static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Converters = { new JsonStringEnumConverter() }
    };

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
                loaded.Normalize();
                Current = loaded;
                return;
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
            {
                // corrupted file: try the next source, finally defaults
            }
        }
        Current = new UserSettings();
    }

    public void Save(UserSettings s)
    {
        s.Normalize();

        // Write to a temp file, then move over the target, so a crash mid-write cannot leave a truncated settings.json.
        Directory.CreateDirectory(DataDir);
        var tmp = SettingsPath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(s, JsonOptions));
        File.Move(tmp, SettingsPath, overwrite: true);

        Current = s.Clone();
        ApplyStartup(Current.StartWithWindows);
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
=======
>>>>>>> 5a326abe9f8e0f7f30ee684c6d30434770aadb38
