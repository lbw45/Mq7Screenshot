using System.Text;
using System.Text.RegularExpressions;

namespace Mq7.Translate;

/// <summary>
/// 混合语言文本的分行翻译：**只翻与目标语言不同的行，目标语言的行原样保留**，
/// 并且严格保持行数一一对应 —— 原图一行，右侧就是一行。
///
/// 三条硬约束：
/// 1. 不合并行。OCR 的段落合并会把几行拼成一段，跟原图对不上，所以这里只按 \n 处理。
/// 2. 不按句切。按句切虽然语言判断更准，但会把一行拆成几行，破坏行结构。
/// 3. 翻译结果按 \n 切回，行数必须和送进去的一致；多出来的并到该块最后一行。
/// </summary>
public static class MixedTranslator
{
    public sealed class Result
    {
        public string Text { get; init; } = "";

        /// <summary>实际送去翻译的行数。</summary>
        public int TranslatedSegments { get; init; }

        /// <summary>原样保留的行数（已是目标语言，或纯数字符号）。</summary>
        public int KeptSegments { get; init; }

        /// <summary>翻译服务失败的段数（失败段原样保留，调用方应如实告知而不是当成"没有外文"）。</summary>
        public int FailedSegments { get; init; }

        /// <summary>
        /// 送翻了、服务也正常返回，但**把原文原样吐回来**的段数（翻译引擎对文件名/标识符无解时会这样）。
        /// 这类段既不是「没有外文」也不是「服务挂了」，提示语要分开说 ——
        /// 用户实测：「框里明明全是英文，却提示没有外文，原文保留」。
        /// </summary>
        public int EchoedSegments { get; init; }

        public bool NothingToTranslate => TranslatedSegments == 0;
    }

    public const string Chinese = "zh-CN";
    public const string English = "en";

    /// <summary>
    /// 单次请求最多带多少字。太大会拖长单次延迟（LLM 出字越多越慢），
    /// 太小又会让请求数变多 —— 实测 1200 字左右最平衡：一张普通截图 1~2 次请求搞定。
    /// </summary>
    private const int MaxCharsPerRequest = 1200;

    /// <summary>"auto" / 空 / "中文" 之类统一成 MyMemory 认的代码。</summary>
    public static string NormalizeLanguage(string? lang)
    {
        if (string.IsNullOrWhiteSpace(lang)) return Chinese;
        var s = lang.Trim().ToLowerInvariant();

        if (s is "auto" or "zh" or "zh-cn" or "zh-hans" or "zh-hans-cn" or "中文") return Chinese;
        if (s is "en" or "en-us" or "en-gb" or "英文") return English;
        return lang.Trim();
    }

