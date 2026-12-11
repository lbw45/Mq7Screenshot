using System.Diagnostics;
using System.Net.Http;
using Mq7.Config;

namespace Mq7.Ocr;

/// <summary>
/// PP-OCR「增强识别」模型的下载与加载。
///
/// 设计取舍（对应「占用小、好用、简约」的定位）：
/// - Windows 自带 OCR 仍是回退档，安装包零模型；
/// - 增强识别是**默认引擎**（2026-12-10 用户指定），所以模型改成
///   **首次运行就自动下载**（进程一起来就后台下，不等用户第一次识别）；
/// - 模型落在 **保存页选的保存目录** 下 models\ppocr-tiny\（用户指定：模型跟着保存目录走），
///   保存目录没配就退回 exe 同目录 models\ppocr-tiny\；
/// - 下载失败 / 模型缺失时自动回退系统引擎，绝不因为增强档而识别不了。
/// </summary>
internal static class PpocrModels
{
    private const string DetUrl =
        "https://www.modelscope.cn/api/v1/models/RapidAI/RapidOCR/repo?Revision=master&FilePath=onnx%2FPP-OCRv6%2Fdet%2FPP-OCRv6_det_tiny.onnx";
    private const string RecUrl =
        "https://www.modelscope.cn/api/v1/models/RapidAI/RapidOCR/repo?Revision=master&FilePath=onnx%2FPP-OCRv6%2Frec%2FPP-OCRv6_rec_tiny.onnx";

    private const string DetName = "PP-OCRv6_det_tiny.onnx";
    private const string RecName = "PP-OCRv6_rec_tiny.onnx";
    private const string ModelFolder = "ppocr-tiny";

    /// <summary>模型目录：保存目录\models\ppocr-tiny\（跟着保存目录走，用户指定）。</summary>
    public static string Dir
    {
        get
        {
            var root = Settings.Current?.ModelRoot ?? Path.Combine(AppContext.BaseDirectory, "models");
            return Path.Combine(root, ModelFolder);
        }
    }

    private static string DetPath => Path.Combine(Dir, DetName);
    private static string RecPath => Path.Combine(Dir, RecName);

    /// <summary>模型文件齐了没（不代表已加载进内存）。</summary>
    public static bool Installed => File.Exists(DetPath) && File.Exists(RecPath);

    /// <summary>增强引擎是否已经可用（模型已加载）。没加载就先 TryLoad。</summary>
    public static bool Ready
    {
        get
        {
            if (!PaddleOcr.IsReady) TryLoad();
            return PaddleOcr.IsReady;
        }
    }

    /// <summary>本地已有模型就加载；没有不下载，返回 false。</summary>
    public static bool TryLoad()
    {
        if (!Installed) return false;
        return PaddleOcr.Load(Dir, out _);
    }

    /// <summary>
    /// 确保模型就绪：没有就下载（带进度回调），完了加载。
    /// 返回 false = 下载或加载失败（调用方应回退系统引擎）。
    /// </summary>
    public static async Task<bool> EnsureReadyAsync(Action<string>? progress, CancellationToken ct = default)
    {
        if (Ready) return true;

        try
        {
            Directory.CreateDirectory(Dir);
            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("Mq7Screenshot/1.0");

            foreach (var (url, path) in new[] { (DetUrl, DetPath), (RecUrl, RecPath) })
            {
                if (File.Exists(path)) continue;

                string part = path + ".part";
                progress?.Invoke($"正在下载 {Path.GetFileName(path)}…");

                using (var resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct))
                {
                    resp.EnsureSuccessStatusCode();
                    long total = resp.Content.Headers.ContentLength ?? -1;
                    await using var src = await resp.Content.ReadAsStreamAsync(ct);
                    await using var dst = File.Create(part);

                    var buf = new byte[81920];
                    long read = 0;
                    int n;
                    var sw = Stopwatch.StartNew();
                    while ((n = await src.ReadAsync(buf, ct)) > 0)
                    {
                        await dst.WriteAsync(buf.AsMemory(0, n), ct);
                        read += n;
                        // 下载中每秒最多刷一次进度，避免状态栏狂闪
                        if (total > 0 && sw.ElapsedMilliseconds > 1000)
                        {
                            progress?.Invoke($"正在下载 {Path.GetFileName(path)}… {read * 100 / total}%");
                            sw.Restart();
                        }
                    }
                }

                File.Move(part, path);
            }

            progress?.Invoke("正在加载增强模型…");
            // InferenceSession 构建要 1~3 秒，别在调用方（UI 线程）上做
            return await Task.Run(() => PaddleOcr.Load(Dir, out _), ct);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception)
        {
            // 网络不通 / 磁盘只读 → 回退系统引擎。残留的 .part 清掉，下次重下
            try { foreach (var p in Directory.GetFiles(Dir, "*.part")) File.Delete(p); } catch { }
            return false;
        }
    }

    /// <summary>
    /// 老版本把模型放在 **exe 同目录** models\；现在改成「保存目录下 models\」，
    /// 所以启动时把老位置已有的模型搬过去，别让用户白下 6 MB。只在目标缺失时做一次。
    /// </summary>
    public static void MigrateLegacyIfNeeded()
    {
        try
        {
            var root = Settings.Current?.ModelRoot;
            if (string.IsNullOrEmpty(root)) return;
            string legacy = Path.Combine(AppContext.BaseDirectory, "models");
            if (string.Equals(Path.GetFullPath(legacy).TrimEnd('\\'),
                              Path.GetFullPath(root).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                return;
            if (!File.Exists(Path.Combine(legacy, ModelFolder, DetName))) return;   // 老位置也没模型
            Relocate(legacy, root);
        }
        catch { /* 搬不成就走自动下载 */ }
    }

    /// <summary>
    /// 保存目录改了以后，把已经下好的模型搬到新目录（约 6 MB，别让用户白下一次）。
    /// 源文件可能正被 ONNX 会话占着 → 用共享读打开流式复制；
    /// 搬不动就不搬（下次启动会按新目录自动重下），绝不因为搬家失败影响使用。
    /// </summary>
    public static void Relocate(string fromModelRoot, string toModelRoot)
    {
        try
        {
            if (fromModelRoot.Length == 0 || toModelRoot.Length == 0) return;
            string from = Path.Combine(fromModelRoot, ModelFolder);
            string to = Path.Combine(toModelRoot, ModelFolder);
            if (string.Equals(from.TrimEnd('\\', '/'), to.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
                return;
            if (!File.Exists(Path.Combine(from, DetName))) return;   // 源头没模型，没什么可搬
            if (File.Exists(Path.Combine(to, DetName))) return;      // 目标已有，不覆盖

            Directory.CreateDirectory(to);
            foreach (var name in new[] { DetName, RecName })
            {
                string src = Path.Combine(from, name);
                if (!File.Exists(src)) continue;
                string dst = Path.Combine(to, name);
                using var si = new FileStream(src, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var di = new FileStream(dst, FileMode.Create, FileAccess.Write, FileShare.None);
                si.CopyTo(di);
            }
            try { Directory.Delete(from, true); } catch { /* 还被占着就留着，不影响使用 */ }
        }
        catch { /* 搬不动就算了，下次按新目录重下 */ }
    }
}
