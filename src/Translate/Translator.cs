using System.Net;
using System.Text;
using System.Text.Json;

namespace Mq7.Translate;

public interface ITranslator
{
    string Name { get; }

    Task<string> TranslateAsync(string text, string from, string to, CancellationToken ct = default);
}

public sealed class TranslationException : Exception
{
    public TranslationException(string message) : base(message) { }
}

/// <summary>语言判定。MyMemory 不支持 langpair=auto|xx，所以必须自己判中英。</summary>
public static class LangDetector
{
    /// <summary>CJK 占比超过 20% 就当中文。</summary>
    public static bool LooksChinese(string text)
    {
        int cjk = 0, letters = 0;
        foreach (char c in text)
        {
            if (c is >= '\u4e00' and <= '\u9fff') cjk++;
            else if (char.IsLetter(c)) letters++;
        }
        int total = cjk + letters;
        return total > 0 && cjk * 100 / total > 20;
    }

    /// <summary>按设置决定 (源, 目标)。</summary>
    public static (string From, string To) Resolve(string text, string srcSetting, string tgtSetting)
    {
        string from = srcSetting;
        if (string.IsNullOrWhiteSpace(from) || from.Equals("auto", StringComparison.OrdinalIgnoreCase))
            from = LooksChinese(text) ? "zh-CN" : "en";

        string to = tgtSetting;
        if (string.IsNullOrWhiteSpace(to) || to.Equals("auto", StringComparison.OrdinalIgnoreCase))
            to = from.StartsWith("zh", StringComparison.OrdinalIgnoreCase) ? "en" : "zh-CN";

        return (from, to);
    }
}

/// <summary>
/// MyMemory 免 key 翻译。本机实测（2026-12-06）中英双向、55 词长句全部可用；
/// 谷歌 gtx 直连超时、走代理 502，LibreTranslate 公共实例 502 —— 所以只留这一个默认实现。
/// </summary>
public sealed class MyMemoryTranslator : ITranslator
{
    private const string Endpoint = "https://api.mymemory.translated.net/get";

    /// <summary>单次 q 上限约 500 字节，留点余量。</summary>
    private const int MaxBytesPerChunk = 450;

    private static readonly HttpClient Http = CreateClient();

    public MyMemoryTranslator()
    {
    }

    public string Name => "MyMemory";

    private static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd(
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0 Safari/537.36");
        return c;
    }

    public async Task<string> TranslateAsync(string text, string from, string to, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";

        var paras = text.Replace("\r\n", "\n").Split('\n');
        var outputs = new List<string>(paras.Length);

        foreach (var para in paras)
        {
            if (string.IsNullOrWhiteSpace(para))
            {
                outputs.Add("");
                continue;
            }

            var chunks = SplitByBytes(para, MaxBytesPerChunk);
            var sb = new StringBuilder();
            foreach (var chunk in chunks)
            {
                ct.ThrowIfCancellationRequested();
                sb.Append(await TranslateChunkAsync(chunk, from, to, ct).ConfigureAwait(false));
            }
            outputs.Add(sb.ToString());
        }

        return string.Join("\n", outputs).Trim();
    }

    private async Task<string> TranslateChunkAsync(string chunk, string from, string to, CancellationToken ct)
    {
        string url = $"{Endpoint}?q={Uri.EscapeDataString(chunk)}" +
                     $"&langpair={Uri.EscapeDataString(from)}%7C{Uri.EscapeDataString(to)}";

        string body;
        try
        {
            using var resp = await Http.GetAsync(url, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
                throw new TranslationException($"翻译服务返回 HTTP {(int)resp.StatusCode}");
            body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        }
        catch (TranslationException)
        {
            throw;
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TranslationException("翻译超时（网络可能不通）");
        }
        catch (HttpRequestException ex)
        {
            throw new TranslationException("翻译失败：" + ex.Message);
        }

        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;

            if (root.TryGetProperty("quotaFinished", out var quota) &&
                quota.ValueKind == JsonValueKind.True)
            {
                throw new TranslationException("今日免费翻译额度已用完（明天恢复）");
            }

            int status = 200;
            if (root.TryGetProperty("responseStatus", out var st))
            {
                if (st.ValueKind == JsonValueKind.Number) status = st.GetInt32();
                else if (st.ValueKind == JsonValueKind.String && int.TryParse(st.GetString(), out int s2)) status = s2;
            }

            string translated = "";
            if (root.TryGetProperty("responseData", out var rd) &&
                rd.TryGetProperty("translatedText", out var tt))
            {
                translated = tt.GetString() ?? "";
            }

            if (status != 200)
                throw new TranslationException($"翻译服务返回状态 {status}");

            if (translated.Contains("MYMEMORY WARNING", StringComparison.OrdinalIgnoreCase))
                throw new TranslationException("今日免费翻译额度已用完（明天恢复）");

            // 返回里会夹 HTML 实体
            return WebUtility.HtmlDecode(translated);
        }
        catch (JsonException)
        {
            throw new TranslationException("翻译服务返回了无法解析的内容");
        }
    }