    public static async Task<Result> TranslateAsync(
        string text, string targetLang, ITranslator translator, CancellationToken ct = default,
        bool keepIdentifiers = true, Action<int, int>? onProgress = null)
    {
        string target = NormalizeLanguage(targetLang);

        // 行内混排预处理（用户实测问题：「Clipboard_Screenshot.png 为什么还有这么多文件」——
        // 中文占比高导致整行被判「无需翻译」，里面的英文文件名原样留下还报「没有外文」）。
        // 这里只挑「下划线/驼峰拼出的多词英文标识符」单独翻，成功才替换回原行，
        // 失败/翻不动一律原样，绝不破坏行数和已有内容。
        int inlineTranslated = 0;
        if (target == Chinese && keepIdentifiers)
        {
            var pre = await TranslateInlineTokensAsync(text, translator, ct).ConfigureAwait(false);
            text = pre.Text;
            inlineTranslated = pre.Count;
        }

        var lines = text.Replace("\r\n", "\n").Split('\n');

        // 第一遍只做「留 / 翻」判定，不做请求 —— 这样能把**全图**待翻的行一次性攒起来，
        // 而不是每遇到一行中文就发一批。用户实测「翻译很慢」的根因就在这里：
        // 每个待翻块各发一次请求，一次 3~7 秒，块一多就是几十秒。
        var output = new string[lines.Length];
        var toTranslate = new List<int>();
        int kept = 0;

        for (int i = 0; i < lines.Length; i++)
        {
            ct.ThrowIfCancellationRequested();
            string line = lines[i].TrimEnd();
            output[i] = line;                     // 翻不出来时原文自动保留

            if (line.Length == 0) continue;
            if (ShouldKeep(line, target, keepIdentifiers)) kept++;
            else toTranslate.Add(i);
        }

        int translated = 0;
        int failed = 0;
        var echoedIdx = new List<int>();
        int total = toTranslate.Count;
        int done = 0;
        if (total > 0) onProgress?.Invoke(0, total);   // 先报一次「一共要翻多少行」，别让界面干等

        // 第二遍：按「同语言 + 字数上限」合并成尽量少的请求（目标：一张截图的图内文字 1~2 次）
        int cursor = 0;
        while (cursor < total)
        {
            ct.ThrowIfCancellationRequested();

            bool zh = LangDetector.LooksChinese(output[toTranslate[cursor]]);
            var batch = new List<int>();
            int chars = 0;

            while (cursor < total)
            {
                int li = toTranslate[cursor];
                string s = output[li];
                if (batch.Count > 0)
                {
                    // 语言不同就断开（中英混排时别把两种源语言塞进同一个 langpair）
                    if (LangDetector.LooksChinese(s) != zh) break;
                    if (chars + s.Length > MaxCharsPerRequest) break;
                }
                batch.Add(li);
                chars += s.Length + 1;
                cursor++;
            }

            string src = zh ? Chinese : English;
            // 源和目标同语言（目标中文、这批全是中文行）→ 没什么可翻，原样输出。
            // 之前没这个闸：zh→zh 也照发翻译服务，LLM 被问懵了会回显甚至编造。
            if (src == target)
            {
                kept += batch.Count;
                done += batch.Count;
                onProgress?.Invoke(done, total);
                continue;
            }

            string chunk = string.Join("\n", batch.Select(i => output[i]));

            string result;
            try
            {
                result = await translator.TranslateAsync(chunk, src, target, ct).ConfigureAwait(false);
            }
            catch
            {
                // 这批翻失败就原样保留，行结构不能丢 —— 但要计数，
                // 否则调用方会把「服务挂了」误报成「没有外文」（真实踩过）。
                failed += batch.Count;
                done += batch.Count;
                onProgress?.Invoke(done, total);
                continue;
            }

            var got = result.Replace("\r\n", "\n").Split('\n');

            for (int k = 0; k < batch.Count; k++)
            {
                int li = batch[k];
                if (k >= got.Length) break;                     // 少行 → 剩下的保留原文
                output[li] = got[k];
                // 服务正常返回、但和原文几乎一样 = 这一行它译不动（文件名/标识符最常见）。
                // 先记下来，全部跑完后统一做词级兜底，别在这里逐行再发请求。
                if (IsEcho(got[k], lines[li].TrimEnd())) echoedIdx.Add(li);
            }

            // 翻译结果行数多于原文行数时，多余的并到这批最后一行，保证不凭空多出几行
            if (got.Length > batch.Count && batch.Count > 0)
            {
                var extra = new StringBuilder(output[batch[^1]]);
                for (int k = batch.Count; k < got.Length; k++)
                    extra.Append(' ').Append(got[k].Trim());
                output[batch[^1]] = extra.ToString().Trim();
            }

            translated += batch.Count;
            done += batch.Count;
            onProgress?.Invoke(done, total);
        }

        // 词级兜底：整行翻不动时（文件名 settings.json、settings-demo-0.png 这类），
        // 拆出里面的英文单词单独翻再拼回原位 —— MyMemory 实测「settings」→「设置」可用，
        // 但整行「settings.json」会原样吐回。不兜底就会出现「满屏英文却提示没有外文」。
        int echoed = echoedIdx.Count == 0
            ? 0
            : echoedIdx.Count - await FixEchoedLinesAsync(output, echoedIdx, translator, ct).ConfigureAwait(false);

        return new Result
        {
            Text = string.Join("\n", output).Trim(),
            TranslatedSegments = translated + inlineTranslated,
            KeptSegments = kept,
            FailedSegments = failed,
            EchoedSegments = echoed,
        };
    }

