using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace Mq7.Core;

/// <summary>用 GDI 抓整个虚拟屏幕。这是截图链路里唯一碰位图的地方。</summary>
public static class ScreenCapture
{
    /// <summary>
    /// 抓虚拟屏幕。
    /// 位图用 Format32bppRgb 而不是 Argb：GDI 写进 HDC 的 alpha 位是 0，
    /// 用 Argb 装会让 PNG 变成全透明 —— 这是个经典坑，别改回去。
    /// </summary>
    public static Bitmap CaptureVirtualScreen(Rectangle virtualRect, bool includeCursor)
    {
        int w = Math.Max(1, virtualRect.Width);
        int h = Math.Max(1, virtualRect.Height);

        var bmp = new Bitmap(w, h, PixelFormat.Format32bppRgb);
        IntPtr hdcScreen = NativeMethods.GetDC(IntPtr.Zero);
        IntPtr hdcMem = IntPtr.Zero;
        IntPtr hBmp = IntPtr.Zero;
        IntPtr hOld = IntPtr.Zero;
        Graphics? g = null;
        IntPtr hdcDest = IntPtr.Zero;

        try
        {
            hdcMem = NativeMethods.CreateCompatibleDC(hdcScreen);
            hBmp = NativeMethods.CreateCompatibleBitmap(hdcScreen, w, h);
            if (hBmp == IntPtr.Zero) throw new InvalidOperationException("CreateCompatibleBitmap 失败");
            hOld = NativeMethods.SelectObject(hdcMem, hBmp);

            // 先抓进内存 DC（含 CAPTUREBLT 才能抓到分层/透明窗口）
            bool ok = NativeMethods.BitBlt(hdcMem, 0, 0, w, h, hdcScreen,
                                           virtualRect.X, virtualRect.Y,
                                           NativeMethods.SRCCOPY | NativeMethods.CAPTUREBLT);
            if (!ok) throw new InvalidOperationException("BitBlt 失败");

            // 必须趁 hBmp 还选在 hdcMem 里时拷进 Bitmap。
            // 如果先 SelectObject 恢复旧位图再 BitBlt，拷到的就是那张 1×1 的原位图 —— 结果是全黑，
            // 而且 BitBlt 不会报错，非常容易误判成「环境抓不到屏」。
            g = Graphics.FromImage(bmp);
            hdcDest = g.GetHdc();
            NativeMethods.BitBlt(hdcDest, 0, 0, w, h, hdcMem, 0, 0, NativeMethods.SRCCOPY);
            g.ReleaseHdc(hdcDest);
            hdcDest = IntPtr.Zero;
            g.Dispose();
            g = null;

            NativeMethods.SelectObject(hdcMem, hOld);
            hOld = IntPtr.Zero;

            if (includeCursor)
                DrawCursorOn(bmp, virtualRect);
        }
        finally
        {
            if (g is not null)
            {
                if (hdcDest != IntPtr.Zero) g.ReleaseHdc(hdcDest);
                g.Dispose();
            }
            if (hOld != IntPtr.Zero) NativeMethods.SelectObject(hdcMem, hOld);
            if (hBmp != IntPtr.Zero) NativeMethods.DeleteObject(hBmp);
            if (hdcMem != IntPtr.Zero) NativeMethods.DeleteDC(hdcMem);
            if (hdcScreen != IntPtr.Zero) NativeMethods.ReleaseDC(IntPtr.Zero, hdcScreen);
        }

        return bmp;
    }

    /// <summary>把鼠标指针画进位图（可选功能，默认关）。</summary>
    private static void DrawCursorOn(Bitmap bmp, Rectangle virtualRect)
    {
        var ci = new NativeMethods.CURSORINFO { cbSize = Marshal.SizeOf<NativeMethods.CURSORINFO>() };
        if (!NativeMethods.GetCursorInfo(ref ci)) return;
        if ((ci.flags & NativeMethods.CURSOR_SHOWING) == 0) return;
        if (ci.hCursor == IntPtr.Zero) return;

        int x = ci.ptScreenPos.X - virtualRect.X;
        int y = ci.ptScreenPos.Y - virtualRect.Y;
        if (x < 0 || y < 0 || x >= bmp.Width || y >= bmp.Height) return;

        using var g = Graphics.FromImage(bmp);
        IntPtr hdc = g.GetHdc();
        try
        {
            NativeMethods.DrawIconEx(hdc, x, y, ci.hCursor, 0, 0, 0, IntPtr.Zero, NativeMethods.DI_NORMAL);
        }
        finally
        {
            g.ReleaseHdc(hdc);
        }
    }
}
