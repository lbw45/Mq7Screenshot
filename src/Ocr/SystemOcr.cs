using System.Drawing.Imaging;
using System.Text;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

namespace Mq7.Ocr;

public sealed class OcrLineResult
{
    public string Text { get; init; } = "";

    public RectangleF Bounds { get; init; }
}

public sealed class OcrResult
{
    public string Text { get; init; } = "";

    public IReadOnlyList<OcrLineResult> Lines { get; init; } = Array.Empty<OcrLineResult>();

    public string Language { get; init; } = "";

    public bool IsEmpty => string.IsNullOrWhiteSpace(Text);
}

/// <summary>OCR 预处理方式。默认值就是实测下来最准的那套。</summary>
public sealed record OcrOptions
{
    /// <summary>放大用的插值。对 OCR 来说平滑（Bicubic）比最近邻（块状）准。</summary>
    public System.Drawing.Drawing2D.InterpolationMode Interpolation { get; init; }
        = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;

    /// <summary>暗底浅字时是否先反色再识别（Windows OCR 的模型是在白底黑字上训的）。</summary>
    public bool AutoInvertDark { get; init; }

    /// <summary>
    /// 固定放大倍数，0 = 按图幅自动判断（旧行为）。
    /// 真正决定识别率的是**字高**而不是图宽：一条 1400×120 的窄条（一行 UI 文字）
    /// 按图宽判断不会放大，小字就直接崩了。
    /// </summary>
    public float FixedScale { get; init; }

    /// <summary>识别前做自动色阶拉伸：灰蒙蒙/低对比的字拉成黑白分明。</summary>
    public bool ContrastStretch { get; init; }

    /// <summary>十字锐化强度，0 = 关。0.5~0.8 对文字有效，再高会在笔画边缘长毛刺。</summary>
    public float Sharpen { get; init; }

    /// <summary>
    /// 逐行选引擎：整图先用主引擎认，再把「含字母数字」的行单独裁出来用另一个引擎认一遍，
    /// 该行完全没有汉字也没有全角标点时用英文结果替换。
    ///
    /// 为什么需要：中文引擎会拿汉字的地盘去套数字（实测 "68.1 MB" 认成 "68，1 MB"，
    /// "v1.8.2" 认成 "vl，8，2"）。整图挑优只能二选一，混排行永远是牺牲品。
    /// </summary>
    public bool LinewiseLatinPick { get; init; }

    /// <summary>套用 <see cref="OcrPost"/> 的高置信规则修正（全角标点、句号被认成中点等）。</summary>
    public bool PostNormalize { get; init; }

    /// <summary>
    /// 默认：Bicubic 平滑放大，不反色。
    /// 实测（--ocr-bench）：最近邻放大形近字错误 3 处（窗囗/文亻牛/戥），Bicubic 是 0 处；
    /// 反色在这张图上没有额外收益，所以默认关掉，留成可选项。
    /// </summary>
    public static readonly OcrOptions Default = new();

    public static readonly OcrOptions NoInvert = new() { AutoInvertDark = false };

    public static readonly OcrOptions WithInvert = new() { AutoInvertDark = true };

    public static readonly OcrOptions NearestNeighborNoInvert = new()
    {
        Interpolation = System.Drawing.Drawing2D.InterpolationMode.NearestNeighbor,
        AutoInvertDark = false,
    };
}