    /// <summary>译文和原文几乎一样（差一两个字符也算）—— 判定为「服务原样吐回」。</summary>
    private static bool IsEcho(string got, string source)
    {
        if (!source.Any(char.IsAsciiLetter)) return false;          // 纯数字/符号本来就不翻
        // 精确相等之外还要认「几乎一样」：MyMemory 会把整行里的某个字改一改就吐回来
        // （实测 "没有外文，殿保留" → "没有外文，请保留"），那也不是翻译。
        return PollinationsTranslator.Similarity(got, source) > 0.85;
    }

    /// <summary>
    /// 这一行是否原样保留。
    /// keepIdentifiers=false 用于覆盖翻译（原图翻译）：单词按钮标签（Settings/File）也要翻，
    /// 回显由 PollinationsTranslator 的相似度护栏兜住；文字提取结果面板保持 true 防乱翻。
    /// </summary>
    private static bool ShouldKeep(string line, string target, bool keepIdentifiers)
    {
        // 纯数字、符号、版本号（"68.1 MB" 这种）翻了也没意义
        if (!line.Any(char.IsLetter)) return true;

        bool isChinese = LangDetector.LooksChinese(line);

        if (target == Chinese)
        {
            // 纯拉丁行如果是标识符形态（Mq7Screenshot、v1.8.2、路径、单字母）也保留 ——
            // 送去翻只会产出垃圾。判据：带数字，或整行没有空格（不是成句的英文）。
            if (!isChinese && keepIdentifiers && IsIdentifierLike(line)) return true;
            // 中文行里夹着「Clipboard_Screenshot」这类多词英文标识符：不要让整行因为
            // 「是中文」就被原样保留（预处理已尝试翻它；没翻动这里保留也不影响）
            if (isChinese && keepIdentifiers && ContainsTranslatableToken(line)) return false;
            return isChinese;
        }
        if (target == English) return !isChinese;

        return false;
    }

    /// <summary>标识符形态：整行不宜送去翻（会是原文回显甚至乱码）。</summary>
    /// <remarks>
    /// 旧实现只要「整行没有空格」就判标识符 —— 于是 Settings / Continue / Filename
    /// 这种**普通英文单词**全被当成变量名保留，界面上明明满屏英文却报「没有外文」。
    /// 现在改成逐条特征判定，认不出来的就当普通英文去翻。
    /// </remarks>
    private static bool IsIdentifierLike(string line)
    {
        string s = line.Trim();
        if (s.Length == 0) return true;

        if (s.Contains('/') || s.Contains('\\') || s.Contains("://")) return true;   // 路径 / URL
        if (s.Any(char.IsDigit)) return true;                                        // v1.8.2、Mq7Screenshot、x64
        if (s.IndexOfAny(CodeSymbols) >= 0) return true;                              // Ctrl+Alt+A、a=b、#tag
        if (s.Contains('_') || HasInnerUpper(s)) return true;                         // File_Explorer、camelCase
        if (s.Contains('.')) return true;                                            // 文件名 settings.json
        if (s.Length <= 6 && s.Where(char.IsLetter).All(char.IsUpper)) return true;   // 缩写 OK / API

        return false;   // 其余都是普通英文（单词或句子）→ 该翻
    }

    private static readonly char[] CodeSymbols = { '+', '=', '@', '#', '&', '|', '<', '>' };

    /// <summary>内部有大写（CamelCase），首字母大写不算。</summary>
    private static bool HasInnerUpper(string s)
    {
        for (int i = 1; i < s.Length; i++)
            if (char.IsUpper(s[i]) && char.IsLetter(s[i - 1])) return true;
        return false;
    }


    /// <summary>
    /// 行内混排的英文标识符：Clipboard_Screenshot、File_Explorer 这种「多个英文单词拼起来」的形态。
    /// 判据保守：至少两段、每段 ≥3 个字母、整 token 不含数字/路径/协议头。
    /// 纯产品名（Mq7Screenshot）、版本号（v1_2）、路径都不算。
    /// </summary>
    private static readonly Regex MultiWordToken =
        new(@"(?<![A-Za-z0-9_])([A-Za-z]{3,})(?:[_\-]([A-Za-z]{3,}))+(?![A-Za-z0-9_])",
            RegexOptions.Compiled);

