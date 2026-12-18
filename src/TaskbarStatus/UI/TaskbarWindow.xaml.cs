using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Media;
using TaskbarStatus.Models;
using TaskbarStatus.Services;
using Windows.Foundation;
using Brush = Microsoft.UI.Xaml.Media.Brush;
using Point = Windows.Foundation.Point;
using Rectangle = Microsoft.UI.Xaml.Shapes.Rectangle;

namespace TaskbarStatus.UI;
/// <summary>Responsive state decided by the host from the available taskbar width.</summary>
public enum LayoutState { Full, Compact, Hidden }

/// <summary>
/// Taskbar content. This file is glue only: it writes readings into the named elements,
/// draws the mini graphs, and switches theme / module / layout state.
/// </summary>
public sealed partial class TaskbarWindow : Window
{
    private const int HistoryLength = 30;
    private const int BarCount = 15;

    private readonly Queue<double> _cpuHistory = new();
    private readonly Queue<double> _gpuHistory = new();
    private UserSettings _settings = new();
    private ThemeStyle _theme => _settings.ThemeStyle;
    private GraphStyle _graph => _settings.GraphStyle;
    private LayoutState _layout = LayoutState.Full;
    private LavaColorBar _colorBar = LavaColorBar.Default;
    private LavaColorVariation _variation = new();
    private double _bubbleScale = 1;
    private LavaLampRenderer? _lava;
    private LavaFrameInput _lavaInput;
    private readonly AudioLevelService _audio = new();
    private byte[]? _coverBytes;
    private Storyboard? _titleScroll;

    private readonly HardwareMonitorService _hms;
    private readonly MediaSessionService _mss;
    private readonly DispatcherQueueTimer _uiTimer;

    /// <summary>The named container that Platform/TaskbarHost passes to TaskbarContentHost.</summary>
    internal FrameworkElement TaskbarContent => RootGrid;

    public event EventHandler? MediaPrevClicked;
    public event EventHandler? MediaPlayPauseClicked;
    public event EventHandler? MediaNextClicked;

    public TaskbarWindow(HardwareMonitorService hms, MediaSessionService mss)
    {
        InitializeComponent();
        SystemBackdrop = new TransparentBackdrop(); // no black plate behind the frames
        _hms = hms;
        _mss = mss;
        PrevButton.Click += async (_, _) => { MediaPrevClicked?.Invoke(this, EventArgs.Empty); await SendToPlayer(_mss.PreviousAsync); };
        PlayPauseButton.Click += async (_, _) => { MediaPlayPauseClicked?.Invoke(this, EventArgs.Empty); await SendToPlayer(_mss.PlayPauseAsync); };
        NextButton.Click += async (_, _) => { MediaNextClicked?.Invoke(this, EventArgs.Empty); await SendToPlayer(_mss.NextAsync); };

        TitleClip.SizeChanged += (_, _) => UpdateTitleScroll();
        MediaTitle.SizeChanged += (_, _) => UpdateTitleScroll();
        CpuGraph.SizeChanged += (_, _) => RedrawGraphs();
        GpuGraph.SizeChanged += (_, _) => RedrawGraphs();
        // UI loop: every 1 s, copy hms.Latest onto the screen (cheap, never touches sensors).
        _uiTimer = DispatcherQueue.CreateTimer();
        _uiTimer.Interval = TimeSpan.FromSeconds(1);
        _uiTimer.Tick += (_, _) =>
        {
            ShowReadings(_hms.Latest);
            ShowMedia(_mss.Latest);
        };
        _uiTimer.Start();

        Closed += (_, _) => { _uiTimer.Stop(); _lava?.Dispose(); _lava = null; _audio.Dispose(); };
        RootGrid.ActualThemeChanged += (_, _) => Refresh();
        ShowModule(_settings.RightFrameModule);
        Refresh();
    }

    // ---------------------------------------------------------------- readings

