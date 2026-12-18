using System.ComponentModel;
using System.Runtime.InteropServices;
using TaskbarStatus.Services;
using TaskbarStatus.Models;
// System.ComponentModel 提供設計器屬性註解；Runtime.InteropServices 提供 DWM 原生 API 宣告。
// 這兩個專案命名空間分別提供設定服務與設定資料模型。

namespace TaskbarStatus.UI;

/// <summary>
/// WinForms settings window. Edits a clone of the current settings; Save persists + applies, Cancel discards.
/// Background is a Windows 11 Acrylic backdrop applied through dwmapi.dll (DWMWA_SYSTEMBACKDROP_TYPE).
/// Must be created and shown on an STA thread.
/// </summary>
public sealed class SettingsForm : Form
{
    // ───────── dwmapi ─────────
    // 下面是 Windows DWM（Desktop Window Manager）屬性識別碼，與 dwmapi.dll 的原生呼叫搭配使用。
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWA_SYSTEMBACKDROP_TYPE = 38;
    private const int DWMSBT_TRANSIENTWINDOW = 3;   // Acrylic
    private const int DWMWCP_ROUND = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct MARGINS { public int Left, Right, Top, Bottom; } // DWM 擴張視窗框架時使用的四邊界距。

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size); // 設定視窗單一 DWM 屬性。

    [DllImport("dwmapi.dll")]
    private static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref MARGINS margins); // 擴張玻璃框架至客戶區。

    // ───────── state ─────────
    private readonly SettingsService _service;
    private bool _acrylic;                          // true 表示目前確實啟用了 DWM 背景效果
    private Color _glass;                           // Acrylic 啟用時使用純黑，讓底層玻璃透出來
    private static readonly Color InputBack = Color.FromArgb(48, 48, 52); // 輸入控制項與按鈕背景色。
    private static readonly Color FallbackBack = Color.FromArgb(32, 32, 32); // Acrylic 不支援時的實心深色背景。

    // Text sits on opaque cards, NOT on the see-through black. GDI text edges are anti-aliased gray pixels;
    // on "transparent" black they stay opaque dark-gray and show up as black halos over the bright Acrylic.
    private static readonly Color CardBack = Color.FromArgb(38, 38, 43); // 卡片使用不透明深灰，避免文字在玻璃上產生灰暈。
    private string? _imagePath; // 使用者選取的圖片或 GIF 路徑。

    private TableLayoutPanel _page = null!;    // 垂直堆疊所有設定卡片的容器，背景可透出玻璃效果
    private TableLayoutPanel _card = null!;    // 目前接收設定列的單一不透明卡片
    private readonly List<Control> _lavaControls = new(); // Lava lamp 模組專用控制項清單。
    private readonly List<Control> _imageControls = new(); // 圖片/GIF 模組專用控制項清單。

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
        _service = service; // 保存設定服務，之後用它載入、匯入圖片及儲存設定。

        // DWMWA_SYSTEMBACKDROP_TYPE needs Windows 11 22H2 (build 22621). The real result is only known once the
        // window handle exists (ApplyAcrylic); until then assume success and fall back there if it fails.
        _acrylic = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22621); // 事先假定 Windows 11 22621+ 支援 Acrylic。
        _glass = _acrylic ? Color.Black : FallbackBack; // 支援時純黑透明；否則使用實心深灰。

        // Scale all hard-coded sizes with the monitor DPI (design units are 96 dpi).
        AutoScaleDimensions = new SizeF(96f, 96f); // 以 96 DPI 作為介面的設計基準。
        AutoScaleMode = AutoScaleMode.Dpi; // 根據螢幕 DPI 自動縮放控制項與文字。

        Text = "WinTaskStat Settings"; // 設定視窗標題。
        Font = new Font("Segoe UI", 9f); // 統一使用 Segoe UI 字型。
        ForeColor = Color.White; // 預設前景文字為白色。
        BackColor = _glass; // 套用 Acrylic 或實心背景色。
        FormBorderStyle = FormBorderStyle.FixedDialog; // 固定對話框邊框，避免調整視窗大小。
        MaximizeBox = false; // 隱藏最大化按鈕。
        MinimizeBox = false; // 隱藏最小化按鈕。
        StartPosition = FormStartPosition.CenterScreen; // 由螢幕中央開啟視窗。
        ClientSize = new Size(560, 680); // 設定視窗客戶區尺寸（單位為像素）。
        ShowInTaskbar = true; // 讓視窗出現在 Windows 工作列。

        BuildUi(); // 建立所有設定區塊與控制項。
        LoadToUi(_service.Current); // 將目前設定值載入控制項。
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e); // 保留基底 Form 的載入處理邏輯。
        // At high DPI the scaled window can be taller than the screen; the inner panel scrolls, so just cap it.
        var area = Screen.FromControl(this).WorkingArea; // 取得視窗所在螢幕可用工作區。
        if (Height > area.Height) // 若視窗高度超出螢幕可用高度才調整。
        {
            Height = area.Height; // 限制視窗高度在工作區內。
            CenterToScreen(); // 重新置中視窗。
        }
    }

    // ───────── Acrylic ─────────
    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e); // 先執行 WinForms 基底視窗控點建立邏輯。
        ApplyAcrylic(); // 視窗 Handle 建立後才可呼叫 DWM 原生 API。
    }

    private void ApplyAcrylic()
    {
        int dark = 1; // 1 代表啟用沉浸式深色模式。
        DwmSetWindowAttribute(Handle, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int)); // 將標題列與視窗框架設為深色。

        int corner = DWMWCP_ROUND; // 2 代表要求圓角視窗。
        DwmSetWindowAttribute(Handle, DWMWA_WINDOW_CORNER_PREFERENCE, ref corner, sizeof(int)); // 套用圓角偏好。

        bool ok = false; // 記錄 Acrylic 與框架擴張是否都成功。
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22621)) // 只有 Windows 11 22621 以上支援指定背景類型。
        {
            int backdrop = DWMSBT_TRANSIENTWINDOW; // 3 代表暫時視窗的 Acrylic 背景。
            int hr1 = DwmSetWindowAttribute(Handle, DWMWA_SYSTEMBACKDROP_TYPE, ref backdrop, sizeof(int)); // 設定 Acrylic 背景。

            // Sheet of glass: the backdrop shows through every pixel painted pure black.
            var m = new MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 }; // 四邊使用 -1 表示整個視窗框架延伸。
            int hr2 = DwmExtendFrameIntoClientArea(Handle, ref m); // 延伸玻璃框架到客戶區。

            ok = hr1 == 0 && hr2 == 0;   // 兩個 HRESULT 都是 0（S_OK）才視為 Acrylic 成功。
        }

        if (!ok && _acrylic) UseSolidFallback(); // 原生呼叫失敗時改用不透明深色背景。
    }

    /// <summary>Acrylic could not be applied: replace the "see-through" black with an opaque dark gray.</summary>
    private void UseSolidFallback()
    {
        _acrylic = false; // 記錄 Acrylic 已停用。
        _glass = FallbackBack; // 後續背景使用實心深灰。
        Recolor(this, Color.Black, FallbackBack); // 將所有純黑背景遞迴改為實心背景色。
    }

    private static void Recolor(Control control, Color from, Color to)
    {
        // User-chosen swatch colors (ColorButton) must never be touched, even if the user picked black.
        // 使用者自行選的 ColorButton 黑色不能被全域背景替換邏輯改變。
        if (control is ColorButton) return; // 發現色彩按鈕時直接略過，不修改其背景。
        if (control.BackColor == from) control.BackColor = to; // 只有背景是來源純黑時才改成回退色。
        foreach (Control child in control.Controls) Recolor(child, from, to); // 逐一遞迴處理子控制項。
    }

    // ───────── UI construction ─────────
    private void BuildUi()
    {
        _page = new TableLayoutPanel
        {
            Dock = DockStyle.Top, // 將主頁面面板停靠在視窗上方。
            AutoSize = true, // 根據內容自動決定高度。
            AutoSizeMode = AutoSizeMode.GrowAndShrink, // 同時允許面板依內容放大或縮小。
            ColumnCount = 1, // 主頁面只建立一欄。
            Padding = new Padding(14, 12, 14, 4), // 設定頁面內距。
            BackColor = _glass // 套用玻璃或回退背景。
        };
        _page.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); // 唯一欄位佔滿 100% 寬度。

        var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = _glass }; // 建立可捲動主容器。
        scroll.Controls.Add(_page); // 將主頁面放進捲動容器。

        // — Right frame module —
        Section("Taskbar");
        _cboModule = Combo(("RAM + VRAM", RightModule.RamVram), // 建立右側模組下拉選單的第一個選項。
                           ("SMTC / Now playing", RightModule.Smtc),
                           ("Live lava lamp", RightModule.LavaLamp),
                           ("Image / GIF", RightModule.ImageGif));
        _cboModule.SelectedIndexChanged += (_, _) => UpdateEnabledState(); // 模組切換時更新專屬控制項可用狀態。
        Row("Module:", _cboModule); // 在 Taskbar 卡片中加入模組選擇列。

        // — Hardware frame —
        Section("Hardware");
        _chkCpuUsage = Check("CPU usage"); _chkGpuUsage = Check("GPU usage"); // 建立 CPU/GPU 使用率顯示核取方塊。
        Row("Show usage:", Flow(_chkCpuUsage, _chkGpuUsage)); // 把兩個使用率選項並排放入同一列。
        _chkCpuTemp = Check("CPU temp"); _chkGpuTemp = Check("GPU temp"); _chkGraphs = Check("Mini graphs"); // 建立溫度與小圖顯示選項。
        Row("Show temp:", Flow(_chkCpuTemp, _chkGpuTemp, _chkGraphs)); // 把溫度與小圖選項放入同一列。

        _btnText = new ColorButton(_glass, allowNull: true); // 建立文字色彩按鈕，允許恢復為 null 預設值。
        _btnWarning = new ColorButton(_glass); // 建立警告色彩按鈕；不允許清除為空。
        var clearText = SmallButton("Default", (_, _) => _btnText.Value = null); // 建立文字色彩恢復預設按鈕。
        Row("Colors:", Flow(Caption("Text"), _btnText, clearText, Caption("Warning"), _btnWarning)); // 排列文字與警告色設定。

        _btnGraphCpu = new ColorButton(_glass, allowNull: true); // 建立 CPU 小圖色彩按鈕。
        _btnGraphGpu = new ColorButton(_glass, allowNull: true); // 建立 GPU 小圖色彩按鈕。
        var clearGraph = SmallButton("Default", (_, _) => { _btnGraphCpu.Value = null; _btnGraphGpu.Value = null; }); // 同時清除兩個圖表色彩。
        Row("Graph colors:", Flow(Caption("CPU"), _btnGraphCpu, Caption("GPU"), _btnGraphGpu, clearGraph)); // 排列圖表色彩設定。

        _numWarnCpu = Num(30, 120, 1, 70); _numWarnGpu = Num(30, 120, 1, 70); // 建立 CPU/GPU 警告溫度輸入框，範圍 30–120°C。
        Row("Warning (°C):", Flow(Caption("CPU"), _numWarnCpu, Caption("GPU"), _numWarnGpu)); // 排列兩個警告溫度設定。

        _numRefresh = Num(250, 10_000, 250, 90); // 建立重新整理間隔輸入框，範圍 250–10000 毫秒。
        _chkStartup = Check("Start with Windows"); // 建立開機自動啟動選項。
        Row("Refresh (ms):", Flow(_numRefresh, _chkStartup)); // 在同一列放入重新整理間隔與開機啟動設定。

        // — Lava lamp —
        Section("Lava lamp");
        _cboMotion = Combo(("CPU usage", MotionSource.CpuUsage), ("GPU usage", MotionSource.GpuUsage)); // Lava lamp 動畫來源可選 CPU 或 GPU 使用率。
        _cboColorSrc = Combo(("Max temperature", LavaColorSource.MaxTemp),
                             ("CPU temperature", LavaColorSource.CpuTemp),
                             ("GPU temperature", LavaColorSource.GpuTemp),
                             ("CPU usage", LavaColorSource.CpuUsage),
                             ("GPU usage", LavaColorSource.GpuUsage),
                             ("RAM usage", LavaColorSource.RamUsage),
                             ("Volume", LavaColorSource.Volume)); // 增加音量作為 Lava lamp 色彩來源。
        _btnCold = new ColorButton(_glass); // 建立漸層冷色端色彩按鈕。
        _btnHot = new ColorButton(_glass); // 建立漸層熱色端色彩按鈕。
        _chkRamSize = Check("RAM usage controls blob size"); // 建立記憶體使用率控制氣泡大小選項。
        _trkIntensity = new TrackBar
        {
            Minimum = 0, Maximum = 200, TickStyle = TickStyle.None, AutoSize = false, // 強度範圍為 0–200%，不顯示刻度。
            Width = 190, Height = 26, BackColor = CardBack, Margin = new Padding(0, 2, 0, 2) // 設定滑桿尺寸、背景與外距。
        };
        _lblIntensity = Caption("1.00"); // 顯示預設強度 1.00 倍。
        _trkIntensity.ValueChanged += (_, _) => _lblIntensity.Text = (_trkIntensity.Value / 100.0).ToString("0.00"); // 拖動滑桿時同步顯示百分比倍率。
        _numFps = Num(5, 60, 5, 70); // 建立 FPS 輸入框，範圍 5–60 幀。

        _lavaControls.Add(Row("Motion source:", _cboMotion)); // 記錄動畫來源列供模組切換時啟停。
        _lavaControls.Add(Row("Color source:", _cboColorSrc)); // 記錄色彩來源列供模組切換時啟停。
        _lavaControls.Add(Row("Palette:", Flow(Caption("Cold"), _btnCold, Caption("Hot"), _btnHot))); // 記錄冷熱漸層列。
        _lavaControls.Add(Row("RAM mapping:", _chkRamSize)); // 記錄 RAM 映射選項列。
        _lavaControls.Add(Row("Intensity:", Flow(_trkIntensity, _lblIntensity))); // 記錄強度滑桿列。
        _lavaControls.Add(Row("FPS:", _numFps)); // 記錄 FPS 列。

        // — Image / GIF —
        Section("Image / GIF");
        _lblImage = new Label
        {
            AutoSize = false, AutoEllipsis = true, Width = 200, Height = 24, TextAlign = ContentAlignment.MiddleLeft, // 固定尺寸、省略過長路徑並靠左垂直置中。
            ForeColor = Color.Silver, BackColor = CardBack, Margin = new Padding(8, 3, 0, 3), Tag = "muted" // 使用銀灰文字、卡片背景並標記為 muted。
        };
        var choose = SmallButton("Choose file…", (_, _) => ChooseImage()); // 建立選取圖片檔案按鈕。
        var clear = SmallButton("Clear", (_, _) => SetImagePath(null)); // 建立清除圖片路徑按鈕。
        _imageControls.Add(Row("File:", Flow(choose, clear, _lblImage))); // 記錄檔案選取列供模組切換時啟停。
        _cboFit = Combo(("Fit", ImageFitMode.Fit), ("Fill", ImageFitMode.Fill)); // 建立完整容納或填滿裁切的縮放模式選項。
        _imageControls.Add(Row("Fit mode:", _cboFit)); // 記錄縮放模式列供模組切換時啟停。

        // — Save / Cancel bar —
        var save = new Button { Text = "Save", DialogResult = DialogResult.None, Width = 96, Height = 30 }; // 建立儲存按鈕，點擊後由 OnSave 決定對話框結果。
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Width = 96, Height = 30 }; // 建立取消按鈕，點擊後直接設為 Cancel。
        StyleButton(save); StyleButton(cancel); // 套用統一深色 Flat 按鈕外觀。
        save.Click += OnSave; // 點擊儲存時呼叫 OnSave。
        AcceptButton = save; // Enter 鍵預設觸發儲存。
        CancelButton = cancel; // Escape 鍵預設觸發取消。

        var bar = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom, Height = 54, FlowDirection = FlowDirection.RightToLeft, // 底部固定高度、按鈕由右向左排列。
            Padding = new Padding(18, 10, 18, 0), BackColor = _glass // 設定按鈕列內距與背景。
        };
        bar.Controls.Add(cancel); // 由右向左配置時先加入取消按鈕。
        bar.Controls.Add(save); // 再加入儲存按鈕。

        Controls.Add(scroll);   // 先填滿中間區域，再加入停靠邊界的控制項。
        Controls.Add(bar); // 將底部按鈕列加入視窗。
    }

    // ───────── Layout helpers ─────────
    /// <summary>Starts a new card (opaque rounded-looking panel) with a bold title; following Row() calls fill it.</summary>
    private void Section(string title)
    {
        _card = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, // 卡片填滿可用水平空間。
            AutoSize = true, // 卡片高度依列數自動增長。
            AutoSizeMode = AutoSizeMode.GrowAndShrink, // 同時允許依內容縮回合適高度。
            ColumnCount = 2, // 卡片分為標籤欄與控制項欄。
            Padding = new Padding(14, 8, 14, 10), // 設定卡片內部留白。
            Margin = new Padding(0, 0, 0, 10), // 卡片底部保留間距。
            BackColor = CardBack // 使用不透明深灰卡片背景。
        };
        _card.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 130)); // 標籤欄固定約 130 像素。
        _card.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); // 控制項欄佔用剩餘寬度。
        _page.Controls.Add(_card); // 將新卡片加入垂直頁面。

        var l = new Label
        {
            Text = title, AutoSize = true, ForeColor = Color.White, BackColor = CardBack, // 設定標題文字與背景。
            Font = new Font(Font, FontStyle.Bold), Margin = new Padding(0, 2, 0, 6) // 標題使用粗體並保留上下間距。
        };
        _card.Controls.Add(l); // 將標題加入卡片。
        _card.SetColumnSpan(l, 2); // 標題橫跨兩個欄位。
    }

    /// <summary>Adds "label | control" and returns the label+control pair as one group-able container.</summary>
    private Control Row(string label, Control control)
    {
        var l = new Label
        {
            Text = label, AutoSize = true, ForeColor = Color.White, BackColor = CardBack, // 建立左側設定標籤。
            Anchor = AnchorStyles.Left, Margin = new Padding(0, 6, 8, 6) // 靠左並設定上下左右間距。
        };
        control.Margin = new Padding(0, 3, 0, 3); // 統一設定控制項上下間距。
        control.Anchor = AnchorStyles.Left; // 控制項靠左錨定。
        _card.Controls.Add(l); // 將標籤加入卡片。
        _card.Controls.Add(control); // 將控制項加入卡片。
        // Group both so Enabled toggling covers the label as well (disabled label = greyed out).
        return new RowHandle(l, control); // 傳回標籤與控制項的共同啟停容器。
    }

    private static readonly Color TextNormal = Color.White;
    private static readonly Color TextMuted = Color.Silver;
    // Text of an inactive row. Light gray on purpose: a really disabled WinForms control is drawn in system
    // gray (~#6D6D6D), which is unreadable on the dark cards. Set this to Color.White to make it identical.
    private static readonly Color TextDisabled = Color.FromArgb(165, 165, 172);

    /// <summary>Shows a control as active/inactive without WinForms' unreadable disabled text color.</summary>
    private static void SetLook(Control c, bool on)
    {
        switch (c) //依控制項型別套用不同的啟用或停用外觀。
        {
            case Label l:
                l.ForeColor = !on ? TextDisabled : (l.Tag as string == "muted" ? TextMuted : TextNormal); // 停用時灰色；啟用時依 muted 標記選白色或銀灰。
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
        private readonly Control _a, _b; // 儲存同一列中的標籤與控制項。
        public RowHandle(Control a, Control b) { _a = a; _b = b; Visible = false; } // 建構標記物件並隱藏，避免佔用版面。
        protected override void OnEnabledChanged(EventArgs e)
        {
            SetLook(_a, Enabled); // 啟停狀態變更時同步套用到標籤。
            SetLook(_b, Enabled); // 啟停狀態變更時同步套用到控制項。
            base.OnEnabledChanged(e); // 保留基底 Control 的事件處理。
        }
    }

    private FlowLayoutPanel Flow(params Control[] children)
    {
        var f = new FlowLayoutPanel
        {
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false, // 不換行並依子控制項自動調整。
            FlowDirection = FlowDirection.LeftToRight, BackColor = CardBack, Margin = Padding.Empty // 子項從左到右排列。
        };
        f.Controls.AddRange(children); // 一次加入所有同列控制項。
        return f; // 傳回建立好的水平容器。
    }

    private Label Caption(string text) => new()
    {
        Text = text, AutoSize = true, ForeColor = Color.White, BackColor = CardBack, // 建立白色小標題文字。
        Margin = new Padding(8, 7, 6, 0) // 設定文字周圍間距。
    };

    private CheckBox Check(string text) => new()
    {
        Text = text, AutoSize = true, ForeColor = Color.White, BackColor = CardBack, // 建立白色核取方塊。
        Margin = new Padding(0, 3, 18, 3) // 設定核取方塊間距。
    };

    private NumericUpDown Num(int min, int max, int step, int width) => new()
    {
        Minimum = min, Maximum = max, Increment = step, Width = width, // 設定數值上下界、步進與寬度。
        BackColor = InputBack, ForeColor = Color.White, BorderStyle = BorderStyle.FixedSingle, // 設定深色輸入外觀。
        Margin = new Padding(0, 3, 12, 3) // 設定數值框間距。
    };

    private Button SmallButton(string text, EventHandler onClick)
    {
        var b = new LockableButton { Text = text, AutoSize = true, Height = 26, Margin = new Padding(6, 1, 6, 1) }; // 建立可停用的小按鈕。
        StyleButton(b); //套用統一深色 Flat 按鈕樣式。
        b.Click += onClick; // 註冊點擊時執行的處理委派。
        return b; // 傳回建立好的按鈕。
    }

    private static void StyleButton(Button b)
    {
        b.FlatStyle = FlatStyle.Flat; // 使用不繪製系統立體效果的 Flat 樣式。
        b.BackColor = InputBack; // 套用深色按鈕背景。
        b.ForeColor = Color.White; // 套用白色按鈕文字。
        b.UseVisualStyleBackColor = false; // 不讓系統覆蓋自訂背景色。
        b.FlatAppearance.BorderColor = Color.FromArgb(110, 110, 115); // 設定中灰色邊框。
    }

    private sealed record Choice<T>(string Text, T Value)
    {
        public override string ToString() => Text; // 讓下拉選單顯示使用者可讀的文字。
    }

    private ComboBox Combo<T>(params (string text, T value)[] items)
    {
        var c = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList, FlatStyle = FlatStyle.Flat, Width = 210, // 不允許手動輸入，只能選清單項目。
            BackColor = InputBack, ForeColor = Color.White // 套用深色下拉選單外觀。
        };
        foreach (var (text, value) in items) c.Items.Add(new Choice<T>(text, value)); // 建立文字與實際值配對的選項。
        c.SelectedIndex = 0; // 預設選取第一個項目。
        return c; // 傳回設定好的下拉選單。
    }

    private static T Selected<T>(ComboBox c) => ((Choice<T>)c.SelectedItem!).Value; // 從下拉選單取出目前選項的型別化值。

    private static void Select<T>(ComboBox c, T value)
    {
        foreach (Choice<T> item in c.Items)
        {
            if (EqualityComparer<T>.Default.Equals(item.Value, value)) { c.SelectedItem = item; return; } // 找到相等值就選取並結束。
        }
        c.SelectedIndex = 0; // 找不到時退回第一個選項。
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
        private readonly bool _allowNull; // 是否允許色彩值為 null（使用預設）。
        private Color? _value; // 實際儲存的色彩值。

        public ColorButton(Color glass, bool allowNull = false)
        {
            _allowNull = allowNull; // 記錄是否允許清除色彩。
            FlatStyle = FlatStyle.Flat; // 使用 Flat 外觀。
            UseVisualStyleBackColor = false; // 不使用系統預設背景覆蓋色彩。
            FlatAppearance.BorderColor = Color.FromArgb(150, 150, 155); // 設定淺灰邊框。
            Width = 90; Height = 26; // 設定色彩按鈕固定寬高。
            Margin = new Padding(0, 1, 6, 1); // 設定與其他控制項的間距。
            Sync(); // 初始化按鈕文字與背景。
        }

        // Not a designer-editable property: keeps the WinForms designer from serializing it (WFO1000).
        [Browsable(false)]
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public Color? Value
        {
            get => _value; // 傳回目前色彩。
            set { _value = _allowNull ? value : (value ?? Color.White); Sync(); } // 不允許 null 時改用白色，然後同步顯示。
        }

        [Browsable(false)]
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public string? Hex => _value is Color c ? $"#{c.R:X2}{c.G:X2}{c.B:X2}" : null; // 色彩存在時輸出 #RRGGBB 格式。

        public void SetHex(string? hex)
        {
            try { Value = string.IsNullOrWhiteSpace(hex) ? null : ColorTranslator.FromHtml(hex); } // 空字串視為預設；否則解析 HTML 色彩。
            catch (Exception ex) when (ex is ArgumentException or FormatException) { Value = null; } // 格式無效時清除為預設色彩。
        }

        protected override void OnClick(EventArgs e)
        {
            if (Locked) return; // 鎖定時忽略點擊。
            using var dlg = new ColorDialog { FullOpen = true, Color = _value ?? Color.White }; // 開啟完整色彩選擇器，以目前色彩為初值。
            if (dlg.ShowDialog(FindForm()) == DialogResult.OK) Value = dlg.Color; // 使用者確認後更新色彩。
            base.OnClick(e); // 保留基底 Button 的點擊處理。
        }

        private void Sync()
        {
            if (_value is Color c)
            {
                BackColor = c; // 按鈕背景設為選取色彩。
                ForeColor = (0.299 * c.R + 0.587 * c.G + 0.114 * c.B) > 140 ? Color.Black : Color.White; // 亮色背景用黑字，暗色背景用白字。
                Text = Hex; // 按鈕文字顯示十六進位色碼。
            }
            else
            {
                BackColor = InputBack; // null 時恢復深色輸入背景。
                ForeColor = Color.Silver; // null 時使用銀灰文字。
                Text = "Default"; // 顯示 Default 表示使用預設色彩。
            }
        }
    }

    // ───────── Image picking ─────────
    private void ChooseImage()
    {
        using var dlg = new OpenFileDialog
        {
            Title = "Choose image or GIF", // 對話框標題。
            Filter = "Images (*.gif;*.png;*.jpg;*.jpeg)|*.gif;*.png;*.jpg;*.jpeg|All files (*.*)|*.*" // 限制可選檔案類型並提供全部檔案選項。
        };
        if (dlg.ShowDialog(this) == DialogResult.OK) SetImagePath(dlg.FileName); // 使用者確認選取後記錄檔案完整路徑。
    }

    private void SetImagePath(string? path)
    {
        _imagePath = path; // 更新表單內保存的圖片路徑。
        _lblImage.Text = string.IsNullOrEmpty(path) ? "(none)" : path; // 無路徑時顯示 (none)，否則顯示完整路徑。
    }

    // ───────── Settings <-> UI ─────────
    private void LoadToUi(UserSettings s)
    {
        Select(_cboModule, s.RightFrameModule); // 載入右側模組選擇。

        _chkCpuUsage.Checked = s.ShowUsage.Cpu; // 載入 CPU 使用率顯示設定。
        _chkGpuUsage.Checked = s.ShowUsage.Gpu; // 載入 GPU 使用率顯示設定。
        _chkCpuTemp.Checked = s.ShowTemp.Cpu; // 載入 CPU 溫度顯示設定。
        _chkGpuTemp.Checked = s.ShowTemp.Gpu; // 載入 GPU 溫度顯示設定。
        _chkGraphs.Checked = s.ShowMiniGraphs; // 載入迷你圖表顯示設定。

        _btnText.SetHex(s.Colors.Text); // 載入文字色彩；支援 null 表示使用預設。
        _btnGraphCpu.SetHex(s.Colors.GraphCpu); // 載入 CPU 圖表色彩。
        _btnGraphGpu.SetHex(s.Colors.GraphGpu); // 載入 GPU 圖表色彩。
        _btnWarning.SetHex(s.Colors.Warning); // 載入警告色彩。

        _numWarnCpu.Value = Math.Clamp(s.WarningTempC.Cpu, (int)_numWarnCpu.Minimum, (int)_numWarnCpu.Maximum); // 載入並限制 CPU 警告溫度。
        _numWarnGpu.Value = Math.Clamp(s.WarningTempC.Gpu, (int)_numWarnGpu.Minimum, (int)_numWarnGpu.Maximum); // 載入並限制 GPU 警告溫度。
        _numRefresh.Value = Math.Clamp(s.RefreshMs, (int)_numRefresh.Minimum, (int)_numRefresh.Maximum); // 載入並限制重新整理間隔。
        _chkStartup.Checked = s.StartWithWindows; // 載入開機啟動設定。

        Select(_cboMotion, s.LavaLamp.MotionSource); // 載入 Lava lamp 動畫來源。
        Select(_cboColorSrc, s.LavaColorSource); // 載入 Lava lamp 色彩來源。
        _btnCold.SetHex(s.LavaColorStops[0].Color); // 載入漸層第一個冷色停止點。
        _btnHot.SetHex(s.LavaColorStops[^1].Color); // 載入漸層最後一個熱色停止點。
        _chkRamSize.Checked = s.LavaLamp.UseRamForBlobSize; // 載入 RAM 控制氣泡大小設定。
        _trkIntensity.Value = Math.Clamp((int)Math.Round(s.LavaLamp.Intensity * 100), 0, 200); // 倍率乘以 100 後載入滑桿。
        _lblIntensity.Text = (_trkIntensity.Value / 100.0).ToString("0.00"); // 顯示兩位小數的強度倍率。
        _numFps.Value = Math.Clamp(s.LavaLamp.Fps, (int)_numFps.Minimum, (int)_numFps.Maximum); // 載入並限制 Lava lamp FPS。

        SetImagePath(s.ImageGif.FilePath); // 載入圖片/GIF 路徑。
        Select(_cboFit, s.ImageGif.FitMode); // 載入圖片縮放模式。

        UpdateEnabledState(); // 根據模組選擇設定 Lava lamp 與圖片控制項的啟停狀態。
    }

    // Starts from the current settings so fields this form doesn't show (theme, media, middle color stops...) are kept.
    private UserSettings ReadFromUi() => _service.Current with // 從目前設定複製物件，只覆寫本表單可修改的欄位。
    {
        RightFrameModule = Selected<RightModule>(_cboModule), // 讀取右側模組選擇。
        ShowUsage = new CpuGpu<bool>(_chkCpuUsage.Checked, _chkGpuUsage.Checked), // 讀取 CPU/GPU 使用率勾選值。
        ShowTemp = new CpuGpu<bool>(_chkCpuTemp.Checked, _chkGpuTemp.Checked), // 讀取 CPU/GPU 溫度勾選值。
        ShowMiniGraphs = _chkGraphs.Checked, // 讀取迷你圖表勾選值。
        Colors = new ColorSettings(
            Text: _btnText.Hex, // 讀取文字色彩十六進位字串。
            GraphCpu: _btnGraphCpu.Hex, // 讀取 CPU 圖表色彩。
            GraphGpu: _btnGraphGpu.Hex, // 讀取 GPU 圖表色彩。
            Warning: _btnWarning.Hex ?? "#DC2626"), // 讀取警告色彩；缺少時使用預設紅色。
        WarningTempC = new CpuGpu<int>((int)_numWarnCpu.Value, (int)_numWarnGpu.Value), // 讀取兩個警告溫度。
        RefreshMs = (int)_numRefresh.Value, // 讀取重新整理間隔。
        StartWithWindows = _chkStartup.Checked, // 讀取開機啟動選項。
        LavaLamp = new LavaLampSettings(
            MotionSource: Selected<MotionSource>(_cboMotion), // 讀取動畫來源。
            UseRamForBlobSize: _chkRamSize.Checked, // 讀取 RAM 控制氣泡大小選項。
            Intensity: _trkIntensity.Value / 100.0, // 將滑桿整數值轉成倍率。
            Fps: (int)_numFps.Value), // 讀取 Lava lamp FPS。
        LavaColorSource = Selected<LavaColorSource>(_cboColorSrc), // 讀取色彩來源。
        LavaColorStops = WithEndColors(_service.Current.LavaColorStops,
                                       _btnCold.Hex ?? "#7FD4FF", _btnHot.Hex ?? "#FF5A2A"), // 保留中間停止點，只替換冷熱兩端色彩。
        ImageGif = new ImageGifSettings(
            FilePath: _imagePath, // 讀取圖片或 GIF 路徑。
            FitMode: Selected<ImageFitMode>(_cboFit)) // 讀取圖片縮放模式。
    };

    /// <summary>Cold/Hot buttons edit the first and last gradient stop; any stops in between are kept.</summary>
    private static IReadOnlyList<LavaColorStop> WithEndColors(IReadOnlyList<LavaColorStop> stops, string cold, string hot)
    {
        if (stops.Count < 2) return [new(0.0, cold), new(1.0, hot)]; // 偏少於兩個停止點時直接建立冷色在 0、熱色在 1 的漸層。
        var copy = stops.ToArray(); //複製停止點陣列，避免直接修改目前設定物件。
        copy[0] = copy[0] with { Color = cold }; // 只替換第一個停止點的色彩。
        copy[^1] = copy[^1] with { Color = hot }; // 只替換最後一個停止點的色彩。
        return copy; // 傳回保留中間停止點的完整漸層。
    }

    private void UpdateEnabledState()
    {
        var module = Selected<RightModule>(_cboModule); //讀取目前選中的右側模組。
        foreach (var c in _lavaControls) c.Enabled = module == RightModule.LavaLamp; // 只有 Lava lamp 模組選中時啟用相關列。
        foreach (var c in _imageControls) c.Enabled = module == RightModule.ImageGif; // 只有圖片/GIF 模組選中時啟用相關列。
    }

    // ───────── Save ─────────
    private void OnSave(object? sender, EventArgs e)
    {
        var s = ReadFromUi();   // 從介面讀取不可變設定物件；後續修改會以 with 建立新物件。

        if (!string.IsNullOrEmpty(s.ImageGif.FilePath)) // 只有設定了圖片/GIF 路徑才進行檔案驗證。
        {
            if (!File.Exists(s.ImageGif.FilePath)) // 檔案已不存在時顯示警告並停止儲存。
            {
                MessageBox.Show(this, "The selected image file no longer exists.", "WinTaskStat",
                                MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return; // 不關閉視窗，讓使用者重新選擇或清除。
            }
            try { s = s with { ImageGif = s.ImageGif with { FilePath = _service.ImportImage(s.ImageGif.FilePath) } }; } // 嘗試將圖片複製到應用程式管理的位置。
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                MessageBox.Show(this, $"Could not copy the image:\n{ex.Message}", "WinTaskStat",
                                MessageBoxButtons.OK, MessageBoxIcon.Error);
                return; // 匯入失敗時不儲存設定。
            }
        }

        try { _service.Save(s); } // 呼叫設定服務儲存並套用設定。
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, $"Could not save settings:\n{ex.Message}", "WinTaskStat",
                            MessageBoxButtons.OK, MessageBoxIcon.Error);
            return; // 儲存失敗時保留視窗供使用者處理。
        }

        DialogResult = DialogResult.OK; // 儲存成功後將對話框結果設為 OK。
        Close(); // 關閉設定視窗。
    }
}