    /// <summary>按 UTF-8 字节数切块，尽量落在句子边界上。</summary>
    internal static List<string> SplitByBytes(string text, int maxBytes)
    {
        var result = new List<string>();
        if (text.Length == 0) return result;

        var sb = new StringBuilder();
        int bytes = 0;
        int lastBreak = -1;

        foreach (char c in text)
        {
            int cb = Encoding.UTF8.GetByteCount(c.ToString());
            if (bytes + cb > maxBytes && sb.Length > 0)
            {
                // 优先在最近的句读处断开
                if (lastBreak > 0 && lastBreak < sb.Length - 1)
                {
                    result.Add(sb.ToString(0, lastBreak + 1));
                    var tail = sb.ToString(lastBreak + 1, sb.Length - lastBreak - 1);
                    sb.Clear();
                    sb.Append(tail);
                    bytes = Encoding.UTF8.GetByteCount(sb.ToString());
                }
                else
                {
                    result.Add(sb.ToString());
                    sb.Clear();
                    bytes = 0;
                }
                lastBreak = -1;
            }

            sb.Append(c);
            bytes += cb;

            if (c is '。' or '！' or '？' or '，' or '；' or '.' or '!' or '?' or ',' or ';' or ' ')
                lastBreak = sb.Length - 1;
        }

        if (sb.Length > 0) result.Add(sb.ToString());
        return result;
    }
}

/// <summary>
/// AI 翻译（Pollinations 免 key LLM 网关，2026-12-07 本机实测可用）。
/// 质量明显高于 MyMemory（TM 拼接引擎）：整段上下文、专有名词保留、行结构可保持。
///
/// 可靠性三道闸：
/// 1. 行数校验 —— 输出行数必须等于输入行数（截图文案一行对一行是硬要求）；
/// 2. 行数对不上时降级为逐行翻译（单行请求不存在对齐问题）；
/// 3. 全部失败时抛 TranslationException，由 ChainedTranslator 落回 MyMemory。
/// 注意：匿名额度按 IP 限速，绝不能并发请求（BV播报项目实测并发会 402）。
/// </summary>
public sealed class PollinationsTranslator : ITranslator
{
    private const string Endpoint = "https://text.pollinations.ai/openai";

    /// <summary>单块字符上限，超过按行切块（LLM 无字节限制，这个上限防超时）。</summary>
    private const int MaxCharsPerChunk = 2000;

    private static readonly HttpClient Http = CreateClient();

    public string Name => "AI";

    /// <summary>最近一次成功用的引擎名（给状态栏展示用）。</summary>
    public string LastEngine { get; private set; } = "";