    private void ShowReadings(HardwareReadings r)
    {
        UpdateCpu(r.CpuLoad, r.CpuTemp);
        UpdateGpu(r.GpuLoad, r.GpuTemp);

        double? ramUsage = null;
        if (r.RamUsedGb is float used && r.RamTotalGb is float total && total > 0)
        {
            ramUsage = used / total * 100;
            double? vramUsedGb = r.VramUsedMb / 1024.0;
            double? vramTotalGb = r.VramTotalMb / 1024.0;
            UpdateMemory(used, total, vramUsedGb, vramTotalGb);
        }
        SetLava(new LavaFrameInput(r.CpuLoad, r.CpuTemp, r.GpuTemp, ramUsage, r.GpuLoad));
    }

    /// <summary>usage in 0..100, tempC null when the sensor is unavailable.</summary>
    public void UpdateCpu(double? usage, double? tempC) => UpdateRow(CpuUsage, CpuTemp, _cpuHistory, usage, tempC);

    public void UpdateGpu(double? usage, double? tempC) => UpdateRow(GpuUsage, GpuTemp, _gpuHistory, usage, tempC);

    public void UpdateMemory(double ramUsedGb, double ramTotalGb, double? vramUsedGb, double? vramTotalGb)
    {
        RamBar.Value = ramTotalGb > 0 ? ramUsedGb / ramTotalGb * 100 : 0;
        RamText.Text = $"{ramUsedGb:0.0} / {ramTotalGb:0} GB";
        if (vramUsedGb is double vu && vramTotalGb is double vt && vt > 0)
        {
            VramBar.Value = vu / vt * 100;
            VramText.Text = $"{vu:0.0} / {vt:0} GB";
        }
        else
        {
            VramBar.Value = 0;
            VramText.Text = "n/a";
        }
    }

    public void SetMedia(string? title, string? artist, bool playing)
    {
        MediaTitle.Text = string.IsNullOrEmpty(title) ? "Nothing playing" : title;
        MediaArtist.Text = artist ?? "";
        PlayPauseButton.Content = playing ? "" : ""; // pause / play
    }

    private static string FormatTemp(float? temp) => temp is float t ? $"{t:0}°C" : "—";   // null = no sensor

    private void ShowMedia(MediaReadings m)
    {
        SetMedia(m.Title, m.Artist, m.IsPlaying);
        _ = SetCoverAsync(m.Cover);
        _audio.SetActive(_lava != null && m.IsPlaying); // listen only while a lamp is showing music
        PrevButton.IsEnabled = m.CanPrevious;
        PlayPauseButton.IsEnabled = m.CanPlayPause;
        NextButton.IsEnabled = m.CanNext;
    }

    /// <summary>Scroll the title only when it does not fit: pause, slide to the end, pause, start over.</summary>
    private void UpdateTitleScroll()
    {
        _titleScroll?.Stop();
        _titleScroll = null;
        TitleClip.Clip = new RectangleGeometry { Rect = new Rect(0, 0, TitleClip.ActualWidth, TitleClip.ActualHeight) };

        double overflow = MediaTitle.ActualWidth - TitleClip.ActualWidth;
        if (TitleClip.ActualWidth <= 0 || overflow <= 1) return;

        double pause = _settings.MediaTitleScrollPauseSeconds, speed = Math.Max(1, _settings.MediaTitleScrollSpeed); // seconds, pixels per second
        double end = pause + overflow / speed;
        var frames = new DoubleAnimationUsingKeyFrames { RepeatBehavior = RepeatBehavior.Forever };
        void Key(double seconds, double x) => frames.KeyFrames.Add(
            new LinearDoubleKeyFrame { KeyTime = KeyTime.FromTimeSpan(TimeSpan.FromSeconds(seconds)), Value = x });
        Key(0, 0);
        Key(pause, 0);
        Key(end, -overflow);
        Key(end + pause, -overflow);
        Storyboard.SetTarget(frames, TitleShift);
        Storyboard.SetTargetProperty(frames, "X");

        _titleScroll = new Storyboard();
        _titleScroll.Children.Add(frames);
        _titleScroll.Begin();
    }

