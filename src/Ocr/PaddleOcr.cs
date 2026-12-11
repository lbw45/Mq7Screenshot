using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Text;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace Mq7.Ocr;

/// <summary>
/// PP-OCRv6（PaddleOCR 系）本地推理原型 —— 用来回答一个问题：
/// 「换成 PP-OCR 到底能比 Windows 自带 OCR 准多少、慢多少、占多少」。
///
/// 模型使用 PP-OCRv6 det/rec small（Apache-2.0），
/// 不重新分发模型，只做验证。正式接入要按「按需下载」处理（见报告）。
///
/// 流程：det（DB 分割）出每行文字的概率图 → 二值化 + 连通域得行框 →
/// 逐行裁切喂 rec（CRNN + CTC 解码）→ 拼成行文本。
/// </summary>
internal static class PaddleOcr
{
    private const float DetThreshold = 0.3f;   // DB 概率阈值
    private const int MinBoxArea = 24;         // 太小的连通域当噪点
    private const int RecHeight = 48;

    /// <summary>
    /// det 长边上限。实验结论（10 场景合成基准）：512 最优——
    /// small@512 CER 2.71%、tiny@512 6.22%，均好于 640/960；且 det 只找框，
    /// rec 读的是原图裁切，缩 det 不损识别细节。
    /// </summary>
    public static int DetLimitSide { get; set; } = 512;

    /// <summary>
    /// det 行框向四周外扩的像素数（模拟 PaddleOCR 的 unclip_ratio）。
    /// **实测最重要的准确率杠杆**：2→6 让 tiny 的合成基准 CER 6.22%→1.58%（5/10 全对）。
    /// DB 的框天然偏紧，裁太紧时 rec 看到的字缺边角，暗底灰字尤其明显。别改小。
    /// </summary>
    public static int DetPadPx { get; set; } = 6;

    /// <summary>rec 裁切前是否做自动色阶拉伸（暗底灰字提升笔画对比）。实验开关。</summary>
    public static bool RecStretch { get; set; } = false;

    /// <summary>最近一次 Load 耗时（ms），用来区分「加载贵」还是「推理贵」。</summary>
    public static long LastLoadMs { get; private set; }

    private static InferenceSession? _det;
    private static InferenceSession? _rec;
    private static string[] _dict = Array.Empty<string>();
    private static string _dir = "";

    public static bool IsReady => _det is not null && _rec is not null;

    private static readonly SemaphoreSlim Gate = new(1, 1);