/// <summary>
/// 用系统自带的 Windows.Media.Ocr 引擎。
/// 0 MB、0 模型、不需要任何 NuGet —— 因为识别对象是屏幕截图（干净印刷体），正是它最擅长的场景。
/// 单线程串行：OcrEngine 不是线程安全的，同一时刻只能跑一个 RecognizeAsync。
/// </summary>
public static class SystemOcr
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static OcrEngine? _engine;
    private static string _engineLang = "";

    public static IReadOnlyList<string> AvailableLanguages()
    {
        try
        {
            return OcrEngine.AvailableRecognizerLanguages.Select(l => l.LanguageTag).ToList();
        }
        catch
        {
            return Array.Empty<string>();
        }
    }

    public static bool IsAvailable => AvailableLanguages().Count > 0;

    /// <summary>挑一个能用的语言：优先首选，其次系统语言，最后列表第一个。</summary>
    public static string PickLanguage(string preferred)
    {
        var langs = AvailableLanguages();
        if (langs.Count == 0) return "";

        if (!string.IsNullOrWhiteSpace(preferred))
        {
            var hit = langs.FirstOrDefault(l => string.Equals(l, preferred, StringComparison.OrdinalIgnoreCase));
            if (hit is not null) return hit;

            // "zh-CN" 对 "zh-Hans-CN" 这类
            var prefix = preferred.Split('-')[0];
            hit = langs.FirstOrDefault(l => l.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
            if (hit is not null) return hit;
        }

        var zh = langs.FirstOrDefault(l => l.StartsWith("zh", StringComparison.OrdinalIgnoreCase));
        return zh ?? langs[0];
    }

    private static OcrEngine? GetEngine(string langTag)
    {
        if (_engine is not null && _engineLang == langTag) return _engine;

        OcrEngine? engine = null;
        try
        {
            if (!string.IsNullOrWhiteSpace(langTag))
                engine = OcrEngine.TryCreateFromLanguage(new Language(langTag));
        }
        catch
        {
            engine = null;
        }

        engine ??= OcrEngine.TryCreateFromUserProfileLanguages();
        if (engine is null) return null;

        _engine = engine;
        _engineLang = langTag;
        return engine;
    }

    /// <summary>
    /// 认一遍。默认会跑两个引擎再挑 ——
    /// 中文引擎认汉字强、认拉丁字母数字弱（会把 "68.1" 的 . 认成全角逗号、把 o 认成 0），
    /// 英文引擎正好相反。两个都跑再挑，成本是多一次 200ms 左右的识别。
    /// </summary>
    public static async Task<OcrResult> RecognizeAsync(Bitmap source, string preferredLang,
                                                       OcrOptions? options = null)
    {
        options ??= OcrOptions.Default;

        string primary = PickLanguage(preferredLang);
        string? secondary = OtherLang(primary);

        await Gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var first = await RecognizeWithAsync(source, primary, options).ConfigureAwait(false);

            if (secondary is null || !HasEngine(secondary))
                return first;

            var second = await RecognizeWithAsync(source, secondary, options).ConfigureAwait(false);

            var chosen = PickBetter(first, second);

            // 整图挑优之后还有一层：混排的「行」也能各自选引擎
            if (options.LinewiseLatinPick)
                chosen = await RefineLatinLinesAsync(source, chosen, secondary, options).ConfigureAwait(false);

            if (options.PostNormalize)
                chosen = ApplyPostNormalize(chosen);

            return chosen;
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>
    /// 挑哪个结果。
    ///
    /// 不能按「字符多」挑：中文引擎认错的字也算长度，实测 "Mq7Screensh0t.exe 68，1 MB" 比英文引擎的
    /// "Mq7Screenshot.exe 68.1 MB" 还长一个字，反而会被选中。
    /// 真正的判据是**图里到底有没有汉字**：
    ///   · 结果里一个汉字都没有 → 图是纯英数 → 英文引擎明显更准，直接用它的
    ///   · 有汉字 → 英文引擎会把中文全丢掉，只能用中文引擎的
    /// </summary>
    private static OcrResult PickBetter(OcrResult a, OcrResult b)
    {
        var chinese = a.Language.StartsWith("zh", StringComparison.OrdinalIgnoreCase) ? a : b;
        var latin = ReferenceEquals(chinese, a) ? b : a;

        bool hasCjk = ContainsCjk(chinese.Text);

        if (!hasCjk && !latin.IsEmpty) return latin;   // 纯英数：英文引擎更可靠
        if (hasCjk) return chinese;                    // 有中文：只能靠中文引擎
        return chinese.IsEmpty ? latin : chinese;      // 中文引擎啥都没认出来
    }

    private static bool ContainsCjk(string text)
    {
        foreach (char c in text)
            if (c >= '\u4e00' && c <= '\u9fff') return true;
        return false;
    }

    /// <summary>全角标点 / 全角字母数字 —— 中文引擎的典型「手滑」。</summary>
    private static bool HasFullWidth(string text)
    {
        foreach (char c in text)
            if (c >= '\uFF00' && c <= '\uFFEF') return true;
        return false;
    }

    /// <summary>这一行里有值得重认的字母或数字吗（纯汉字行没必要再花一次调用）。</summary>
    private static bool HasLatinOrDigit(string text)
    {
        foreach (char c in text)
            if (c is >= '0' and <= '9' or >= 'A' and <= 'Z' or >= 'a' and <= 'z') return true;
        return false;
    }

    /// <summary>套用后处理规则，重算行文本与整段文本。</summary>
    private static OcrResult ApplyPostNormalize(OcrResult result)
    {
        if (result.IsEmpty) return result;

        bool changed = false;
        var lines = new List<OcrLineResult>(result.Lines.Count);

        foreach (var line in result.Lines)
        {
            string fixedText = OcrPost.Line(line.Text);
            if (fixedText != line.Text) changed = true;
            lines.Add(new OcrLineResult { Text = fixedText, Bounds = line.Bounds });
        }

        if (!changed) return result;

        return new OcrResult
        {
            Text = MergeParagraphs(lines),
            Lines = lines,
            Language = result.Language,
        };
    }

    /// <summary>
    /// 逐行重认：只处理「含字母数字」的行，裁出来交给另一个语言包。
    /// 接受条件刻意保守 —— 必须**没有汉字**、**没有全角字符**、长度不明显缩水，
    /// 否则宁可保留原行（改错的代价比不改大）。
    /// </summary>
    private static async Task<OcrResult> RefineLatinLinesAsync(
        Bitmap source, OcrResult primary, string otherLang, OcrOptions options)
    {
        if (primary.IsEmpty || !HasEngine(otherLang)) return primary;

        var lines = new List<OcrLineResult>(primary.Lines.Count);
        bool changed = false;

        foreach (var line in primary.Lines)
        {
            string text = line.Text;
            bool worth = HasLatinOrDigit(text) && (HasFullWidth(text) || ContainsCjk(text));

            if (!worth || line.Bounds.Width < 8 || line.Bounds.Height < 6)
            {
                lines.Add(line);
                continue;
            }

            // 外扩一点：行框常常刚好卡在笔画上，多给 3px 免得把字切掉
            int pad = 3;
            int x = Math.Max(0, (int)line.Bounds.Left - pad);
            int y = Math.Max(0, (int)line.Bounds.Top - pad);
            int w = Math.Min(source.Width - x, (int)line.Bounds.Width + pad * 2);
            int h = Math.Min(source.Height - y, (int)line.Bounds.Height + pad * 2);
            if (w <= 0 || h <= 0)
            {
                lines.Add(line);
                continue;
            }

            OcrResult alt;
            try
            {
                using var crop = source.Clone(new Rectangle(x, y, w, h), PixelFormat.Format32bppRgb);
                alt = await RecognizeWithAsync(crop, otherLang, options).ConfigureAwait(false);
            }
            catch
            {
                lines.Add(line);
                continue;
            }

            string altText = string.Join("", alt.Lines.Select(l => l.Text)).Trim();

            bool accept = altText.Length > 0
                          && !ContainsCjk(altText)
                          && !HasFullWidth(altText)
                          && altText.Length >= text.Length - 1;

            if (accept && altText != text)
            {
                lines.Add(new OcrLineResult { Text = altText, Bounds = line.Bounds });
                changed = true;
            }
            else
            {
                lines.Add(line);
            }
        }

        if (!changed) return primary;

        return new OcrResult
        {
            Text = MergeParagraphs(lines),
            Lines = lines,
            Language = primary.Language,
        };
    }

    /// <summary>只用一个指定语言包认一遍（自测对比用，不参与自动挑优）。</summary>
    internal static async Task<OcrResult> RecognizeSingleAsync(Bitmap source, string langTag)
    {
        await Gate.WaitAsync().ConfigureAwait(false);
        try
        {
            return await RecognizeWithAsync(source, langTag, OcrOptions.Default).ConfigureAwait(false);
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>
    /// 跳过内部预处理直接识别 —— 给 --ocr-test 的预处理变体矩阵用（变体在外面已经做好了）。
    /// </summary>
    internal static async Task<OcrResult> RecognizeDirectAsync(Bitmap source)
    {
        await Gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var engine = GetEngine(PickLanguage("zh-CN"));
            if (engine is null)
                throw new InvalidOperationException("系统没有可用的 OCR 语言包。");

            var bytes = ToBmpBytes(source);
            var ras = new InMemoryRandomAccessStream();
            using (var writer = new DataWriter(ras.GetOutputStreamAt(0)))
            {
                writer.WriteBytes(bytes);
                await writer.StoreAsync().AsTask().ConfigureAwait(false);
                await writer.FlushAsync().AsTask().ConfigureAwait(false);
                writer.DetachStream();
            }
            ras.Seek(0);

            var decoder = await BitmapDecoder.CreateAsync(ras).AsTask().ConfigureAwait(false);
            using var sb = await decoder.GetSoftwareBitmapAsync(
                BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied).AsTask().ConfigureAwait(false);

            var ocr = await engine.RecognizeAsync(sb).AsTask().ConfigureAwait(false);

            var lines = new List<OcrLineResult>();
            foreach (var line in ocr.Lines)
            {
                var u = UnionOf(line);
                lines.Add(new OcrLineResult
                {
                    Text = JoinWordsSmart(line),
                    Bounds = u.HasValue
                        ? new RectangleF((float)u.Value.X, (float)u.Value.Y,
                            (float)u.Value.Width, (float)u.Value.Height)
                        : RectangleF.Empty,
                });
            }

            var text = string.Join("\n", lines.Select(l => l.Text));
            return new OcrResult { Text = text, Lines = lines, Language = "" };
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>中英互补的另一个语言包。</summary>
    private static string? OtherLang(string lang)
    {
        bool isChinese = lang.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
        return isChinese ? "en-US" : "zh-Hans-CN";
    }

    private static bool HasEngine(string langTag)
    {
        try
        {
            return OcrEngine.AvailableRecognizerLanguages
                .Any(l => l.LanguageTag.Equals(langTag, StringComparison.OrdinalIgnoreCase));
        }
        catch
        {
            return false;
        }
    }

    private static async Task<OcrResult> RecognizeWithAsync(Bitmap source, string langTag, OcrOptions options)
    {
        var engine = GetEngine(langTag);
        if (engine is null)
            throw new InvalidOperationException("系统没有可用的 OCR 语言包。");

        using var prepared = PrepareForOcr(source, engine, options);

        var bytes = ToBmpBytes(prepared);
        var ras = new InMemoryRandomAccessStream();
        using (var writer = new DataWriter(ras.GetOutputStreamAt(0)))
        {
            writer.WriteBytes(bytes);
            await writer.StoreAsync().AsTask().ConfigureAwait(false);
            await writer.FlushAsync().AsTask().ConfigureAwait(false);
            writer.DetachStream();
        }
        ras.Seek(0);

        var decoder = await BitmapDecoder.CreateAsync(ras).AsTask().ConfigureAwait(false);
        using var sb = await decoder.GetSoftwareBitmapAsync(
            BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied).AsTask().ConfigureAwait(false);

        var ocr = await engine.RecognizeAsync(sb).AsTask().ConfigureAwait(false);

        // 缩放过就要把坐标缩回去，否则将来做贴图翻译会全偏
        float back = prepared.Tag is float f && f > 0 ? f : 1f;

        var lines = new List<OcrLineResult>();
        foreach (var line in ocr.Lines)
        {
                var u = UnionOf(line);
                var rect = u.HasValue
                    ? new RectangleF(
                        (float)u.Value.X * back, (float)u.Value.Y * back,
                        (float)u.Value.Width * back, (float)u.Value.Height * back)
                    : RectangleF.Empty;
                lines.Add(new OcrLineResult { Text = JoinWordsSmart(line), Bounds = rect });
            }

            // 有些多列布局 ocr.Lines 的顺序不等于视觉顺序，按 Top 排一遍
            lines.Sort((a, b) =>
            {
                int dy = (int)Math.Round(a.Bounds.Top - b.Bounds.Top);
                if (Math.Abs(dy) > 6) return dy;
                return (int)Math.Round(a.Bounds.Left - b.Bounds.Left);
            });

            return new OcrResult
            {
                Text = MergeParagraphs(lines),
                Lines = lines,
                Language = langTag,
            };
    }

    /// <summary>
    /// 小字识别率会崩，所以选区窄于 600px 放大 3 倍、窄于 1200px 放大 2 倍。
    /// 太大的图要缩到 MaxImageDimension 以内，否则 RecognizeAsync 直接抛 E_INVALIDARG。
    /// </summary>
    private static Bitmap PrepareForOcr(Bitmap src, OcrEngine engine, OcrOptions options)
    {
        int max = 4000;
        try { max = (int)Math.Min(4000, OcrEngine.MaxImageDimension); } catch { }

        float scale = 1f;
        if (options.FixedScale > 0)
            scale = options.FixedScale;
        else if (src.Width < 600 && src.Height < 600) scale = 3f;
        else if (src.Width < 1200) scale = 2f;

        int targetW = (int)(src.Width * scale);
        int targetH = (int)(src.Height * scale);

        if (targetW > max || targetH > max)
        {
            float shrink = Math.Min(max / (float)targetW, max / (float)targetH);
            targetW = Math.Max(1, (int)(targetW * shrink));
            targetH = Math.Max(1, (int)(targetH * shrink));
            scale *= shrink;
        }

        // 实际缩放比（防止整数取整带来偏移）
        float realScale = targetW / (float)Math.Max(1, src.Width);

        var dst = new Bitmap(targetW, targetH, PixelFormat.Format32bppRgb);
        using (var g = Graphics.FromImage(dst))
        {
            g.InterpolationMode = options.Interpolation;
            g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
            g.DrawImage(src, new Rectangle(0, 0, targetW, targetH));
        }

        // 反缩放比：要把识别结果的坐标除回去
        dst.Tag = 1f / Math.Max(0.01f, realScale);

        // 先拉对比度再锐化：顺序反了会把噪声当成笔画一起锐化
        if (options.ContrastStretch)
            Preprocess.StretchContrast(dst);

        if (options.Sharpen > 0)
            Preprocess.Sharpen(dst, options.Sharpen);

        // 暗底浅字：反成白底黑字再识别。Windows OCR 的模型是在白底黑字上训练的，
        // 深色主题的截图直接喂进去，笔画细、对比度低，形近字特别容易认错（口/囗、件/亻牛）。
        if (options.AutoInvertDark && AverageLuma(dst) < 110)
        {
            var inverted = Invert(dst);
            dst.Dispose();
            inverted.Tag = 1f / Math.Max(0.01f, realScale);
            return inverted;
        }

        return dst;
    }

    /// <summary>抽样估个平均亮度，用来判断是不是暗底浅字。</summary>
    private static double AverageLuma(Bitmap bmp)
    {
        int w = bmp.Width, h = bmp.Height;
        if (w < 4 || h < 4) return 255;

        double sum = 0;
        int n = 0;

        for (int gy = 1; gy <= 8; gy++)
        {
            for (int gx = 1; gx <= 8; gx++)
            {
                int x = Math.Min(w - 1, w * gx / 9);
                int y = Math.Min(h - 1, h * gy / 9);
                var c = bmp.GetPixel(x, y);
                sum += 0.299 * c.R + 0.587 * c.G + 0.114 * c.B;
                n++;
            }
        }

        return n == 0 ? 255 : sum / n;
    }

    private static Bitmap Invert(Bitmap src)
    {
        var dst = new Bitmap(src.Width, src.Height, PixelFormat.Format32bppRgb);
        using var g = Graphics.FromImage(dst);
        using var attrs = new ImageAttributes();

        var matrix = new ColorMatrix(new[]
        {
            new[] { -1f, 0f, 0f, 0f, 0f },
            new[] { 0f, -1f, 0f, 0f, 0f },
            new[] { 0f, 0f, -1f, 0f, 0f },
            new[] { 0f, 0f, 0f, 1f, 0f },
            new[] { 1f, 1f, 1f, 0f, 1f },
        });
        attrs.SetColorMatrix(matrix);

        g.DrawImage(src, new Rectangle(0, 0, src.Width, src.Height),
            0, 0, src.Width, src.Height, GraphicsUnit.Pixel, attrs);

        return dst;
    }

    private static byte[] ToBmpBytes(Bitmap bmp)
    {
        using var ms = new MemoryStream();
        bmp.Save(ms, ImageFormat.Bmp);
        return ms.ToArray();
    }

    /// <summary>
    /// 按词拼回一行，但是不是加空格取决于**实际间距**，不看「是不是一个词」。
    ///
    /// 为什么不能直接用 line.Text：它是按「词」用空格连的，而中文里每个字都是一个词，
    /// 拼出来就是「截 图 工 具 的 两 种 输 出 方 式」。
    /// 反过来英文有时候会把一个单词拆成两段（"extra cts"），间距判断也能把它接回去。
    /// </summary>
    private static string JoinWordsSmart(OcrLine line)
    {
        if (line.Words.Count == 0) return line.Text;

        var sb = new StringBuilder();
        Windows.Foundation.Rect prev = default;
        bool hasPrev = false;

        foreach (var w in line.Words)
        {
            var r = w.BoundingRect;

            if (hasPrev)
            {
                double gap = r.X - (prev.X + prev.Width);
                // 行高的 ~16% 作为「这是空格」的门槛：中文字间距远小于它，英文空格大于它
                double threshold = Math.Max(0.8, prev.Height * 0.16);

                char last = sb.Length > 0 ? sb[^1] : '\0';
                char first = w.Text.Length > 0 ? w.Text[0] : '\0';

                // 中文/全角标点两侧一律不加空格 —— 中文本来就不用空格分隔，
                // 而全角标点自带前后留白，按间距判会得到「剪贴板 ， 可以」这种怪东西。
                bool wideSide = IsWide(last) || IsWide(first);

                if (gap > threshold && !wideSide) sb.Append(' ');
            }

            sb.Append(w.Text);
            prev = r;
            hasPrev = true;
        }

        return sb.ToString();
    }

    private static bool IsWide(char c) =>
        c is >= '\u4e00' and <= '\u9fff' ||   // CJK 汉字
        c is >= '\u3000' and <= '\u303f' ||   // CJK 标点（，。；：？！等）
        c is >= '\uff00' and <= '\uffef';     // 全角字母数字标点

    private static Windows.Foundation.Rect? UnionOf(OcrLine line)    {
        if (line.Words.Count == 0) return null;
        double l = double.MaxValue, t = double.MaxValue, r = double.MinValue, b = double.MinValue;
        foreach (var w in line.Words)
        {
            var rr = w.BoundingRect;
            if (rr.X < l) l = rr.X;
            if (rr.Y < t) t = rr.Y;
            if (rr.X + rr.Width > r) r = rr.X + rr.Width;
            if (rr.Y + rr.Height > b) b = rr.Y + rr.Height;
        }
        if (l > r || t > b) return null;
        return new Windows.Foundation.Rect(l, t, r - l, b - t);
    }

    /// <summary>
    /// 段落合并。另有 line2para 小模型方案（2.92 MB），
    /// 我们按几何关系判：
    ///   左边界差 &lt; 行高 × 0.5 且 行距 &lt; 行高 × 1.6 → 同一段
    /// 对屏幕文字够用。
    /// </summary>
    public static string MergeParagraphs(IReadOnlyList<OcrLineResult> lines)
    {
        if (lines.Count == 0) return "";

        var sb = new StringBuilder();
        OcrLineResult? prev = null;

        foreach (var cur in lines)
        {
            if (prev is null)
            {
                sb.Append(cur.Text);
            }
            else
            {
                float lineH = Math.Max(1f, prev.Bounds.Height);
                float leftDelta = Math.Abs(cur.Bounds.Left - prev.Bounds.Left);
                float gap = cur.Bounds.Top - prev.Bounds.Bottom;

                bool samePara = leftDelta < lineH * 0.5f && gap < lineH * 1.6f;

                if (samePara)
                {
                    // 中文行末不加空格，英文行末补一个
                    if (NeedsSpace(prev.Text, cur.Text)) sb.Append(' ');
                }
                else
                {
                    sb.Append('\n');
                }
                sb.Append(cur.Text);
            }
            prev = cur;
        }

        return sb.ToString().Trim();
    }

    private static bool NeedsSpace(string a, string b)
    {
        if (a.Length == 0 || b.Length == 0) return false;
        char x = a[^1];
        char y = b[0];
        if (IsCjk(x) || IsCjk(y)) return false;
        if (char.IsPunctuation(x)) return true;
        return char.IsLetterOrDigit(x) && char.IsLetterOrDigit(y);
    }

    private static bool IsCjk(char c) =>
        c is >= '\u4e00' and <= '\u9fff' ||
        c is >= '\u3000' and <= '\u303f' ||
        c is >= '\uff00' and <= '\uffef';
}