    /// <summary>Null or undecodable art leaves CoverArt empty, which shows the placeholder underneath.</summary>
    private async Task SetCoverAsync(byte[]? bytes)
    {
        if (ReferenceEquals(bytes, _coverBytes)) return;
        _coverBytes = bytes;
        CoverArt.Background = null;
        if (bytes is null) return;
        try
        {
            var image = new BitmapImage { DecodePixelType = DecodePixelType.Logical, DecodePixelHeight = 36 };
            using var stream = new MemoryStream(bytes);
            await image.SetSourceAsync(stream.AsRandomAccessStream());
            if (ReferenceEquals(bytes, _coverBytes)) // the track may have changed while decoding
                CoverArt.Background = new ImageBrush { ImageSource = image, Stretch = Stretch.UniformToFill };
        }
        catch { } // unsupported format: keep the placeholder
    }

    private static async Task SendToPlayer(Func<Task> command)
    {
        try { await command(); }
        catch { } // the player closed before it got the click; the next tick updates the view
    }

    private void UpdateRow(TextBlock usageText, TextBlock tempText, Queue<double> history, double? usage, double? tempC)
    {
        usageText.Text = usage is double u ? $"{u:0}%" : "--%";
        tempText.Text = tempC is double t ? $"{t:0}°C" : "--°C";
        history.Enqueue(usage ?? 0);
        while (history.Count > HistoryLength) history.Dequeue();
        RedrawGraphs();
    }

    // ---------------------------------------------------------------- appearance

    /// <summary>Apply a settings snapshot. Must be called on the UI thread.</summary>
    public void ApplySettings(UserSettings s)
    {
        var old = _settings;
        _settings = s;

        ApplyLavaColors(s);
        ApplyLavaTuning(new LavaColorVariation(s.LavaSizeSpread, s.LavaChangeMeanSeconds, s.LavaChangeAlpha, s.LavaChangeBeta), s.LavaBubbleScale);
        if (_lava != null) _lava.FollowMusic = s.LavaFollowMusic;

        ShowModule(s.RightFrameModule);          // also re-applies lamp opacity and media options
        ApplyMediaOptions(s);
        ApplyLayout();
        ApplyTheme(s);
    }

    private void ApplyLavaColors(UserSettings s)
    {
        var stops = s.LavaColorStops
            .Select(x => new ColorStop(x.Position, ParseColor(x.Color) ?? Microsoft.UI.Colors.White))
            .OrderBy(x => x.Position).ToList();
        if (stops.Count < 2) return;
        ApplyColorBar(new LavaColorBar((ColorSource)(int)s.LavaColorSource, s.LavaColorMin, s.LavaColorMax, stops));
    }

