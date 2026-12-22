using System.ComponentModel;
using System.Drawing.Drawing2D;
using System.Globalization;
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
    private readonly Font _fontBody = new("Segoe UI", 9.5f);
    private readonly Font _fontTitle = new("Segoe UI Semibold", 18f);
    private readonly Font _fontSection = new("Segoe UI Semibold", 8.5f);
    private readonly Font _fontSmall = new("Segoe UI", 8.5f);
    private readonly Font _fontButton = new("Segoe UI", 9f);
    private Icon? _windowIcon;
    private string? _imagePath;
    private bool _loading;

    private readonly List<NavButton> _navButtons = [];
    private readonly List<Panel> _pages = [];
    private Panel _contentHost = null!;
    private TableLayoutPanel _currentCardGrid = null!;

    // General
    private RoundedComboBox _cboModule = null!;
    private RoundedComboBox _cboTheme = null!;
    private RoundedComboBox _cboGraphStyle = null!;
    private RoundedNumericUpDown _numRefresh = null!;
    private CheckBox _chkStartup = null!;

    // Hardware
    private CheckBox _chkCpuUsage = null!, _chkGpuUsage = null!, _chkCpuTemp = null!, _chkGpuTemp = null!, _chkGraphs = null!;
    private ColorButton _btnText = null!, _btnGraphCpu = null!, _btnGraphGpu = null!, _btnWarning = null!;
    private RoundedNumericUpDown _numWarnCpu = null!, _numWarnGpu = null!;

    // Lava lamp
    private RoundedComboBox _cboColorSrc = null!;
    private RoundedNumericUpDown _numColorMin = null!, _numColorMax = null!;
    private Label _lblColorUnit = null!;
    private ColorBarEditor _colorBar = null!;
    private Button _btnStopColor = null!, _btnRemoveStop = null!;
    private FluentSlider _trkSpread = null!;
    private Label _lblSpread = null!;
    private RoundedNumericUpDown _numChangeMean = null!, _numChangeAlpha = null!, _numChangeBeta = null!;
    private TimeSpreadChart _timeSpreadChart = null!;
    private RoundedComboBox _cboMotion = null!;
    private CheckBox _chkFollowMusic = null!, _chkRamSize = null!;
    private FluentSlider _trkBubbleScale = null!, _trkIntensity = null!;
    private Label _lblBubbleScale = null!, _lblIntensity = null!;
    private RoundedNumericUpDown _numFps = null!;

    // Media & Image
    private CheckBox _chkMediaCover = null!, _chkMediaButtons = null!, _chkMediaLampBg = null!;
    private FluentSlider _trkMediaOpacity = null!;
    private Label _lblMediaOpacity = null!;
    private RoundedNumericUpDown _numScrollSpeed = null!, _numScrollPause = null!;
    private Label _lblImage = null!;
    private RoundedComboBox _cboFit = null!;

    public SettingsForm(SettingsService service)
    {
        _service = service;

        SuspendLayout();
        AutoScaleDimensions = new SizeF(96f, 96f);
        AutoScaleMode = AutoScaleMode.Dpi;

        Text = "WinTaskStat Settings";
        Font = _fontBody;
        ForeColor = TextPrimary;
        BackColor = ContentBack;
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowIcon = true;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(800, 640);
        ShowInTaskbar = true;

        var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "WTS.ico");
        if (File.Exists(iconPath))
        {
            _windowIcon = new Icon(iconPath);
            Icon = _windowIcon;
        }

        BuildUi();
        ResumeLayout(false);
        PerformLayout();

        WireAutoSave();
        LoadToUi(_service.Current);
        SelectPage(0);
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        var area = Screen.FromControl(this).WorkingArea;
        bool resized = false;
        if (Width > area.Width) { Width = area.Width; resized = true; }
        if (Height > area.Height) { Height = area.Height; resized = true; }
        if (resized) CenterToScreen();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int dark = 1;
        DwmSetWindowAttribute(Handle, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
        int corner = DWMWCP_ROUND;
        DwmSetWindowAttribute(Handle, DWMWA_WINDOW_CORNER_PREFERENCE, ref corner, sizeof(int));
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _windowIcon?.Dispose();
            _windowIcon = null;
            _fontBody.Dispose();
            _fontTitle.Dispose();
            _fontSection.Dispose();
            _fontSmall.Dispose();
            _fontButton.Dispose();
        }
        base.Dispose(disposing);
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
        _lblColorUnit = Hint("°C");
        Row("Range:", Flow(Caption("Min"), _numColorMin, Caption("Max"), _numColorMax, _lblColorUnit));

        // Interactive color bar + stop action buttons + helper text
        _colorBar = new ColorBarEditor { Dock = DockStyle.Top, Height = 38, Margin = new Padding(0, 2, 0, 6) };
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
        barBlock.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        barBlock.Controls.Add(_colorBar);
        barBlock.Controls.Add(Flow(_btnStopColor, _btnRemoveStop));
        barBlock.Controls.Add(stopHint);
        Row("Color bar:", barBlock, fillWidth: true);

        _trkSpread = Slider(0, 100, 220);
        _lblSpread = ValueLabel("15%");
        _trkSpread.ValueChanged += (_, _) => _lblSpread.Text = $"{_trkSpread.Value}%";
        Row("Blob difference:", Flow(_trkSpread, _lblSpread));

        _numChangeMean = DecimalNum(0.2m, 5.0m, 0.1m, 1, 74);
        Row("Change time (s):", Flow(_numChangeMean, Hint("mean per blob, 0.2 – 5")));

        _numChangeAlpha = DecimalNum(0.05m, 5.0m, 0.05m, 2, 74);
        _numChangeBeta = DecimalNum(0.5m, 5.0m, 0.1m, 1, 74);
        Row("Spread / shape:", Flow(Caption("α"), _numChangeAlpha, Caption("β"), _numChangeBeta));

        _timeSpreadChart = new TimeSpreadChart { Width = 320, Height = 96, Font = _fontSmall, Margin = new Padding(0, 4, 0, 2) };
        Row("Time spread:", _timeSpreadChart, fillWidth: true);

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
            Font = _fontTitle,
            ForeColor = TextPrimary,
            BackColor = ContentBack,
            Margin = new Padding(0, 0, 0, 4)
        };

        var lblSub = new Label
        {
            Text = subtitle,
            AutoSize = true,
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
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 148));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        var hdr = new Label
        {
            Text = sectionHeader,
            AutoSize = true,
            Font = _fontSection,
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

    private void Row(string label, Control control, bool fillWidth = false)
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
        control.Anchor = fillWidth ? (AnchorStyles.Left | AnchorStyles.Right) : AnchorStyles.Left;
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

    private Label Hint(string text) => new()
    {
        Text = text,
        AutoSize = true,
        Font = _fontSmall,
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

    private static CheckBox Check(string text) => new RoundedCheckBox
    {
        Text = text,
        ForeColor = TextPrimary,
        BackColor = CardBack,
        Margin = new Padding(0, 4, 18, 4)
    };

    private static RoundedNumericUpDown Num(int min, int max, int step, int width) =>
        DecimalNum(min, max, step, 0, width);

    private static RoundedNumericUpDown DecimalNum(decimal min, decimal max, decimal step, int decimals, int width) => new()
    {
        Minimum = min,
        Maximum = max,
        Increment = step,
        DecimalPlaces = decimals,
        Width = Math.Max(width, 82),
        Height = 28,
        Margin = new Padding(0, 3, 10, 3)
    };

    private static FluentSlider Slider(int min, int max, int width) => new()
    {
        Minimum = min,
        Maximum = max,
        Width = width,
        Height = 26,
        Margin = new Padding(0, 2, 0, 2)
    };

    private Button FlatButton(string text, EventHandler onClick, int width = 96)
    {
        var b = new RoundedButton
        {
            Text = text,
            Font = _fontButton,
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

    private static RoundedComboBox Combo<T>(params (string text, T value)[] items)
    {
        var c = new RoundedComboBox
        {
            Width = 220,
            Height = 30
        };
        foreach (var (text, value) in items) c.Items.Add(new Choice<T>(text, value));
        c.SelectedIndex = 0;
        return c;
    }

    private static T Selected<T>(RoundedComboBox c) => ((Choice<T>)c.SelectedItem!).Value;

    private static void Select<T>(RoundedComboBox c, T value)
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

        _lblColorUnit.Text = isTemp ? "°C" : "%";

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

    private static decimal ClampDec(decimal value, RoundedNumericUpDown control) =>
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
    /// <summary>Windows 11 Fluent-style slider: rounded capsule track + circular thumb with animated accent core.</summary>
    private sealed class FluentSlider : Control
    {
        private int _min;
        private int _max = 100;
        private int _value;
        private int _smallChange = 1;
        private int _largeChange = 10;
        private bool _hovered;
        private bool _dragging;

        public event EventHandler? ValueChanged;

        public FluentSlider()
        {
            SetStyle(
                ControlStyles.UserPaint |
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.ResizeRedraw |
                ControlStyles.Selectable,
                true);

            Cursor = Cursors.Hand;
            BackColor = CardBack;
        }

        [Browsable(false)]
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public int Minimum
        {
            get => _min;
            set { _min = value; if (_max < _min) _max = _min; Value = Math.Clamp(_value, _min, _max); Invalidate(); }
        }

        [Browsable(false)]
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public int Maximum
        {
            get => _max;
            set { _max = value; if (_min > _max) _min = _max; Value = Math.Clamp(_value, _min, _max); Invalidate(); }
        }

        [Browsable(false)]
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public int SmallChange
        {
            get => _smallChange;
            set => _smallChange = Math.Max(1, value);
        }

        [Browsable(false)]
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public int LargeChange
        {
            get => _largeChange;
            set => _largeChange = Math.Max(1, value);
        }

        [Browsable(false)]
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public int Value
        {
            get => _value;
            set
            {
                int clamped = Math.Clamp(value, _min, _max);
                if (clamped == _value) return;
                _value = clamped;
                Invalidate();
                ValueChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        private float DpiScale => DeviceDpi / 96f;
        private float ThumbRadius => 9f * DpiScale;
        private float TrackLeft => ThumbRadius + 2f;
        private float TrackRight => Math.Max(TrackLeft + 1f, Width - ThumbRadius - 2f);

        private int XToValue(int x)
        {
            double frac = Math.Clamp((x - TrackLeft) / (TrackRight - TrackLeft), 0.0, 1.0);
            double raw = _min + frac * (_max - _min);
            if (_smallChange > 1)
                raw = _min + Math.Round((raw - _min) / _smallChange) * _smallChange;
            return Math.Clamp((int)Math.Round(raw), _min, _max);
        }

        protected override void OnMouseEnter(EventArgs e) { _hovered = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hovered = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            Focus();
            _dragging = true;
            Capture = true;
            Value = XToValue(e.X);
            Invalidate();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_dragging) Value = XToValue(e.X);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (_dragging)
            {
                _dragging = false;
                Capture = false;
                Invalidate();
            }
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (!Enabled) return;
            Value = _value + (e.Delta > 0 ? _smallChange : -_smallChange);
            if (e is HandledMouseEventArgs h) h.Handled = true;
        }

        protected override bool IsInputKey(Keys keyData) =>
            keyData is Keys.Left or Keys.Right or Keys.Home or Keys.End || base.IsInputKey(keyData);

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Left) { Value = _value - _smallChange; e.Handled = true; }
            else if (e.KeyCode == Keys.Right) { Value = _value + _smallChange; e.Handled = true; }
            else if (e.KeyCode == Keys.PageDown) { Value = _value - _largeChange; e.Handled = true; }
            else if (e.KeyCode == Keys.PageUp) { Value = _value + _largeChange; e.Handled = true; }
            else if (e.KeyCode == Keys.Home) { Value = _min; e.Handled = true; }
            else if (e.KeyCode == Keys.End) { Value = _max; e.Handled = true; }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Parent?.BackColor ?? CardBack);

            float scale = DpiScale;
            float left = TrackLeft;
            float right = TrackRight;
            float cy = Height / 2f;
            float trackH = 4f * scale;
            float trackR = trackH / 2f;

            double frac = _max > _min ? (_value - _min) / (double)(_max - _min) : 0.0;
            float thumbX = left + (float)(frac * (right - left));

            // Full background track
            using (var bgPath = RoundedRect(new RectangleF(left, cy - trackR, right - left, trackH), trackR))
            using (var bgBrush = new SolidBrush(Color.FromArgb(82, 82, 92)))
                g.FillPath(bgBrush, bgPath);

            // Active filled track
            float activeW = Math.Max(0f, thumbX - left);
            if (activeW > 0.5f)
            {
                using var fillPath = RoundedRect(new RectangleF(left, cy - trackR, activeW, trackH), trackR);
                using var fillBrush = new SolidBrush(Enabled ? Accent : Color.FromArgb(85, 130, 155));
                g.FillPath(fillBrush, fillPath);
            }

            // Outer circular thumb ring
            float outerR = ThumbRadius;
            var outerRect = new RectangleF(thumbX - outerR, cy - outerR, outerR * 2f, outerR * 2f);
            using (var ringBrush = new SolidBrush(Color.FromArgb(62, 62, 70)))
            using (var ringPen = new Pen(Focused ? Accent : Color.FromArgb(110, 110, 122), 1.1f))
            {
                g.FillEllipse(ringBrush, outerRect);
                g.DrawEllipse(ringPen, outerRect);
            }

            // Inner accent core (expands on hover, shrinks slightly while dragging — Fluent Win11 style)
            float coreR = (_dragging ? 4.2f : (_hovered ? 6.2f : 5.0f)) * scale;
            var coreRect = new RectangleF(thumbX - coreR, cy - coreR, coreR * 2f, coreR * 2f);
            using var coreBrush = new SolidBrush(Enabled ? Accent : TextDisabled);
            g.FillEllipse(coreBrush, coreRect);
        }
    }

    private sealed class RoundedComboBox : Control
    {
        private int _selectedIndex = -1;
        private bool _hovered;
        private bool _open;
        private DateTime _lastClosedUtc;
        private ToolStripDropDown? _dropDown;

        public List<object> Items { get; } = [];
        public event EventHandler? SelectedIndexChanged;

        public RoundedComboBox()
        {
            SetStyle(
                ControlStyles.UserPaint |
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.ResizeRedraw |
                ControlStyles.Selectable,
                true);

            Cursor = Cursors.Hand;
            ForeColor = TextPrimary;
            BackColor = CardBack;
        }

        [Browsable(false)]
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public int SelectedIndex
        {
            get => _selectedIndex;
            set
            {
                int next = Items.Count == 0 ? -1 : Math.Clamp(value, 0, Items.Count - 1);
                if (next == _selectedIndex) return;
                _selectedIndex = next;
                Invalidate();
                SelectedIndexChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        [Browsable(false)]
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public object? SelectedItem
        {
            get => _selectedIndex >= 0 && _selectedIndex < Items.Count ? Items[_selectedIndex] : null;
            set => SelectedIndex = value is null ? -1 : Items.IndexOf(value);
        }

        private float DpiScale => DeviceDpi / 96f;

        protected override void OnMouseEnter(EventArgs e) { _hovered = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hovered = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left || Items.Count == 0) return;
            Focus();

            // Prevent immediate reopen when clicking the button itself to dismiss the popup.
            if ((DateTime.UtcNow - _lastClosedUtc).TotalMilliseconds < 150) return;
            if (_open) _dropDown?.Close();
            else ShowDropDown();
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (!Enabled || Items.Count == 0) return;
            int delta = e.Delta > 0 ? -1 : 1;
            SelectedIndex = Math.Clamp(_selectedIndex + delta, 0, Items.Count - 1);
            if (e is HandledMouseEventArgs h) h.Handled = true;
        }

        protected override bool IsInputKey(Keys keyData) =>
            keyData is Keys.Up or Keys.Down or Keys.Enter or Keys.Space || base.IsInputKey(keyData);

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (Items.Count == 0) return;
            if (e.KeyCode == Keys.Down) { SelectedIndex = Math.Min(Items.Count - 1, _selectedIndex + 1); e.Handled = true; }
            else if (e.KeyCode == Keys.Up) { SelectedIndex = Math.Max(0, _selectedIndex - 1); e.Handled = true; }
            else if (e.KeyCode is Keys.Space or Keys.Enter) { ShowDropDown(); e.Handled = true; }
        }

        private void ShowDropDown()
        {
            if (Items.Count == 0) return;
            _dropDown?.Dispose();

            int itemH = (int)Math.Round(32f * DpiScale);
            int pad = (int)Math.Round(4f * DpiScale);
            int listH = Items.Count * itemH + pad * 2;
            var list = new PopupList(Items, _selectedIndex, itemH, pad, Font)
            {
                Size = new Size(Width, listH)
            };

            var host = new ToolStripControlHost(list)
            {
                AutoSize = false,
                Padding = Padding.Empty,
                Margin = Padding.Empty,
                Size = list.Size
            };

            var dd = new ToolStripDropDown
            {
                AutoSize = false,
                Padding = Padding.Empty,
                Margin = Padding.Empty,
                BackColor = Color.FromArgb(42, 42, 48),
                DropShadowEnabled = true,
                Size = new Size(list.Width + 2, list.Height + 2)
            };
            dd.Items.Add(host);

            list.ItemChosen += (_, idx) =>
            {
                dd.Close();
                SelectedIndex = idx;
            };

            dd.Opened += (_, _) =>
            {
                int corner = DWMWCP_ROUND;
                DwmSetWindowAttribute(dd.Handle, DWMWA_WINDOW_CORNER_PREFERENCE, ref corner, sizeof(int));
            };
            dd.Closed += (_, _) =>
            {
                _open = false;
                _lastClosedUtc = DateTime.UtcNow;
                Invalidate();
            };

            _dropDown = dd;
            _open = true;
            Invalidate();
            dd.Show(this, new Point(0, Height + 3));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Parent?.BackColor ?? CardBack);

            float scale = DpiScale;
            float radius = 5f * scale;
            var rect = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            using var path = RoundedRect(rect, radius);

            Color fillCol = !Enabled
                ? Color.FromArgb(44, 44, 48)
                : (_open || _hovered ? Color.FromArgb(62, 62, 69) : InputBack);
            Color borderCol = _open || Focused
                ? Accent
                : (_hovered ? Color.FromArgb(116, 116, 126) : InputBorder);

            using (var fill = new SolidBrush(fillCol))
                g.FillPath(fill, path);
            using (var pen = new Pen(borderCol, _open || Focused ? 1.4f : 1f))
                g.DrawPath(pen, path);

            int arrowArea = (int)Math.Round(28f * scale);
            int padL = (int)Math.Round(10f * scale);
            string text = SelectedItem?.ToString() ?? string.Empty;
            TextRenderer.DrawText(
                g,
                text,
                Font,
                new Rectangle(padL, 0, Math.Max(0, Width - padL - arrowArea), Height),
                Enabled ? TextPrimary : TextDisabled,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);

            // Chevron arrow on the right
            float cx = Width - arrowArea / 2f;
            float cy = Height / 2f;
            float aw = 4f * scale;
            float ah = 2.4f * scale;
            using var arrowPen = new Pen(Enabled ? TextMuted : TextDisabled, 1.5f)
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round,
                LineJoin = LineJoin.Round
            };
            PointF[] pts = _open
                ? [new(cx - aw, cy + ah), new(cx, cy - ah), new(cx + aw, cy + ah)]
                : [new(cx - aw, cy - ah), new(cx, cy + ah), new(cx + aw, cy - ah)];
            g.DrawLines(arrowPen, pts);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _dropDown?.Dispose();
            base.Dispose(disposing);
        }

        private sealed class PopupList : Control
        {
            private readonly List<object> _items;
            private readonly int _selectedIndex;
            private readonly int _itemHeight;
            private readonly int _pad;
            private int _hoverIndex = -1;

            public event EventHandler<int>? ItemChosen;

            public PopupList(List<object> items, int selectedIndex, int itemHeight, int pad, Font font)
            {
                _items = items;
                _selectedIndex = selectedIndex;
                _itemHeight = itemHeight;
                _pad = pad;
                Font = font;
                DoubleBuffered = true;
                Cursor = Cursors.Hand;
                BackColor = Color.FromArgb(42, 42, 48);
            }

            private int IndexAt(int y)
            {
                int idx = (y - _pad) / _itemHeight;
                return idx >= 0 && idx < _items.Count ? idx : -1;
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                int idx = IndexAt(e.Y);
                if (idx != _hoverIndex) { _hoverIndex = idx; Invalidate(); }
                base.OnMouseMove(e);
            }

            protected override void OnMouseLeave(EventArgs e)
            {
                _hoverIndex = -1;
                Invalidate();
                base.OnMouseLeave(e);
            }

            protected override void OnMouseClick(MouseEventArgs e)
            {
                base.OnMouseClick(e);
                if (e.Button != MouseButtons.Left) return;
                int idx = IndexAt(e.Y);
                if (idx >= 0) ItemChosen?.Invoke(this, idx);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(BackColor);

                float scale = DeviceDpi / 96f;
                using (var border = new Pen(Color.FromArgb(68, 68, 76), 1f))
                    g.DrawRectangle(border, 0, 0, Width - 1, Height - 1);

                for (int i = 0; i < _items.Count; i++)
                {
                    int y = _pad + i * _itemHeight;
                    bool sel = i == _selectedIndex;
                    bool hov = i == _hoverIndex;
                    var itemRect = new RectangleF(_pad, y + 1, Width - _pad * 2, _itemHeight - 2);

                    if (sel || hov)
                    {
                        var bg = hov ? Color.FromArgb(62, 62, 70) : Color.FromArgb(52, 52, 60);
                        using var pill = RoundedRect(itemRect, 5f * scale);
                        using var brush = new SolidBrush(bg);
                        g.FillPath(brush, pill);
                    }

                    if (sel)
                    {
                        float barW = 3f * scale;
                        float barInset = 7f * scale;
                        using var accentBar = RoundedRect(
                            new RectangleF(_pad + 2f * scale, y + barInset, barW, Math.Max(4f, _itemHeight - barInset * 2f)),
                            barW / 2f);
                        using var brush = new SolidBrush(Accent);
                        g.FillPath(brush, accentBar);
                    }

                    int textInset = _pad + (int)Math.Round(12f * scale);
                    TextRenderer.DrawText(
                        g,
                        _items[i].ToString() ?? string.Empty,
                        Font,
                        new Rectangle(textInset, y, Math.Max(0, Width - textInset - _pad - 4), _itemHeight),
                        TextPrimary,
                        TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
                }
            }
        }
    }

    private sealed class RoundedNumericUpDown : Control
    {
        private readonly TextBox _box;
        private readonly System.Windows.Forms.Timer _repeatTimer;
        private decimal _min = 0;
        private decimal _max = 100;
        private decimal _increment = 1;
        private int _decimalPlaces;
        private decimal _value;
        private int _hoverPart;   // 0 = none, 1 = up, 2 = down
        private int _pressedPart; // 0 = none, 1 = up, 2 = down
        private bool _hovered;

        public event EventHandler? ValueChanged;

        public RoundedNumericUpDown()
        {
            SetStyle(
                ControlStyles.UserPaint |
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.ResizeRedraw,
                true);

            BackColor = CardBack;
            ForeColor = TextPrimary;

            _box = new TextBox
            {
                BorderStyle = BorderStyle.None,
                BackColor = InputBack,
                ForeColor = TextPrimary,
                Font = Font
            };
            _box.Enter += (_, _) => Invalidate();
            _box.Leave += (_, _) => { CommitText(); Invalidate(); };
            _box.KeyDown += OnBoxKeyDown;
            _box.MouseWheel += OnWheel;
            Controls.Add(_box);

            _repeatTimer = new System.Windows.Forms.Timer { Interval = 380 };
            _repeatTimer.Tick += (_, _) =>
            {
                _repeatTimer.Interval = 65;
                if (_pressedPart == 1) Step(1);
                else if (_pressedPart == 2) Step(-1);
            };

            UpdateText();
            LayoutInner();
        }

        [Browsable(false)]
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public decimal Minimum
        {
            get => _min;
            set { _min = value; if (_max < _min) _max = _min; Value = Math.Clamp(_value, _min, _max); Invalidate(); }
        }

        [Browsable(false)]
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public decimal Maximum
        {
            get => _max;
            set { _max = value; if (_min > _max) _min = _max; Value = Math.Clamp(_value, _min, _max); Invalidate(); }
        }

        [Browsable(false)]
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public decimal Increment
        {
            get => _increment;
            set => _increment = value > 0 ? value : 1;
        }

        [Browsable(false)]
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public int DecimalPlaces
        {
            get => _decimalPlaces;
            set { _decimalPlaces = Math.Clamp(value, 0, 6); UpdateText(); }
        }

        [Browsable(false)]
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public decimal Value
        {
            get => _value;
            set
            {
                var clamped = Math.Round(Math.Clamp(value, _min, _max), _decimalPlaces);
                bool changed = clamped != _value;
                _value = clamped;
                UpdateText();
                if (changed)
                {
                    Invalidate();
                    ValueChanged?.Invoke(this, EventArgs.Empty);
                }
            }
        }

        private float DpiScale => DeviceDpi / 96f;
        private int ButtonWidth => (int)Math.Round(22f * DpiScale);

        private void LayoutInner()
        {
            int padL = (int)Math.Round(8f * DpiScale);
            int padR = ButtonWidth + (int)Math.Round(4f * DpiScale);
            int boxH = _box.PreferredHeight;
            _box.SetBounds(padL, Math.Max(2, (Height - boxH) / 2), Math.Max(10, Width - padL - padR), boxH);
        }

        private void UpdateText()
        {
            string formatted = _value.ToString($"F{_decimalPlaces}", CultureInfo.InvariantCulture);
            if (_box.Text != formatted) _box.Text = formatted;
        }

        private void CommitText()
        {
            string raw = _box.Text.Trim();
            if (decimal.TryParse(raw, NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed) ||
                decimal.TryParse(raw, NumberStyles.Number, CultureInfo.CurrentCulture, out parsed))
            {
                Value = parsed;
            }
            else
            {
                UpdateText();
            }
        }

        private void Step(int dir)
        {
            CommitText();
            Value = _value + _increment * dir;
        }

        private void OnBoxKeyDown(object? sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Up) { Step(1); e.Handled = true; e.SuppressKeyPress = true; }
            else if (e.KeyCode == Keys.Down) { Step(-1); e.Handled = true; e.SuppressKeyPress = true; }
            else if (e.KeyCode == Keys.Enter) { CommitText(); e.Handled = true; e.SuppressKeyPress = true; }
        }

        private void OnWheel(object? sender, MouseEventArgs e)
        {
            if (!Enabled) return;
            Step(e.Delta > 0 ? 1 : -1);
            if (e is HandledMouseEventArgs h) h.Handled = true;
        }

        private int HitPart(Point p)
        {
            if (p.X < Width - ButtonWidth) return 0;
            return p.Y < Height / 2 ? 1 : 2;
        }

        protected override void OnResize(EventArgs e) { base.OnResize(e); LayoutInner(); }
        protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); _box.Font = Font; LayoutInner(); Invalidate(); }
        protected override void OnDpiChangedAfterParent(EventArgs e) { base.OnDpiChangedAfterParent(e); _box.Font = Font; LayoutInner(); Invalidate(); }
        protected override void OnMouseWheel(MouseEventArgs e) { OnWheel(this, e); base.OnMouseWheel(e); }

        protected override void OnMouseEnter(EventArgs e) { _hovered = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e)
        {
            _hovered = false;
            _hoverPart = 0;
            _pressedPart = 0;
            _repeatTimer.Stop();
            Invalidate();
            base.OnMouseLeave(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            int part = HitPart(e.Location);
            if (part != _hoverPart)
            {
                _hoverPart = part;
                Cursor = part > 0 ? Cursors.Hand : Cursors.IBeam;
                Invalidate();
            }
            base.OnMouseMove(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            int part = HitPart(e.Location);
            if (part == 0)
            {
                _box.Focus();
                return;
            }
            _pressedPart = part;
            Step(part == 1 ? 1 : -1);
            _repeatTimer.Interval = 380;
            _repeatTimer.Start();
            Invalidate();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (_pressedPart != 0)
            {
                _pressedPart = 0;
                _repeatTimer.Stop();
                Invalidate();
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Parent?.BackColor ?? CardBack);

            float radius = 5f * DpiScale;
            var rect = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            using var outerPath = RoundedRect(rect, radius);

            using (var fill = new SolidBrush(InputBack))
                g.FillPath(fill, outerPath);

            int btnW = ButtonWidth;
            float splitX = Width - btnW;
            float midY = Height / 2f;

            // Highlight hovered or pressed stepper half, clipped to rounded outer shape
            if (_hoverPart > 0 || _pressedPart > 0)
            {
                int active = _pressedPart > 0 ? _pressedPart : _hoverPart;
                var partCol = _pressedPart > 0 ? Color.FromArgb(80, 80, 90) : Color.FromArgb(66, 66, 74);
                var halfRect = active == 1
                    ? new RectangleF(splitX, 0, btnW, midY)
                    : new RectangleF(splitX, midY, btnW, Height - midY);
                g.SetClip(outerPath);
                using var partBrush = new SolidBrush(partCol);
                g.FillRectangle(partBrush, halfRect);
                g.ResetClip();
            }

            // Divider lines for stepper buttons
            using (var divPen = new Pen(Color.FromArgb(72, 72, 80), 1f))
            {
                g.DrawLine(divPen, splitX, 2f, splitX, Height - 2f);
                g.DrawLine(divPen, splitX, midY, Width - 2f, midY);
            }

            // Up & down chevrons
            float cx = splitX + btnW / 2f;
            float aw = 3.5f * DpiScale;
            float ah = 2.2f * DpiScale;
            DrawChevron(g, cx, midY / 2f + 0.5f, aw, ah, up: true, enabled: Enabled && _value < _max);
            DrawChevron(g, cx, midY + (Height - midY) / 2f - 0.5f, aw, ah, up: false, enabled: Enabled && _value > _min);

            // Outer border (accent blue when focused)
            Color borderCol = _box.Focused ? Accent : (_hovered ? Color.FromArgb(116, 116, 126) : InputBorder);
            using var borderPen = new Pen(borderCol, _box.Focused ? 1.4f : 1f);
            g.DrawPath(borderPen, outerPath);
        }

        private static void DrawChevron(Graphics g, float cx, float cy, float aw, float ah, bool up, bool enabled)
        {
            using var pen = new Pen(enabled ? TextPrimary : TextDisabled, 1.4f)
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round,
                LineJoin = LineJoin.Round
            };
            PointF[] pts = up
                ? [new(cx - aw, cy + ah), new(cx, cy - ah), new(cx + aw, cy + ah)]
                : [new(cx - aw, cy - ah), new(cx, cy + ah), new(cx + aw, cy - ah)];
            g.DrawLines(pen, pts);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _repeatTimer.Dispose();
            base.Dispose(disposing);
        }
    }

    private sealed class RoundedCheckBox : CheckBox
    {
        private bool _hovered;

        public RoundedCheckBox()
        {
            SetStyle(
                ControlStyles.UserPaint |
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.ResizeRedraw,
                true);
            AutoSize = false;
            Cursor = Cursors.Hand;
            ForeColor = TextPrimary;
            BackColor = CardBack;
        }

        private float DpiScale => DeviceDpi / 96f;

        private void UpdateSize()
        {
            Size = GetPreferredSize(Size.Empty);
        }

        protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); UpdateSize(); }
        protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); UpdateSize(); }
        protected override void OnDpiChangedAfterParent(EventArgs e) { base.OnDpiChangedAfterParent(e); UpdateSize(); }
        protected override void OnMouseEnter(EventArgs e) { _hovered = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hovered = false; Invalidate(); base.OnMouseLeave(e); }

        public override Size GetPreferredSize(Size proposedSize)
        {
            float scale = DpiScale;
            int box = (int)Math.Round(18f * scale);
            int gap = (int)Math.Round(8f * scale);
            var textSize = TextRenderer.MeasureText(Text, Font, Size.Empty, TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
            int width = box + gap + textSize.Width + (int)Math.Round(6f * scale);
            int height = Math.Max(box + (int)Math.Round(4f * scale), textSize.Height + (int)Math.Round(4f * scale));
            return new Size(width, height);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Parent?.BackColor ?? CardBack);

            float scale = DpiScale;
            float box = 18f * scale;
            float gap = 8f * scale;
            float radius = 4f * scale;
            float y = (Height - box) / 2f;
            var boxRect = new RectangleF(1f, y, box, box);

            using var path = RoundedRect(boxRect, radius);
            if (Checked)
            {
                var fillCol = !Enabled
                    ? Color.FromArgb(70, 120, 150)
                    : (_hovered ? Color.FromArgb(115, 206, 252) : Accent);
                using var fill = new SolidBrush(fillCol);
                g.FillPath(fill, path);

                using var checkPen = new Pen(Color.FromArgb(18, 22, 26), Math.Max(1.8f, 2f * scale))
                {
                    StartCap = LineCap.Round,
                    EndCap = LineCap.Round,
                    LineJoin = LineJoin.Round
                };
                PointF[] check =
                [
                    new(boxRect.Left + box * 0.23f, boxRect.Top + box * 0.52f),
                    new(boxRect.Left + box * 0.43f, boxRect.Top + box * 0.72f),
                    new(boxRect.Left + box * 0.78f, boxRect.Top + box * 0.30f)
                ];
                g.DrawLines(checkPen, check);
            }
            else
            {
                var fillCol = _hovered ? Color.FromArgb(62, 62, 68) : InputBack;
                var borderCol = _hovered ? Color.FromArgb(128, 128, 138) : InputBorder;
                using var fill = new SolidBrush(fillCol);
                using var pen = new Pen(borderCol, 1.2f);
                g.FillPath(fill, path);
                g.DrawPath(pen, path);
            }

            int textX = (int)Math.Round(box + gap + 1f);
            TextRenderer.DrawText(
                g,
                Text,
                Font,
                new Rectangle(textX, 0, Math.Max(0, Width - textX), Height),
                Enabled ? ForeColor : TextDisabled,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
        }
    }

    private sealed class NavButton : Control
    {
        private bool _selected;
        private bool _hovered;

        public NavButton(string text)
        {
            Text = text;
            DoubleBuffered = true;
            Cursor = Cursors.Hand;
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

            float scale = DeviceDpi / 96f;
            if (_selected || _hovered)
            {
                var bg = _selected ? Color.FromArgb(48, 48, 54) : Color.FromArgb(38, 38, 43);
                using var path = RoundedRect(new RectangleF(0, 1, Width - 1, Height - 2), 6f * scale);
                using var brush = new SolidBrush(bg);
                g.FillPath(brush, path);
            }

            if (_selected)
            {
                float pillW = 3.5f * scale;
                float pillInset = 9f * scale;
                using var pill = RoundedRect(
                    new RectangleF(2f * scale, pillInset, pillW, Math.Max(6f, Height - pillInset * 2f)),
                    pillW / 2f);
                using var brush = new SolidBrush(Accent);
                g.FillPath(brush, pill);
            }

            int textX = (int)Math.Round(16f * scale);
            TextRenderer.DrawText(g, Text, Font, new Rectangle(textX, 0, Math.Max(0, Width - textX - 4), Height),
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
            float scale = DeviceDpi / 96f;
            var rect = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            using var path = RoundedRect(rect, 8f * scale);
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

            float scale = DeviceDpi / 96f;
            var fillCol = !Enabled
                ? Color.FromArgb(44, 44, 48)
                : (_hovered ? Color.FromArgb(64, 64, 70) : InputBack);
            var borderCol = !Enabled ? Color.FromArgb(60, 60, 66) : InputBorder;

            using var path = RoundedRect(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), 5f * scale);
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

        private float DpiScale => DeviceDpi / 96f;
        private int PadX => (int)Math.Round(8f * DpiScale);
        private float HandleW => 10f * DpiScale;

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

        private Rectangle BarRect
        {
            get
            {
                int padX = PadX;
                int padY = (int)Math.Round(7f * DpiScale);
                return new Rectangle(padX, padY, Math.Max(10, Width - padX * 2), Math.Max(8, Height - padY * 2));
            }
        }

        private float PosToX(double pos) => BarRect.Left + (float)(Math.Clamp(pos, 0.0, 1.0) * BarRect.Width);

        private double XToPos(int x) => Math.Clamp((x - BarRect.Left) / (double)BarRect.Width, 0.0, 1.0);

        private int HitTestHandle(int x)
        {
            int best = -1;
            float bestDist = HandleW + 4f * DpiScale;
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
            float scale = DpiScale;
            float hw = HandleW;
            float insetY = 3f * scale;
            float cx = PosToX(_stops[idx].Pos);
            var r = new RectangleF(cx - hw / 2f, insetY, hw, Math.Max(8f, Height - insetY * 2f));
            using var path = RoundedRect(r, 2f * scale);
            using var fill = new SolidBrush(_stops[idx].Col);
            g.FillPath(fill, path);

            using var outer = new Pen(selected ? Accent : Color.FromArgb(225, 225, 232), (selected ? 2f : 1.3f) * scale);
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

            float scale = DeviceDpi / 96f;
            var labelSize = TextRenderer.MeasureText("0.0", Font, Size.Empty, TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
            int labelH = Math.Max(14, labelSize.Height);

            float padL = 6f * scale;
            float padR = 8f * scale;
            float padT = labelH + 2f * scale;
            float padB = labelH + 6f * scale;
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
                float py = plot.Bottom - (float)(y * (plot.Height - 4f * scale));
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
            using (var grayPen = new Pen(Color.FromArgb(150, 150, 160), Math.Max(1.6f, 1.8f * scale)))
                g.DrawLines(grayPen, pts);

            g.SetClip(new RectangleF(cutX, plot.Top - 2, Math.Max(0, plot.Right - cutX + 2), plot.Height + 4));
            using (var cyanPen = new Pen(Accent, Math.Max(1.8f, 2f * scale)))
                g.DrawLines(cyanPen, pts);
            g.ResetClip();

            // Dashed vertical line at effective average
            float avgX = plot.Left + (float)(Math.Clamp(avg, 0, maxT) / maxT * plot.Width);
            using (var dash = new Pen(Color.FromArgb(180, 220, 225, 235), 1f) { DashStyle = DashStyle.Dash })
                g.DrawLine(dash, avgX, plot.Top + 2f * scale, avgX, plot.Bottom);

            // Top-right average label (sized dynamically from measured font height)
            TextRenderer.DrawText(g, $"avg {avg:0.00} s", Font,
                new Rectangle(0, 0, Width - (int)Math.Round(4f * scale), labelH + 2), TextPrimary,
                TextFormatFlags.Right | TextFormatFlags.Top | TextFormatFlags.NoPadding);

            // Bottom axis labels: 0.0, mid, maxT
            int axisY = (int)Math.Round(plot.Bottom + 3f * scale);
            int tickW = (int)Math.Round(56f * scale);
            TextRenderer.DrawText(g, "0.0", Font,
                new Rectangle((int)plot.Left - 2, axisY, tickW, labelH + 2), TextMuted,
                TextFormatFlags.Left | TextFormatFlags.NoPadding);
            TextRenderer.DrawText(g, $"{maxT / 2.0:0.0}", Font,
                new Rectangle((int)(plot.Left + plot.Width / 2f - tickW / 2f), axisY, tickW, labelH + 2), TextMuted,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPadding);
            TextRenderer.DrawText(g, $"{maxT:0.0}", Font,
                new Rectangle((int)plot.Right - tickW + 2, axisY, tickW, labelH + 2), TextMuted,
                TextFormatFlags.Right | TextFormatFlags.NoPadding);
        }
    }
}