    private static HttpClient CreateClient()
    {
        // 20 秒封顶：免 key LLM 偶尔会挂很久，等一分钟才落兜底等于「点了没反应」。
        // 超时 → ChainedTranslator 直接落 MyMemory（2~3 秒），用户至少拿得到译文。
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd(
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/131.0 Safari/537.36");
        return c;
    }

    public async Task<string> TranslateAsync(string text, string from, string to, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";

        string targetName = to.StartsWith("zh", StringComparison.OrdinalIgnoreCase) ? "简体中文" : "English";
        string sourceName = from.StartsWith("zh", StringComparison.OrdinalIgnoreCase) ? "中文" : "英文";

        var lines = text.Replace("\r\n", "\n").Split('\n');

        // 先按行 + 字数切块，每块一次请求（块内要求保持行数）
        var chunks = SplitByLines(lines, MaxCharsPerChunk);
        var outputs = new List<string>(lines.Length);

        foreach (var chunk in chunks)
        {
            ct.ThrowIfCancellationRequested();
            string got = await TranslateBlockAsync(chunk, sourceName, targetName, ct).ConfigureAwait(false);
            outputs.AddRange(got.Replace("\r\n", "\n").Split('\n'));
        }

        return string.Join("\n", outputs).Trim();
    }

    /// <summary>翻一块（多行）。行数校验不过就降级逐行。</summary>
    private static async Task<string> TranslateBlockAsync(string block, string sourceName, string targetName, CancellationToken ct)
    {
        int inputLines = block.Count(c => c == '\n') + 1;

        try
        {
            string result = await RequestAsync(block, sourceName, targetName, ct).ConfigureAwait(false);

            // 回显护栏：LLM 答非所问时会把原句（甚至原句加编造）吐回来。
            // 译文和原文几乎一样 = 这次翻译没有信息量，别把可能被弄脏的回显塞给用户。
            if (Similarity(result, block) > 0.9)
                return block;

            int outLines = result.Length == 0 ? 0 : result.Count(c => c == '\n') + 1;
            if (outLines == inputLines) return result;

            // 行数对不上 —— 尝试剥掉常见的前缀废话后重数一次
            string cleaned = StripPreamble(result, inputLines);
            int cleanedLines = cleaned.Count(c => c == '\n') + 1;
            if (cleanedLines == inputLines) return cleaned;
        }
        catch (TranslationException)
        {
            throw;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TranslationException("AI 翻译超时");
        }
        catch (Exception ex)
        {
            throw new TranslationException("AI 翻译失败：" + ex.Message);
        }

        // 降级：逐行翻。单行请求不存在行数对齐问题。
        // 但行数一多就变成「每行一次请求」—— 20 行 = 20 次 × 3 秒，用户等到怀疑卡死。
        // 所以只在行数不多时逐行重试，多的直接抛给下一环（MyMemory 按行处理，从不合并行）。
        if (inputLines > 6)
            throw new TranslationException("AI 翻译行数对不齐，改用下一引擎");

        var sb = new StringBuilder();
        foreach (var line in block.Split('\n'))
        {
            ct.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(line)) { sb.Append(line); }
            else sb.Append(await RequestAsync(line, sourceName, targetName, ct).ConfigureAwait(false));
            sb.Append('\n');
        }
        return sb.ToString().TrimEnd('\n');
    }

    private static async Task<string> RequestAsync(string text, string sourceName, string targetName, CancellationToken ct)
    {
        string sys =
            "你是截图文字翻译器。把用户给出的文本从" + sourceName + "翻译成" + targetName + "。" +
            "规则：1) 只输出译文，不要任何解释、引号或前缀；" +
            "2) 输出的行数必须和输入完全一致，逐行对应，绝不合并或拆分行；" +
            "3) 网址、文件路径、版本号、快捷键和编程变量名保留原样；" +
            "4) 但**文件名、按钮/菜单/界面上的英文词要翻译**，只保留扩展名和分隔符" +
            "（settings.json → 设置.json，Save as → 另存为，Delete → 删除）；" +
            "5) 原文里与目标语言相同的行原样保留。";

        var payload = new
        {
            model = "openai",
            messages = new[]
            {
                new { role = "system", content = sys },
                new { role = "user", content = text },
            },
        };

        string body = JsonSerializer.Serialize(payload);

        using var resp = await Http.PostAsync(Endpoint,
            new StringContent(body, Encoding.UTF8, "application/json"), ct).ConfigureAwait(false);
        string raw = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

        if (!resp.IsSuccessStatusCode)
            throw new TranslationException($"AI 翻译服务返回 HTTP {(int)resp.StatusCode}");

        try
        {
            using var doc = JsonDocument.Parse(raw);
            var root = doc.RootElement;

            string content = "";
            if (root.TryGetProperty("choices", out var choices) && choices.GetArrayLength() > 0 &&
                choices[0].TryGetProperty("message", out var msg) &&
                msg.TryGetProperty("content", out var cnt))
            {
                content = cnt.GetString() ?? "";
            }
            else if (root.ValueKind == JsonValueKind.Object &&
                     root.TryGetProperty("error", out var err))
            {
                throw new TranslationException("AI 翻译服务出错：" + err.ToString()[..Math.Min(80, err.ToString().Length)]);
            }

            return content.Trim();
        }
        catch (JsonException)
        {
            // 某些模型会直接吐纯文本 —— 只要不是错误页就当译文用
            string t = raw.Trim();
            if (t.Length > 0 && !t.StartsWith('{')) return t;
            throw new TranslationException("AI 翻译返回了无法解析的内容");
        }
    }

