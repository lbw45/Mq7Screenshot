using System.Text;
using System.Text.RegularExpressions;

namespace Mq7.Ocr;

/// <summary>
/// OCR 结果的后处理规则。
///
/// 只做**高置信、可解释**的修正 —— 目标是把「引擎手滑」改回来，而不是猜内容：
///   · 全角标点在纯英数行里必然是错的（中文引擎拿汉字的地盘套数字）
///   · 汉字后面的孤立「·」几乎都是句号被认歪
///   · 「囗」在不是引号语境时不会被单独使用
///
/// 任何需要「猜意思」的替换一律不做。改错的代价比不改大得多。
/// </summary>
internal static class OcrPost
{
    /// <summary>数字之间的全角逗号/句点 → 半角句点。只在整行以英数为主时启用。</summary>
    private static readonly Regex DigitDot = new(@"(?<=\d)[．。](?=\d)", RegexOptions.Compiled);

    /// <summary>汉字后面的「·」→ 句号（句中/行尾都算，中点符号在截图里极少出现）。</summary>
    private static readonly Regex DotAfterCjk = new(@"(?<=[\u4e00-\u9fff])·", RegexOptions.Compiled);

    /// <summary>行尾孤立的句点/中点，前面是汉字 → 补成中文句号。</summary>
    private static readonly Regex TrailingMark = new(@"([\u4e00-\u9fff])[·．.]$", RegexOptions.Compiled);

    public static string Line(string text)
    {
        if (string.IsNullOrEmpty(text)) return text;

        // 纯英数行（含少量汉字但以英数为主）：全角标点一定是错的，统统转半角
        if (IsLatinDominant(text))
        {
            text = DigitDot.Replace(text, ".");
            text = text.Replace('，', ',').Replace('：', ':').Replace('；', ';');
            text = text.Replace('％', '%').Replace('／', '/').Replace('（', '(').Replace('）', ')');
            text = text.Replace('Ｘ', 'x').Replace('×', 'x');
        }

        text = DotAfterCjk.Replace(text, "。");
        text = TrailingMark.Replace(text, "$1。");

        return text;
    }

    /// <summary>以字母数字/ASCII 标点为主（占比 ≥ 60%），且汉字不多（≤ 3 个）。</summary>
    private static bool IsLatinDominant(string s)
    {
        int latin = 0, cjk = 0, visible = 0;

        foreach (char c in s)
        {
            if (char.IsWhiteSpace(c)) continue;
            visible++;
            if (c >= '\u4e00' && c <= '\u9fff') cjk++;
            else if (c < 128 || (c >= '\uFF00' && c <= '\uFFEF' && !char.IsLetter(c))) latin++;
        }

        if (visible == 0 || cjk > 3) return false;
        return latin / (double)visible >= 0.6;
    }
}
