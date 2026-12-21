using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Win32;
using TaskbarStatus.Models;

namespace TaskbarStatus.Services;

// ───────── Service ─────────
/// <summary>Loads/saves %LocalAppData%\TaskbarStatus\settings.json. Falls back to the bundled Assets\UserConfig.json.</summary>
public sealed class SettingsService
{
    // Windows 登錄檔「目前使用者的 Run 機碼」路徑，用來控制登入時自動啟動。
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    // 自動啟動登錄值的名稱；實際內容會是應用程式執行檔路徑。
    private const string RunValueName = "WinTaskStat";

    // 使用者資料的根目錄，位於目前 Windows 帳戶的 LocalAppData。
    public static string DataDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TaskbarStatus");
    // 個人設定檔的完整路徑。
    public static string SettingsPath => Path.Combine(DataDir, "settings.json");
    // 匯入媒體檔案的存放目錄。
    public static string MediaDir => Path.Combine(DataDir, "Media");

    // 統一 JSON 讀寫選項：縮排輸出、忽略註釋、容許尾逗號，並以字串表示列舉。
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Converters = { new JsonStringEnumConverter() }
    };

    // 對外提供目前生效的設定；載入或儲存時會以新物件取代，而非修改原物件。
    /// <summary>
    /// The settings in effect. UserSettings is immutable, so this is a safe snapshot to hold on to:
    /// Save() never changes it, it replaces it. To edit: <c>service.Current with { RefreshMs = 2000 }</c>.
    /// </summary>
    public UserSettings Current { get; private set; } = new();

    // 儲存完成後通知訂閱者；訂閱者需自行處理需要切換到 UI 執行緒的工作。
    /// <summary>Raised after Save. May fire on the WinForms thread; marshal to the WinUI DispatcherQueue yourself.</summary>
    public event Action<UserSettings>? Changed;

    // 依序嘗試使用者設定和隨程式附帶的設定，兩者都不可用時採用模型預設值。
    public void Load()
    {
        // 取得安裝目錄中隨程式附帶的預設設定檔位置。
        var bundled = Path.Combine(AppContext.BaseDirectory, "Assets", "UserConfig.json");
        // 個人設定優先；只有無法讀取或內容無效時才嘗試內建設定。
        foreach (var path in new[] { SettingsPath, bundled })
        {
            try
            {
                // 檔案不存在就繼續嘗試下一個來源。
                if (!File.Exists(path)) continue;
                // 讀取整份文字並反序列化為使用者設定物件。
                var loaded = JsonSerializer.Deserialize<UserSettings>(File.ReadAllText(path), JsonOptions);
                // JSON 的根值若為 null，視同此來源沒有可用設定。
                if (loaded is null) continue;
                // 清理不完整或超出允許範圍的值，再設為目前設定。
                Current = Normalize(loaded);
                // 找到第一份可用設定後即結束載入。
                return;
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
            {
                // corrupted file: try the next source, finally defaults
            }
        }
        // 沒有任何設定檔可用時，建立完整的預設設定。
        Current = new UserSettings();
    }

    // 製作安全且完整的設定副本；不直接修改傳入物件，並可重複呼叫而保持結果一致。
    /// <summary>
    /// Returns a safe copy of <paramref name="input"/>: JSON "null"/missing sub-objects become defaults,
    /// out-of-range numbers are clamped, undefined enum values and blank colors are reset. Idempotent.
    /// </summary>
    internal static UserSettings Normalize(UserSettings? input)
    {
        // 建立預設設定，供缺漏、無效或不合法的值回退使用。
        var d = new UserSettings();            // defaults
        // 傳入 null 時，整份設定都採用預設值。
        var s = input ?? d;

        // 子設定可能因 JSON 明確指定 null 或欄位缺漏而為 null，逐一回退至預設子物件。
        var usage = s.ShowUsage ?? d.ShowUsage;
        var temp = s.ShowTemp ?? d.ShowTemp;
        var warn = s.WarningTempC ?? d.WarningTempC;
        var colors = s.Colors ?? d.Colors;
        var lava = s.LavaLamp ?? d.LavaLamp;
        var image = s.ImageGif ?? d.ImageGif;

        // 未定義的顏色來源列舉值改回預設值。
        var colorSource = Enum.IsDefined(s.LavaColorSource) ? s.LavaColorSource : d.LavaColorSource;
        // 溫度來源採用攝氏溫度範圍；其他來源採用百分比範圍。
        bool isTempSource = colorSource is LavaColorSource.MaxTemp or LavaColorSource.CpuTemp or LavaColorSource.GpuTemp;
        // 依來源設定色彩映射下限，避免落在合理數值之外。
        double rangeMin = isTempSource ? -20.0 : 0.0;
        // 依來源設定色彩映射上限。
        double rangeMax = isTempSource ? 150.0 : 100.0;
        // 溫度來源沿用預設範圍下限，非溫度來源以 0 作為預設下限。
        double defaultMin = isTempSource ? d.LavaColorMin : 0.0;
        // 溫度來源沿用預設範圍上限，非溫度來源以 100 作為預設上限。
        double defaultMax = isTempSource ? d.LavaColorMax : 100.0;

        // 將色彩範圍下限限制在有效區間，非有限數值使用預設下限。
        double colorMin = ClampFinite(s.LavaColorMin, rangeMin, rangeMax, defaultMin);
        // 將色彩範圍上限限制在有效區間，非有限數值使用預設上限。
        double colorMax = ClampFinite(s.LavaColorMax, rangeMin, rangeMax, defaultMax);
        // 下限必須小於上限；否則整組範圍回復預設，避免無效映射。
        if (colorMin >= colorMax)
        {
            colorMin = defaultMin;
            colorMax = defaultMax;
        }

        // 以不可變 record 的 with 語法複製原設定，並覆寫正規化後的欄位。
        return s with
        {
            // 列舉值若未定義則使用預設模組。
            RightFrameModule = Enum.IsDefined(s.RightFrameModule) ? s.RightFrameModule : d.RightFrameModule,
            // 列舉值若未定義則使用預設主題。
            ThemeStyle = Enum.IsDefined(s.ThemeStyle) ? s.ThemeStyle : d.ThemeStyle,
            // 列舉值若未定義則使用預設圖表樣式。
            GraphStyle = Enum.IsDefined(s.GraphStyle) ? s.GraphStyle : d.GraphStyle,
            // 使用前面補齊預設值的使用率顯示設定。
            ShowUsage = usage,
            // 使用前面補齊預設值的溫度顯示設定。
            ShowTemp = temp,
            // CPU、GPU 警告溫度各自限制在 40 至 120 度。
            WarningTempC = new CpuGpu<int>(Math.Clamp(warn.Cpu, 40, 120), Math.Clamp(warn.Gpu, 40, 120)),
            // 更新間隔限制在 250 至 5000 毫秒。
            RefreshMs = Math.Clamp(s.RefreshMs, 250, 5000),
            // 重建文字、CPU 圖表及 GPU 圖表顏色；空白值整理為 null。
            Colors = new ColorSettings(
                Text: OrNull(colors.Text),
                GraphCpu: OrNull(colors.GraphCpu),
                GraphGpu: OrNull(colors.GraphGpu),
                Warning: OrDefault(colors.Warning, d.Colors.Warning)),
            // 重建熔岩燈設定，修正列舉值並限制數值範圍。
            LavaLamp = new LavaLampSettings(
                // 未定義的動畫來源回退到預設來源。
                MotionSource: Enum.IsDefined(lava.MotionSource) ? lava.MotionSource : d.LavaLamp.MotionSource,
                // 保留是否以記憶體用量決定氣泡大小的設定。
                UseRamForBlobSize: lava.UseRamForBlobSize,
                // 強度限制在 0.2 至 2.0，非有限數值回退預設值。
                Intensity: ClampFinite(lava.Intensity, 0.2, 2.0, d.LavaLamp.Intensity),
                // 每秒影格數限制在 15 至 60。
                Fps: Math.Clamp(lava.Fps, 15, 60)),
            // 重建 GIF 設定：空白路徑清成 null，無效的顯示模式回退預設。
            ImageGif = new ImageGifSettings(
                FilePath: OrNull(image.FilePath),
                FitMode: Enum.IsDefined(image.FitMode) ? image.FitMode : d.ImageGif.FitMode),
            // 設定已驗證的熔岩燈顏色來源及其範圍。
            LavaColorSource = colorSource,
            LavaColorMin = colorMin,
            LavaColorMax = colorMax,
            // 驗證漸層色標，只保留有效色標並限制數量。
            LavaColorStops = NormalizeStops(s.LavaColorStops, d.LavaColorStops),
            // 氣泡大小差異限制在 0 至 1。
            LavaSizeSpread = ClampFinite(s.LavaSizeSpread, 0.0, 1.0, d.LavaSizeSpread),
            // 平均變化時間限制在 0.2 至 5 秒。
            LavaChangeMeanSeconds = ClampFinite(s.LavaChangeMeanSeconds, 0.2, 5.0, d.LavaChangeMeanSeconds),
            // Alpha 變化參數限制在 0.05 至 5。
            LavaChangeAlpha = ClampFinite(s.LavaChangeAlpha, 0.05, 5.0, d.LavaChangeAlpha),
            // Beta 變化參數限制在 0.5 至 5。
            LavaChangeBeta = ClampFinite(s.LavaChangeBeta, 0.5, 5.0, d.LavaChangeBeta),
            // 氣泡縮放比例限制在 0.5 至 2。
            LavaBubbleScale = ClampFinite(s.LavaBubbleScale, 0.5, 2.0, d.LavaBubbleScale),
            // 媒體燈透明度限制在 0.1 至 1。
            MediaLampOpacity = ClampFinite(s.MediaLampOpacity, 0.1, 1.0, d.MediaLampOpacity),
            // 媒體標題捲動速度限制在 10 至 100。
            MediaTitleScrollSpeed = ClampFinite(s.MediaTitleScrollSpeed, 10.0, 100.0, d.MediaTitleScrollSpeed),
            // 媒體標題捲動暫停時間限制在 0 至 5 秒。
            MediaTitleScrollPauseSeconds = ClampFinite(s.MediaTitleScrollPauseSeconds, 0.0, 5.0, d.MediaTitleScrollPauseSeconds)
        };
    }

    // 驗證、裁切並排序漸層色標；有效色標不足兩個時整體回退到預設清單。
    private static IReadOnlyList<LavaColorStop> NormalizeStops(
        IReadOnlyList<LavaColorStop>? stops,
        IReadOnlyList<LavaColorStop> fallback)
    {
        // 沒有提供清單時直接使用預設清單。
        if (stops is null) return fallback;

        // 僅留下位置為有限數值且顏色格式有效的色標。
        var valid = stops
            .Where(st => st is not null && double.IsFinite(st.Position) && IsHexRgb(st.Color))
            // 將位置限制在 0 到 1，並清除顏色字串首尾空白。
            .Select(st => new LavaColorStop(Math.Clamp(st.Position, 0.0, 1.0), st.Color.Trim()))
            // 依位置由小至大排列，確保漸層順序一致。
            .OrderBy(st => st.Position)
            // 最多保留八個色標。
            .Take(8)
            .ToArray();

        // 至少兩個有效色標才能形成漸層，否則採用預設色標。
        return valid.Length >= 2 ? valid : fallback;
    }

    // 確認字串符合 #RRGGBB 格式，英文字母可為大小寫。
    private static bool IsHexRgb(string? value)
    {
        // null、空字串或只含空白的輸入都不是有效色碼。
        if (string.IsNullOrWhiteSpace(value)) return false;
        // 取得去除首尾空白後的 span，避免建立額外字串。
        var span = value.AsSpan().Trim();
        // RGB 色碼必須剛好七個字元，且第一個字元為井字號。
        if (span.Length != 7 || span[0] != '#') return false;
        // 檢查井字號後的六個字元是否皆為十六進位數字。
        for (int i = 1; i < span.Length; i++)
        {
            if (!Uri.IsHexDigit(span[i])) return false;
        }
        // 全部字元都符合格式。
        return true;
    }

    // 有限數值裁切至指定範圍；NaN 或正負無限大則改用 fallback。
    private static double ClampFinite(double value, double min, double max, double fallback) =>
        double.IsFinite(value) ? Math.Clamp(value, min, max) : fallback;

    // 空白字串轉為 null，其餘字串去除首尾空白後回傳。
    private static string? OrNull(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    // 空白字串改用指定預設值，其餘字串去除首尾空白後回傳。
    private static string OrDefault(string? value, string fallback) =>
        string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();

    // 正規化並寫入設定，更新目前狀態、套用開機啟動，再通知訂閱者。
    public void Save(UserSettings settings)
    {
        // 防止呼叫端傳入的數值或子設定不合法。
        var s = Normalize(settings);

        // Write to a temp file, then move over the target, so a crash mid-write cannot leave a truncated settings.json.
        // 確保資料目錄存在，再建立暫存檔並序列化設定。
        Directory.CreateDirectory(DataDir);
        var tmp = SettingsPath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(s, JsonOptions));
        // 將完整暫存檔取代正式檔，避免直接寫入時留下半份檔案。
        File.Move(tmp, SettingsPath, overwrite: true);

        // 磁碟寫入成功後才更新記憶體中的目前設定。
        bool startupChanged = s.StartWithWindows != Current.StartWithWindows;
        Current = s;
        // 僅在開機自動啟動設定真的有變更時，才更新 Windows 登入自動啟動。
        if (startupChanged) ApplyStartup(s.StartWithWindows);
        // 通知所有已註冊的設定變更處理器。
        RaiseChanged(Current);
    }

    // 逐一通知 Changed 訂閱者，單一處理器失敗不會阻止其他處理器。
    /// <summary>One faulty subscriber must not break Save or the other subscribers.</summary>
    private void RaiseChanged(UserSettings settings)
    {
        // 先複製事件委派，避免通知期間訂閱清單變動影響本次迭代。
        var handlers = Changed;
        // 沒有訂閱者時不需要執行通知。
        if (handlers is null) return;
        // 取得事件中的每個處理器並分別呼叫。
        foreach (var handler in handlers.GetInvocationList().Cast<Action<UserSettings>>())
        {
            try { handler(settings); }
            // 記錄失敗但繼續通知其餘處理器，避免事件錯誤讓 Save 失敗。
            catch (Exception ex) { Debug.WriteLine($"SettingsService.Changed subscriber failed: {ex}"); }
        }
    }

    // 將使用者選取的圖片複製至應用程式媒體目錄，以內容雜湊作為檔名。
    /// <summary>
    /// Copies a user-picked image into %LocalAppData%\TaskbarStatus\Media and returns the copy's path.
    /// The copy is named after a hash of its content, so a different image never overwrites another one
    /// and a file that is currently being displayed is never rewritten.
    /// </summary>
    public string ImportImage(string sourcePath)
    {
        // 確保媒體目錄已建立。
        Directory.CreateDirectory(MediaDir);
        // 將來源路徑轉成絕對路徑，方便比較和讀取。
        var full = Path.GetFullPath(sourcePath);

        // Trailing separator avoids treating ...\Media2\x.png as being inside ...\Media.
        // 比較時保留目錄分隔符，避免把 Media2 等相似名稱誤認為 Media 子目錄。
        var mediaPrefix = Path.TrimEndingDirectorySeparator(Path.GetFullPath(MediaDir)) + Path.DirectorySeparatorChar;
        // 若來源已在媒體目錄內，就直接回傳，避免重複複製。
        if (full.StartsWith(mediaPrefix, StringComparison.OrdinalIgnoreCase)) return full; // already imported

        // 開啟來源檔案並計算 SHA-256，取前 16 個十六進位字元作為短識別碼。
        string hash;
        using (var fs = File.OpenRead(full))
            hash = Convert.ToHexString(SHA256.HashData(fs))[..16];

        // 組合目的檔路徑：使用內容雜湊檔名，並保留小寫副檔名。
        var dest = Path.Combine(MediaDir, hash + Path.GetExtension(full).ToLowerInvariant());
        // 目的檔尚不存在才複製，避免覆寫已匯入或正在使用的檔案。
        if (!File.Exists(dest)) File.Copy(full, dest);
        // 回傳媒體目錄中可供設定引用的完整路徑。
        return dest;
    }

    // 將 Windows 目前使用者的登入自動啟動登錄值設為啟用或停用。
    private static void ApplyStartup(bool enable)
    {
        try
        {
            // 以可寫入模式開啟目前使用者的 Run 機碼。
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            // 機碼不存在或無法開啟時，略過登錄檔操作。
            if (key is null) return;
            // 啟用且能取得執行檔路徑時，寫入帶引號的執行檔路徑。
            if (enable && Environment.ProcessPath is { } exe)
                key.SetValue(RunValueName, $"\"{exe}\"");
            else
                // 否則移除自動啟動值；值原本不存在也不視為錯誤。
                key.DeleteValue(RunValueName, throwOnMissingValue: false);
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            // Settings are already saved; failing to register autostart must not turn Save into a failure.
            // 設定檔已成功儲存；記錄自動啟動設定失敗，但不讓這項副作用造成儲存失敗。
            Debug.WriteLine($"ApplyStartup failed: {ex.Message}");
        }
    }
}