    /// <summary>剥掉 LLM 爱加的开场白（"以下是译文："之类），只保留正文。</summary>
    private static string StripPreamble(string text, int inputLines)
    {
        var lines = text.Replace("\r\n", "\n").Split('\n').ToList();
        // 开头找第一个「像译文」的行：跳过空行和明显的引导句
        while (lines.Count > inputLines &&
               (lines[0].Length == 0 ||
                lines[0].StartsWith("以下是") || lines[0].StartsWith("译文") ||
                lines[0].StartsWith("翻译") || lines[0].StartsWith("Here")))
        {
            lines.RemoveAt(0);
        }
        return string.Join("\n", lines).Trim();
    }

    /// <summary>粗略相似度（归一化后按字符求 LCS 占比），0~1。</summary>
    internal static double Similarity(string a, string b)
    {
        string x = new string(a.Where(char.IsLetterOrDigit).ToArray());
        string y = new string(b.Where(char.IsLetterOrDigit).ToArray());
        if (x.Length == 0 && y.Length == 0) return 1;
        if (x.Length == 0 || y.Length == 0) return 0;

        // LCS（滚动数组），截断防长文本 O(n*m) 爆内存
        const int MaxLen = 1500;
        if (x.Length > MaxLen) x = x[..MaxLen];
        if (y.Length > MaxLen) y = y[..MaxLen];

        var prev = new int[y.Length + 1];
        var cur = new int[y.Length + 1];
        for (int i = 1; i <= x.Length; i++)
        {
            for (int j = 1; j <= y.Length; j++)
                cur[j] = x[i - 1] == y[j - 1] ? prev[j - 1] + 1 : Math.Max(prev[j], cur[j - 1]);
            (prev, cur) = (cur, prev);
            Array.Clear(cur);
        }
        return prev[y.Length] / (double)Math.Max(x.Length, y.Length);
    }

    /// <summary>按行切块：单块不超过 maxChars，块边界永远落在整行上。</summary>
    internal static List<string> SplitByLines(string[] lines, int maxChars)
    {
        var result = new List<string>();
        var sb = new StringBuilder();

        foreach (var line in lines)
        {
            if (sb.Length > 0 && sb.Length + line.Length + 1 > maxChars)
            {
                result.Add(sb.ToString());
                sb.Clear();
            }
            if (sb.Length > 0) sb.Append('\n');
            sb.Append(line);
        }

        if (sb.Length > 0) result.Add(sb.ToString());
        return result;
    }
}

/// <summary>
/// 会话内翻译缓存：同一段文字第二次出现**不再发请求**。
/// 免 key 服务单次都是 2~7 秒，而截图翻译的重复度极高
/// （同一张图重跑、弹窗反复出现、文件名/按钮词反复出现），缓存能把第二次做到「秒出」。
/// 只存内存、进程内有效，不落盘 —— 翻译结果不值得持久化，也不该留用户内容痕迹。
/// </summary>
public sealed class CachingTranslator : ITranslator
{
    private const int MaxEntries = 400;

    private static readonly Dictionary<string, string> Cache = new();
    private static readonly Queue<string> Order = new();

    private readonly ITranslator _inner;

    public CachingTranslator(ITranslator inner) => _inner = inner;

    public string Name => _inner.Name;

    /// <summary>上一次真正发出的请求命中的引擎（缓存命中时沿用上次的）。</summary>
    public string LastUsed => _inner is ChainedTranslator c ? c.LastUsed : _inner.Name;

