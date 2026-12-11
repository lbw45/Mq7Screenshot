using System.Drawing.Imaging;

namespace Mq7.Ocr;

/// <summary>
/// OCR 预处理用的像素操作。全部走 <see cref="Bitmap.LockBits"/> + 指针，
/// 一张 1920×1080 的图也就几毫秒；用 GetPixel/SetPixel 会慢到没法用。
///
/// 这两步（对比度拉伸、锐化）是 Windows OCR 之前最划算的投入：
/// 系统引擎的模型对「笔画细、灰蒙蒙」的字特别不耐受，把笔画拉黑、边缘提亮之后，
/// 形近字的错误会明显下降。
/// </summary>
internal static unsafe class Preprocess
{
    /// <summary>
    /// 自动色阶：按亮度取 1% / 99% 分位当黑场和白场，把中间拉伸到 0..255。
    /// 用同一张 LUT 映射三通道，保住色相（不引入偏色）。
    /// </summary>
    public static void StretchContrast(Bitmap bmp)
    {
        var hist = new int[256];
        int total = 0;

        ForEachPixel(bmp, (byte* p) =>
        {
            int luma = Luma(p);
            hist[luma]++;
            total++;
        }, readOnly: true);

        if (total == 0) return;

        int p1 = Percentile(hist, total, 0.01);
        int p99 = Percentile(hist, total, 0.99);

        // 已经是全对比度的图就别动，硬拉只会把噪点放大
        if (p99 - p1 < 24) return;

        var lut = new byte[256];
        for (int i = 0; i < 256; i++)
        {
            int v = (i - p1) * 255 / Math.Max(1, p99 - p1);
            lut[i] = (byte)Math.Clamp(v, 0, 255);
        }

        ForEachPixel(bmp, (byte* p) =>
        {
            p[0] = lut[p[0]];
            p[1] = lut[p[1]];
            p[2] = lut[p[2]];
        });
    }

    /// <summary>
    /// 十字形锐化核 [0,-a,0; -a,1+4a,-a; 0,-a,0]。
    /// amount 0.6 对文字足够，再高会在笔画边缘长出「毛刺」，反而更难认。
    /// </summary>
    public static void Sharpen(Bitmap bmp, float amount)
    {
        if (amount <= 0) return;

        int w = bmp.Width, h = bmp.Height;
        var data = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
        try
        {
            int stride = data.Stride;
            byte* src = (byte*)data.Scan0;

            // 先拷一份原图，卷积必须只读原始像素（就地算会把结果再喂给自己）
            var copy = new byte[stride * h];
            fixed (byte* tmp = copy)
            {
                Buffer.MemoryCopy(src, tmp, copy.Length, stride * h);

                for (int y = 0; y < h; y++)
                {
                    byte* row = src + y * stride;
                    byte* up = tmp + Math.Max(0, y - 1) * stride;
                    byte* down = tmp + Math.Min(h - 1, y + 1) * stride;
                    byte* mid = tmp + y * stride;

                    for (int x = 0; x < w; x++)
                    {
                        int left = Math.Max(0, x - 1) * 4;
                        int right = Math.Min(w - 1, x + 1) * 4;
                        int c = x * 4;

                        for (int ch = 0; ch < 3; ch++)
                        {
                            float v = mid[c + ch] * (1 + 4 * amount)
                                      - (up[c + ch] + down[c + ch] + mid[left + ch] + mid[right + ch]) * amount;
                            row[c + ch] = (byte)Math.Clamp((int)v, 0, 255);
                        }
                    }
                }
            }
        }
        finally
        {
            bmp.UnlockBits(data);
        }
    }

    /// <summary>指针不能当泛型参数，只能自己声明委托。</summary>
    private delegate void PixelAction(byte* p);

    private static void ForEachPixel(Bitmap bmp, PixelAction body, bool readOnly = false)
    {
        var rect = new Rectangle(0, 0, bmp.Width, bmp.Height);
        var data = bmp.LockBits(rect, readOnly ? ImageLockMode.ReadOnly : ImageLockMode.ReadWrite,
            PixelFormat.Format32bppRgb);
        try
        {
            int stride = data.Stride;
            byte* p0 = (byte*)data.Scan0;

            for (int y = 0; y < bmp.Height; y++)
            {
                byte* row = p0 + y * stride;
                for (int x = 0; x < bmp.Width; x++)
                    body(row + x * 4);
            }
        }
        finally
        {
            bmp.UnlockBits(data);
        }
    }

    private static int Luma(byte* bgra)
        => (bgra[2] * 77 + bgra[1] * 150 + bgra[0] * 29) >> 8;

    private static int Percentile(int[] hist, int total, double q)
    {
        int target = (int)(total * q);
        int acc = 0;
        for (int i = 0; i < 256; i++)
        {
            acc += hist[i];
            if (acc >= target) return i;
        }
        return 255;
    }
}
