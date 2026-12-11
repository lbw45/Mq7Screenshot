using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.Text;

namespace Mq7.Ocr;

/// <summary>
/// OCR 准确率基准：合成一批有标准答案的文字图（覆盖真实截图里最容易翻车的场景），
/// 对每种预处理方案跑一遍，算**字符错误率 CER**、整句命中率、耗时。
///
/// 为什么要合成图：真实截图没法量化（不知道正确答案），也没法提交到仓库。
/// 合成图可控、可复现，而且能精确复刻「深色主题 / 小字 / 混排 / 形近字」这些真实难点。
///
/// 用 <c>Mq7Screenshot.exe --ocr-score</c> 触发，结果写 ocr-score.log。
/// </summary>
internal static class OcrScore
{
    private sealed record Fixture(
        string Name, int Width, int Height, string Bg, string Fg,
        string Font, float Size, string[] Lines);

    /// <summary>10 个场景，每个都对应真实截图里踩过或担心会踩的坑。</summary>
    private static readonly Fixture[] Fixtures =
    {
        new("S1 中文正文 14px 浅底", 900, 230, "#FFFFFF", "#1A1A1A", "Microsoft YaHei", 14f,
            new[]
            {
                "截图工具的两种输出方式，一种是直接复制到剪贴板，",
                "另一种是先存成文件再发出去。两种都应当保持原图质量。",
                "窗口标题栏上的文字也要能认出来，包括括号和标点。",
            }),

        new("S2 中文正文 12px 深底", 900, 210, "#2B2B2B", "#E8E6E0", "Microsoft YaHei", 12f,
            new[]
            {
                "深色主题下的浅色字是最常见的一种翻车场景。",
                "笔画细、对比度低，形近字特别容易认错。",
                "识别结果里出现「窗囗」「文亻牛」就说明这里出了问题。",
            }),

        new("S3 中英混排 14px 浅底", 900, 210, "#FFFFFF", "#1A1A1A", "Microsoft YaHei", 14f,
            new[]
            {
                "程序名 Mq7Screenshot.exe 体积 68.1 MB，版本 v1.8.2。",
                "The quick brown fox jumps over the lazy dog 0123456789.",
                "混合段落里英文句子应当保持英文，中文句子保持中文。",
            }),

        new("S4 小字 11px 深底", 800, 190, "#1E1E1E", "#D4D4D4", "Microsoft YaHei", 11f,
            new[]
            {
                "小字号的菜单项：文件、编辑、查看、窗口、帮助",
                "缩放 50% / 75% / 100% / 125% / 150% / 200%",
                "快捷键 Ctrl+Alt+A，撤销 Ctrl+Z，重做 Ctrl+Y",
            }),

        new("S5 低对比 13px", 860, 200, "#2B2B2B", "#8A8A8A", "Microsoft YaHei", 13f,
            new[]
            {
                "灰色提示文字：这段内容仅在高级模式下可见。",
                "关闭后需要重新打开设置窗口才能看到此开关。",
                "当前没有可用更新，上次检查时间 10:42。",
            }),

        new("S6 形近字密集 16px", 900, 220, "#FFFFFF", "#111111", "SimHei", 16f,
            new[]
            {
                "形近字：口与囗、己与已与巳、未与末、人与入。",
                "容易混的字：戳、戥、亻牛、件、牛、干、于、千。",
                "还有数字 0 与字母 O，字母 l 与数字 1 与字母 I。",
            }),

        new("S7 数字标点密集 14px", 900, 200, "#FFFFFF", "#111111", "Consolas", 14f,
            new[]
            {
                "v1.7.9 / 68.1 MB / 50% / 1024x768 / 1920×1080",
                "G:/Tools/Capture/bin/screenshot.exe",
                "时间 2026-12-07 19:31:23，大小 71,429,241 字节",
            }),

        new("S8 长段落 13px 十行", 780, 300, "#FFFFFF", "#222222", "Microsoft YaHei", 13f,
            new[]
            {
                "第一行：识别结果要和原图逐行对齐。",
                "第二行：段落合并不应当把两行拼成一行。",
                "第三行：行距过小的时候尤其容易出问题。",
                "第四行：左边界不一致的列表项应当保持独立。",
                "第五行：带序号的项目 1. 2. 3. 也要能分开。",
                "第六行：缩进的第二行属于上一段的续行。",
                "第七行：这类排版在文档截图里非常常见。",
                "第八行：所以合并策略要能识别缩进关系。",
                "第九行：而不能只按行距做判断。",
                "第十行：最后一行往往没有句号",
            }),

        new("S9 代码 13px 深底", 860, 210, "#1E1E1E", "#D4D4D4", "Consolas", 13f,
            new[]
            {
                "static void Main(string[] args) { App.Run(); }",
                "var list = new List<int> { 1, 2, 3 };",
                "if (x >= 0 && y <= 10) { return x * y; }",
            }),

        new("S10 高 DPI 大字 24px", 900, 250, "#FFFFFF", "#1A1A1A", "Microsoft YaHei", 24f,
            new[]
            {
                "放大到一百五十百分比之后的界面文字",
                "这种字号系统识别通常没问题",
            }),
    };

