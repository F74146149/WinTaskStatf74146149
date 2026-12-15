namespace TaskbarStatus.Services;

public sealed class TrayService
{
    private Action _onSettings;
    private Action? _onExit;
    private string _iconpath;

    // App tells us what to do for each click



    public TrayService(string iconpath)
    {
        _iconpath = iconpath;
    }
    public void ApplyonSetting(Action onSettings)
    {
        _onSettings = onSettings;
    }

    public void ApplyonExit(Action onExit)
    {
        _onExit = onExit;
    }

    public void Start()
    {
        var thread = new Thread(Run);
        thread.SetApartmentState(ApartmentState.STA);  // WinForms requires STA
        thread.IsBackground = true;                    // won't keep the app alive
        thread.Start();
    }

    private void Run()
    {
        Application.SetColorMode(SystemColorMode.System);   // dark or light, same as Windows
        var menu = new ContextMenuStrip { ShowImageMargin = false, Font = new Font("Segoe UI", 10) };
        using var tray = new NotifyIcon
        {
            Icon = new Icon(_iconpath),
            Text = "WinTaskStat",
            ContextMenuStrip = menu,
            Visible = true
        };

        menu.Items.Add("Settings", null, (_, _) => _onSettings());
        menu.Items.Add("Exit", null, (_, _) =>
            {
                tray.Visible = false;
                if(_onExit is not null)_onExit();
                Application.ExitThread();   // ends Application.Run() below
            });

        tray.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left) _onSettings();
        };

        Application.Run();
    }
}