    /// <summary>命中缓存的次数（体检日志用）。</summary>
    public static int Hits { get; private set; }

    public async Task<string> TranslateAsync(string text, string from, string to, CancellationToken ct = default)
    {
        string key = from + "|" + to + "|" + text;

        lock (Cache)
        {
            if (Cache.TryGetValue(key, out var hit))
            {
                Hits++;
                return hit;
            }
        }

        string result = await _inner.TranslateAsync(text, from, to, ct).ConfigureAwait(false);

        if (!string.IsNullOrWhiteSpace(result))
        {
            lock (Cache)
            {
                if (!Cache.ContainsKey(key))
                {
                    while (Cache.Count >= MaxEntries && Order.Count > 0) Cache.Remove(Order.Dequeue());
                    Cache[key] = result;
                    Order.Enqueue(key);
                }
            }
        }

        return result;
    }
}

/// <summary>从（可能被缓存装饰过的）翻译器上取「实际用了哪个引擎」。</summary>
public static class TranslatorInfo
{
    public static string Engine(ITranslator t) => t switch
    {
        ChainedTranslator c => c.LastUsed.Length > 0 ? c.LastUsed : c.Name,
        CachingTranslator c => c.LastUsed.Length > 0 ? c.LastUsed : c.Name,
        _ => t.Name,
    };
}

/// <summary>
/// 翻译引擎链：按顺序试，第一个成功的赢。每一环都各自保证行结构，失败抛 TranslationException。
/// 用于「AI 优先、MyMemory 兜底」的默认策略 —— 任何一个环节挂了都不会让翻译整体不可用。
/// </summary>
public sealed class ChainedTranslator : ITranslator
{
    private readonly ITranslator[] _chain;

    public ChainedTranslator(params ITranslator[] chain) => _chain = chain;

    /// <summary>实际用的引擎名（状态栏展示）。</summary>
    public string Name => _chain.FirstOrDefault(t => t is not ChainedTranslator) is { } first
        ? first.Name
        : _chain.FirstOrDefault()?.Name ?? "";

    /// <summary>上次 TranslateAsync 实际成功的引擎。</summary>
    public string LastUsed { get; private set; } = "";

    public async Task<string> TranslateAsync(string text, string from, string to, CancellationToken ct = default)
    {
        TranslationException? last = null;
        // 有的引擎「正常返回」却把原文原样吐回来（AI 把文件名当代码放过、MyMemory 认不出文件名）。
        // 这种也算失败一次，要继续试下一环；全都没辙时再原样返回，不能抛异常 ——
        // 抛了会被上层记成「服务不可用」，用户看到的就是「满屏英文却提示没有外文」。
        string? echo = null;

        foreach (var translator in _chain)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                string result = await translator.TranslateAsync(text, from, to, ct).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(result))
                {
                    LastUsed = translator.Name;
                    if (!LooksLikeEcho(result, text)) return result;
                    echo ??= result;

                    // 整行就是一个文件名/标识符时，别为它再等下一环（AI 一次 7~12 秒）。
                    // 这种内容由 MixedTranslator 的词级兜底拆词翻，1~2 秒就够，质量也够。
                    if (IsSingleTokenLike(text)) return result;
                }
            }
            catch (TranslationException ex) when (!ct.IsCancellationRequested)
            {
                last = ex; // 这个引擎挂了，试下一个
            }
        }

        if (echo is not null) return echo;
        throw last ?? new TranslationException("所有翻译引擎都失败了");
    }

    /// <summary>返回值与原文一字不差（且原文确实有英文字母）= 原样回显，不算翻译成功。</summary>
    private static bool LooksLikeEcho(string result, string source)
    {
        if (!source.Any(char.IsAsciiLetter)) return false;
        if (LangDetector.LooksChinese(source)) return false;   // 中文源本来就该原样
        return PollinationsTranslator.Similarity(result, source) > 0.99;
    }

    /// <summary>整段就是一行、里面没有空格（文件名 settings.json、路径、标识符）。</summary>
    private static bool IsSingleTokenLike(string text)
        => text.Length <= 64 && !text.Contains('\n') && !text.Contains(' ');
}
