using System.ComponentModel;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using TaskbarStatus.Models;
using TaskbarStatus.Services;

namespace TaskbarStatus.UI;

/// <summary>
/// WinForms settings window styled after Windows 11 Settings (left navigation rail + rounded cards).
/// Every change updates UserSettings and persists to settings.json immediately.
/// Must be created and shown on an STA thread.
/// </summary>
public sealed class SettingsForm : Form
{
    // ───────── dwmapi ─────────
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWA_SYSTEMBACKDROP_TYPE = 38;
    private const int DWMSBT_TRANSIENTWINDOW = 3; // Acrylic
    private const int DWMWCP_ROUND = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct MARGINS { public int Left, Right, Top, Bottom; }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    [DllImport("dwmapi.dll")]
    private static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref MARGINS margins);

    // ───────── palette ─────────
    private static readonly Color SidebarBack = Color.FromArgb(26, 26, 29);
    private static readonly Color ContentBack = Color.FromArgb(32, 32, 35);
    private static readonly Color CardBack = Color.FromArgb(40, 40, 44);
    private static readonly Color CardBorder = Color.FromArgb(58, 58, 64);
    private static readonly Color InputBack = Color.FromArgb(52, 52, 57);
    private static readonly Color InputBorder = Color.FromArgb(86, 86, 94);
    private static readonly Color Accent = Color.FromArgb(91, 194, 248);
    private static readonly Color TextPrimary = Color.FromArgb(245, 245, 247);
    private static readonly Color TextMuted = Color.FromArgb(164, 164, 172);
    private static readonly Color TextDisabled = Color.FromArgb(118, 118, 126);

    // ───────── state ─────────
    private readonly SettingsService _service;
    private string? _imagePath;
    private bool _loading;

    private readonly List<NavButton> _navButtons = [];
    private readonly List<Panel> _pages = [];
    private Panel _contentHost = null!;
    private TableLayoutPanel _currentCardGrid = null!;

    // General
    private ComboBox _cboModule = null!;
    private ComboBox _cboTheme = null!;
    private ComboBox _cboGraphStyle = null!;
    private NumericUpDown _numRefresh = null!;
    private CheckBox _chkStartup = null!;

    // Hardware
    private CheckBox _chkCpuUsage = null!, _chkGpuUsage = null!, _chkCpuTemp = null!, _chkGpuTemp = null!, _chkGraphs = null!;
    private ColorButton _btnText = null!, _btnGraphCpu = null!, _btnGraphGpu = null!, _btnWarning = null!;
    private NumericUpDown _numWarnCpu = null!, _numWarnGpu = null!;

    // Lava lamp
    private ComboBox _cboColorSrc = null!;
    private NumericUpDown _numColorMin = null!, _numColorMax = null!;
    private Label _lblColorUnit = null!;
    private ColorBarEditor _colorBar = null!;
    private Button _btnStopColor = null!, _btnRemoveStop = null!;
    private TrackBar _trkSpread = null!;
    private Label _lblSpread = null!;
    private NumericUpDown _numChangeMean = null!, _numChangeAlpha = null!, _numChangeBeta = null!;
    private TimeSpreadChart _timeSpreadChart = null!;
    private ComboBox _cboMotion = null!;
    private CheckBox _chkFollowMusic = null!, _chkRamSize = null!;
    private TrackBar _trkBubbleScale = null!, _trkIntensity = null!;
    private Label _lblBubbleScale = null!, _lblIntensity = null!;
    private NumericUpDown _numFps = null!;

    // Media & Image
    private CheckBox _chkMediaCover = null!, _chkMediaButtons = null!, _chkMediaLampBg = null!;
    private TrackBar _trkMediaOpacity = null!;
    private Label _lblMediaOpacity = null!;
    private NumericUpDown _numScrollSpeed = null!, _numScrollPause = null!;
    private Label _lblImage = null!;
    private ComboBox _cboFit = null!;

    public SettingsForm(SettingsService service)
    {
        _service = service;

        AutoScaleDimensions = new SizeF(96f, 96f);
        AutoScaleMode = AutoScaleMode.Dpi;

        Text = "WinTaskStat Settings";
        Font = new Font("Segoe UI", 9.5f);
        ForeColor = TextPrimary;
        BackColor = ContentBack;
        FormBorderStyle = FormBorderStyle.FixedSingle; // FixedDialog 會隱藏標題列圖示，改用 FixedSingle 才能顯示左上角 icon
        ShowIcon = true;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(760, 640);
        ShowInTaskbar = true;

        var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "WTS.ico");
        if (File.Exists(iconPath)) Icon = new Icon(iconPath);

        BuildUi();
        WireAutoSave();
        LoadToUi(_service.Current);
        SelectPage(0);
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        var area = Screen.FromControl(this).WorkingArea;
        if (Height > area.Height)
        {
            Height = area.Height;
            CenterToScreen();
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int dark = 1;
        DwmSetWindowAttribute(Handle, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
        int corner = DWMWCP_ROUND;
        DwmSetWindowAttribute(Handle, DWMWA_WINDOW_CORNER_PREFERENCE, ref corner, sizeof(int));
    }

    // ───────── UI construction ─────────
    private void BuildUi()
    {
        var sidebar = new Panel
        {
            Dock = DockStyle.Left,
            Width = 176,
            BackColor = SidebarBack,
            Padding = new Padding(12, 16, 12, 16)
        };

        _contentHost = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = ContentBack
        };

        Controls.Add(_contentHost);
        Controls.Add(sidebar);

        string[] navTitles = ["General", "Hardware", "Lava lamp", "Media & Image"];
        // Add in reverse because DockStyle.Top stacks from bottom to top in Controls order.
        for (int i = navTitles.Length - 1; i >= 0; i--)
        {
            int idx = i;
            var btn = new NavButton(navTitles[i])
            {
                Dock = DockStyle.Top,
                Height = 38,
                Margin = new Padding(0, 0, 0, 4)
            };
            btn.Click += (_, _) => SelectPage(idx);
            sidebar.Controls.Add(btn);
            _navButtons.Insert(0, btn);

            // Small vertical spacer between nav items
            sidebar.Controls.Add(new Panel { Dock = DockStyle.Top, Height = 4, BackColor = SidebarBack });
        }

        _pages.Add(BuildGeneralPage());
        _pages.Add(BuildHardwarePage());
        _pages.Add(BuildLavaLampPage());
        _pages.Add(BuildMediaImagePage());

        foreach (var page in _pages)
        {
            page.Dock = DockStyle.Fill;
            page.Visible = false;
            _contentHost.Controls.Add(page);
        }
    }

    private void SelectPage(int index)
    {
        for (int i = 0; i < _pages.Count; i++)
        {
            _pages[i].Visible = i == index;
            _navButtons[i].Selected = i == index;
        }
    }

    private Panel BuildGeneralPage()
    {
        var (scroll, stack) = CreatePage("General", "Choose the right taskbar module, visual style, and refresh rate.");

        AddCard(stack, "TASKBAR");
        _cboModule = Combo(
            ("RAM + VRAM", RightModule.RamVram),
            ("SMTC / Now playing", RightModule.Smtc),
            ("Live lava lamp", RightModule.LavaLamp),
            ("Image / GIF", RightModule.ImageGif));
        Row("Right module:", _cboModule);

        _cboTheme = Combo(
            ("Windows 11 (rounded)", ThemeStyle.Win11),
            ("Windows 10 (flat)", ThemeStyle.Win10));
        Row("Theme style:", _cboTheme);

        _cboGraphStyle = Combo(
            ("Area line", GraphStyle.AreaLine),
            ("Line", GraphStyle.Line),
            ("Bars", GraphStyle.Bars));
        Row("Graph style:", _cboGraphStyle);

        AddCard(stack, "SYSTEM");
        _numRefresh = Num(250, 5000, 50, 86);
        Row("Refresh (ms):", Flow(_numRefresh, Hint("250 – 5000 ms")));

        _chkStartup = Check("Start with Windows");
        Row("Startup:", _chkStartup);

        return scroll;
    }

    private Panel BuildHardwarePage()
    {
        var (scroll, stack) = CreatePage("Hardware", "Configure CPU and GPU readouts, mini graphs, colors, and temperature warnings.");

        AddCard(stack, "DISPLAY");
        _chkCpuUsage = Check("CPU usage");
        _chkGpuUsage = Check("GPU usage");
        Row("Show usage:", Flow(_chkCpuUsage, _chkGpuUsage));

        _chkCpuTemp = Check("CPU temp");
        _chkGpuTemp = Check("GPU temp");
        Row("Show temp:", Flow(_chkCpuTemp, _chkGpuTemp));

        _chkGraphs = Check("Show mini graphs");
        Row("Mini graphs:", _chkGraphs);

        AddCard(stack, "COLORS");
        _btnText = new ColorButton(allowNull: true);
        var clearText = FlatButton("Default", (_, _) => { _btnText.Value = null; SaveFromUi(); }, width: 76);
        Row("Text color:", Flow(_btnText, clearText));

        _btnGraphCpu = new ColorButton(allowNull: true);
        _btnGraphGpu = new ColorButton(allowNull: true);
        var clearGraph = FlatButton("Default", (_, _) => { _btnGraphCpu.Value = null; _btnGraphGpu.Value = null; SaveFromUi(); }, width: 76);
        Row("Graph colors:", Flow(Caption("CPU"), _btnGraphCpu, Caption("GPU"), _btnGraphGpu, clearGraph));

        _btnWarning = new ColorButton();
        Row("Warning color:", _btnWarning);

        AddCard(stack, "WARNINGS");
        _numWarnCpu = Num(40, 120, 1, 74);
        _numWarnGpu = Num(40, 120, 1, 74);
        Row("Warning (°C):", Flow(Caption("CPU"), _numWarnCpu, Caption("GPU"), _numWarnGpu, Hint("40 – 120 °C")));

        return scroll;
    }

    private Panel BuildLavaLampPage()
    {
        var (scroll, stack) = CreatePage("Lava lamp", "These apply when the right frame is Live lava lamp or Now playing.");

        AddCard(stack, "COLOR");
        _cboColorSrc = Combo(
            ("Max temperature", LavaColorSource.MaxTemp),
            ("CPU temperature", LavaColorSource.CpuTemp),
            ("GPU temperature", LavaColorSource.GpuTemp),
            ("CPU usage", LavaColorSource.CpuUsage),
            ("GPU usage", LavaColorSource.GpuUsage),
            ("RAM usage", LavaColorSource.RamUsage),
            ("Volume", LavaColorSource.Volume));
        Row("Color changes by:", _cboColorSrc);

        _numColorMin = DecimalNum(-20, 150, 1, 0, 74);
        _numColorMax = DecimalNum(-20, 150, 1, 0, 74);
        _lblColorUnit = Hint("°C (min < max)");
        Row("Range:", Flow(Caption("Min"), _numColorMin, Caption("Max"), _numColorMax, _lblColorUnit));

        // Interactive color bar + stop action buttons + helper text
        _colorBar = new ColorBarEditor { Width = 360, Height = 38, Margin = new Padding(0, 2, 0, 6) };
        _btnStopColor = FlatButton("Stop color…", (_, _) => PickSelectedStopColor(), width: 118);
        _btnRemoveStop = FlatButton("Remove stop", (_, _) => _colorBar.RemoveSelected(), width: 118);
        var stopHint = Hint("Drag to move · click to add · right-click to remove");
        stopHint.Margin = new Padding(0, 4, 0, 2);

        var barBlock = new TableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1,
            BackColor = CardBack,
            Margin = Padding.Empty
        };
        barBlock.Controls.Add(_colorBar);
        barBlock.Controls.Add(Flow(_btnStopColor, _btnRemoveStop));
        barBlock.Controls.Add(stopHint);
        Row("Color bar:", barBlock);

        _trkSpread = Slider(0, 100, 220);
        _lblSpread = ValueLabel("15%");
        _trkSpread.ValueChanged += (_, _) => _lblSpread.Text = $"{_trkSpread.Value}%";
        Row("Blob difference:", Flow(_trkSpread, _lblSpread));

        _numChangeMean = DecimalNum(0.2m, 5.0m, 0.1m, 1, 74);
        Row("Change time (s):", Flow(_numChangeMean, Hint("mean per blob, 0.2 – 5")));

        _numChangeAlpha = DecimalNum(0.05m, 5.0m, 0.05m, 2, 74);
        _numChangeBeta = DecimalNum(0.5m, 5.0m, 0.1m, 1, 74);
        Row("Spread / shape:", Flow(Caption("α"), _numChangeAlpha, Caption("β"), _numChangeBeta));

        _timeSpreadChart = new TimeSpreadChart { Width = 360, Height = 92, Margin = new Padding(0, 4, 0, 2) };
        Row("Time spread:", _timeSpreadChart);

        AddCard(stack, "MOTION & SIZE");
        _cboMotion = Combo(("CPU usage", MotionSource.CpuUsage), ("GPU usage", MotionSource.GpuUsage));
        Row("Motion source:", _cboMotion);

        _chkFollowMusic = Check("React to music volume & beat");
        Row("Follow music:", _chkFollowMusic);

        _chkRamSize = Check("RAM usage controls blob size");
        Row("RAM mapping:", _chkRamSize);

        _trkBubbleScale = Slider(50, 200, 220);
        _trkBubbleScale.SmallChange = 5;
        _trkBubbleScale.LargeChange = 10;
        _lblBubbleScale = ValueLabel("100%");
        _trkBubbleScale.ValueChanged += (_, _) => _lblBubbleScale.Text = $"{_trkBubbleScale.Value}%";
        Row("Bubble scale:", Flow(_trkBubbleScale, _lblBubbleScale));

        _trkIntensity = Slider(20, 200, 220);
        _lblIntensity = ValueLabel("1.00");
        _trkIntensity.ValueChanged += (_, _) => _lblIntensity.Text = (_trkIntensity.Value / 100.0).ToString("0.00");
        Row("Intensity:", Flow(_trkIntensity, _lblIntensity));

        _numFps = Num(15, 60, 5, 74);
        Row("FPS:", Flow(_numFps, Hint("15 – 60")));

        return scroll;
    }

    private Panel BuildMediaImagePage()
    {
        var (scroll, stack) = CreatePage("Media & Image", "Configure the Now playing (SMTC) panel and custom Image / GIF module.");

        AddCard(stack, "NOW PLAYING (SMTC)");
        _chkMediaCover = Check("Show album cover");
        _chkMediaButtons = Check("Show media buttons");
        Row("Display:", Flow(_chkMediaCover, _chkMediaButtons));

        _chkMediaLampBg = Check("Show lava lamp behind Now playing");
        Row("Background:", _chkMediaLampBg);

        _trkMediaOpacity = Slider(10, 100, 220);
        _lblMediaOpacity = ValueLabel("45%");
        _trkMediaOpacity.ValueChanged += (_, _) => _lblMediaOpacity.Text = $"{_trkMediaOpacity.Value}%";
        Row("Lamp opacity:", Flow(_trkMediaOpacity, _lblMediaOpacity));

        _numScrollSpeed = Num(10, 100, 5, 74);
        Row("Scroll speed:", Flow(_numScrollSpeed, Hint("10 – 100 px / s")));

        _numScrollPause = DecimalNum(0m, 5m, 0.5m, 1, 74);
        Row("Scroll pause (s):", Flow(_numScrollPause, Hint("0 – 5 s before & after")));

        AddCard(stack, "IMAGE / GIF");
        _lblImage = new Label
        {
            AutoSize = false,
            AutoEllipsis = true,
            Width = 190,
            Height = 26,
            TextAlign = ContentAlignment.MiddleLeft,
            ForeColor = TextMuted,
            BackColor = CardBack,
            Margin = new Padding(6, 2, 0, 2)
        };
        var choose = FlatButton("Choose file…", (_, _) => ChooseImage(), width: 104);
        var clear = FlatButton("Clear", (_, _) => { SetImagePath(null); SaveFromUi(); }, width: 68);
        Row("File:", Flow(choose, clear, _lblImage));

        _cboFit = Combo(("Fit", ImageFitMode.Fit), ("Fill", ImageFitMode.Fill));
        Row("Fit mode:", _cboFit);

        return scroll;
    }

    // ───────── Layout helpers ─────────
    private (Panel scroll, TableLayoutPanel stack) CreatePage(string title, string subtitle)
    {
        var scroll = new Panel
        {
            AutoScroll = true,
            BackColor = ContentBack,
            Padding = new Padding(26, 22, 26, 22)
        };

        var stack = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1,
            BackColor = ContentBack,
            Margin = Padding.Empty,
            Padding = new Padding(0, 0, 0, 16)
        };
        stack.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        var lblTitle = new Label
        {
            Text = title,
            AutoSize = true,
            Font = new Font("Segoe UI Semibold", 18f),
            ForeColor = TextPrimary,
            BackColor = ContentBack,
            Margin = new Padding(0, 0, 0, 4)
        };

        var lblSub = new Label
        {
            Text = subtitle,
            AutoSize = true,
            Font = new Font("Segoe UI", 9.5f),
            ForeColor = TextMuted,
            BackColor = ContentBack,
            Margin = new Padding(0, 0, 0, 16)
        };

        stack.Controls.Add(lblTitle);
        stack.Controls.Add(lblSub);
        scroll.Controls.Add(stack);
        return (scroll, stack);
    }

    private void AddCard(TableLayoutPanel stack, string sectionHeader)
    {
        var card = new RoundedCard
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(18, 14, 18, 14),
            Margin = new Padding(0, 0, 0, 14)
        };

        var grid = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 2,
            BackColor = CardBack,
            Margin = Padding.Empty
        };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 138));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        var hdr = new Label
        {
            Text = sectionHeader,
            AutoSize = true,
            Font = new Font("Segoe UI Semibold", 8.5f),
            ForeColor = Accent,
            BackColor = CardBack,
            Margin = new Padding(0, 0, 0, 10)
        };
        grid.Controls.Add(hdr);
        grid.SetColumnSpan(hdr, 2);

        card.Controls.Add(grid);
        stack.Controls.Add(card);
        _currentCardGrid = grid;
    }

    private void Row(string label, Control control)
    {
        var l = new Label
        {
            Text = label,
            AutoSize = true,
            ForeColor = TextPrimary,
            BackColor = CardBack,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(0, 7, 10, 7)
        };
        control.Margin = new Padding(0, 4, 0, 4);
        control.Anchor = AnchorStyles.Left;
        _currentCardGrid.Controls.Add(l);
        _currentCardGrid.Controls.Add(control);
    }

    private static FlowLayoutPanel Flow(params Control[] children)
    {
        var f = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = false,
            FlowDirection = FlowDirection.LeftToRight,
            BackColor = CardBack,
            Margin = Padding.Empty
        };
        f.Controls.AddRange(children);
        return f;
    }

    private static Label Caption(string text) => new()
    {
        Text = text,
        AutoSize = true,
        ForeColor = TextPrimary,
        BackColor = CardBack,
        Margin = new Padding(4, 6, 6, 0)
    };

    private static Label Hint(string text) => new()
    {
        Text = text,
        AutoSize = true,
        Font = new Font("Segoe UI", 8.8f),
        ForeColor = TextMuted,
        BackColor = CardBack,
        Margin = new Padding(8, 6, 0, 0)
    };

    private static Label ValueLabel(string text) => new()
    {
        Text = text,
        AutoSize = true,
        ForeColor = TextMuted,
        BackColor = CardBack,
        Margin = new Padding(8, 5, 0, 0)
    };

    private static CheckBox Check(string text) => new()
    {
        Text = text,
        AutoSize = true,
        ForeColor = TextPrimary,
        BackColor = CardBack,
        Margin = new Padding(0, 4, 18, 4)
    };

    private static NumericUpDown Num(int min, int max, int step, int width) =>
        DecimalNum(min, max, step, 0, width);

    private static NumericUpDown DecimalNum(decimal min, decimal max, decimal step, int decimals, int width) => new()
    {
        Minimum = min,
        Maximum = max,
        Increment = step,
        DecimalPlaces = decimals,
        Width = width,
        BackColor = InputBack,
        ForeColor = TextPrimary,
        BorderStyle = BorderStyle.FixedSingle,
        Margin = new Padding(0, 3, 10, 3)
    };

    private static TrackBar Slider(int min, int max, int width) => new()
    {
        Minimum = min,
        Maximum = max,
        TickStyle = TickStyle.None,
        AutoSize = false,
        Width = width,
        Height = 26,
        BackColor = CardBack,
        Margin = new Padding(0, 2, 0, 2)
    };

    private static Button FlatButton(string text, EventHandler onClick, int width = 96)
    {
        var b = new RoundedButton
        {
            Text = text,
            Width = width,
            Height = 28,
            Margin = new Padding(0, 2, 8, 2)
        };
        b.Click += onClick;
        return b;
    }

    private sealed record Choice<T>(string Text, T Value)
    {
        public override string ToString() => Text;
    }

    private static ComboBox Combo<T>(params (string text, T value)[] items)
    {
        var c = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            FlatStyle = FlatStyle.Flat,
            Width = 220,
            BackColor = InputBack,
            ForeColor = TextPrimary
        };
        foreach (var (text, value) in items) c.Items.Add(new Choice<T>(text, value));
        c.SelectedIndex = 0;
        return c;
    }

    private static T Selected<T>(ComboBox c) => ((Choice<T>)c.SelectedItem!).Value;

    private static void Select<T>(ComboBox c, T value)
    {
        foreach (Choice<T> item in c.Items)
        {
            if (EqualityComparer<T>.Default.Equals(item.Value, value)) { c.SelectedItem = item; return; }
        }
        c.SelectedIndex = 0;
    }

    // ───────── Auto-save wiring ─────────
    private void WireAutoSave()
    {
        EventHandler save = (_, _) => SaveFromUi();

        // General
        _cboModule.SelectedIndexChanged += save;
        _cboTheme.SelectedIndexChanged += save;
        _cboGraphStyle.SelectedIndexChanged += save;
        _numRefresh.ValueChanged += save;
        _chkStartup.CheckedChanged += save;

        // Hardware
        _chkCpuUsage.CheckedChanged += save;
        _chkGpuUsage.CheckedChanged += save;
        _chkCpuTemp.CheckedChanged += save;
        _chkGpuTemp.CheckedChanged += save;
        _chkGraphs.CheckedChanged += save;
        _btnText.ColorChanged += save;
        _btnGraphCpu.ColorChanged += save;
        _btnGraphGpu.ColorChanged += save;
        _btnWarning.ColorChanged += save;
        _numWarnCpu.ValueChanged += save;
        _numWarnGpu.ValueChanged += save;

        // Lava lamp
        _cboColorSrc.SelectedIndexChanged += (_, _) =>
        {
            if (_loading) return;
            UpdateColorRangeBounds(clampCurrentValues: true);
            SaveFromUi();
        };
        _numColorMin.ValueChanged += (_, _) =>
        {
            if (_loading) return;
            if (_numColorMin.Value >= _numColorMax.Value)
                _numColorMax.Value = Math.Min(_numColorMax.Maximum, _numColorMin.Value + 1);
            SaveFromUi();
        };
        _numColorMax.ValueChanged += (_, _) =>
        {
            if (_loading) return;
            if (_numColorMax.Value <= _numColorMin.Value)
                _numColorMin.Value = Math.Max(_numColorMin.Minimum, _numColorMax.Value - 1);
            SaveFromUi();
        };
        _colorBar.SelectionChanged += (_, _) => UpdateStopButtons();
        _colorBar.StopsChanged += (_, _) =>
        {
            UpdateStopButtons();
            SaveFromUi();
        };
        _trkSpread.ValueChanged += save;

        EventHandler updateTimeSpread = (_, _) =>
        {
            _timeSpreadChart.SetParameters((double)_numChangeMean.Value, (double)_numChangeAlpha.Value, (double)_numChangeBeta.Value);
            SaveFromUi();
        };
        _numChangeMean.ValueChanged += updateTimeSpread;
        _numChangeAlpha.ValueChanged += updateTimeSpread;
        _numChangeBeta.ValueChanged += updateTimeSpread;

        _cboMotion.SelectedIndexChanged += save;
        _chkFollowMusic.CheckedChanged += save;
        _chkRamSize.CheckedChanged += save;
        _trkBubbleScale.ValueChanged += save;
        _trkIntensity.ValueChanged += save;
        _numFps.ValueChanged += save;

        // Media & Image
        _chkMediaCover.CheckedChanged += save;
        _chkMediaButtons.CheckedChanged += save;
        _chkMediaLampBg.CheckedChanged += save;
        _trkMediaOpacity.ValueChanged += save;
        _numScrollSpeed.ValueChanged += save;
        _numScrollPause.ValueChanged += save;
        _cboFit.SelectedIndexChanged += save;
    }

    private void UpdateColorRangeBounds(bool clampCurrentValues)
    {
        var src = Selected<LavaColorSource>(_cboColorSrc);
        bool isTemp = src is LavaColorSource.MaxTemp or LavaColorSource.CpuTemp or LavaColorSource.GpuTemp;
        decimal minBound = isTemp ? -20m : 0m;
        decimal maxBound = isTemp ? 150m : 100m;

        _lblColorUnit.Text = isTemp ? "°C (min < max)" : "% (min < max)";

        if (clampCurrentValues)
        {
            bool prevLoading = _loading;
            _loading = true;
            try
            {
                decimal curMin = Math.Clamp(_numColorMin.Value, minBound, maxBound);
                decimal curMax = Math.Clamp(_numColorMax.Value, minBound, maxBound);
                if (curMin >= curMax)
                {
                    curMin = isTemp ? 35m : 0m;
                    curMax = isTemp ? 90m : 100m;
                }
                _numColorMin.Minimum = minBound;
                _numColorMin.Maximum = maxBound;
                _numColorMax.Minimum = minBound;
                _numColorMax.Maximum = maxBound;
                _numColorMin.Value = curMin;
                _numColorMax.Value = curMax;
            }
            finally
            {
                _loading = prevLoading;
            }
        }
        else
        {
            _numColorMin.Minimum = minBound;
            _numColorMin.Maximum = maxBound;
            _numColorMax.Minimum = minBound;
            _numColorMax.Maximum = maxBound;
        }
    }

    private void UpdateStopButtons()
    {
        _btnRemoveStop.Enabled = _colorBar.CanRemove;
    }

    private void PickSelectedStopColor()
    {
        var current = ParseHex(_colorBar.SelectedColorHex, Color.White);
        using var dlg = new ColorDialog { FullOpen = true, Color = current };
        if (dlg.ShowDialog(this) == DialogResult.OK)
        {
            _colorBar.SetSelectedColor(dlg.Color);
        }
    }

    // ───────── Image picking ─────────
    private void ChooseImage()
    {
        using var dlg = new OpenFileDialog
        {
            Title = "Choose image or GIF",
            Filter = "Images (*.gif;*.png;*.jpg;*.jpeg)|*.gif;*.png;*.jpg;*.jpeg|All files (*.*)|*.*"
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;

        if (!File.Exists(dlg.FileName))
        {
            MessageBox.Show(this, "The selected image file no longer exists.", "WinTaskStat",
                            MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        string imported;
        try { imported = _service.ImportImage(dlg.FileName); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, $"Could not copy the image:\n{ex.Message}", "WinTaskStat",
                            MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        SetImagePath(imported);
        SaveFromUi();
    }

    private void SetImagePath(string? path)
    {
        _imagePath = path;
        _lblImage.Text = string.IsNullOrEmpty(path) ? "(none)" : Path.GetFileName(path);
    }

    // ───────── Settings <-> UI ─────────
    private void LoadToUi(UserSettings s)
    {
        _loading = true;
        try
        {
            // General
            Select(_cboModule, s.RightFrameModule);
            Select(_cboTheme, s.ThemeStyle);
            Select(_cboGraphStyle, s.GraphStyle);
            _numRefresh.Value = ClampDec(s.RefreshMs, _numRefresh);
            _chkStartup.Checked = s.StartWithWindows;

            // Hardware
            _chkCpuUsage.Checked = s.ShowUsage.Cpu;
            _chkGpuUsage.Checked = s.ShowUsage.Gpu;
            _chkCpuTemp.Checked = s.ShowTemp.Cpu;
            _chkGpuTemp.Checked = s.ShowTemp.Gpu;
            _chkGraphs.Checked = s.ShowMiniGraphs;
            _btnText.SetHex(s.Colors.Text);
            _btnGraphCpu.SetHex(s.Colors.GraphCpu);
            _btnGraphGpu.SetHex(s.Colors.GraphGpu);
            _btnWarning.SetHex(s.Colors.Warning);
            _numWarnCpu.Value = ClampDec(s.WarningTempC.Cpu, _numWarnCpu);
            _numWarnGpu.Value = ClampDec(s.WarningTempC.Gpu, _numWarnGpu);

            // Lava lamp
            Select(_cboColorSrc, s.LavaColorSource);
            UpdateColorRangeBounds(clampCurrentValues: false);
            _numColorMin.Value = ClampDec((decimal)s.LavaColorMin, _numColorMin);
            _numColorMax.Value = ClampDec((decimal)s.LavaColorMax, _numColorMax);
            _colorBar.SetStops(s.LavaColorStops);
            UpdateStopButtons();

            _trkSpread.Value = Math.Clamp((int)Math.Round(s.LavaSizeSpread * 100), _trkSpread.Minimum, _trkSpread.Maximum);
            _lblSpread.Text = $"{_trkSpread.Value}%";

            _numChangeMean.Value = ClampDec((decimal)s.LavaChangeMeanSeconds, _numChangeMean);
            _numChangeAlpha.Value = ClampDec((decimal)s.LavaChangeAlpha, _numChangeAlpha);
            _numChangeBeta.Value = ClampDec((decimal)s.LavaChangeBeta, _numChangeBeta);
            _timeSpreadChart.SetParameters(s.LavaChangeMeanSeconds, s.LavaChangeAlpha, s.LavaChangeBeta);

            Select(_cboMotion, s.LavaLamp.MotionSource);
            _chkFollowMusic.Checked = s.LavaFollowMusic;
            _chkRamSize.Checked = s.LavaLamp.UseRamForBlobSize;
            _trkBubbleScale.Value = Math.Clamp((int)Math.Round(s.LavaBubbleScale * 100), _trkBubbleScale.Minimum, _trkBubbleScale.Maximum);
            _lblBubbleScale.Text = $"{_trkBubbleScale.Value}%";
            _trkIntensity.Value = Math.Clamp((int)Math.Round(s.LavaLamp.Intensity * 100), _trkIntensity.Minimum, _trkIntensity.Maximum);
            _lblIntensity.Text = (_trkIntensity.Value / 100.0).ToString("0.00");
            _numFps.Value = ClampDec(s.LavaLamp.Fps, _numFps);

            // Media & Image
            _chkMediaCover.Checked = s.MediaShowCover;
            _chkMediaButtons.Checked = s.MediaShowButtons;
            _chkMediaLampBg.Checked = s.MediaLampBackground;
            _trkMediaOpacity.Value = Math.Clamp((int)Math.Round(s.MediaLampOpacity * 100), _trkMediaOpacity.Minimum, _trkMediaOpacity.Maximum);
            _lblMediaOpacity.Text = $"{_trkMediaOpacity.Value}%";
            _numScrollSpeed.Value = ClampDec((decimal)s.MediaTitleScrollSpeed, _numScrollSpeed);
            _numScrollPause.Value = ClampDec((decimal)s.MediaTitleScrollPauseSeconds, _numScrollPause);

            SetImagePath(s.ImageGif.FilePath);
            Select(_cboFit, s.ImageGif.FitMode);
        }
        finally
        {
            _loading = false;
        }
    }

    private UserSettings ReadFromUi() => _service.Current with
    {
        RightFrameModule = Selected<RightModule>(_cboModule),
        ThemeStyle = Selected<ThemeStyle>(_cboTheme),
        GraphStyle = Selected<GraphStyle>(_cboGraphStyle),
        ShowUsage = new CpuGpu<bool>(_chkCpuUsage.Checked, _chkGpuUsage.Checked),
        ShowTemp = new CpuGpu<bool>(_chkCpuTemp.Checked, _chkGpuTemp.Checked),
        WarningTempC = new CpuGpu<int>((int)_numWarnCpu.Value, (int)_numWarnGpu.Value),
        ShowMiniGraphs = _chkGraphs.Checked,
        RefreshMs = (int)_numRefresh.Value,
        StartWithWindows = _chkStartup.Checked,
        Colors = new ColorSettings(
            Text: _btnText.Hex,
            GraphCpu: _btnGraphCpu.Hex,
            GraphGpu: _btnGraphGpu.Hex,
            Warning: _btnWarning.Hex ?? "#DC2626"),
        LavaLamp = new LavaLampSettings(
            MotionSource: Selected<MotionSource>(_cboMotion),
            UseRamForBlobSize: _chkRamSize.Checked,
            Intensity: _trkIntensity.Value / 100.0,
            Fps: (int)_numFps.Value),
        LavaColorSource = Selected<LavaColorSource>(_cboColorSrc),
        LavaColorMin = (double)_numColorMin.Value,
        LavaColorMax = (double)_numColorMax.Value,
        LavaColorStops = _colorBar.GetStops(),
        LavaSizeSpread = _trkSpread.Value / 100.0,
        LavaChangeMeanSeconds = (double)_numChangeMean.Value,
        LavaChangeAlpha = (double)_numChangeAlpha.Value,
        LavaChangeBeta = (double)_numChangeBeta.Value,
        LavaBubbleScale = _trkBubbleScale.Value / 100.0,
        LavaFollowMusic = _chkFollowMusic.Checked,
        MediaShowCover = _chkMediaCover.Checked,
        MediaLampBackground = _chkMediaLampBg.Checked,
        MediaLampOpacity = _trkMediaOpacity.Value / 100.0,
        MediaTitleScrollSpeed = (double)_numScrollSpeed.Value,
        MediaTitleScrollPauseSeconds = (double)_numScrollPause.Value,
        MediaShowButtons = _chkMediaButtons.Checked,
        ImageGif = new ImageGifSettings(
            FilePath: _imagePath,
            FitMode: Selected<ImageFitMode>(_cboFit))
    };

    private void SaveFromUi()
    {
        if (_loading) return;

        var s = ReadFromUi();
        try { _service.Save(s); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, $"Could not save settings:\n{ex.Message}", "WinTaskStat",
                            MessageBoxButtons.OK, MessageBoxIcon.Error);
            LoadToUi(_service.Current);
        }
    }

    private static decimal ClampDec(decimal value, NumericUpDown control) =>
        Math.Clamp(value, control.Minimum, control.Maximum);

    private static Color ParseHex(string? hex, Color fallback)
    {
        try { return string.IsNullOrWhiteSpace(hex) ? fallback : ColorTranslator.FromHtml(hex); }
        catch { return fallback; }
    }

    private static string ToHex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    private static GraphicsPath RoundedRect(RectangleF r, float radius)
    {
        float d = radius * 2f;
        var path = new GraphicsPath();
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    // ───────── Custom controls ─────────
    private sealed class NavButton : Control
    {
        private bool _selected;
        private bool _hovered;

        public NavButton(string text)
        {
            Text = text;
            DoubleBuffered = true;
            Cursor = Cursors.Hand;
            Font = new Font("Segoe UI", 9.5f);
            ForeColor = TextPrimary;
            BackColor = SidebarBack;
        }

        [Browsable(false)]
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public bool Selected
        {
            get => _selected;
            set { if (_selected != value) { _selected = value; Invalidate(); } }
        }

        protected override void OnMouseEnter(EventArgs e) { _hovered = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hovered = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(SidebarBack);

            if (_selected || _hovered)
            {
                var bg = _selected ? Color.FromArgb(48, 48, 54) : Color.FromArgb(38, 38, 43);
                using var path = RoundedRect(new RectangleF(0, 1, Width - 1, Height - 2), 6);
                using var brush = new SolidBrush(bg);
                g.FillPath(brush, path);
            }

            if (_selected)
            {
                using var pill = RoundedRect(new RectangleF(2, 9, 3.5f, Height - 18), 1.75f);
                using var brush = new SolidBrush(Accent);
                g.FillPath(brush, pill);
            }

            TextRenderer.DrawText(g, Text, Font, new Rectangle(16, 0, Width - 20, Height),
                _selected ? TextPrimary : Color.FromArgb(220, 220, 226),
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
        }
    }

    private sealed class RoundedCard : Panel
    {
        public RoundedCard()
        {
            DoubleBuffered = true;
            BackColor = ContentBack;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var rect = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            using var path = RoundedRect(rect, 8f);
            using var fill = new SolidBrush(CardBack);
            using var pen = new Pen(CardBorder, 1f);
            g.FillPath(fill, path);
            g.DrawPath(pen, path);
        }
    }

    private sealed class RoundedButton : Button
    {
        private bool _hovered;

        public RoundedButton()
        {
            DoubleBuffered = true;
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            Cursor = Cursors.Hand;
            Font = new Font("Segoe UI", 9f);
            ForeColor = TextPrimary;
            BackColor = CardBack;
        }

        protected override void OnMouseEnter(EventArgs e) { _hovered = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hovered = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Parent?.BackColor ?? CardBack);

            var fillCol = !Enabled
                ? Color.FromArgb(44, 44, 48)
                : (_hovered ? Color.FromArgb(64, 64, 70) : InputBack);
            var borderCol = !Enabled ? Color.FromArgb(60, 60, 66) : InputBorder;

            using var path = RoundedRect(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), 5f);
            using var fill = new SolidBrush(fillCol);
            using var pen = new Pen(borderCol, 1f);
            g.FillPath(fill, path);
            g.DrawPath(pen, path);

            TextRenderer.DrawText(g, Text, Font, ClientRectangle,
                Enabled ? TextPrimary : TextDisabled,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }
    }

    private sealed class ColorButton : Button
    {
        private readonly bool _allowNull;
        private Color? _value;

        public ColorButton(bool allowNull = false)
        {
            _allowNull = allowNull;
            FlatStyle = FlatStyle.Flat;
            UseVisualStyleBackColor = false;
            FlatAppearance.BorderColor = InputBorder;
            Width = 88;
            Height = 26;
            Margin = new Padding(0, 2, 8, 2);
            Cursor = Cursors.Hand;
            Sync();
        }

        public event EventHandler? ColorChanged;

        [Browsable(false)]
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public Color? Value
        {
            get => _value;
            set { _value = _allowNull ? value : (value ?? Color.White); Sync(); }
        }

        [Browsable(false)]
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public string? Hex => _value is Color c ? ToHex(c) : null;

        public void SetHex(string? hex)
        {
            try { Value = string.IsNullOrWhiteSpace(hex) ? null : ColorTranslator.FromHtml(hex); }
            catch (Exception ex) when (ex is ArgumentException or FormatException) { Value = null; }
        }

        protected override void OnClick(EventArgs e)
        {
            using var dlg = new ColorDialog { FullOpen = true, Color = _value ?? Color.White };
            if (dlg.ShowDialog(FindForm()) == DialogResult.OK)
            {
                Value = dlg.Color;
                ColorChanged?.Invoke(this, EventArgs.Empty);
            }
            base.OnClick(e);
        }

        private void Sync()
        {
            if (_value is Color c)
            {
                BackColor = c;
                ForeColor = (0.299 * c.R + 0.587 * c.G + 0.114 * c.B) > 140 ? Color.Black : Color.White;
                Text = Hex;
            }
            else
            {
                BackColor = InputBack;
                ForeColor = TextMuted;
                Text = "Default";
            }
        }
    }

    /// <summary>Interactive gradient color-stop bar: drag handles to move, click bar to add (up to 8), right-click handle to remove.</summary>
    private sealed class ColorBarEditor : Control
    {
        private const int MaxStops = 8;
        private const int PadX = 8;
        private const int HandleW = 10;

        private readonly List<(double Pos, Color Col)> _stops =
        [
            (0.0, Color.FromArgb(0x7F, 0xD4, 0xFF)),
            (1.0, Color.FromArgb(0xFF, 0x5A, 0x2A))
        ];
        private int _selected;
        private bool _dragging;

        public event EventHandler? SelectionChanged;
        public event EventHandler? StopsChanged;

        public ColorBarEditor()
        {
            DoubleBuffered = true;
            BackColor = CardBack;
            Cursor = Cursors.Hand;
        }

        public bool CanRemove => _stops.Count > 2;
        public string SelectedColorHex => ToHex(_stops[Math.Clamp(_selected, 0, _stops.Count - 1)].Col);

        public void SetStops(IReadOnlyList<LavaColorStop> stops)
        {
            _stops.Clear();
            foreach (var st in stops.OrderBy(s => s.Position).Take(MaxStops))
                _stops.Add((Math.Clamp(st.Position, 0.0, 1.0), ParseHex(st.Color, Color.White)));

            if (_stops.Count < 2)
            {
                _stops.Clear();
                _stops.Add((0.0, Color.FromArgb(0x7F, 0xD4, 0xFF)));
                _stops.Add((1.0, Color.FromArgb(0xFF, 0x5A, 0x2A)));
            }
            _selected = Math.Clamp(_selected, 0, _stops.Count - 1);
            Invalidate();
            SelectionChanged?.Invoke(this, EventArgs.Empty);
        }

        public IReadOnlyList<LavaColorStop> GetStops() =>
            _stops.OrderBy(s => s.Pos).Select(s => new LavaColorStop(Math.Round(s.Pos, 4), ToHex(s.Col))).ToArray();

        public void SetSelectedColor(Color color)
        {
            if (_selected < 0 || _selected >= _stops.Count) return;
            _stops[_selected] = (_stops[_selected].Pos, color);
            Invalidate();
            StopsChanged?.Invoke(this, EventArgs.Empty);
        }

        public void RemoveSelected()
        {
            if (!CanRemove || _selected < 0 || _selected >= _stops.Count) return;
            _stops.RemoveAt(_selected);
            _selected = Math.Clamp(_selected, 0, _stops.Count - 1);
            Invalidate();
            SelectionChanged?.Invoke(this, EventArgs.Empty);
            StopsChanged?.Invoke(this, EventArgs.Empty);
        }

        private Rectangle BarRect => new(PadX, 7, Math.Max(10, Width - PadX * 2), Height - 14);

        private float PosToX(double pos) => BarRect.Left + (float)(Math.Clamp(pos, 0.0, 1.0) * BarRect.Width);

        private double XToPos(int x) => Math.Clamp((x - BarRect.Left) / (double)BarRect.Width, 0.0, 1.0);

        private int HitTestHandle(int x)
        {
            int best = -1;
            float bestDist = HandleW + 4;
            for (int i = 0; i < _stops.Count; i++)
            {
                float d = Math.Abs(x - PosToX(_stops[i].Pos));
                if (d <= bestDist) { bestDist = d; best = i; }
            }
            return best;
        }

        private Color SampleAt(double pos)
        {
            var ordered = _stops.OrderBy(s => s.Pos).ToArray();
            if (pos <= ordered[0].Pos) return ordered[0].Col;
            for (int i = 1; i < ordered.Length; i++)
            {
                var a = ordered[i - 1];
                var b = ordered[i];
                if (pos > b.Pos) continue;
                double f = b.Pos == a.Pos ? 1.0 : (pos - a.Pos) / (b.Pos - a.Pos);
                return Color.FromArgb(
                    (int)(a.Col.R + (b.Col.R - a.Col.R) * f),
                    (int)(a.Col.G + (b.Col.G - a.Col.G) * f),
                    (int)(a.Col.B + (b.Col.B - a.Col.B) * f));
            }
            return ordered[^1].Col;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            int hit = HitTestHandle(e.X);

            if (e.Button == MouseButtons.Right)
            {
                if (hit >= 0 && CanRemove)
                {
                    _selected = hit;
                    RemoveSelected();
                }
                return;
            }

            if (e.Button != MouseButtons.Left) return;

            if (hit >= 0)
            {
                _selected = hit;
                _dragging = true;
                Invalidate();
                SelectionChanged?.Invoke(this, EventArgs.Empty);
            }
            else if (_stops.Count < MaxStops)
            {
                double pos = XToPos(e.X);
                var col = SampleAt(pos);
                _stops.Add((pos, col));
                _selected = _stops.Count - 1;
                _dragging = true;
                Invalidate();
                SelectionChanged?.Invoke(this, EventArgs.Empty);
                StopsChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!_dragging || _selected < 0 || _selected >= _stops.Count) return;
            _stops[_selected] = (XToPos(e.X), _stops[_selected].Col);
            Invalidate();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (!_dragging) return;
            _dragging = false;

            // Keep stops ordered while preserving selection on the moved stop.
            var moved = _stops[_selected];
            _stops.Sort((a, b) => a.Pos.CompareTo(b.Pos));
            _selected = _stops.IndexOf(moved);
            Invalidate();
            SelectionChanged?.Invoke(this, EventArgs.Empty);
            StopsChanged?.Invoke(this, EventArgs.Empty);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(CardBack);

            var bar = BarRect;
            var ordered = _stops.OrderBy(s => s.Pos).ToArray();

            // Paint horizontal gradient strip pixel-by-pixel via segments so duplicate positions (hard stops) render accurately.
            using (var clip = RoundedRect(bar, 3f))
            {
                g.SetClip(clip);
                for (int px = bar.Left; px < bar.Right; px++)
                {
                    double t = (px - bar.Left) / (double)Math.Max(1, bar.Width - 1);
                    using var pen = new Pen(SampleAt(t));
                    g.DrawLine(pen, px, bar.Top, px, bar.Bottom);
                }
                g.ResetClip();
            }

            using (var borderPen = new Pen(Color.FromArgb(90, 90, 98), 1f))
            using (var clip = RoundedRect(bar, 3f))
                g.DrawPath(borderPen, clip);

            // Draw handles (selected last so it sits on top)
            for (int i = 0; i < _stops.Count; i++)
                if (i != _selected) DrawHandle(g, i, selected: false);
            if (_selected >= 0 && _selected < _stops.Count)
                DrawHandle(g, _selected, selected: true);
        }

        private void DrawHandle(Graphics g, int idx, bool selected)
        {
            float cx = PosToX(_stops[idx].Pos);
            var r = new RectangleF(cx - HandleW / 2f, 3f, HandleW, Height - 6f);
            using var path = RoundedRect(r, 2f);
            using var fill = new SolidBrush(_stops[idx].Col);
            g.FillPath(fill, path);

            using var outer = new Pen(selected ? Accent : Color.FromArgb(225, 225, 232), selected ? 2f : 1.3f);
            g.DrawPath(outer, path);
        }
    }

    /// <summary>Live preview of the generalized-normal color transition time distribution (matching LavaColorVariation).</summary>
    private sealed class TimeSpreadChart : Control
    {
        private const double Shortest = 0.2;
        private double _mean = 0.5;
        private double _alpha = 1.25;
        private double _beta = 1.5;

        public TimeSpreadChart()
        {
            DoubleBuffered = true;
            BackColor = CardBack;
        }

        public void SetParameters(double mean, double alpha, double beta)
        {
            _mean = Math.Clamp(mean, 0.2, 5.0);
            _alpha = Math.Clamp(alpha, 0.05, 5.0);
            _beta = Math.Clamp(beta, 0.5, 5.0);
            Invalidate();
        }

        private double Pdf(double t) => Math.Exp(-Math.Pow(Math.Abs(t - _mean) / _alpha, _beta));

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(CardBack);

            float padL = 6f, padR = 8f, padT = 16f, padB = 20f;
            var plot = new RectangleF(padL, padT, Width - padL - padR, Height - padT - padB);
            if (plot.Width <= 10 || plot.Height <= 10) return;

            double maxT = Math.Max(1.0, Math.Ceiling((_mean + _alpha * 1.6) * 2.0) / 2.0);
            const int samples = 160;
            var pts = new PointF[samples + 1];
            double weightedSum = 0, weightSum = 0;

            for (int i = 0; i <= samples; i++)
            {
                double t = maxT * i / samples;
                double y = Pdf(t);
                if (t >= Shortest)
                {
                    weightedSum += t * y;
                    weightSum += y;
                }
                float px = plot.Left + (float)(t / maxT * plot.Width);
                float py = plot.Bottom - (float)(y * (plot.Height - 4));
                pts[i] = new PointF(px, py);
            }

            double avg = weightSum > 0 ? weightedSum / weightSum : Shortest;
            float cutX = plot.Left + (float)(Math.Min(Shortest, maxT) / maxT * plot.Width);

            // Fill under curve: muted gray for rejected (< 0.2s), translucent cyan for active (>= 0.2s)
            using (var areaPath = new GraphicsPath())
            {
                areaPath.AddLine(plot.Left, plot.Bottom, pts[0].X, pts[0].Y);
                areaPath.AddLines(pts);
                areaPath.AddLine(pts[^1].X, pts[^1].Y, plot.Right, plot.Bottom);
                areaPath.CloseFigure();

                g.SetClip(new RectangleF(plot.Left, plot.Top, Math.Max(0, cutX - plot.Left), plot.Height + 1));
                using (var grayFill = new SolidBrush(Color.FromArgb(95, 130, 130, 140)))
                    g.FillPath(grayFill, areaPath);

                g.SetClip(new RectangleF(cutX, plot.Top, Math.Max(0, plot.Right - cutX), plot.Height + 1));
                using (var cyanFill = new SolidBrush(Color.FromArgb(65, 91, 194, 248)))
                    g.FillPath(cyanFill, areaPath);

                g.ResetClip();
            }

            // Curve stroke: gray left of 0.2s, cyan right of 0.2s
            g.SetClip(new RectangleF(plot.Left - 1, plot.Top - 2, Math.Max(0, cutX - plot.Left + 1), plot.Height + 4));
            using (var grayPen = new Pen(Color.FromArgb(150, 150, 160), 1.8f))
                g.DrawLines(grayPen, pts);

            g.SetClip(new RectangleF(cutX, plot.Top - 2, Math.Max(0, plot.Right - cutX + 2), plot.Height + 4));
            using (var cyanPen = new Pen(Accent, 2f))
                g.DrawLines(cyanPen, pts);
            g.ResetClip();

            // Dashed vertical line at effective average
            float avgX = plot.Left + (float)(Math.Clamp(avg, 0, maxT) / maxT * plot.Width);
            using (var dash = new Pen(Color.FromArgb(180, 220, 225, 235), 1f) { DashStyle = DashStyle.Dash })
                g.DrawLine(dash, avgX, plot.Top + 2, avgX, plot.Bottom);

            // Top-right average label
            using var smallFont = new Font("Segoe UI", 8.5f);
            TextRenderer.DrawText(g, $"avg {avg:0.00} s", smallFont,
                new Rectangle(0, 0, Width - 4, 18), TextPrimary,
                TextFormatFlags.Right | TextFormatFlags.Top);

            // Bottom axis labels: 0.0, mid, maxT
            int axisY = (int)plot.Bottom + 3;
            TextRenderer.DrawText(g, "0.0", smallFont, new Point((int)plot.Left - 2, axisY), TextMuted);
            TextRenderer.DrawText(g, $"{maxT / 2.0:0.0}", smallFont,
                new Rectangle((int)(plot.Left + plot.Width / 2f - 24), axisY, 48, 16), TextMuted,
                TextFormatFlags.HorizontalCenter);
            TextRenderer.DrawText(g, $"{maxT:0.0}", smallFont,
                new Rectangle((int)plot.Right - 40, axisY, 42, 16), TextMuted,
                TextFormatFlags.Right);
        }
    }
}
