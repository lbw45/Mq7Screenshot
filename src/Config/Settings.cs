using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Mq7.UI;

namespace Mq7.Config;

/// <summary>便携配置：与 exe 同目录的 settings.json，不写注册表、不写用户目录。</summary>
public sealed class Settings
{
    public string Hotkey { get; set; } = "Ctrl+Alt+A";

    /// <summary>
    /// 「贴剪贴板」热键：把剪贴板里的图片直接钉到屏幕。留空 = 不注册。
    /// sniplite/Snipaste 用 F3，默认跟它一致。
    /// </summary>
    public string PinHotkey { get; set; } = "F3";

    /// <summary>
    /// 工具条上显示哪些按钮，逗号分隔的 ToolId 名（如 "Rect,Arrow,Ocr"）。
    /// 留空 = 全部显示。「取消」「完成」两个按钮永远在，不受这个配置影响。
    /// </summary>
    public string VisibleTools { get; set; } = "";

    /// <summary>文件名前面加所截窗口的程序名（如 WeChat_2026-12-08_1737.png）。智能选区/窗口下截图才有。</summary>
    public bool FileNameAddAppName { get; set; } = true;

    /// <summary>
    /// 截图默认保存目录。**首次运行**取系统「图片」文件夹下的 Mq7Screenshots，
    /// 不在源码里写死任何机器专属路径（开源后每个人机器上的路径都不一样）；
    /// 识别模型也跟着它走（见 <see cref="ModelRoot"/>）。用户在设置里改过就以用户的为准。
    /// </summary>
    public string SaveDirectory { get; set; } = DefaultSaveDirectory;