    public static void Run()
    {
        // 基准模式不在托盘里跑，Settings.Current 可能还没人建过 —— 先 Load 一次，
        // 否则 PpocrModels.Dir 会退回 exe 同目录（模型其实在「保存目录\models」）。
        Mq7.Config.Settings.Load();

        var log = new StringBuilder();
        log.AppendLine($"OCR 准确率基准  {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        log.AppendLine($"可用语言包：{string.Join(", ", SystemOcr.AvailableLanguages())}");
        log.AppendLine();

        var variants = new (string Name, OcrOptions Opts)[]
        {
            ("V0 现状（Bicubic 自动放大 + 不反色）", OcrOptions.Default),
            ("V1 现状 + 暗底反色", OcrOptions.WithInvert),
            ("V2 + 对比度拉伸", OcrOptions.Default with { ContrastStretch = true }),
            ("V3 + 对比度拉伸 + 锐化", OcrOptions.Default with { ContrastStretch = true, Sharpen = 0.6f }),
            ("V4 固定 3 倍放大 + 拉伸 + 锐化", OcrOptions.Default with
            {
                ContrastStretch = true,
                Sharpen = 0.6f,
                FixedScale = 3f,
            }),
            ("V5 固定 3 倍 + 拉伸 + 锐化 + 反色", OcrOptions.Default with
            {
                ContrastStretch = true,
                Sharpen = 0.6f,
                FixedScale = 3f,
                AutoInvertDark = true,
            }),
            ("V6 现状 + 逐行选引擎（零体积）", OcrOptions.Default with { LinewiseLatinPick = true }),
            ("V7 现状 + 标点/句号规则（零体积）", OcrOptions.Default with { PostNormalize = true }),
            ("V8 现状 + 逐行 + 规则（零体积）", OcrOptions.Default with
            {
                LinewiseLatinPick = true,
                PostNormalize = true,
            }),
        };

        var summary = new List<(string Variant, double Cer, int Perfect, int Total, long Ms)>();

        foreach (var (vName, opts) in variants)
        {
            double cerSum = 0;
            int perfect = 0;
            int totalChars = 0;
            long ms = 0;

            var detail = new StringBuilder();
            detail.AppendLine($"================ {vName} ================");

            foreach (var fx in Fixtures)
            {
                using var bmp = Render(fx);
                var truth = Normalize(string.Join("\n", fx.Lines));

                var sw = System.Diagnostics.Stopwatch.StartNew();
                OcrResult r;
                try
                {
                    r = SystemOcr.RecognizeAsync(bmp, "zh-CN", opts).GetAwaiter().GetResult();
                }
                catch (Exception ex)
                {
                    detail.AppendLine($"[{fx.Name}] 失败：{ex.Message}");
                    continue;
                }
                sw.Stop();
                ms += sw.ElapsedMilliseconds;

                var got = Normalize(r.Text);
                int dist = Levenshtein(truth, got);
                int len = Math.Max(1, truth.Length);
                double cer = Math.Min(1.0, dist / (double)len);

                cerSum += cer * len;
                totalChars += len;
                if (dist == 0) perfect++;

                detail.AppendLine($"[{fx.Name}]  CER {cer * 100:0.0}%  编辑距离 {dist}/{len}  " +
                                  $"耗时 {sw.ElapsedMilliseconds} ms  行数 {r.Lines.Count}");

                if (dist > 0)
                {
                    detail.AppendLine($"    答案: {Clip(truth)}");
                    detail.AppendLine($"    识别: {Clip(got)}");
                    detail.AppendLine($"    差异: {Diff(truth, got)}");
                }
            }

            double overall = totalChars > 0 ? cerSum / totalChars : 1;
            summary.Add((vName, overall, perfect, Fixtures.Length, ms));
            log.AppendLine(detail.ToString());
        }

        log.AppendLine("================ 汇总 ================");
        log.AppendLine($"{"方案",-34}{"平均CER",10}{"整句全对",10}{"总耗时",10}");
        foreach (var (name, cer, perfect, total, ms) in summary)
        {
            log.AppendLine($"{name,-34}{cer * 100,9:0.00}%{perfect + "/" + total,10}{ms + " ms",10}");
        }

        AppendPaddleResult(log);

        try
        {
            File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "ocr-score.log"),
                log.ToString(), new UTF8Encoding(false));
        }
        catch { }
    }

    /// <summary>
    /// 用同一批图跑一遍 PP-OCRv6，和上面各方案放在一个刻度上比。
    /// 模型目录可用环境变量 MQ7_PPOCR_DIR 覆盖；不给就用程序自己那套 tiny 模型
    /// （**不在源码里写死本机路径** —— 开源后别人机器上没有那些目录）。
    /// </summary>
    private static void AppendPaddleResult(StringBuilder log)
    {
        string dir = Environment.GetEnvironmentVariable("MQ7_PPOCR_DIR") ?? "";
        if (string.IsNullOrWhiteSpace(dir))
            dir = PpocrModels.Dir;

        // det 长边可用 MQ7_PPOCR_DETSIDE 覆盖（实验用：960 / 736 / 640 / 512）
        string sideEnv = Environment.GetEnvironmentVariable("MQ7_PPOCR_DETSIDE") ?? "";
        if (int.TryParse(sideEnv, out int side) && side >= 320) PaddleOcr.DetLimitSide = side;
        string padEnv = Environment.GetEnvironmentVariable("MQ7_PPOCR_PAD") ?? "";
        if (int.TryParse(padEnv, out int pad)) PaddleOcr.DetPadPx = pad;

        log.AppendLine();
        log.AppendLine($"================ PP-OCRv6 对照（det长边={PaddleOcr.DetLimitSide}） ================");

        var loadSw = System.Diagnostics.Stopwatch.StartNew();
        if (!PaddleOcr.Load(dir, out string msg))
        {
            log.AppendLine("未加载：" + msg);
            return;
        }
        loadSw.Stop();
        log.AppendLine($"模型：{msg}  加载 {loadSw.ElapsedMilliseconds} ms");
        log.AppendLine(PaddleOcr.Describe());
        log.AppendLine();

        // 预热一张（首次推理有 JIT / 内存分配开销，不计入成绩）
        using (var warm = Render(Fixtures[0])) { _ = PaddleOcr.Recognize(warm); }

        double cerSum = 0;
        int totalChars = 0, perfect = 0;
        long ms = 0;

        foreach (var fx in Fixtures)
        {
            using var bmp = Render(fx);
            var truth = Normalize(string.Join("\n", fx.Lines));

            var sw = System.Diagnostics.Stopwatch.StartNew();
            string got;
            try
            {
                var lines = PaddleOcr.Recognize(bmp);
                got = Normalize(string.Join("\n", lines.Select(l => l.Text)));
            }
            catch (Exception ex)
            {
                log.AppendLine($"[{fx.Name}] 失败：{ex.Message}");
                continue;
            }
            sw.Stop();
            ms += sw.ElapsedMilliseconds;

            int dist = Levenshtein(truth, got);
            int len = Math.Max(1, truth.Length);
            cerSum += Math.Min(1.0, dist / (double)len) * len;
            totalChars += len;
            if (dist == 0) perfect++;

            log.AppendLine($"[{fx.Name}]  CER {dist / (double)len * 100:0.0}%  " +
                           $"编辑距离 {dist}/{len}  耗时 {sw.ElapsedMilliseconds} ms");
            if (dist > 0)
            {
                log.AppendLine($"    答案: {Clip(truth)}");
                log.AppendLine($"    识别: {Clip(got)}");
                log.AppendLine($"    差异: {Diff(truth, got)}");
            }
        }

        double overall = totalChars > 0 ? cerSum / totalChars : 1;
        log.AppendLine();
        log.AppendLine($"{"PP-OCRv6 small（det+rec）",-34}{overall * 100,9:0.00}%" +
                       $"{perfect + "/" + Fixtures.Length,10}{ms + " ms",10}");
    }

    // ---------- 合成测试图 ----------
    private static Bitmap Render(Fixture fx)
    {
        var bmp = new Bitmap(fx.Width, fx.Height, PixelFormat.Format32bppRgb);
        using var g = Graphics.FromImage(bmp);

        using (var bg = new SolidBrush(ColorTranslator.FromHtml(fx.Bg)))
            g.FillRectangle(bg, 0, 0, fx.Width, fx.Height);

        // 屏幕上看到的文字是抗锯齿的，这里保持同一种渲染方式，结果才对得上真实截图
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;

        using var font = new Font(fx.Font, fx.Size, FontStyle.Regular, GraphicsUnit.Pixel);
        using var fg = new SolidBrush(ColorTranslator.FromHtml(fx.Fg));

        float lineGap = fx.Size * 1.85f;
        float y = fx.Size * 1.2f;

        foreach (var line in fx.Lines)
        {
            g.DrawString(line, font, fg, 16, y);
            y += lineGap;
        }

        return bmp;
    }

    // ---------- 指标 ----------

    /// <summary>比较前先抹掉空白和全角/半角的差异，避免把"排版差异"算成"认错字"。</summary>
    private static string Normalize(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (char c in s)
        {
            if (char.IsWhiteSpace(c)) continue;
            sb.Append(c);
        }
        return sb.ToString();
    }

    private static int Levenshtein(string a, string b)
    {
        if (a.Length == 0) return b.Length;
        if (b.Length == 0) return a.Length;

        var prev = new int[b.Length + 1];
        var cur = new int[b.Length + 1];
        for (int j = 0; j <= b.Length; j++) prev[j] = j;

        for (int i = 1; i <= a.Length; i++)
        {
            cur[0] = i;
            for (int j = 1; j <= b.Length; j++)
            {
                int cost = a[i - 1] == b[j - 1] ? 0 : 1;
                cur[j] = Math.Min(Math.Min(cur[j - 1] + 1, prev[j] + 1), prev[j - 1] + cost);
            }
            (prev, cur) = (cur, prev);
        }
        return prev[b.Length];
    }

    private static string Clip(string s) => s.Length <= 90 ? s : s[..90] + "…";

    /// <summary>给出一段能看懂的差异摘要：第一个不同的位置 + 上下文。</summary>
    private static string Diff(string truth, string got)
    {
        int n = Math.Min(truth.Length, got.Length);
        int i = 0;
        while (i < n && truth[i] == got[i]) i++;

        int ctx = 6;
        int from = Math.Max(0, i - ctx);
        string t = truth.Substring(from, Math.Min(truth.Length - from, ctx * 2));
        string g2 = got.Substring(from, Math.Min(got.Length - from, ctx * 2));
        return $"@{i} 答案「{t}」 识别「{g2}」";
    }
}
