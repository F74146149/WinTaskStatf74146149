using System.Text.Json.Serialization;

namespace TaskbarStatus.Models;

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