    /// <summary>默认保存目录：优先「程序同目录\Screenshots」（便携、不碰系统盘）；不可写再退回系统「图片」夹。</summary>
    public static string DefaultSaveDirectory
    {
        get
        {
            // 便携优先：截图跟程序待在一起 —— 单文件工具的老规矩，也绝不往系统盘塞东西
            try
            {
                string portable = Path.Combine(AppContext.BaseDirectory, "Screenshots");
                Directory.CreateDirectory(portable);
                return portable;
            }
            catch { /* 装在 Program Files 之类不可写的位置 */ }

            try
            {
                string pics = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
                if (!string.IsNullOrWhiteSpace(pics)) return Path.Combine(pics, "Mq7Screenshots");
            }
            catch { }

            try
            {
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                    "Mq7Screenshots");
            }
            catch { }

            return "Screenshots";
        }
    }

    public string FileNameFormat { get; set; } = "Shot_{yyyy-MM-dd_HHmmss}";

    /// <summary>
    /// 自动保存（截图后直接存盘）。**默认关闭** —— 2026-12-10 用户指定的首次运行默认状态：
    /// 只进剪贴板、要存再点。改过之后就是你自己的选择，升级不会再动它。
    /// </summary>
    public bool AutoSave { get; set; } = false;

    public bool CopyToClipboard { get; set; } = true;

    public bool CaptureCursor { get; set; } = false;

    public bool LaunchOnStartup { get; set; } = false;

    /// <summary>OCR 语言，留空则自动挑中文优先。</summary>
    public string OcrLanguage { get; set; } = "zh-CN";

    /// <summary>
    /// 识别引擎："system" = Windows 自带（0 MB，秒出）；"enhanced" = 内置 PP-OCR（模型约 6 MB，更准）。
    /// **默认 enhanced** —— 2026-12-10 用户指定；模型在首次运行（或首次识别）时自动下载，
    /// 落在保存页选的保存目录下 models\ppocr-tiny\。
    /// enhanced 且模型不可用时自动回退 system，绝不会因为模型缺失而识别不了。
    /// </summary>
    public string OcrEngine { get; set; } = "enhanced";

    /// <summary>标注主色，形如 "#E41E26"。样式条上选的颜色会写回这里。</summary>
    public string AnnotationColor { get; set; } = "#E41E26";

    /// <summary>
    /// 框选画面时选区四周的指示边框颜色（设置页「框选边框颜色」选择）。
    /// 与标注颜色独立：样式条里换标注色不影响这个边框。
    /// </summary>
    public string SelectionBorderColor { get; set; } = "#FFFFFF";

    /// <summary>标注线宽（像素）。</summary>
    public float AnnotationWidth { get; set; } = 3.5f;

    /// <summary>翻译源语言，"auto" 表示自动判断中英。</summary>
    public string TranslateSource { get; set; } = "auto";

    /// <summary>
    /// 翻译目标语言。默认译成中文 —— 也就是「只翻图里的外文，中文原样保留」。
    /// 写成 "auto" 等价于中文；想反过来把中文翻成英文就填 "en"。
    /// </summary>
    public string TranslateTarget { get; set; } = "zh-CN";

    /// <summary>
    /// 翻译引擎："ai" = AI 优先（免 key LLM，质量好），失败自动落 MyMemory；
    /// "auto" = 按场景自动（覆盖翻译走极速通道 MyMemory 优先）；
    /// "mymemory" = 只用 MyMemory 传统引擎。
    /// **默认 "ai"** —— 2026-12-10 用户指定（质量优先）。
    /// </summary>
    public string TranslateEngine { get; set; } = "ai";

    /// <summary>
    /// 翻译结果的展示方式：false = 打开结果面板小窗（左图右文，默认）；
    /// true = 直接把译文贴在截图内容的原位置上（每行一块译文卡片，不开窗口）。
    /// 点击截图任意处即可收起译文块，回到正常截图状态。
    /// </summary>
    public bool TranslateOverlay { get; set; } = false;

    /// <summary>
    /// 提取文字（Ctrl+D）也用覆盖式展示：识别出的文字块直接贴在截图原位置上，
    /// 不弹结果面板小窗。点击任意处收起。
    /// </summary>
    public bool OcrOverlay { get; set; } = false;

    /// <summary>
    /// 功能条各工具的快捷键（设置页可自定义）。键 = ToolId 名，值 = "Ctrl+R" 这类键串。
    /// 缺省条目用 <see cref="DefaultToolHotkeys"/> 里的默认值；空串 = 禁用该快捷键。
    /// </summary>
    public Dictionary<string, string> ToolHotkeys { get; set; } = new();

    /// <summary>工具快捷键默认表。顺序即设置页展示顺序。</summary>
    public static readonly (ToolId Id, string Name, string Hotkey)[] DefaultToolHotkeys =
    {
        (ToolId.Rect, "矩形", "R"),
        (ToolId.Ellipse, "椭圆", "O"),
        (ToolId.Arrow, "箭头", "A"),
        (ToolId.Pen, "画笔", "P"),
        (ToolId.Mosaic, "马赛克", "M"),
        (ToolId.Text, "文字", "T"),
        (ToolId.Number, "序号", "N"),
        (ToolId.Ocr, "文字识别", "Ctrl+D"),
        (ToolId.Translate, "识别并翻译", "Ctrl+T"),
        (ToolId.Copy, "只复制", "Ctrl+C"),
        (ToolId.SaveAs, "另存为", "Ctrl+S"),
        (ToolId.Pin, "固定到屏幕", "Ctrl+P"),
        // 撤销/重做在工具条最右（取消的左边），这里也排最后，跟工具条一眼对得上
        (ToolId.Undo, "撤销", "Ctrl+Z"),
        (ToolId.Redo, "重做", "Ctrl+Y"),
    };

    /// <summary>取某工具的快捷键：优先用户自定义，否则默认；空串 = 禁用。</summary>
    public string GetToolHotkey(ToolId id)
    {
        if (ToolHotkeys.TryGetValue(id.ToString(), out var custom))
            return custom;
        return DefaultToolHotkeys.FirstOrDefault(t => t.Id == id).Hotkey ?? "";
    }

    [JsonIgnore]
    public static string FilePath => Path.Combine(AppContext.BaseDirectory, "settings.json");

    /// <summary>
    /// 配置版本：只用来做一次性默认值迁移。**老文件里没有这个字段 → 读成 0**，
    /// 所以属性初始值必须是 0（写成 CurrentConfigVersion 的话，老文件反序列化后也会是 2，
    /// 迁移就永远不触发 —— 这是 System.Text.Json 的行为，别踩）。
    /// </summary>
    public int ConfigVersion { get; set; }

    /// <summary>当前默认值版本。改动默认值就 +1。</summary>
    public const int CurrentConfigVersion = 2;

    /// <summary>最近一次 Load() 出来的实例。模型下载这类基础设施要读「保存目录」，别四处传参。</summary>
    [JsonIgnore]
    public static Settings? Current { get; private set; }

    /// <summary>
    /// 模型根目录：**保存页选的保存目录** 下的 models\（用户指定，模型跟着保存目录走）；
    /// 保存目录没配 / 非法时退回 exe 同目录 models\（便携兜底）。
    /// </summary>
    [JsonIgnore]
    public string ModelRoot
    {
        get
        {
            var dir = (SaveDirectory ?? "").Trim();
            if (dir.Length > 0)
            {
                try { return Path.Combine(Path.GetFullPath(dir), "models"); }
                catch { /* 路径非法 → 走兜底 */ }
            }
            return Path.Combine(AppContext.BaseDirectory, "models");
        }
    }

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public static Settings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var json = File.ReadAllText(FilePath);
                var s = JsonSerializer.Deserialize<Settings>(json, JsonOpts);
                if (s is not null)
                {
                    MigrateAddPinTool(s);
                    MigrateDefaults(s);
                    Current = s;
                    return s;
                }
            }
        }
        catch
        {
            // 配置坏了就用默认值继续跑，绝不因为读配置失败而无法启动
        }
        var def = new Settings();
        def.ConfigVersion = CurrentConfigVersion;   // 全新安装：默认值已经是新的，不用迁移
        Current = def;
        try { def.Save(); } catch { /* 只读目录下忽略 */ }
        return def;
    }

    /// <summary>
    /// 一次性默认值迁移（2026-12-10 用户指定的新默认状态：增强识别 / AI 翻译 / 不自动保存）。
    /// 原则：**只改「还等于老默认值」的项** —— 用户明确改过的保持不动；
    /// 改完盖版本号落盘，以后再也不动，用户改成什么样就是什么样。
    /// </summary>
    private static void MigrateDefaults(Settings s)
    {
        if (s.ConfigVersion >= CurrentConfigVersion) return;

        // 老默认 system / auto / 自动保存开 —— 这三项若仍是老默认，说明用户没主动改过
        if (string.Equals(s.OcrEngine, "system", StringComparison.OrdinalIgnoreCase))
            s.OcrEngine = "enhanced";
        if (string.Equals(s.TranslateEngine, "auto", StringComparison.OrdinalIgnoreCase))
            s.TranslateEngine = "ai";
        if (s.AutoSave) s.AutoSave = false;

        s.ConfigVersion = CurrentConfigVersion;
        try { s.Save(); } catch { /* 只读目录下忽略 */ }
    }

    /// <summary>
    /// 旧配置的一次性迁移：把后来新增的工具按钮补进 VisibleTools 并落盘 ——
    /// 只补一次，之后用户在设置里取消勾选就不会再被塞回来。
    /// </summary>
    private static void MigrateAddPinTool(Settings s)
    {
        if (string.IsNullOrWhiteSpace(s.VisibleTools)) return;   // 空 = 全部显示，本来就包含

        var items = s.VisibleTools
            .Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(x => x.Trim())
            .Where(x => x.Length > 0)
            .ToList();

        bool dirty = false;
        // 「贴图」以前只是占位按钮，老配置普遍没勾它（放在「识别并翻译」后面）
        if (!s.VisibleTools.Contains(nameof(ToolId.Pin), StringComparison.OrdinalIgnoreCase))
        {
            int at = items.FindIndex(x => x.Equals(nameof(ToolId.Translate), StringComparison.OrdinalIgnoreCase));
            items.Insert(at >= 0 ? at + 1 : items.Count, nameof(ToolId.Pin));
            dirty = true;
        }
        // 「序号」是后来加的标注工具（放在「文字」后面）
        if (!s.VisibleTools.Contains(nameof(ToolId.Number), StringComparison.OrdinalIgnoreCase))
        {
            int at = items.FindIndex(x => x.Equals(nameof(ToolId.Text), StringComparison.OrdinalIgnoreCase));
            items.Insert(at >= 0 ? at + 1 : items.Count, nameof(ToolId.Number));
            dirty = true;
        }

        if (!dirty) return;
        s.VisibleTools = string.Join(",", items);
        try { s.Save(); } catch { /* 只读目录下忽略 */ }
    }

    public void Save()
    {
        try
        {
            var json = JsonSerializer.Serialize(this, JsonOpts);
            File.WriteAllText(FilePath, json);
        }
        catch
        {
            // 落盘失败不影响使用
        }
    }

    /// <summary>把 "#RRGGBB" 解析成颜色；失败返回 null。</summary>
    public static Color? ParseColor(string hex)
    {
        if (string.IsNullOrWhiteSpace(hex)) return null;
        var s = hex.Trim();
        if (s.StartsWith('#')) s = s[1..];
        if (s.Length != 6) return null;

        try
        {
            int r = Convert.ToInt32(s[..2], 16);
            int g = Convert.ToInt32(s[2..4], 16);
            int b = Convert.ToInt32(s[4..6], 16);
            return Color.FromArgb(255, r, g, b);
        }
        catch
        {
            return null;
        }
    }

    public static string ToHex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    /// <summary>
    /// 解析 VisibleTools。null = 全部显示；非空集合 = 只显示列出的。
    /// 没认出来的名字直接忽略 —— 配置里写错不会让工具条消失。
    /// </summary>
    public HashSet<ToolId>? GetVisibleTools()
    {
        if (string.IsNullOrWhiteSpace(VisibleTools)) return null;

        var set = new HashSet<ToolId>();
        foreach (var part in VisibleTools.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            if (Enum.TryParse<ToolId>(part.Trim(), true, out var id) && id != ToolId.None)
                set.Add(id);
        }
        return set;
    }

    /// <summary>把可见集合写回 CSV；null/全量写空串（= 全部显示）。</summary>
    public void SetVisibleTools(HashSet<ToolId>? visible, int totalCount)
    {
        if (visible is null || visible.Count >= totalCount)
        {
            VisibleTools = "";
            return;
        }

        // 按枚举声明顺序输出，配置文件里看起来稳定
        var ordered = Enum.GetValues<ToolId>()
            .Where(visible.Contains)
            .Select(id => id.ToString());
        VisibleTools = string.Join(",", ordered);
    }

    /// <summary>把 "Ctrl+Alt+A" 解析成 (modifiers, vk)。失败返回 false。</summary>
    public bool TryParseHotkey(out uint modifiers, out uint vk)
        => TryParseHotkey(Hotkey, out modifiers, out vk);

    /// <summary>解析任意热键字符串（贴图热键等第二个热键也用它）。</summary>
    public static bool TryParseHotkey(string? hotkey, out uint modifiers, out uint vk)
    {
        modifiers = 0;
        vk = 0;
        if (string.IsNullOrWhiteSpace(hotkey)) return false;

        foreach (var raw in hotkey.Split('+', StringSplitOptions.RemoveEmptyEntries))
        {
            var part = raw.Trim();
            switch (part.ToLowerInvariant())
            {
                case "ctrl" or "control": modifiers |= NativeMethods.MOD_CONTROL; break;
                case "alt": modifiers |= NativeMethods.MOD_ALT; break;
                case "shift": modifiers |= NativeMethods.MOD_SHIFT; break;
                case "win" or "windows": modifiers |= NativeMethods.MOD_WIN; break;
                default:
                    if (!TryParseKey(part, out vk)) return false;
                    break;
            }
        }

        // 只有一个修饰键没有主键 = 无效
        return vk != 0;
    }

    private static bool TryParseKey(string s, out uint vk)
    {
        vk = 0;
        if (s.Length == 1)
        {
            char c = char.ToUpperInvariant(s[0]);
            if (c is >= 'A' and <= 'Z') { vk = c; return true; }
            if (c is >= '0' and <= '9') { vk = c; return true; }
        }

        if (s.Length is 2 or 3 && (s[0] is 'F' or 'f') && int.TryParse(s[1..], out int fn)
            && fn is >= 1 and <= 24)
        {
            vk = (uint)(0x70 + fn - 1); // VK_F1 = 0x70
            return true;
        }

        switch (s.ToLowerInvariant())
        {
            case "printscreen" or "prtsc": vk = 0x2C; return true;
            case "space": vk = 0x20; return true;
            case "insert": vk = 0x2D; return true;
            case "home": vk = 0x24; return true;
            case "end": vk = 0x23; return true;
        }
        return false;
    }
}
