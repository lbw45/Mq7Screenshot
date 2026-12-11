using System.Drawing.Imaging;
using System.Text;

namespace Mq7.Core;

/// <summary>把位图落到指定目录，文件名按模板生成，重名自动加序号。</summary>
public static class FileSaver
{
    /// <summary>返回实际写入的完整路径；失败返回 null。appName 非空时作为文件名前缀（WeChat_Shot_...）。</summary>
    public static string? SavePng(Bitmap bmp, string directory, string format, string? appName = null)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(directory)) return null;
            Directory.CreateDirectory(directory);

            string stem = BuildStem(format, appName);
            string path = Path.Combine(directory, stem + ".png");

            int n = 1;
            while (File.Exists(path))
            {
                path = Path.Combine(directory, $"{stem}_{n}.png");
                n++;
                if (n > 9999) break;
            }

            bmp.Save(path, ImageFormat.Png);
            return path;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>给「另存为」对话框预填文件名用，不落盘。</summary>
    public static string PreviewName(string format, string? appName = null)
    {
        return BuildStem(format, appName) + ".png";
    }

    /// <summary>
    /// 只把 {...} 里的当 DateTime 格式，外面的字面量原样保留。
    /// 直接 DateTime.ToString(模板) 会出坑：模板 "Shot_{...}" 里 S/h/o/t 全是格式说明符，
    /// 实测把 "selftest_" 渲染成了 "50el2下e50下_"。
    /// </summary>
    private static string ApplyPlaceholders(string format, DateTime now)
    {
        var sb = new StringBuilder();
        int i = 0;

        while (i < format.Length)
        {
            int open = format.IndexOf('{', i);
            if (open < 0)
            {
                sb.Append(format, i, format.Length - i);
                break;
            }

            int close = format.IndexOf('}', open + 1);
            if (close < 0)
            {
                sb.Append(format, i, format.Length - i);
                break;
            }

            sb.Append(format, i, open - i);

            string token = format.Substring(open + 1, close - open - 1);
            try
            {
                sb.Append(now.ToString(token));
            }
            catch (FormatException)
            {
                sb.Append('{').Append(token).Append('}');
            }

            i = close + 1;
        }

        return sb.ToString();
    }

    private static string BuildStem(string format, string? appName)
    {
        var now = DateTime.Now;
        string stem;

        try
        {
            stem = string.IsNullOrWhiteSpace(format)
                ? "Shot_" + now.ToString("yyyy-MM-dd_HHmmss")
                : ApplyPlaceholders(format, now);
        }
        catch
        {
            stem = "Shot_" + now.ToString("yyyy-MM-dd_HHmmss");
        }

        // 窗口程序名前缀（WeChat_Shot_2026-12-08_1737.png），找图时一眼知道来源
        if (!string.IsNullOrWhiteSpace(appName))
            stem = appName + "_" + stem;

        // 去掉 Windows 文件名非法字符
        foreach (char c in Path.GetInvalidFileNameChars())
            stem = stem.Replace(c, '_');

        return string.IsNullOrWhiteSpace(stem)
            ? "Shot_" + now.ToString("yyyy-MM-dd_HHmmss")
            : stem;
    }
}