    internal static bool ContainsTranslatableToken(string line) => MultiWordToken.IsMatch(line);

    /// <summary>
    /// 把文本里所有可翻译的多词英文标识符收集起来，一次请求批量翻译（en→zh-CN），
    /// 成功的结果写回原文。任何失败/异常都原样返回 text（翻译服务不该破坏原文结构）。
    /// </summary>
    private static async Task<(string Text, int Count)> TranslateInlineTokensAsync(
        string text, ITranslator translator, CancellationToken ct)
    {
        try
        {
            var unique = new List<string>();
            foreach (Match m in MultiWordToken.Matches(text))
            {
                string token = m.Value;
                if (!unique.Contains(token, StringComparer.OrdinalIgnoreCase)) unique.Add(token);
            }
            if (unique.Count == 0) return (text, 0);

            // 交给翻译器时用空格分词：Clipboard_Screenshot → "Clipboard Screenshot"，
            // 比原样的下划线更像英文，AI 才不会把它当代码原样回显。
            string request = string.Join("\n", unique.Select(t => t.Replace('_', ' ').Replace('-', ' ')));
            string reply = await translator.TranslateAsync(request, English, Chinese, ct).ConfigureAwait(false);
            var results = reply.Replace("\r\n", "\n").Split('\n');

            string translated = text;
            int count = 0;
            for (int i = 0; i < unique.Count && i < results.Length; i++)
            {
                string outText = results[i].Trim();
                // 护栏：空/超长/与原词几乎相同（服务回显）都跳过，避免把原文搞脏
                if (outText.Length == 0 || outText.Length > 24) continue;
                if (outText.Equals(unique[i], StringComparison.OrdinalIgnoreCase)) continue;
                if (outText.Any(c => c is >= '\u4e00' and <= '\u9fff') == false) continue;
                translated = Regex.Replace(translated,
                    Regex.Escape(unique[i]), outText, RegexOptions.IgnoreCase);
                count++;
            }
            return (translated, count);
        }
        catch
        {
            return (text, 0);   // 服务挂了 = 不改动原文，下方照常按行处理
        }
    }

    // ==================== 词级兜底（整行翻不动时） ====================

    /// <summary>行里的英文词（前一个字符不是字母数字，保证落在分隔符/行首之后）。</summary>
    private static readonly Regex WordToken =
        new(@"(?<![A-Za-z0-9])[A-Za-z][A-Za-z0-9]*", RegexOptions.Compiled);

    /// <summary>常见扩展名 —— 位置在末尾点号之后时绝不翻（settings.json 的 json 不是词）。</summary>
    private static readonly HashSet<string> CommonExt = new(StringComparer.OrdinalIgnoreCase)
    {
        "png", "jpg", "jpeg", "gif", "bmp", "webp", "ico", "svg",
        "json", "txt", "md", "log", "ini", "cfg", "yml", "yaml", "xml", "csv",
        "exe", "dll", "zip", "rar", "7z", "tar", "gz", "apk", "msi", "bat", "cmd", "ps1",
        "doc", "docx", "xls", "xlsx", "ppt", "pptx", "pdf",
        "mp3", "wav", "flac", "mp4", "mkv", "avi", "mov", "webm",
        "js", "ts", "cs", "py", "java", "cpp", "h", "kt", "rs", "go", "html", "css",
    };

