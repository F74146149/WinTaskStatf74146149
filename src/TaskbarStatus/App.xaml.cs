using TaskbarStatus.Platform;
using TaskbarStatus.Services;
using TaskbarStatus.UI;

namespace TaskbarStatus;

public partial class App : Microsoft.UI.Xaml.Application
{
    private static string iconpath = Path.Combine(AppContext.BaseDirectory, "Assets", "WTS.ico");
    private TaskbarWindow? _window;
    private string version = "0.1";
    private readonly HardwareMonitorService _hms = new();
    private readonly MediaSessionService _MSS = new();
    private readonly TrayService _TS = new(iconpath);
    private readonly SettingsService _SettingSer = new();
    private SettingsForm? _settingsForm;

    private void OpenSetting()
    {
        if (_settingsForm != null && !_settingsForm.IsDisposed)
        {
            _settingsForm.Activate();            
            return;
        }
        _settingsForm = new SettingsForm(_SettingSer);
        _settingsForm.FormClosed += (_, _) => _settingsForm = null;
        _settingsForm.Show();                     
    }
    private void onExit()
    {
        //queue to UI thread
        _window?.DispatcherQueue.TryEnqueue(() =>
        {
            _window.Close();
            Exit();
        }
        );
        }
    public App()
    {
        InitializeComponent();
    }

    protected override async void OnLaunched(Microsoft.UI.Xaml.LaunchActivatedEventArgs args)
    {
        _hms.Start(TimeSpan.FromSeconds(1));
        _MSS.Start(TimeSpan.FromSeconds(1));
        _TS.ApplyonSetting(OpenSetting);
        _TS.ApplyonExit(onExit);

        _TS.Start();
        _window = new TaskbarWindow(_hms, _MSS);
        _window.Closed += (_, _) => _hms.Dispose();
        await TaskbarHost.AttachAsync(_window, _window.TaskbarContent);
        _window.Activate();
    }
}
