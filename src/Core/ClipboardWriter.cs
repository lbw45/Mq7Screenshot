using System.Drawing.Imaging;

namespace Mq7.Core;

/// <summary>
/// 写剪贴板。这两个格式必须同时给：
///   CF_DIB / Bitmap —— 微信、QQ、Word 粘贴靠它
///   PNG           —— 保留无损，画图工具/浏览器优先用它
/// OpenClipboard 会被输入法、剪贴板管理器短暂占用，所以一定要重试。
/// </summary>
public static class ClipboardWriter
{
    public static bool CopyImage(Bitmap bmp, int retries = 10, int delayMs = 40)
    {
        for (int attempt = 0; attempt < retries; attempt++)
        {
            try
            {
                var dto = new DataObject();
                using var ms = new MemoryStream();
                bmp.Save(ms, ImageFormat.Png);
                ms.Position = 0;
                dto.SetData("PNG", false, ms);
                dto.SetData(DataFormats.Bitmap, true, bmp);
                // copy: true 让数据留在剪贴板（进程退出也还在）
                Clipboard.SetDataObject(dto, true, 3, 20);
                return true;
            }
            catch
            {
                Thread.Sleep(delayMs);
            }
        }

        // PNG 失败时退回最朴素的 SetImage
        try
        {
            Clipboard.SetImage(bmp);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static bool CopyText(string text, int retries = 5, int delayMs = 30)
    {
        for (int attempt = 0; attempt < retries; attempt++)
        {
            try
            {
                Clipboard.SetText(text);
                return true;
            }
            catch
            {
                Thread.Sleep(delayMs);
            }
        }
        return false;
    }
}
