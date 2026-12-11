namespace Mq7.Core;

/// <summary>
/// 覆盖翻译的排版层 —— 设计参考：覆盖翻译的排版算法：
///
/// 1. 智能合并：OCR 行按「垂直间距 / 行高一致 / 左缘亲和」聚成段落块再翻译，
///    按钮、短标签（standalone）保持独立不合并；
/// 2. 背景估计：不贴黑块，而是采样该区域的边缘带 + 内部网格估计原图底色，
///    译文底填成与原图一致的颜色（视觉上像文字被原生替换）；
/// 3. 擦除边距：clamp(min(w,h)×0.15, 2, 6) + 1px。
/// </summary>
internal static class TranslationLayout
{
    public sealed class Block
    {
        /// <summary>块内合并的原始行（selection 局部坐标）。</summary>
        public List<RectangleF> LineRects { get; } = new();
        public List<string> LineTexts { get; } = new();
        /// <summary>行矩形并集（未扩边）。</summary>
        public RectangleF Rect;
        /// <summary>合并后的整段文本（供翻译）。</summary>
        public string Text = "";
        /// <summary>行高中位数（决定理想字号）。</summary>
        public float MedianLineHeight;
    }

    // ---- 智能合并（STranslate 关键阈值的务实子集）----

    /// <summary>
    /// 把 OCR 行聚成段落块。顺序按 Y 排序后贪心链接：
    /// 间距 ≤ 行高×1.25、行高比 ≤1.45、（水平重叠 ≥0.45 或左缘差 ≤ 行高×1.2）才并。
    /// standalone 短标签（≤14 字、无空格、宽高比 ≤6.2、无句末标点）绝不合并。
    /// </summary>
    public static List<Block> Merge(IEnumerable<(RectangleF Rect, string Text)> lines)
    {
        var items = lines
            .Select(l => (l.Rect, Text: l.Text.Trim()))
            .Where(l => l.Text.Length > 0 && !l.Rect.IsEmpty)
            .OrderBy(l => l.Rect.Top)
            .ToList();

        var blocks = new List<Block>();
        foreach (var item in items)
        {
            bool placed = false;
            // 倒序找最近的块（Y 排序后最后建的块通常就在正上方）
            for (int bi = blocks.Count - 1; bi >= 0 && !placed; bi--)
            {
                var b = blocks[bi];
                var lastRect = b.LineRects[^1];
                float h = MedianHeight(b, item.Rect.Height);
                float gap = item.Rect.Top - lastRect.Bottom;
                float leftDiff = Math.Abs(item.Rect.Left - b.LineRects[0].Left);
                float overlap = HorizontalOverlapRatio(item.Rect, lastRect);

                if (gap < -h * 0.5f) continue;              // 重叠太多（不同列的行）
                if (gap > h * 1.25f) continue;              // 垂直间距过大 = 段落边界
                float ratio = item.Rect.Height / Math.Max(1f, lastRect.Height);
                if (ratio > 1.45f || ratio < 1f / 1.45f) continue;  // 字号突变不合并
                if (overlap < 0.45f && leftDiff > h * 1.2f) continue; // 既不对齐也不重叠
                if (IsStandalone(item.Text, item.Rect) || IsStandalone(b.LineTexts[^1], lastRect)) continue;

                b.LineRects.Add(item.Rect);
                b.LineTexts.Add(item.Text);
                b.Text = JoinText(b.Text, item.Text);
                b.Rect = RectangleF.Union(b.Rect, item.Rect);
                placed = true;
            }

            if (!placed)
            {
                var b = new Block { Text = item.Text, Rect = item.Rect, MedianLineHeight = item.Rect.Height };
                b.LineRects.Add(item.Rect);
                b.LineTexts.Add(item.Text);
                blocks.Add(b);
            }
        }

        foreach (var b in blocks)
            b.MedianLineHeight = Median(b.LineRects.Select(r => (float)r.Height));

        return blocks;
    }

    /// <summary>独立短文本（按钮 / 标签 / 单词），参考 STranslate standalone 启发式。</summary>
    private static bool IsStandalone(string text, RectangleF r)
    {
        text = text.Trim();
        if (text.Length == 0) return true;
        // 文件名/列表行一律独立：settings-demo-0.png 这种 20 多字符的列表项
        // 按长度判不出来（>14），会被并成一段，译文就糊成一大块压住整列。
        if (LooksLikeFileName(text)) return true;
        if (text.Length > 14) return false;
        if (text.Contains(' ')) return false;
        float aspect = (float)r.Width / Math.Max(1, r.Height);
        if (aspect > 6.2f) return false;
        char last = text[^1];
        if (".!?。！？;；:：,，".Contains(last)) return false;
        return true;
    }

    /// <summary>整段就是一个带扩展名的文件名（无空格、末尾点号后是常见扩展名）。</summary>
    private static bool LooksLikeFileName(string text)
    {
        if (text.Contains(' ')) return false;
        int dot = text.LastIndexOf('.');
        if (dot <= 0 || dot == text.Length - 1) return false;
        string ext = text[(dot + 1)..];
        return ext.Length is >= 2 and <= 5 && FileExtensions.Contains(ext);
    }