    /// <summary>
    /// 整行翻不动时的兜底：拆出英文单词单独翻，按原位置拼回（分隔符、扩展名、数字全保留）。
    /// 只处理「不像句子」的行（文件名 / 标识符 / 一两个单词），句子逐词翻会翻烂，不如留给引擎。
    /// </summary>
    /// <returns>修好的行数。</returns>
    private static async Task<int> FixEchoedLinesAsync(
        string[] output, List<int> echoedIdx, ITranslator translator, CancellationToken ct)
    {
        var targets = echoedIdx.Where(i => IsWordSplitCandidate(output[i])).ToList();
        if (targets.Count == 0) return 0;

        // 1) 收集所有行里待翻的词（去重），一次请求批量翻
        var words = new List<string>();
        var perLine = new Dictionary<int, List<string>>();
        foreach (int idx in targets)
        {
            var list = WordTokensIn(output[idx]);
            if (list.Count == 0) continue;
            perLine[idx] = list;
            foreach (var w in list)
                if (!words.Contains(w, StringComparer.OrdinalIgnoreCase)) words.Add(w);
        }
        if (words.Count == 0) return 0;

        string reply;
        try
        {
            reply = await translator
                .TranslateAsync(string.Join("\n", words), English, Chinese, ct)
                .ConfigureAwait(false);
        }
        catch
        {
            return 0;   // 服务挂了就是修不动，保留原文，由调用方如实提示
        }

        var results = reply.Replace("\r\n", "\n").Split('\n');
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < words.Count && i < results.Length; i++)
        {
            string zh = results[i].Trim();
            if (zh.Length == 0 || zh.Length > 12) continue;                     // 空/超长不要
            if (zh.Equals(words[i], StringComparison.OrdinalIgnoreCase)) continue; // 还是原词 = 回显
            if (!zh.Any(c => c is >= '\u4e00' and <= '\u9fff')) continue;       // 必须真的出了汉字
            map[words[i]] = zh;
        }
        if (map.Count == 0) return 0;

        // 2) 逐行按词回填（只替换独立的词，不动分隔符/扩展名/数字）
        int fixedLines = 0;
        foreach (int idx in targets)
        {
            if (!perLine.TryGetValue(idx, out var list)) continue;
            string line = output[idx];
            foreach (var w in list)
            {
                if (!map.TryGetValue(w, out var zh)) continue;
                line = Regex.Replace(line,
                    $@"(?<![A-Za-z0-9]){Regex.Escape(w)}(?![A-Za-z0-9])", zh,
                    RegexOptions.IgnoreCase);
            }
            if (line != output[idx])
            {
                output[idx] = line;
                fixedLines++;
            }
        }
        return fixedLines;
    }

    /// <summary>这一行是否适合拆词翻：不含中文、不像成句的英文。</summary>
    private static bool IsWordSplitCandidate(string line)
    {
        if (line.Length == 0) return false;
        if (!line.Any(char.IsAsciiLetter)) return false;

        // 中文为主的行不拆（避免把句子里的人名/技术名乱翻成中文词）；
        // 英文为主才拆 —— 段落合并常把「几个文件名 + 一点中文」并成一行。
        int latin = line.Count(char.IsAsciiLetter);
        int cjk = line.Count(c => c is >= '\u4e00' and <= '\u9fff');
        if (cjk > 0 && latin < cjk * 2) return false;

        // 有分隔符（文件名/路径/复合词）或单词量很少 → 拆；超过两个词的句子不拆
        if (line.IndexOfAny(Separators) >= 0) return true;
        return line.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length <= 2;
    }

    private static readonly char[] Separators = { '_', '-', '.', '/', '\\', '(', ')', '[', ']' };

    /// <summary>取行里可翻的词：跳过扩展名、缩写、纯数字。</summary>
    private static List<string> WordTokensIn(string line)
    {
        var list = new List<string>();
        int lastDot = line.LastIndexOf('.');
        foreach (Match m in WordToken.Matches(line))
        {
            string w = m.Value;
            if (w.Length < 2) continue;                                     // 单字母（a、x）不翻
            if (w.Where(char.IsLetter).All(char.IsUpper)) continue;          // 缩写 PNG / API / UI
            if (lastDot > 0 && m.Index == lastDot + 1 && m.Index + m.Length == line.Length)
            {
                if (CommonExt.Contains(w)) continue;                        // 末尾扩展名
            }
            if (CommonExt.Contains(w) && line.Length <= w.Length + 1) continue;
            if (!list.Contains(w, StringComparer.OrdinalIgnoreCase)) list.Add(w);
        }
        return list;
    }
}