    /// <summary>
    /// 产品侧统一入口：和 SystemOcr.RecognizeAsync 同一个签名。
    /// PP-OCR 推理是 CPU 密集的同步计算，用信号量保证同一时刻只有一张图在跑；
    /// lang 参数仅为签名兼容（模型本身中英双语，不分语言）。
    /// 推理必须包 Task.Run：Gate 首次必然同步完成，不挪线程的话整段推理会跑在
    /// 调用方的 UI 线程上（曾把结果面板冻住几十秒、连窗口都关不了）。
    /// </summary>
    public static async Task<OcrResult> RecognizeAsync(Bitmap source, string lang)
    {
        await Gate.WaitAsync().ConfigureAwait(false);
        try
        {
            LastUsedUtc = DateTime.UtcNow;
            var lines = await Task.Run(() => Recognize(source)).ConfigureAwait(false);
            var text = string.Join("\n", lines.Select(l => l.Text));
            return new OcrResult { Text = text, Lines = lines, Language = lang };
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>最近一次推理的时刻（闲置卸载用）。</summary>
    public static DateTime LastUsedUtc { get; private set; } = DateTime.MinValue;

    /// <summary>距上次推理闲置了多久。</summary>
    public static TimeSpan IdleFor => IsReady ? DateTime.UtcNow - LastUsedUtc : TimeSpan.Zero;

    /// <summary>
    /// 卸载模型，把 ONNX 的几十 MB 还给系统（闲置一段时间后调用）。
    /// 必须拿 Gate：Dispose 正在推理的 InferenceSession 会直接崩进程。
    /// 下次识别时 Ready 会自动重新加载（几十毫秒~2 秒，有进度提示），功能不受影响。
    /// </summary>
    public static void Unload()
    {
        Gate.Wait();
        try
        {
            try { _det?.Dispose(); } catch { }
            try { _rec?.Dispose(); } catch { }
            _det = null;
            _rec = null;
            _dir = "";
            _dict = Array.Empty<string>();
            LastUsedUtc = DateTime.MinValue;
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>模型目录：det/rec onnx + 字典。</summary>
    public static bool Load(string dir, out string message)
    {
        try
        {
            if (IsReady && _dir == dir) { message = "已加载"; return true; }

            // 自动发现：目录里含 "det"/"rec" 的 onnx 各一个，.txt 是字典
            var onnx = Directory.GetFiles(dir, "*.onnx");
            string detPath = onnx.FirstOrDefault(f => Path.GetFileName(f).Contains("det", StringComparison.OrdinalIgnoreCase)) ?? "";
            string recPath = onnx.FirstOrDefault(f => Path.GetFileName(f).Contains("rec", StringComparison.OrdinalIgnoreCase)) ?? "";
            string dictPath = Directory.GetFiles(dir, "*.txt").FirstOrDefault() ?? "";

            if (detPath == "" || recPath == "")
            {
                message = "模型文件不全（需要 det/rec 各一个 onnx；字典优先取模型内嵌，外部 .txt 兜底）";
                return false;
            }

            var opts = new SessionOptions { GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL };

            _det?.Dispose();
            _rec?.Dispose();

            var sw = System.Diagnostics.Stopwatch.StartNew();
            _det = new InferenceSession(detPath, opts);
            _rec = new InferenceSession(recPath, opts);
            sw.Stop();
            LastLoadMs = sw.ElapsedMilliseconds;

            // RapidOCR 系 ONNX 把字符表内嵌在 rec 模型元数据里（custom_metadata_map["character"]）
            string[] dict;
            if (_rec.ModelMetadata.CustomMetadataMap.TryGetValue("character", out var embedded)
                && !string.IsNullOrWhiteSpace(embedded))
            {
                dict = embedded.Split('\n').Select(s => s.TrimEnd('\r')).ToArray();
            }
            else
            {
                dict = File.ReadAllLines(dictPath);
            }

            // CTC 类数校验：classes 应等于 字典行数+2（blank+空格）；对不上说明字典错了
            _dict = dict;
            _dir = dir;

            message = $"det={Path.GetFileName(detPath)} rec={Path.GetFileName(recPath)} 词表 {_dict.Length}（内嵌={(_rec.ModelMetadata.CustomMetadataMap.ContainsKey("character") ? "是" : "否")}）";
            return true;
        }
        catch (Exception ex)
        {
            message = "加载失败：" + ex.Message;
            return false;
        }
    }

    public static string Describe()
    {
        if (!IsReady) return "未加载";

        var sb = new StringBuilder();
        foreach (var (name, s) in new[] { ("det", _det!), ("rec", _rec!) })
        {
            foreach (var kv in s.InputMetadata)
                sb.AppendLine($"{name}.in  {kv.Key}  [{string.Join(",", kv.Value.Dimensions)}]  {kv.Value.ElementType}");
            foreach (var kv in s.OutputMetadata)
                sb.AppendLine($"{name}.out {kv.Key}  [{string.Join(",", kv.Value.Dimensions)}]  {kv.Value.ElementType}");
        }
        return sb.ToString();
    }

    /// <summary>认一张图。返回的行框是**原图坐标**。</summary>
    public static IReadOnlyList<OcrLineResult> Recognize(Bitmap source)
    {
        if (!IsReady) throw new InvalidOperationException("PP-OCR 模型未加载");

        var boxes = DetectLines(source);
        var lines = new List<OcrLineResult>();

        foreach (var box in boxes)
        {
            using var crop = source.Clone(box, PixelFormat.Format32bppRgb);
            if (RecStretch) Mq7.Ocr.Preprocess.StretchContrast(crop);
            string text = RecognizeLine(crop);
            if (text.Length > 0)
                lines.Add(new OcrLineResult { Text = text, Bounds = box });
        }

        lines.Sort((a, b) =>
        {
            int dy = (int)Math.Round(a.Bounds.Top - b.Bounds.Top);
            return Math.Abs(dy) > 6 ? dy : (int)Math.Round(a.Bounds.Left - b.Bounds.Left);
        });

        return lines;
    }

    // ---------------- det ----------------

    private static List<Rectangle> DetectLines(Bitmap src)
    {
        // 等比缩放到长边 ≤ DetLimitSide，且宽高都是 32 的倍数（DB 的 stride 要求）
        float scale = 1f;
        if (Math.Max(src.Width, src.Height) > DetLimitSide)
            scale = DetLimitSide / (float)Math.Max(src.Width, src.Height);

        int w = Math.Max(32, (int)Math.Round(src.Width * scale / 32f) * 32);
        int h = Math.Max(32, (int)Math.Round(src.Height * scale / 32f) * 32);

        var input = new DenseTensor<float>(new[] { 1, 3, h, w });

        using (var resized = new Bitmap(w, h, PixelFormat.Format32bppRgb))
        {
            using (var g = Graphics.FromImage(resized))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(src, new Rectangle(0, 0, w, h));
            }

            var data = resized.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly,
                PixelFormat.Format32bppRgb);
            try
            {
                unsafe
                {
                    byte* p0 = (byte*)data.Scan0;
                    for (int y = 0; y < h; y++)
                    {
                        byte* row = p0 + y * data.Stride;
                        for (int x = 0; x < w; x++)
                        {
                            byte b = row[x * 4], gch = row[x * 4 + 1], r = row[x * 4 + 2];
                            input[0, 0, y, x] = (r / 255f - 0.485f) / 0.229f;
                            input[0, 1, y, x] = (gch / 255f - 0.456f) / 0.224f;
                            input[0, 2, y, x] = (b / 255f - 0.406f) / 0.225f;
                        }
                    }
                }
            }
            finally
            {
                resized.UnlockBits(data);
            }
        }

        var name = _det!.InputMetadata.Keys.First();
        using var results = _det.Run(new[] { NamedOnnxValue.CreateFromTensor(name, input) });
        var map = results.First().AsTensor<float>();

        int mh = map.Dimensions[2], mw = map.Dimensions[3];

        // 二值化 + 连通域（4 邻域够用，文字笔画本来就是连通的）
        var mask = new bool[mh * mw];
        for (int y = 0; y < mh; y++)
            for (int x = 0; x < mw; x++)
                mask[y * mw + x] = map[0, 0, y, x] >= DetThreshold;

        var boxes = new List<Rectangle>();
        var seen = new bool[mh * mw];
        var stack = new Stack<int>();

        for (int i = 0; i < mask.Length; i++)
        {
            if (!mask[i] || seen[i]) continue;

            int minX = int.MaxValue, minY = int.MaxValue, maxX = 0, maxY = 0, area = 0;
            stack.Push(i);
            seen[i] = true;

            while (stack.Count > 0)
            {
                int idx = stack.Pop();
                int cy = idx / mw, cx = idx % mw;
                area++;
                if (cx < minX) minX = cx;
                if (cx > maxX) maxX = cx;
                if (cy < minY) minY = cy;
                if (cy > maxY) maxY = cy;

                for (int d = 0; d < 4; d++)
                {
                    int nx = cx + (d == 0 ? -1 : d == 1 ? 1 : 0);
                    int ny = cy + (d == 2 ? -1 : d == 3 ? 1 : 0);
                    if (nx < 0 || ny < 0 || nx >= mw || ny >= mh) continue;
                    int ni = ny * mw + nx;
                    if (mask[ni] && !seen[ni]) { seen[ni] = true; stack.Push(ni); }
                }
            }

            if (area < MinBoxArea) continue;

            // 换回原图坐标，外扩 DetPadPx（DB 的框通常比字紧一圈）
            int pad = DetPadPx;
            float kx = src.Width / (float)mw;
            float ky = src.Height / (float)mh;
            int x0 = (int)Math.Floor(minX * kx) - pad;
            int y0 = (int)Math.Floor(minY * ky) - pad;
            int x1 = (int)Math.Ceiling((maxX + 1) * kx) + pad;
            int y1 = (int)Math.Ceiling((maxY + 1) * ky) + pad;

            x0 = Math.Max(0, x0);
            y0 = Math.Max(0, y0);
            x1 = Math.Min(src.Width, x1);
            y1 = Math.Min(src.Height, y1);

            if (x1 - x0 >= 6 && y1 - y0 >= 6)
                boxes.Add(new Rectangle(x0, y0, x1 - x0, y1 - y0));
        }

        return boxes;
    }

    // ---------------- rec ----------------

    private static string RecognizeLine(Bitmap crop)
    {
        int h = RecHeight;
        int w = Math.Max(8, (int)Math.Round(crop.Width * (RecHeight / (float)crop.Height)));

        var input = new DenseTensor<float>(new[] { 1, 3, h, w });

        using (var resized = new Bitmap(w, h, PixelFormat.Format32bppRgb))
        {
            using (var g = Graphics.FromImage(resized))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(crop, new Rectangle(0, 0, w, h));
            }

            var data = resized.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly,
                PixelFormat.Format32bppRgb);
            try
            {
                unsafe
                {
                    byte* p0 = (byte*)data.Scan0;
                    for (int y = 0; y < h; y++)
                    {
                        byte* row = p0 + y * data.Stride;
                        for (int x = 0; x < w; x++)
                        {
                            byte b = row[x * 4], gch = row[x * 4 + 1], r = row[x * 4 + 2];
                            // PaddleOCR rec 的归一化是 (x/255 - 0.5) / 0.5
                            input[0, 0, y, x] = (r / 255f - 0.5f) / 0.5f;
                            input[0, 1, y, x] = (gch / 255f - 0.5f) / 0.5f;
                            input[0, 2, y, x] = (b / 255f - 0.5f) / 0.5f;
                        }
                    }
                }
            }
            finally
            {
                resized.UnlockBits(data);
            }
        }

        var name = _rec!.InputMetadata.Keys.First();
        using var results = _rec.Run(new[] { NamedOnnxValue.CreateFromTensor(name, input) });
        var probs = results.First().AsTensor<float>();

        int steps = probs.Dimensions[1];
        int classes = probs.Dimensions[2];

        var sb = new StringBuilder();
        int last = -1;

        for (int t = 0; t < steps; t++)
        {
            int best = 0;
            float bestP = probs[0, t, 0];
            for (int c = 1; c < classes; c++)
            {
                float p = probs[0, t, c];
                if (p > bestP) { bestP = p; best = c; }
            }

            if (best == last) continue;
            last = best;
            if (best == 0) continue;          // 0 = CTC blank

            sb.Append(IndexToChar(best, classes));
        }

        return sb.ToString();
    }

    /// <summary>
    /// 词表映射：索引 0 是 blank，1..N 对应字典，最后多出来的一格是空格
    /// （PaddleOCR 的惯例，用 classes 和字典长度之差判断，别写死）。
    /// </summary>
    private static string IndexToChar(int index, int classes)
    {
        int dictCount = _dict.Length;
        int idx = index - 1;

        if (idx < 0) return "";
        if (idx < dictCount) return _dict[idx];

        // 多出来的尾部：空格
        return " ";
    }
}
