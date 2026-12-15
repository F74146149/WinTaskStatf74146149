using Microsoft.UI.Dispatching;
using TaskbarStatus.Services;

namespace TaskbarStatus.UI;

public sealed partial class TaskbarWindow : Microsoft.UI.Xaml.Window
{
    private readonly HardwareMonitorService _hms;
    private readonly MediaSessionService _MSS;
    private readonly DispatcherQueueTimer _uiTimer;

    internal Microsoft.UI.Xaml.FrameworkElement TaskbarContent => RootGrid;

    public TaskbarWindow(HardwareMonitorService hms, MediaSessionService mss)
    {
        InitializeComponent();
        _hms = hms;
        _MSS = mss;

        // UI loop: every 1 s, copy both Latest snapshots onto the screen (cheap, never touches sensors or players).
        _uiTimer = DispatcherQueue.CreateTimer();
        _uiTimer.Interval = TimeSpan.FromSeconds(1);
        _uiTimer.Tick += (_, _) =>
        {
            ShowReadings(_hms.Latest);
            ShowMedia(_MSS.Latest);
        };
        _uiTimer.Start();

        Closed += (_, _) => _uiTimer.Stop();
    }

    private void ShowReadings(HardwareReadings r)
    {
        TopText.Text = $"CPU {r.CpuLoad:0}% {FormatTemp(r.CpuTemp)}  RAM {r.RamUsedGb:0.0}/{r.RamTotalGb:0.0}GB";
        BottomText.Text = $"GPU {r.GpuLoad:0}% {FormatTemp(r.GpuTemp)}  VRAM {r.VramUsedMb / 1024:0.0}/{r.VramTotalMb / 1024:0.0}GB";
    }

    private static string FormatTemp(float? temp) => temp is float t ? $"{t:0}°C" : "—";   // null = no sensor

    private void ShowMedia(MediaReadings m)
    {
        if (m.Title is null) MediaText.Text = "No media";
        else if (string.IsNullOrEmpty(m.Artist)) MediaText.Text = m.Title;
        else MediaText.Text = $"{m.Title} – {m.Artist}";

        PlayPauseIcon.Glyph = m.IsPlaying ? "\uE769" : "\uE768";   // pause : play
        PreviousButton.IsEnabled = m.CanPrevious;
        PlayPauseButton.IsEnabled = m.CanPlayPause;
        NextButton.IsEnabled = m.CanNext;
    }

    private async void OnPreviousClick(object sender, Microsoft.UI.Xaml.RoutedEventArgs args) => await SendToPlayer(_MSS.PreviousAsync);
    private async void OnPlayPauseClick(object sender, Microsoft.UI.Xaml.RoutedEventArgs args) => await SendToPlayer(_MSS.PlayPauseAsync);
    private async void OnNextClick(object sender, Microsoft.UI.Xaml.RoutedEventArgs args) => await SendToPlayer(_MSS.NextAsync);

    private static async Task SendToPlayer(Func<Task> command)
    {
        try { await command(); }
        catch { }   // the player closed before it got the click; the next tick updates the view
    }

    private void buttonsayhiandexit(object sender, Microsoft.UI.Xaml.RoutedEventArgs args)
    {
        MessageBox.Show("hi and bye", "WTS");
        Close();
    }
}