    private static Windows.UI.Color? ParseColor(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex)) return null;
        var t = hex.Trim().TrimStart('#');
        if (t.Length == 6 && uint.TryParse(t, System.Globalization.NumberStyles.HexNumber, null, out var v))
            return Windows.UI.Color.FromArgb(255, (byte)(v >> 16), (byte)(v >> 8), (byte)v);
        return null;
    }

    private void ApplyMediaOptions(UserSettings s)
    {
        CoverPlate.Visibility = CoverTint.Visibility = CoverArt.Visibility = s.MediaShowCover ? Visibility.Visible : Visibility.Collapsed;
        MediaButtons.Visibility = s.MediaShowButtons ? Visibility.Visible : Visibility.Collapsed;
        UpdateTitleScroll();
    }

    /// <summary>Layout state (from the host) combined with the user's show/hide choices.</summary>
    private void ApplyLayout()
    {
        bool full = _layout == LayoutState.Full;
        bool cpuTemp = full && _settings.ShowTemp.Cpu, gpuTemp = full && _settings.ShowTemp.Gpu;
        CpuTemp.Visibility = cpuTemp ? Visibility.Visible : Visibility.Collapsed;
        GpuTemp.Visibility = gpuTemp ? Visibility.Visible : Visibility.Collapsed;
        CpuTempColumn.Width = new GridLength(cpuTemp ? 37 : 0);
        GpuTempColumn.Width = new GridLength(gpuTemp ? 37 : 0);
        CpuGraph.Visibility = GpuGraph.Visibility = _settings.ShowMiniGraphs ? Visibility.Visible : Visibility.Collapsed;
        RamText.Visibility = VramText.Visibility = full ? Visibility.Visible : Visibility.Collapsed;
        RamTextColumn.Width = VramTextColumn.Width = full ? new GridLength(75) : new GridLength(0);
        RightFrame.Visibility = _layout == LayoutState.Hidden ? Visibility.Collapsed : Visibility.Visible;
        LeftFrame.Margin = _layout == LayoutState.Hidden ? new Thickness(3, 2, 3, 2) : new Thickness(3, 2, 1.5, 2);
        RightColumn.Width = _layout == LayoutState.Hidden ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
    }

    /// <summary>Lava lamp colors.</summary>
    public void ApplyColorBar(LavaColorBar bar)
    {
        _colorBar = bar;
        if (_lava != null) _lava.ColorBar = bar;
    }

    /// <summary>How the blobs differ in color, and how big they start (multiplier, 1 = default).</summary>
    public void ApplyLavaTuning(LavaColorVariation variation, double bubbleScale)
    {
        _variation = variation;
        _bubbleScale = Math.Clamp(bubbleScale, 0.5, 2.2);
        if (_lava == null) return;
        _lava.Variation = _variation;
        _lava.BubbleScale = _bubbleScale;
    }

    /// <summary>Theme and graph style: repaint everything that depends on them.</summary>
    private void ApplyTheme(UserSettings s) => Refresh();

    /// <summary>Feed the lava lamp (1 Hz is enough; the renderer eases between samples).</summary>
    public void SetLava(LavaFrameInput input)
    {
        _lavaInput = input;
        _lava?.Apply(input, LavaStyleFor(_theme));
    }

    private static LavaStyle LavaStyleFor(ThemeStyle t) => t == ThemeStyle.Win11 ? LavaStyle.Soft : LavaStyle.Hard;

    private void ShowModule(RightModule module)
    {
        MemoryView.Visibility = module == RightModule.RamVram ? Visibility.Visible : Visibility.Collapsed;
        MediaView.Visibility = module == RightModule.Smtc ? Visibility.Visible : Visibility.Collapsed;
        bool lamp = module is RightModule.LavaLamp or RightModule.Smtc;
        LavaHost.Visibility = lamp ? Visibility.Visible : Visibility.Collapsed;
        LavaHost.Opacity = module == RightModule.Smtc ? (_settings.MediaLampBackground ? _settings.MediaLampOpacity : 0) : 1; // keep the title readable
        CustomImage.Visibility = module == RightModule.ImageGif ? Visibility.Visible : Visibility.Collapsed;

        // The renderer exists only while a module shows the lamp; it never animates while hidden.
        if (lamp)
        {
            _lava ??= new LavaLampRenderer(LavaHost) { Backdrop = ((SolidColorBrush)Res("FrameFillSolid")).Color, CornerRadius = _theme == ThemeStyle.Win11 ? 5 : 0, ColorBar = _colorBar, Variation = _variation, BubbleScale = _bubbleScale, FollowMusic = _settings.LavaFollowMusic, Audio = () => _audio.Active ? _audio.Read() : null };
            _lava.Paused = false;
            _lava.Apply(_lavaInput, LavaStyleFor(_theme));
        }
        else if (_lava != null)
        {
            _lava.Dispose();
            _lava = null;
            _audio.SetActive(false);
        }
    }

    /// <summary>Full: everything. Compact: drop temps and size text. Hidden: hardware frame only.</summary>
    public void SetLayoutState(LayoutState state)
    {
        _layout = state;
        ApplyLayout();
    }

    private static Brush? Custom(string? hex) => ParseColor(hex) is { } c ? new SolidColorBrush(c) : null;

    private Brush Res(string key)
    {
        var name = RootGrid.ActualTheme == ElementTheme.Light ? "Light" : "Dark";
        var dict = (ResourceDictionary)RootGrid.Resources.ThemeDictionaries[name];
        return (Brush)dict[key];
    }

    private void Refresh()
    {
        bool win11 = _theme == ThemeStyle.Win11;
        // Win11: rounded, thin border, translucent fill. Win10: square, no border, solid fill.
        foreach (var frame in new[] { LeftFrame, RightFrame })
        {
            frame.CornerRadius = new CornerRadius(win11 ? 6 : 0);
            frame.BorderThickness = new Thickness(win11 ? 1 : 0);
            frame.BorderBrush = Res("FrameBorder");
            frame.Background = Res(win11 ? "FrameFill" : "FrameFillSolid");
        }
        CoverPlate.CornerRadius = CoverTint.CornerRadius = CoverArt.CornerRadius = new CornerRadius(win11 ? 4 : 0);
        if (_lava != null)
        {
            _lava.Backdrop = ((SolidColorBrush)Res("FrameFillSolid")).Color;
            _lava.CornerRadius = _theme == ThemeStyle.Win11 ? 5 : 0; // frame radius 6 minus 1px border
            _lava.Apply(_lavaInput, LavaStyleFor(_theme));
        }
        RamBar.Foreground = Res("BarRam");
        VramBar.Foreground = Res("BarVram");
        RamBar.Background = VramBar.Background = Res("Track");
        RamBar.CornerRadius = VramBar.CornerRadius = new CornerRadius(win11 ? 2 : 0);
        RedrawGraphs();
    }

    // ---------------------------------------------------------------- mini graph

    private void RedrawGraphs()
    {
        DrawGraph(CpuGraph, _cpuHistory, Custom(_settings.Colors.GraphCpu) ?? Res("GraphCpu"));
        DrawGraph(GpuGraph, _gpuHistory, Custom(_settings.Colors.GraphGpu) ?? Res("GraphGpu"));
    }

    private void DrawGraph(Canvas canvas, Queue<double> history, Brush color)
    {
        canvas.Children.Clear();
        double w = canvas.ActualWidth, h = canvas.ActualHeight;
        if (w <= 0 || h <= 0 || history.Count < 2) return;

        var values = history.ToArray();
        double step = w / (HistoryLength - 1);
        double x0 = w - (values.Length - 1) * step; // newest sample sits on the right edge
        double Y(double v) => h - Math.Clamp(v, 0, 100) / 100 * (h - 1) - 0.5;

        if (_graph == GraphStyle.Bars)
        {
            // 15 rounded bars (latest ~15 samples), newest on the right.
            var recent = values.Length > BarCount ? values[^BarCount..] : values;
            double slot = w / BarCount;
            double bw = slot * 0.7;
            for (int i = 0; i < recent.Length; i++)
            {
                // The round cap (bar width) is the starting height; the reading adds the rest up to the full height.
                double bh = bw + Math.Clamp(recent[i], 0, 100) / 100 * (h - bw);
                var bar = new Rectangle { Width = bw, Height = bh, RadiusX = bw / 2, RadiusY = bw / 2, Fill = color };
                Canvas.SetLeft(bar, w - (recent.Length - i) * slot + (slot - bw) / 2);
                Canvas.SetTop(bar, h - bh);
                canvas.Children.Add(bar);
            }
            return;
        }

        var points = new PointCollection();
        for (int i = 0; i < values.Length; i++) points.Add(new Point(x0 + i * step, Y(values[i])));

        if (_graph == GraphStyle.AreaLine)
        {
            var area = new PointCollection();
            area.Add(new Point(x0, h));
            foreach (var p in points) area.Add(p);
            area.Add(new Point(x0 + (values.Length - 1) * step, h));
            canvas.Children.Add(new Polygon { Points = area, Fill = color, Opacity = _theme == ThemeStyle.Win11 ? 0.25 : 0.4 });
        }
        canvas.Children.Add(new Polyline
        {
            Points = points,
            Stroke = color,
            StrokeThickness = 1.5,
            StrokeLineJoin = PenLineJoin.Round,
        });
    }
}
