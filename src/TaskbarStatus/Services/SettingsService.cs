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