    private static readonly HashSet<string> FileExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        "png", "jpg", "jpeg", "gif", "bmp", "webp", "ico", "svg",
        "json", "txt", "md", "log", "ini", "cfg", "yml", "yaml", "xml", "csv",
        "exe", "dll", "zip", "rar", "7z", "tar", "gz", "apk", "msi", "bat", "cmd", "ps1",
        "doc", "docx", "xls", "xlsx", "ppt", "pptx", "pdf",
        "mp3", "wav", "flac", "mp4", "mkv", "avi", "mov", "webm",
        "js", "ts", "cs", "py", "java", "cpp", "h", "kt", "rs", "go", "html", "css",
    };

    private static float HorizontalOverlapRatio(RectangleF a, RectangleF b)
    {
        float overlap = Math.Min(a.Right, b.Right) - Math.Max(a.Left, b.Left);
        float minWidth = Math.Max(1f, Math.Min(a.Width, b.Width));
        return overlap / minWidth;
    }

    private static float MedianHeight(Block b, float incoming)
    {
        var hs = b.LineRects.Select(r => (float)r.Height).ToList();
        hs.Add(incoming);
        return Median(hs);
    }

    private static float Median(IEnumerable<float> values)
    {
        var s = values.OrderBy(v => v).ToList();
        return s.Count == 0 ? 0f : s[s.Count / 2];
    }

    /// <summary>拼接两行文本：CJK 之间不加空格；连字符续行去掉连字符。</summary>
    private static string JoinText(string a, string b)
    {
        a = a.TrimEnd(); b = b.Trim();
        if (a.Length == 0) return b;
        if (b.Length == 0) return a;
        if (a.EndsWith("-") && b.Length > 0 && char.IsAsciiLetterLower(b[0]))
            return a[..^1] + b;
        if (IsCjk(a[^1]) && IsCjk(b[0])) return a + b;
        return a + " " + b;
    }

    private static bool IsCjk(char c)
        => c is >= (char)0x4E00 and <= (char)0x9FFF      // CJK 统一表意
            or >= (char)0x3040 and <= (char)0x30FF       // 平假名/片假名
            or >= (char)0xAC00 and <= (char)0xD7AF;      // 谚文

    // ---- 背景色估计 ----

    /// <summary>
    /// 估计块区域的原图底色：边缘带（少碰到文字，权重×3）+ 内部 6×6 网格采样，
    /// 16 级/通道分桶取最大桶的平均色。无样本时兜底白色。
    /// </summary>
    public static Color EstimateBackground(Bitmap bmp, RectangleF rectF)
    {
        var rect = Rectangle.Round(rectF);
        rect.Intersect(new Rectangle(0, 0, bmp.Width, bmp.Height));
        if (rect.Width <= 0 || rect.Height <= 0) return Color.White;

        float band = Math.Clamp(Math.Min(rect.Width, rect.Height) * 0.12f, 2f, 6f);

        // 收集采样点：每边 2 条带 × 14 个点 + 内部 6×6
        var samples = new List<(int X, int Y, int Weight)>();
        int steps = 14;
        for (int i = 0; i < steps; i++)
        {
            float t = (i + 0.5f) / steps;
            int x = rect.Left + (int)(rect.Width * t);
            int y = rect.Top + (int)(rect.Height * t);

            // 上/下边缘带（外沿 + 内沿）
            samples.Add((x, rect.Top + (int)(band * 0.5f), 3));
            samples.Add((x, rect.Bottom - 1 - (int)(band * 0.5f), 3));
            // 左/右边缘带
            samples.Add((rect.Left + (int)(band * 0.5f), y, 3));
            samples.Add((rect.Right - 1 - (int)(band * 0.5f), y, 3));
        }
        for (int gy = 0; gy < 6; gy++)
            for (int gx = 0; gx < 6; gx++)
                samples.Add((
                    rect.Left + (rect.Width - 1) * gx / 5,
                    rect.Top + (rect.Height - 1) * gy / 5, 1));

        // 分桶（16 级/通道）取加权最大桶
        var buckets = new Dictionary<(int, int, int), (long R, long G, long B, long W)>();
        foreach (var (x, y, w) in samples)
        {
            Color c;
            try { c = bmp.GetPixel(Math.Clamp(x, 0, bmp.Width - 1), Math.Clamp(y, 0, bmp.Height - 1)); }
            catch { continue; }
            if (c.A < 32) continue;

            var key = (c.R >> 4, c.G >> 4, c.B >> 4);
            var cur = buckets.TryGetValue(key, out var v) ? v : (0L, 0L, 0L, 0L);
            buckets[key] = (cur.Item1 + c.R * w, cur.Item2 + c.G * w, cur.Item3 + c.B * w, cur.Item4 + w);
        }

        if (buckets.Count == 0) return Color.White;

        long bestW = 0; (long, long, long) best = (255, 255, 255);
        foreach (var kv in buckets)
        {
            if (kv.Value.Item4 > bestW) { bestW = kv.Value.Item4; best = (kv.Value.Item1, kv.Value.Item2, kv.Value.Item3); }
        }

        var bg = Color.FromArgb(
            (int)Math.Min(255, best.Item1 / bestW),
            (int)Math.Min(255, best.Item2 / bestW),
            (int)Math.Min(255, best.Item3 / bestW));

        return bg;
    }

    /// <summary>按背景亮度取对比文字色。</summary>
    public static Color ContrastTextColor(Color bg)
    {
        float lum = 0.299f * bg.R + 0.587f * bg.G + 0.114f * bg.B;
        return lum > 150f ? Color.FromArgb(26, 26, 28) : Color.FromArgb(245, 245, 242);
    }
}
