using System.ComponentModel;
using System.Runtime.InteropServices;
using TaskbarStatus.Services;
using TaskbarStatus.Models;

namespace TaskbarStatus.UI;

/// <summary>
/// WinForms settings window. Edits a clone of the current settings; Save persists + applies, Cancel discards.
/// Background is a Windows 11 Acrylic backdrop applied through dwmapi.dll (DWMWA_SYSTEMBACKDROP_TYPE).
/// Must be created and shown on an STA thread.
/// </summary>
public sealed class SettingsForm : Form
{
    // ───────── dwmapi ─────────
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWA_SYSTEMBACKDROP_TYPE = 38;
    private const int DWMSBT_TRANSIENTWINDOW = 3;   // Acrylic
    private const int DWMWCP_ROUND = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct MARGINS { public int Left, Right, Top, Bottom; }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    [DllImport("dwmapi.dll")]
    private static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref MARGINS margins);

    // ───────── state ─────────
    private readonly SettingsService _service;
    private bool _acrylic;                          // true while the DWM backdrop is actually active
    private Color _glass;                           // pure black => see-through over the DWM backdrop
    private static readonly Color InputBack = Color.FromArgb(48, 48, 52);
    private static readonly Color FallbackBack = Color.FromArgb(32, 32, 32);

    // Text sits on opaque cards, NOT on the see-through black. GDI text edges are anti-aliased gray pixels;
    // on "transparent" black they stay opaque dark-gray and show up as black halos over the bright Acrylic.
    private static readonly Color CardBack = Color.FromArgb(38, 38, 43);
    private string? _imagePath;

    private TableLayoutPanel _page = null!;    // vertical stack of cards, drawn on the see-through glass
    private TableLayoutPanel _card = null!;    // the card (opaque panel) currently receiving rows
    private readonly List<Control> _lavaControls = new();
    private readonly List<Control> _imageControls = new();

    private ComboBox _cboModule = null!;
    private CheckBox _chkCpuUsage = null!, _chkGpuUsage = null!, _chkCpuTemp = null!, _chkGpuTemp = null!, _chkGraphs = null!;
    private ColorButton _btnText = null!, _btnGraphCpu = null!, _btnGraphGpu = null!, _btnWarning = null!;
    private NumericUpDown _numWarnCpu = null!, _numWarnGpu = null!, _numRefresh = null!;
    private CheckBox _chkStartup = null!;
    private ComboBox _cboMotion = null!, _cboColorSrc = null!;
    private ColorButton _btnCold = null!, _btnHot = null!;
    private CheckBox _chkRamSize = null!;
    private TrackBar _trkIntensity = null!;
    private Label _lblIntensity = null!, _lblImage = null!;
    private NumericUpDown _numFps = null!;
    private ComboBox _cboFit = null!;

    public SettingsForm(SettingsService service)
    {
        _service = service;

        // DWMWA_SYSTEMBACKDROP_TYPE needs Windows 11 22H2 (build 22621). The real result is only known once the
        // window handle exists (ApplyAcrylic); until then assume success and fall back there if it fails.
        _acrylic = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22621);
        _glass = _acrylic ? Color.Black : FallbackBack;

        // Scale all hard-coded sizes with the monitor DPI (design units are 96 dpi).
        AutoScaleDimensions = new SizeF(96f, 96f);
        AutoScaleMode = AutoScaleMode.Dpi;

        Text = "WinTaskStat Settings";
        Font = new Font("Segoe UI", 9f);
        ForeColor = Color.White;
        BackColor = _glass;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(560, 680);
        ShowInTaskbar = true;

        BuildUi();
        LoadToUi(_service.Current);
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        // At high DPI the scaled window can be taller than the screen; the inner panel scrolls, so just cap it.
        var area = Screen.FromControl(this).WorkingArea;
        if (Height > area.Height)
        {
            Height = area.Height;
            CenterToScreen();
        }
    }

    // ───────── Acrylic ─────────
    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        ApplyAcrylic();
    }

    private void ApplyAcrylic()
    {
        int dark = 1;
        DwmSetWindowAttribute(Handle, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));

        int corner = DWMWCP_ROUND;
        DwmSetWindowAttribute(Handle, DWMWA_WINDOW_CORNER_PREFERENCE, ref corner, sizeof(int));

        bool ok = false;
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22621))
        {
            int backdrop = DWMSBT_TRANSIENTWINDOW;
            int hr1 = DwmSetWindowAttribute(Handle, DWMWA_SYSTEMBACKDROP_TYPE, ref backdrop, sizeof(int));

            // Sheet of glass: the backdrop shows through every pixel painted pure black.
            var m = new MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 };
            int hr2 = DwmExtendFrameIntoClientArea(Handle, ref m);

            ok = hr1 == 0 && hr2 == 0;   // HRESULT: 0 = S_OK
        }

        if (!ok && _acrylic) UseSolidFallback();
    }

    /// <summary>Acrylic could not be applied: replace the "see-through" black with an opaque dark gray.</summary>
    private void UseSolidFallback()
    {
        _acrylic = false;
        _glass = FallbackBack;
        Recolor(this, Color.Black, FallbackBack);
    }

    private static void Recolor(Control control, Color from, Color to)
    {
        // User-chosen swatch colors (ColorButton) must never be touched, even if the user picked black.
        if (control is ColorButton) return;
        if (control.BackColor == from) control.BackColor = to;
        foreach (Control child in control.Controls) Recolor(child, from, to);
    }

    // ───────── UI construction ─────────
    private void BuildUi()
    {
        _page = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1,
            Padding = new Padding(14, 12, 14, 4),
            BackColor = _glass
        };
        _page.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = _glass };
        scroll.Controls.Add(_page);

        // — Right frame module —
        Section("Taskbar");
        _cboModule = Combo(("RAM + VRAM", RightModule.RamVram),
                           ("SMTC / Now playing", RightModule.Smtc),
                           ("Live lava lamp", RightModule.LavaLamp),
                           ("Image / GIF", RightModule.ImageGif));
        _cboModule.SelectedIndexChanged += (_, _) => UpdateEnabledState();
        Row("Module:", _cboModule);

        // — Hardware frame —
        Section("Hardware");
        _chkCpuUsage = Check("CPU usage"); _chkGpuUsage = Check("GPU usage");
        Row("Show usage:", Flow(_chkCpuUsage, _chkGpuUsage));
        _chkCpuTemp = Check("CPU temp"); _chkGpuTemp = Check("GPU temp"); _chkGraphs = Check("Mini graphs");
        Row("Show temp:", Flow(_chkCpuTemp, _chkGpuTemp, _chkGraphs));

        _btnText = new ColorButton(_glass, allowNull: true);
        _btnWarning = new ColorButton(_glass);
        var clearText = SmallButton("Default", (_, _) => _btnText.Value = null);
        Row("Colors:", Flow(Caption("Text"), _btnText, clearText, Caption("Warning"), _btnWarning));

        _btnGraphCpu = new ColorButton(_glass, allowNull: true);
        _btnGraphGpu = new ColorButton(_glass, allowNull: true);
        var clearGraph = SmallButton("Default", (_, _) => { _btnGraphCpu.Value = null; _btnGraphGpu.Value = null; });
        Row("Graph colors:", Flow(Caption("CPU"), _btnGraphCpu, Caption("GPU"), _btnGraphGpu, clearGraph));

        _numWarnCpu = Num(30, 120, 1, 70); _numWarnGpu = Num(30, 120, 1, 70);
        Row("Warning (°C):", Flow(Caption("CPU"), _numWarnCpu, Caption("GPU"), _numWarnGpu));

        _numRefresh = Num(250, 10_000, 250, 90);
        _chkStartup = Check("Start with Windows");
        Row("Refresh (ms):", Flow(_numRefresh, _chkStartup));

        // — Lava lamp —
        Section("Lava lamp");
        _cboMotion = Combo(("CPU usage", MotionSource.CpuUsage), ("GPU usage", MotionSource.GpuUsage));
        _cboColorSrc = Combo(("Max temperature", LavaColorSource.MaxTemp),
                             ("CPU temperature", LavaColorSource.CpuTemp),
                             ("GPU temperature", LavaColorSource.GpuTemp),
                             ("CPU usage", LavaColorSource.CpuUsage),
                             ("GPU usage", LavaColorSource.GpuUsage),
                             ("RAM usage", LavaColorSource.RamUsage),
                             ("Volume", LavaColorSource.Volume));
        _btnCold = new ColorButton(_glass);
        _btnHot = new ColorButton(_glass);
        _chkRamSize = Check("RAM usage controls blob size");
        _trkIntensity = new TrackBar
        {
            Minimum = 0, Maximum = 200, TickStyle = TickStyle.None, AutoSize = false,
            Width = 190, Height = 26, BackColor = CardBack, Margin = new Padding(0, 2, 0, 2)
        };
        _lblIntensity = Caption("1.00");
        _trkIntensity.ValueChanged += (_, _) => _lblIntensity.Text = (_trkIntensity.Value / 100.0).ToString("0.00");
        _numFps = Num(5, 60, 5, 70);

        _lavaControls.Add(Row("Motion source:", _cboMotion));
        _lavaControls.Add(Row("Color source:", _cboColorSrc));
        _lavaControls.Add(Row("Palette:", Flow(Caption("Cold"), _btnCold, Caption("Hot"), _btnHot)));
        _lavaControls.Add(Row("RAM mapping:", _chkRamSize));
        _lavaControls.Add(Row("Intensity:", Flow(_trkIntensity, _lblIntensity)));
        _lavaControls.Add(Row("FPS:", _numFps));

        // — Image / GIF —
        Section("Image / GIF");
        _lblImage = new Label
        {
            AutoSize = false, AutoEllipsis = true, Width = 200, Height = 24, TextAlign = ContentAlignment.MiddleLeft,
            ForeColor = Color.Silver, BackColor = CardBack, Margin = new Padding(8, 3, 0, 3), Tag = "muted"
        };
        var choose = SmallButton("Choose file…", (_, _) => ChooseImage());
        var clear = SmallButton("Clear", (_, _) => SetImagePath(null));
        _imageControls.Add(Row("File:", Flow(choose, clear, _lblImage)));
        _cboFit = Combo(("Fit", ImageFitMode.Fit), ("Fill", ImageFitMode.Fill));
        _imageControls.Add(Row("Fit mode:", _cboFit));

        // — Save / Cancel bar —
        var save = new Button { Text = "Save", DialogResult = DialogResult.None, Width = 96, Height = 30 };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Width = 96, Height = 30 };
        StyleButton(save); StyleButton(cancel);
        save.Click += OnSave;
        AcceptButton = save;
        CancelButton = cancel;

        var bar = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom, Height = 54, FlowDirection = FlowDirection.RightToLeft,
            Padding = new Padding(18, 10, 18, 0), BackColor = _glass
        };
        bar.Controls.Add(cancel);
        bar.Controls.Add(save);

        Controls.Add(scroll);   // Fill first, then edge-docked controls
        Controls.Add(bar);
    }

    // ───────── Layout helpers ─────────
    /// <summary>Starts a new card (opaque rounded-looking panel) with a bold title; following Row() calls fill it.</summary>
    private void Section(string title)
    {
        _card = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 2,
            Padding = new Padding(14, 8, 14, 10),
            Margin = new Padding(0, 0, 0, 10),
            BackColor = CardBack
        };
        _card.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 130));
        _card.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _page.Controls.Add(_card);

        var l = new Label
        {
            Text = title, AutoSize = true, ForeColor = Color.White, BackColor = CardBack,
            Font = new Font(Font, FontStyle.Bold), Margin = new Padding(0, 2, 0, 6)
        };
        _card.Controls.Add(l);
        _card.SetColumnSpan(l, 2);
    }

    /// <summary>Adds "label | control" and returns the label+control pair as one group-able container.</summary>
    private Control Row(string label, Control control)
    {
        var l = new Label
        {
            Text = label, AutoSize = true, ForeColor = Color.White, BackColor = CardBack,
            Anchor = AnchorStyles.Left, Margin = new Padding(0, 6, 8, 6)
        };
        control.Margin = new Padding(0, 3, 0, 3);
        control.Anchor = AnchorStyles.Left;
        _card.Controls.Add(l);
        _card.Controls.Add(control);
        // Group both so Enabled toggling covers the label as well (disabled label = greyed out).
        return new RowHandle(l, control);
    }

    private static readonly Color TextNormal = Color.White;
    private static readonly Color TextMuted = Color.Silver;
    // Text of an inactive row. Light gray on purpose: a really disabled WinForms control is drawn in system
    // gray (~#6D6D6D), which is unreadable on the dark cards. Set this to Color.White to make it identical.
    private static readonly Color TextDisabled = Color.FromArgb(165, 165, 172);

    /// <summary>Shows a control as active/inactive without WinForms' unreadable disabled text color.</summary>
    private static void SetLook(Control c, bool on)
    {
        switch (c)
        {
            case Label l:
                l.ForeColor = !on ? TextDisabled : (l.Tag as string == "muted" ? TextMuted : TextNormal);
                break;
            case CheckBox cb:
                cb.AutoCheck = on;                       // Enabled stays true; AutoCheck=false blocks toggling
                cb.ForeColor = on ? TextNormal : TextDisabled;
                break;
            case ColorButton cbtn:
                cbtn.Locked = !on;                       // keep the swatch color; just ignore clicks
                break;
            case LockableButton b:
                b.Locked = !on;
                b.ForeColor = on ? TextNormal : TextDisabled;
                break;
            case FlowLayoutPanel f:
                foreach (Control child in f.Controls) SetLook(child, on);
                break;
            default:
                c.Enabled = on;                          // ComboBox, NumericUpDown, TrackBar
                break;
        }
    }

    /// <summary>Zero-size marker that carries a label+control pair; Enabled is forwarded to both (see SetLook).</summary>
    private sealed class RowHandle : Control
    {
        private readonly Control _a, _b;
        public RowHandle(Control a, Control b) { _a = a; _b = b; Visible = false; }
        protected override void OnEnabledChanged(EventArgs e)
        {
            SetLook(_a, Enabled);
            SetLook(_b, Enabled);
            base.OnEnabledChanged(e);
        }
    }

    private FlowLayoutPanel Flow(params Control[] children)
    {
        var f = new FlowLayoutPanel
        {
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false,
            FlowDirection = FlowDirection.LeftToRight, BackColor = CardBack, Margin = Padding.Empty
        };
        f.Controls.AddRange(children);
        return f;
    }

    private Label Caption(string text) => new()
    {
        Text = text, AutoSize = true, ForeColor = Color.White, BackColor = CardBack,
        Margin = new Padding(8, 7, 6, 0)
    };

    private CheckBox Check(string text) => new()
    {
        Text = text, AutoSize = true, ForeColor = Color.White, BackColor = CardBack,
        Margin = new Padding(0, 3, 18, 3)
    };

    private NumericUpDown Num(int min, int max, int step, int width) => new()
    {
        Minimum = min, Maximum = max, Increment = step, Width = width,
        BackColor = InputBack, ForeColor = Color.White, BorderStyle = BorderStyle.FixedSingle,
        Margin = new Padding(0, 3, 12, 3)
    };

    private Button SmallButton(string text, EventHandler onClick)
    {
        var b = new LockableButton { Text = text, AutoSize = true, Height = 26, Margin = new Padding(6, 1, 6, 1) };
        StyleButton(b);
        b.Click += onClick;
        return b;
    }

    private static void StyleButton(Button b)
    {
        b.FlatStyle = FlatStyle.Flat;
        b.BackColor = InputBack;
        b.ForeColor = Color.White;
        b.UseVisualStyleBackColor = false;
        b.FlatAppearance.BorderColor = Color.FromArgb(110, 110, 115);
    }

    private sealed record Choice<T>(string Text, T Value)
    {
        public override string ToString() => Text;
    }

    private ComboBox Combo<T>(params (string text, T value)[] items)
    {
        var c = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList, FlatStyle = FlatStyle.Flat, Width = 210,
            BackColor = InputBack, ForeColor = Color.White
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

    // ───────── Color button ─────────
    /// <summary>Button that can be "locked": it ignores clicks but keeps its readable colors.</summary>
    private class LockableButton : Button
    {
        [Browsable(false)]
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public bool Locked { get; set; }

        protected override void OnClick(EventArgs e)
        {
            if (Locked) return;
            base.OnClick(e);
        }
    }

    private sealed class ColorButton : LockableButton
    {
        private readonly bool _allowNull;
        private Color? _value;

        public ColorButton(Color glass, bool allowNull = false)
        {
            _allowNull = allowNull;
            FlatStyle = FlatStyle.Flat;
            UseVisualStyleBackColor = false;
            FlatAppearance.BorderColor = Color.FromArgb(150, 150, 155);
            Width = 90; Height = 26;
            Margin = new Padding(0, 1, 6, 1);
            Sync();
        }

        // Not a designer-editable property: keeps the WinForms designer from serializing it (WFO1000).
        [Browsable(false)]
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public Color? Value
        {
            get => _value;
            set { _value = _allowNull ? value : (value ?? Color.White); Sync(); }
        }

        [Browsable(false)]
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public string? Hex => _value is Color c ? $"#{c.R:X2}{c.G:X2}{c.B:X2}" : null;

        public void SetHex(string? hex)
        {
            try { Value = string.IsNullOrWhiteSpace(hex) ? null : ColorTranslator.FromHtml(hex); }
            catch (Exception ex) when (ex is ArgumentException or FormatException) { Value = null; }
        }

        protected override void OnClick(EventArgs e)
        {
            if (Locked) return;
            using var dlg = new ColorDialog { FullOpen = true, Color = _value ?? Color.White };
            if (dlg.ShowDialog(FindForm()) == DialogResult.OK) Value = dlg.Color;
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
                ForeColor = Color.Silver;
                Text = "Default";
            }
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
        if (dlg.ShowDialog(this) == DialogResult.OK) SetImagePath(dlg.FileName);
    }

    private void SetImagePath(string? path)
    {
        _imagePath = path;
        _lblImage.Text = string.IsNullOrEmpty(path) ? "(none)" : path;
    }

    // ───────── Settings <-> UI ─────────
    private void LoadToUi(UserSettings s)
    {
        Select(_cboModule, s.RightFrameModule);

        _chkCpuUsage.Checked = s.ShowUsage.Cpu;
        _chkGpuUsage.Checked = s.ShowUsage.Gpu;
        _chkCpuTemp.Checked = s.ShowTemp.Cpu;
        _chkGpuTemp.Checked = s.ShowTemp.Gpu;
        _chkGraphs.Checked = s.ShowMiniGraphs;

        _btnText.SetHex(s.Colors.Text);
        _btnGraphCpu.SetHex(s.Colors.GraphCpu);
        _btnGraphGpu.SetHex(s.Colors.GraphGpu);
        _btnWarning.SetHex(s.Colors.Warning);

        _numWarnCpu.Value = Math.Clamp(s.WarningTempC.Cpu, (int)_numWarnCpu.Minimum, (int)_numWarnCpu.Maximum);
        _numWarnGpu.Value = Math.Clamp(s.WarningTempC.Gpu, (int)_numWarnGpu.Minimum, (int)_numWarnGpu.Maximum);
        _numRefresh.Value = Math.Clamp(s.RefreshMs, (int)_numRefresh.Minimum, (int)_numRefresh.Maximum);
        _chkStartup.Checked = s.StartWithWindows;

        Select(_cboMotion, s.LavaLamp.MotionSource);
        Select(_cboColorSrc, s.LavaColorSource);
        _btnCold.SetHex(s.LavaColorStops[0].Color);
        _btnHot.SetHex(s.LavaColorStops[^1].Color);
        _chkRamSize.Checked = s.LavaLamp.UseRamForBlobSize;
        _trkIntensity.Value = Math.Clamp((int)Math.Round(s.LavaLamp.Intensity * 100), 0, 200);
        _lblIntensity.Text = (_trkIntensity.Value / 100.0).ToString("0.00");
        _numFps.Value = Math.Clamp(s.LavaLamp.Fps, (int)_numFps.Minimum, (int)_numFps.Maximum);

        SetImagePath(s.ImageGif.FilePath);
        Select(_cboFit, s.ImageGif.FitMode);

        UpdateEnabledState();
    }

    // Starts from the current settings so fields this form doesn't show (theme, media, middle color stops...) are kept.
    private UserSettings ReadFromUi() => _service.Current with
    {
        RightFrameModule = Selected<RightModule>(_cboModule),
        ShowUsage = new CpuGpu<bool>(_chkCpuUsage.Checked, _chkGpuUsage.Checked),
        ShowTemp = new CpuGpu<bool>(_chkCpuTemp.Checked, _chkGpuTemp.Checked),
        ShowMiniGraphs = _chkGraphs.Checked,
        Colors = new ColorSettings(
            Text: _btnText.Hex,
            GraphCpu: _btnGraphCpu.Hex,
            GraphGpu: _btnGraphGpu.Hex,
            Warning: _btnWarning.Hex ?? "#DC2626"),
        WarningTempC = new CpuGpu<int>((int)_numWarnCpu.Value, (int)_numWarnGpu.Value),
        RefreshMs = (int)_numRefresh.Value,
        StartWithWindows = _chkStartup.Checked,
        LavaLamp = new LavaLampSettings(
            MotionSource: Selected<MotionSource>(_cboMotion),
            UseRamForBlobSize: _chkRamSize.Checked,
            Intensity: _trkIntensity.Value / 100.0,
            Fps: (int)_numFps.Value),
        LavaColorSource = Selected<LavaColorSource>(_cboColorSrc),
        LavaColorStops = WithEndColors(_service.Current.LavaColorStops,
                                       _btnCold.Hex ?? "#7FD4FF", _btnHot.Hex ?? "#FF5A2A"),
        ImageGif = new ImageGifSettings(
            FilePath: _imagePath,
            FitMode: Selected<ImageFitMode>(_cboFit))
    };

    /// <summary>Cold/Hot buttons edit the first and last gradient stop; any stops in between are kept.</summary>
    private static IReadOnlyList<LavaColorStop> WithEndColors(IReadOnlyList<LavaColorStop> stops, string cold, string hot)
    {
        if (stops.Count < 2) return [new(0.0, cold), new(1.0, hot)];
        var copy = stops.ToArray();
        copy[0] = copy[0] with { Color = cold };
        copy[^1] = copy[^1] with { Color = hot };
        return copy;
    }

    private void UpdateEnabledState()
    {
        var module = Selected<RightModule>(_cboModule);
        foreach (var c in _lavaControls) c.Enabled = module == RightModule.LavaLamp;
        foreach (var c in _imageControls) c.Enabled = module == RightModule.ImageGif;
    }

    // ───────── Save ─────────
    private void OnSave(object? sender, EventArgs e)
    {
        var s = ReadFromUi();   // immutable: changes below replace parts of it with "with"

        if (!string.IsNullOrEmpty(s.ImageGif.FilePath))
        {
            if (!File.Exists(s.ImageGif.FilePath))
            {
                MessageBox.Show(this, "The selected image file no longer exists.", "WinTaskStat",
                                MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            try { s = s with { ImageGif = s.ImageGif with { FilePath = _service.ImportImage(s.ImageGif.FilePath) } }; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                MessageBox.Show(this, $"Could not copy the image:\n{ex.Message}", "WinTaskStat",
                                MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
        }

        try { _service.Save(s); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, $"Could not save settings:\n{ex.Message}", "WinTaskStat",
                            MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        DialogResult = DialogResult.OK;
        Close();
    }
}
