using System.Drawing.Drawing2D;

namespace Mq7.UI;

public enum ToolId
{
    None = 0,
    Rect,
    Ellipse,
    Arrow,
    Pen,
    Mosaic,
    Text,
    Number,
    Undo,
    Redo,
    Ocr,
    Translate,
    Pin,
    SaveAs,
    Save,
    Copy,
    Picker,
    Cancel,
    Done,
}

/// <summary>17 个图标全部用 GDI+ 现画：不占资源文件，任意 DPI 都清晰。</summary>
public static class IconRenderer
{
    private const float BaseSize = 24f;

    public static void Draw(Graphics g, ToolId id, RectangleF box, Color color, float stroke = 2.0f)
    {
        var state = g.Save();
        try
        {
            g.TranslateTransform(box.X, box.Y);
            g.ScaleTransform(box.Width / BaseSize, box.Height / BaseSize);
            g.SmoothingMode = SmoothingMode.AntiAlias;

            using var pen = new Pen(color, stroke)
            {
                LineJoin = LineJoin.Round,
                StartCap = LineCap.Round,
                EndCap = LineCap.Round,
            };
            using var brush = new SolidBrush(color);

            switch (id)
            {
                case ToolId.Rect:
                    // 正方形（用户指定：图标形状与标注形状一致）
                    g.DrawRectangle(pen, 4.5f, 4.5f, 15f, 15f);
                    break;

                case ToolId.Ellipse:
                    // 正圆
                    g.DrawEllipse(pen, 4.5f, 4.5f, 15f, 15f);
                    break;


                case ToolId.Arrow:
                    g.DrawLine(pen, 5f, 19f, 18.5f, 5.5f);
                    g.DrawLines(pen, new[] { new PointF(12.5f, 5.5f), new PointF(18.5f, 5.5f), new PointF(18.5f, 11.5f) });
                    break;

                case ToolId.Pen:
                    g.DrawLines(pen, new[]
                    {
                        new PointF(4.6f, 19.4f), new PointF(5.6f, 15.2f),
                        new PointF(16f, 4.8f), new PointF(19.2f, 8f),
                        new PointF(8.8f, 18.4f), new PointF(4.6f, 19.4f),
                    });
                    break;

                case ToolId.Mosaic:
                    g.DrawRectangle(pen, 3.5f, 3.5f, 17f, 17f);
                    g.FillRectangle(brush, 6.5f, 6.5f, 4f, 4f);
                    g.FillRectangle(brush, 13.5f, 10.5f, 4f, 4f);
                    g.FillRectangle(brush, 8f, 14.5f, 4f, 4f);
                    break;

                case ToolId.Text:
                    g.DrawLine(pen, 5f, 6.5f, 19f, 6.5f);
                    g.DrawLine(pen, 12f, 6.5f, 12f, 18.5f);
                    break;

                case ToolId.Number:
                    // 实心圆 + 白色数字 1（序号气泡的样子）
                    using (var fill = new SolidBrush(Color.FromArgb(70, color)))
                        g.FillEllipse(fill, 5f, 5f, 14f, 14f);
                    g.DrawEllipse(pen, 5f, 5f, 14f, 14f);
                    using (var f = new Font("Microsoft YaHei", 8f, FontStyle.Bold, GraphicsUnit.Pixel))
                    using (var fg = new SolidBrush(color))
                    {
                        var size = g.MeasureString("1", f);
                        g.DrawString("1", f, fg, 12f - size.Width / 2f, 12f - size.Height / 2f);
                    }
                    break;

                case ToolId.Undo:
                    DrawUndoArrow(g, pen, false);
                    break;

                case ToolId.Redo:
                    DrawUndoArrow(g, pen, true);
                    break;

                case ToolId.Ocr:
                    // 四个粗直角 + 中间大 A
                    DrawScanIcon(g, pen, color);
                    break;

                case ToolId.Translate:
                    // 「中」+ A 并排，无框
                    DrawTranslateOutlined(g, pen, color);
                    break;

                case ToolId.Pin:
                    g.DrawRectangle(pen, 3.5f, 5.5f, 17f, 11f);
                    g.DrawLine(pen, 12f, 16.5f, 12f, 20f);
                    g.DrawLine(pen, 9f, 20f, 15f, 20f);
                    break;

                case ToolId.SaveAs:
                    g.DrawRectangle(pen, 4f, 5f, 16f, 14f);
                    g.DrawRectangle(pen, 8.5f, 5f, 7f, 5f);
                    break;

                case ToolId.Save:
                    g.DrawLine(pen, 12f, 4f, 12f, 15f);
                    g.DrawLines(pen, new[] { new PointF(8f, 11.5f), new PointF(12f, 15f), new PointF(16f, 11.5f) });
                    g.DrawLine(pen, 5f, 19.5f, 19f, 19.5f);
                    break;

                case ToolId.Copy:
                    g.DrawRectangle(pen, 4.5f, 4.5f, 11f, 11f);
                    g.DrawRectangle(pen, 8.5f, 8.5f, 11f, 11f);
                    break;

                case ToolId.Picker:
                    g.DrawLine(pen, 6.5f, 17.5f, 16f, 8f);
                    g.DrawLine(pen, 16f, 8f, 18.5f, 5.5f);
                    g.DrawLine(pen, 18.5f, 5.5f, 20f, 7f);
                    g.FillEllipse(brush, 4f, 17.2f, 3.2f, 3.2f);
                    break;

                case ToolId.Cancel:
                    g.DrawLine(pen, 6.5f, 6.5f, 17.5f, 17.5f);
                    g.DrawLine(pen, 17.5f, 6.5f, 6.5f, 17.5f);
                    break;

                case ToolId.Done:
                    g.DrawLines(pen, new[] { new PointF(5f, 12.5f), new PointF(9.5f, 17f), new PointF(19f, 7.5f) });
                    break;
            }
        }
        finally
        {
            g.Restore(state);
        }
    }

    /// <summary>
    /// 候选方案预览用：一套方案一个 id。定稿后把选中的那组接到 ToolId.Ocr / ToolId.Translate。
    /// 设计原则照 Minimalism 的「克制」——元素越少越好，不用汉字就不用汉字。
    /// </summary>
    internal static void DrawVariant(Graphics g, string variant, RectangleF box, Color color, float stroke = 2.0f)
    {
        var state = g.Save();
        try
        {
            g.TranslateTransform(box.X, box.Y);
            g.ScaleTransform(box.Width / 24f, box.Height / 24f);
            g.SmoothingMode = SmoothingMode.AntiAlias;

            using var pen = new Pen(color, stroke)
            {
                LineJoin = LineJoin.Round,
                StartCap = LineCap.Round,
                EndCap = LineCap.Round,
            };

            switch (variant)
            {
                // ---- 文字识别 ----
                case "ocr1":
                    // 取景框 + 三条文字行（OCR 的通用符号：Adobe Scan / Google Lens 都是这个思路）
                    DrawCornerFrame(g, pen);
                    g.DrawLine(pen, 5.8f, 9.2f, 18.2f, 9.2f);
                    g.DrawLine(pen, 5.8f, 13.9f, 15.6f, 13.9f);
                    g.DrawLine(pen, 5.8f, 18.6f, 17.4f, 18.6f);
                    break;

                case "ocr2":
                    // 文档 + 三条文字行（更「文档」，少「扫描」）
                    using (var doc = ToolbarLayout.RoundedRect(
                               new Rectangle((int)4.4f, (int)2.8f, 16, 19), 3))
                    {
                        g.DrawPath(pen, doc);
                    }
                    g.DrawLine(pen, 7.6f, 8.4f, 16.4f, 8.4f);
                    g.DrawLine(pen, 7.6f, 12.6f, 14.2f, 12.6f);
                    g.DrawLine(pen, 7.6f, 16.8f, 15.4f, 16.8f);
                    break;

                case "ocr3":
                    // 取景框 + 文 + 箭头（选定样式）
                    DrawScanIcon(g, pen, color);
                    break;

                // ---- 翻译 ----
                case "tr1":
                    // 大 A + 右下角小「文」：主次分明，A 是原文、文 是译文
                    DrawAGlyph(g, color, 9.4f, 9.9f, 12.0f);
                    DrawWenGlyph(g, color, 18.8f, 19.2f, 6.6f);
                    break;

                case "tr2":
                    // 无框，A 与文对角（最克制）
                    DrawAGlyph(g, color, 7.9f, 8.8f, 9.0f);
                    DrawWenGlyph(g, color, 16.6f, 15.6f, 9.0f);
                    break;

                case "tr3":
                    // 取景框 + 左上「文」、右下 A 对角（选定样式）
                    DrawTranslateOutlined(g, pen, color);
                    break;
            }
        }
        finally
        {
            g.Restore(state);
        }
    }

    /// <summary>四角取景框。arm 控制角臂长短 —— 框里要放字时得调短，否则字会压到角上。</summary>
    private static void DrawCornerFrame(Graphics g, Pen pen, float arm = 3.7f)
    {
        const float L = 2.6f, T = 3.0f, R = 21.4f, B = 20.6f;

        g.DrawLines(pen, new[] { new PointF(L, T + arm), new PointF(L, T), new PointF(L + arm, T) });   // 左上
        g.DrawLines(pen, new[] { new PointF(R - arm, T), new PointF(R, T), new PointF(R, T + arm) });   // 右上
        g.DrawLines(pen, new[] { new PointF(L, B - arm), new PointF(L, B), new PointF(L + arm, B) });   // 左下
        g.DrawLines(pen, new[] { new PointF(R - arm, B), new PointF(R, B), new PointF(R, B - arm) });   // 右下
    }

    /// <summary>取景框 + 三条长短不一的文字行 = 文字识别（定稿方案）。</summary>
    private static void DrawOcrOutlined(Graphics g, Pen pen)
    {
        // 角臂和翻译图标保持一致（2.4），两个图标的框才看得出是同一套
        DrawCornerFrame(g, pen, 2.4f);

        // 三行「文字」：首行最长当标题，后面递减，读起来就是一段内容
        g.DrawLine(pen, 5.6f, 9.2f, 18.4f, 9.2f);
        g.DrawLine(pen, 5.6f, 13.9f, 15.6f, 13.9f);
        g.DrawLine(pen, 5.6f, 18.6f, 17.2f, 18.6f);
    }

    /// <summary>
    /// 粗短直角取景角。参数是照参考图量出来换算的：
    /// 参考图里图标 35×34px，角臂约 11.5px、线宽 3.5px，换算到 24 画布 = 臂 7.9 / 线宽 2.4。
    /// 臂必须明显长于线宽，否则两条线一交就糊成实心方块。
    /// </summary>
    private static void DrawBoldCorners(Graphics g, Color color)
    {
        const float L = 2.4f, T = 2.6f, R = 21.6f, B = 21.0f;
        const float arm = 7.6f;
        const float w = 2.4f;

        using var bold = new Pen(color, w)
        {
            LineJoin = LineJoin.Miter,
            StartCap = LineCap.Flat,
            EndCap = LineCap.Flat,
            MiterLimit = 2f,
        };

        g.DrawLines(bold, new[] { new PointF(L, T + arm), new PointF(L, T), new PointF(L + arm, T) });   // 左上
        g.DrawLines(bold, new[] { new PointF(R - arm, T), new PointF(R, T), new PointF(R, T + arm) });   // 右上
        g.DrawLines(bold, new[] { new PointF(L, B - arm), new PointF(L, B), new PointF(L + arm, B) });   // 左下
        g.DrawLines(bold, new[] { new PointF(R - arm, B), new PointF(R, B), new PointF(R, B - arm) });   // 右下
    }

    // ------------------------------------------------------------------
    // 识别 / 翻译两个图标的几何数据。
    //
    // 形状按 1024 画布设计，**折线化**后直接写进代码：
    // 原 path 里的圆角只有 13~32 单位（换算到 24 画布不到 0.8 单位，28px 下看不出来），
    // 所以按直线处理就够。这样落地的是纯 GDI+ 填充 —— 不含 path 字符串、不含位图、
    // 不依赖自写解析器，颜色由调用方给（跟着按钮状态变），任意 DPI 都清晰。
    // ------------------------------------------------------------------

    /// <summary>一个取景角（左上）：竖臂 x 88..168、横臂 y 88..168，臂长到 358 / 360。</summary>
    private static readonly PointF[] CornerArm =
    {
        new(88f, 88f), new(358f, 88f), new(358f, 168f),
        new(168f, 168f), new(168f, 360f), new(88f, 360f),
    };

    /// <summary>
    /// 大写 A 的外轮廓（1024 画布，对称，bbox x 218.6..549.4 / y 256..640）。
    ///
    /// 注意：拆解后的 path **只有左半 + 横杠**（右腿和右脚在拆子路径时丢了），
    /// 照着它画出来是个「右腿被横杠切掉」的残 A。这里按 A 的对称轴 x=384（三角孔正好对称于它）
    /// 把左半镜像补上，补成完整的 A。
    /// </summary>
    private static readonly PointF[] AGlyphOutline =
    {
        // 顶点左 → 左边下行 → 左脚
        new(353.7f, 256f), new(346.1f, 261.4f), new(219f, 629.4f),
        new(218.6f, 632f), new(226.6f, 640f), new(281.7f, 640f),
        new(289.3f, 634.6f), new(322f, 540f),
        // 横杠下沿
        new(446f, 540f),
        // 右腿内沿 → 右脚 → 右边上行 → 顶点右
        new(478.7f, 634.6f), new(486.3f, 640f), new(541.4f, 640f),
        new(549.4f, 632f), new(549f, 629.4f), new(421.9f, 261.4f),
        new(414.3f, 256f),
    };

    /// <summary>A 中间那个三角孔。</summary>
    private static readonly PointF[] AGlyphCounter =
    {
        new(426.7f, 484f), new(341.2f, 484f), new(384f, 360.2f),
    };

    /// <summary>「中」的外轮廓：方框 + 上下贯穿的竖（1024 画布，bbox 约 x 568..960 / y 427..912）。</summary>
    private static readonly PointF[] ZhongOutline =
    {
        new(936f, 528f), new(800f, 528f), new(800f, 435f), new(792f, 427f),
        new(736f, 427f), new(728f, 435f), new(728f, 528f), new(592f, 528f),
        new(568f, 552f), new(568f, 728f), new(592f, 752f), new(728f, 752f),
        new(728f, 904f), new(736f, 912f), new(792f, 912f), new(800f, 904f),
        new(800f, 752f), new(936f, 752f), new(960f, 728f), new(960f, 552f),
    };

    /// <summary>「中」方框里的两个方洞（竖的两侧各一个）。</summary>
    private static readonly RectangleF[] ZhongCounters =
    {
        new(640f, 600f, 88f, 80f),
        new(800f, 600f, 88f, 80f),
    };

    /// <summary>
    /// 四个取景角 + 中间一个大 A = 文字识别。
    /// </summary>
    private static void DrawScanIcon(Graphics g, Pen pen, Color color)
    {
        using var brush = new SolidBrush(color);
        DrawCorners(g, brush, 24f / 1024f);
        FillAGlyph(g, brush, 12.1f, 12f, 12.1f);
    }

    /// <summary>
    /// 翻译：「中」左上 + A 右下 + 右上 / 左下各一段转角弧。
    /// 各元素的位置和大小按参考图量出来的比例摆（内容区占 20.4 单位，四周留白）。
    /// </summary>
    private static void DrawTranslateOutlined(Graphics g, Pen pen, Color color)
    {
        using var brush = new SolidBrush(color);

        FillZhongGlyph(g, brush, 12.0f, 1.8f, 2.3f);        // 左上
        FillAGlyph(g, brush, 11.8f, 16.95f, 16.15f);        // 右下

        DrawCornerL(g, pen, 20.05f, 4.3f, 5.95f, 4.3f, 2.0f, true);    // 右上
        DrawCornerL(g, pen, 3.72f, 20.7f, 5.95f, 5.25f, 2.0f, false);  // 左下
    }

    /// <summary>把一个 L 形角按四个方向镜像填充，拼成四个取景角。</summary>
    private static void DrawCorners(Graphics g, Brush brush, float scale)
    {
        for (int i = 0; i < 4; i++)
        {
            bool flipX = (i & 1) != 0;
            bool flipY = (i & 2) != 0;

            using var path = new GraphicsPath();
            path.AddPolygon(CornerArm);

            using var m = new System.Drawing.Drawing2D.Matrix(
                flipX ? -scale : scale, 0f,
                0f, flipY ? -scale : scale,
                flipX ? 1024f * scale : 0f,
                flipY ? 1024f * scale : 0f);

            path.Transform(m);
            g.FillPath(brush, path);
        }
    }

    /// <summary>
    /// 画 A：外轮廓 + 三角孔塞进同一个 GraphicsPath。
    /// 必须用 <see cref="FillMode.Alternate"/> 才挖得出那个孔（Winding 会填成实心）。
    /// </summary>
    private static void FillAGlyph(Graphics g, Brush brush, float height, float cx, float cy)
    {
        const float glyphHeight = 384f;     // 1024 画布里的 A 高（256..640）
        const float glyphCx = 384f, glyphCy = 448f;

        float k = height / glyphHeight;

        using var path = new GraphicsPath(FillMode.Alternate);
        path.AddPolygon(AGlyphOutline);
        path.AddPolygon(AGlyphCounter);

        using var m = new System.Drawing.Drawing2D.Matrix(k, 0f, 0f, k, cx - glyphCx * k, cy - glyphCy * k);
        path.Transform(m);
        g.FillPath(brush, path);
    }

    /// <summary>画「中」：外轮廓 + 两个方洞，同样靠 Alternate 规则挖空。</summary>
    private static void FillZhongGlyph(Graphics g, Brush brush, float height, float left, float top)
    {
        const float glyphHeight = 485f;     // 1024 画布里的「中」高（427..912）
        const float glyphMinX = 568f, glyphMinY = 427f;

        float k = height / glyphHeight;

        using var path = new GraphicsPath(FillMode.Alternate);
        path.AddPolygon(ZhongOutline);
        path.AddRectangles(ZhongCounters);

        using var m = new System.Drawing.Drawing2D.Matrix(k, 0f, 0f, k, left - glyphMinX * k, top - glyphMinY * k);
        path.Transform(m);
        g.FillPath(brush, path);
    }

    /// <summary>
    /// 画一段「圆角拐角」：水平臂 + 四分之一圆 + 垂直臂，一次描边。
    /// (cx, cy) = 两条臂中心线的交点，lenH / lenV = 两条臂的净长，r = 圆角半径。
    /// upRight = true → 水平臂在左、垂直臂朝下（右上角那种拐法）；
    /// false → 水平臂在右、垂直臂朝上（左下角）。
    /// </summary>
    private static void DrawCornerL(Graphics g, Pen pen, float cx, float cy,
                                    float lenH, float lenV, float r, bool upRight)
    {
        float d = 2 * r;

        using var path = new GraphicsPath();

        if (upRight)
        {
            path.AddLine(cx - lenH, cy, cx - r, cy);
            path.AddArc(cx - d, cy, d, d, 270f, 90f);        // 12 点 → 3 点
            path.AddLine(cx, cy + r, cx, cy + lenV);
        }
        else
        {
            path.AddLine(cx + lenH, cy, cx + r, cy);
            path.AddArc(cx, cy - d, d, d, 90f, 90f);         // 6 点 → 9 点
            path.AddLine(cx, cy - r, cx, cy - lenV);
        }

        g.DrawPath(pen, path);
    }

    /// <summary>取景框 + A 与「文」对角分居（备选方案，保留着方便对比）。</summary>
    private static void DrawTranslateIcon(Graphics g, Pen pen, Color color)
    {
        DrawCornerFrame(g, pen);

        // 用字体渲染之后 A 和「文」都变大了，中间已经塞不下一条斜线
        // （原来那条只剩 4px，反而像噪点）。对角排布本身就能表达「两种语言」，索性去掉。
        DrawAGlyph(g, color, 7.2f, 8.3f, 7.4f);
        DrawWenGlyph(g, color, 17.0f, 15.8f, 8.2f);
    }

    /// <summary>
    /// 汉字「文」，直接用系统字体渲染。size 是字号（等于当前坐标系里的像素数）。
    ///
    /// **必须用黑体（SimHei），不能用微软雅黑。**
    /// 微软雅黑是方正开发的，微软只有「屏幕显示」授权，商用版权归方正，
    /// 单字侵权判例赔偿 500~7000 元/字。黑体、宋体、仿宋、楷体属于「版权无法追溯或已过期」，
    /// 任何场合使用均不受限制 —— 开源项目里画图标必须走这一档。
    /// </summary>
    private static void DrawWenGlyph(Graphics g, Color color, float cx, float cy, float size)
    {
        DrawGlyph(g, color, "文", cx, cy, size);
    }

    /// <summary>大写字母 A。</summary>
    private static void DrawAGlyph(Graphics g, Color color, float cx, float cy, float size)
    {
        DrawGlyph(g, color, "A", cx, cy, size);
    }

    /// <summary>
    /// 可以安全使用的字体族名（中英文名都列上）。
    /// 黑体/宋体/仿宋/楷体/隶书属于「版权无法追溯或已过保护期，任何场合使用均不受限制」；
    /// 微软雅黑、苹方**绝不能进这个集合**（方正 / 汉仪版权，商用要授权）。
    /// </summary>
    private static readonly HashSet<string> SafeFamilies = new(StringComparer.OrdinalIgnoreCase)
    {
        "SimHei", "黑体",
        "SimSun", "宋体", "新宋体", "NSimSun",
        "FangSong", "仿宋",
        "KaiTi", "楷体",
        "LiSu", "隶书",
    };

    /// <summary>
    /// 按优先级尝试的安全字体名。中英文各写一份 ——
    /// 中文系统上 `new Font("SimHei")` 返回的 Family 名是「黑体」，只认英文名会全部撞空。
    /// </summary>
    private static readonly string[] SafeFontCandidates =
    {
        "SimHei", "黑体", "SimSun", "宋体", "FangSong", "仿宋",
    };

    private static void DrawGlyph(Graphics g, Color color, string text,
                                  float cx, float cy, float size)
    {
        var oldHint = g.TextRenderingHint;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;

        try
        {
            using (var brush = new SolidBrush(color))
            using (var fmt = new StringFormat
                   {
                       Alignment = StringAlignment.Center,
                       LineAlignment = StringAlignment.Center,
                       FormatFlags = StringFormatFlags.NoClip,
                   })
            {
                var box = new RectangleF(cx - size, cy - size, size * 2, size * 2);

                foreach (var name in SafeFontCandidates)
                {
                    try
                    {
                        using var font = new Font(name, size, FontStyle.Bold, GraphicsUnit.Pixel);

                        // 关键：中文系统上 `new Font("SimHei")` 返回的 Family 名是「黑体」；
                        // 字体不存在时 GDI+ 还会悄悄换成 Microsoft Sans Serif。
                        // 所以必须拿**实际 Family 名**比对安全集合 ——
                        // 只认英文名会全部撞空（白白走手绘兜底），不比对又可能用到有版权的字体。
                        if (!SafeFamilies.Contains(font.FontFamily.Name)) continue;

                        g.DrawString(text, font, brush, box, fmt);
                        return;
                    }
                    catch
                    {
                        // 试下一个
                    }
                }

                // 一个安全字体都没有 → 手绘骨架兜底，绝不回落到有版权的字体
                DrawGlyphFallback(g, color, text, cx, cy, size);
            }
        }
        finally
        {
            g.TextRenderingHint = oldHint;
        }
    }

    /// <summary>字体缺失时的几何兜底（不好看，但绝不会涉及版权）。</summary>
    private static void DrawGlyphFallback(Graphics g, Color color, string text,
                                          float cx, float cy, float size)
    {
        using var pen = new Pen(color, Math.Max(1.4f, size * 0.18f))
        {
            LineJoin = LineJoin.Round,
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
        };
        float s = size * 0.62f;

        if (text == "A")
        {
            g.DrawLines(pen, new[]
            {
                new PointF(cx - s, cy + s),
                new PointF(cx, cy - s),
                new PointF(cx + s, cy + s),
            });
            g.DrawLine(pen, cx - s * 0.52f, cy + s * 0.26f, cx + s * 0.52f, cy + s * 0.26f);
        }
        else
        {
            // 「文」：点横撇捺
            g.DrawLine(pen, cx - s * 0.14f, cy - s, cx + s * 0.16f, cy - s * 0.58f);
            g.DrawLine(pen, cx - s, cy - s * 0.42f, cx + s, cy - s * 0.42f);
            g.DrawLine(pen, cx + s * 0.70f, cy - s * 0.34f, cx - s * 0.66f, cy + s);
            g.DrawLine(pen, cx - s * 0.42f, cy + s * 0.12f, cx + s * 0.70f, cy + s);
        }
    }

    /// <summary>
    /// 画箭头：线 + 顺着线方向的 V 形箭头头。
    /// 头必须按 atan2 算出来 —— 写死成横平竖直的 L 形，遇到斜线就成歪箭头，一眼看不出来是箭头。
    /// </summary>
    private static void DrawArrow(Graphics g, Pen pen, PointF from, PointF to, float headLen, float spread)
    {
        g.DrawLine(pen, from, to);

        double angle = Math.Atan2(to.Y - from.Y, to.X - from.X);
        var wing1 = new PointF(
            to.X - (float)Math.Cos(angle - spread) * headLen,
            to.Y - (float)Math.Sin(angle - spread) * headLen);
        var wing2 = new PointF(
            to.X - (float)Math.Cos(angle + spread) * headLen,
            to.Y - (float)Math.Sin(angle + spread) * headLen);

        g.DrawLines(pen, new[] { wing1, to, wing2 });
    }

    /// <summary>撤销/重做共用：一段四分之一圆弧 + 一个三角箭头。</summary>
    private static void DrawUndoArrow(Graphics g, Pen pen, bool mirrored)    {
        var state = g.Save();
        try
        {
            if (mirrored)
            {
                // 关于 x=12 镜像
                g.TranslateTransform(24f, 0f);
                g.ScaleTransform(-1f, 1f);
            }

            // 水平段
            g.DrawLine(pen, 8f, 7.5f, 16f, 7.5f);
            // 圆角段：圆心(16,11.5) r=4，从正上方顺时针扫到正下方
            g.DrawArc(pen, 12f, 7.5f, 8f, 8f, 270f, 180f);
            // 收尾小横段
            g.DrawLine(pen, 16f, 15.5f, 15f, 15.5f);
            // 箭头
            g.DrawLines(pen, new[] { new PointF(10.5f, 5f), new PointF(8f, 7.5f), new PointF(10.5f, 10f) });
        }
        finally
        {
            g.Restore(state);
        }
    }
}

public sealed class ToolButtonDef
{
    public ToolId Id { get; init; }
    public Rectangle Rect { get; init; }
    public bool SepBefore { get; init; }
}

/// <summary>
/// 工具条布局与绘制。全部尺寸按逻辑像素（物理像素 1:1，因为本程序进程级 PerMonitorV2 且窗口用 SetWindowPos 定物理矩形）。
/// 尺寸规格来自设计稿 10.2，跟微信截图摆一起应当看不出区别。
/// </summary>
public sealed class ToolbarLayout
{
    // 尺寸对齐微信 2026 版工具条（从截图逐像素量出来的）：
    //   条高 60 ｜ 按钮中心距 60 ｜ 组间中心距 81（多 21）｜ 图标约 24~26
    public const int Height = 60;
    public const int ButtonSize = 44;
    public const int DoneButtonWidth = 44;
    public const int Gap = 16;              // ButtonSize + Gap = 60 = 微信的按钮中心距
    public const int PaddingX = 8;
    public const int PaddingY = 8;          // ButtonSize + 2*PaddingY = Height
    public const int SepWidth = 1;
    public const int SepMargin = 10;        // 组间 = 60 + (SepMargin*2 + SepWidth) = 81
    public const int CornerRadius = 12;

    /// <summary>按钮里图标实际绘制的大小（44 的按钮里居中画 26，微信图标约 24）。</summary>
    public const int IconSize = 26;

    /// <summary>分隔线高度（比按钮矮一截，不顶到上下边）。</summary>
    public const int SepHeight = 24;

    /// <summary>最左侧抓取条宽度：按住可拖动整个工具条（Snipaste 同款交互）。</summary>
    public const int GripWidth = 18;

    // 白色微信款配色（参考微信截图 2026 版工具条：白底描边图标、红叉绿勾、浅灰分隔线）
    public static readonly Color BackColor = Color.FromArgb(255, 255, 255, 255);
    public static readonly Color BorderColor = Color.FromArgb(255, 229, 229, 232);
    public static readonly Color ShadowColor = Color.FromArgb(55, 0, 0, 0);
    public static readonly Color IconColor = Color.FromArgb(255, 62, 62, 64);
    public static readonly Color IconMuted = Color.FromArgb(255, 200, 201, 204);
    public static readonly Color HoverBack = Color.FromArgb(255, 240, 241, 243);
    public static readonly Color ActiveBack = Color.FromArgb(255, 7, 193, 96);
    public static readonly Color DoneIconColor = Color.FromArgb(255, 7, 193, 96);
    public static readonly Color CancelIconColor = Color.FromArgb(255, 250, 81, 81);
    public static readonly Color GripDotColor = Color.FromArgb(255, 184, 187, 192);
    public static readonly Color SepColor = Color.FromArgb(255, 224, 224, 226);

    private static readonly (ToolId id, bool sepBefore)[] Sequence =
    {
        (ToolId.Rect, false),
        (ToolId.Ellipse, false),
        (ToolId.Arrow, false),
        (ToolId.Pen, false),
        (ToolId.Mosaic, false),
        (ToolId.Text, false),
        (ToolId.Number, false),
        (ToolId.Ocr, true),
        (ToolId.Translate, false),
        (ToolId.Pin, true),
        (ToolId.SaveAs, false),
        (ToolId.Save, false),
        (ToolId.Copy, false),
        (ToolId.Picker, false),
        // 撤销/重做挪到最右（用户指定：取消的左边、另存的右边）—— 编辑历史放在
        // 最靠近「取消/完成」的位置，和左侧的「画什么」拉开一段距离，不容易误点。
        (ToolId.Undo, true),
        (ToolId.Redo, false),
        (ToolId.Cancel, true),
        (ToolId.Done, false),
    };

    public List<ToolButtonDef> Buttons { get; } = new();

    public int Width { get; private set; }

    /// <summary>
    /// visible 为 null = 全部显示；否则只渲染集合里的按钮。
    /// 「取消」「完成」永远保留（没有它们截图流程就走不完）。
    /// 被隐藏按钮的分隔线标记会顺延到下一个可见按钮，分隔线才不会丢。
    /// </summary>
    public ToolbarLayout(HashSet<ToolId>? visible = null)
    {
        int x = GripWidth + PaddingX;   // 最左侧留给抓取条
        bool pendingSep = false;

        foreach (var (id, sepBefore) in Sequence)
        {
            if (sepBefore) pendingSep = true;

            bool keep = visible is null
                        || id is ToolId.Cancel or ToolId.Done
                        || visible.Contains(id);
            if (!keep) continue;

            if (pendingSep) x += SepMargin * 2 + SepWidth;

            int w = id == ToolId.Done ? DoneButtonWidth : ButtonSize;
            Buttons.Add(new ToolButtonDef
            {
                Id = id,
                SepBefore = pendingSep,
                Rect = new Rectangle(x, PaddingY, w, ButtonSize),
            });
            x += w + Gap;
            pendingSep = false;
        }

        // 末位多算了一个 Gap
        Width = x - Gap + PaddingX;
    }

    public ToolId HitTest(Point p, Point origin)
    {
        var local = new Point(p.X - origin.X, p.Y - origin.Y);
        if (local.X < 0 || local.Y < 0 || local.X > Width || local.Y > Height) return ToolId.None;
        if (local.X < GripWidth) return ToolId.None;    // 抓取条不是工具
        foreach (var b in Buttons)
        {
            if (b.Rect.Contains(local)) return b.Id;
        }
        return ToolId.None;
    }

    /// <summary>是否点在左侧抓取条上（按住拖动整个工具条）。</summary>
    public bool IsGripHit(Point p, Point origin)
    {
        var local = new Point(p.X - origin.X, p.Y - origin.Y);
        return local.X >= 0 && local.X < GripWidth && local.Y >= 0 && local.Y < Height;
    }

    public bool IsSeparatorBefore(ToolId id)
    {
        foreach (var b in Buttons)
            if (b.Id == id) return b.SepBefore;
        return false;
    }

    /// <summary>按钮相对工具条左上角的矩形（画悬浮提示用）。</summary>
    public Rectangle GetButtonBounds(ToolId id)
    {
        foreach (var b in Buttons)
            if (b.Id == id) return b.Rect;
        return Rectangle.Empty;
    }

    /// <summary>悬浮提示文案。语气跟微信一致：直接说这是什么，后面跟快捷键。</summary>
    public static string GetLabel(ToolId id) => id switch
    {
        ToolId.Rect => "矩形标注  R",
        ToolId.Ellipse => "椭圆标注  O",
        ToolId.Arrow => "箭头标注  A",
        ToolId.Pen => "画笔  P",
        ToolId.Mosaic => "马赛克  M",
        ToolId.Text => "文字标注  T",
        ToolId.Number => "序号标注  N",
        ToolId.Undo => "撤销  Ctrl+Z",
        ToolId.Redo => "重做  Ctrl+Y",
        ToolId.Ocr => "提取文字  Ctrl+D",
        ToolId.Translate => "识别并翻译  Ctrl+T",
        ToolId.Pin => "固定到屏幕  Ctrl+P",
        ToolId.SaveAs => "另存为  Ctrl+S",
        ToolId.Save => "保存到默认目录",
        ToolId.Copy => "复制到剪贴板  Ctrl+C",
        ToolId.Picker => "取色并复制色值",
        ToolId.Cancel => "取消  Esc",
        ToolId.Done => "完成：复制 + 存盘  Enter",
        _ => "",
    };

    public void Draw(Graphics g, Point origin, ToolId hover, ToolId active, bool canUndo, bool canRedo, Color? doneColor = null)
    {
        var state = g.Save();
        try
        {
            g.TranslateTransform(origin.X, origin.Y);
            g.SmoothingMode = SmoothingMode.AntiAlias;

            var outer = new Rectangle(0, 0, Width, Height);

            // 投影：白底工具条要有淡淡的落影才贴得住亮背景
            using (var shadowPath = RoundedRect(new Rectangle(0, 2, Width, Height), CornerRadius))
            using (var shadow = new SolidBrush(ShadowColor))
                g.FillPath(shadow, shadowPath);

            using (var path = RoundedRect(outer, CornerRadius))
            using (var back = new SolidBrush(BackColor))
            using (var border = new Pen(BorderColor, 1f))
            {
                g.FillPath(back, path);
                g.DrawPath(border, path);
            }

            // 最左抓取条：2×3 圆点，按住拖动整个工具条
            int dotGapX = 4, dotGapY = 6;
            int gripW = 2, gripH = 2;
            int dotsX = (GripWidth - dotGapX - gripW) / 2;
            int dotsY = (Height - 2 * dotGapY - gripH) / 2;
            using (var dot = new SolidBrush(GripDotColor))
            {
                for (int row = 0; row < 3; row++)
                    for (int col = 0; col < 2; col++)
                        g.FillEllipse(dot,
                            dotsX + col * dotGapX, dotsY + row * dotGapY, gripW, gripH);
            }

            // 分隔线（在按钮之前画，避免盖住）
            foreach (var b in Buttons)
            {
                if (!b.SepBefore) continue;
                int sx = b.Rect.X - Gap / 2 - SepMargin - SepWidth / 2;
                using var sp = new Pen(SepColor, SepWidth);
                g.DrawLine(sp, sx, (Height - SepHeight) / 2f, sx, (Height + SepHeight) / 2f);
            }

            foreach (var b in Buttons)
            {
                bool enabled = b.Id switch
                {
                    ToolId.Undo => canUndo,
                    ToolId.Redo => canRedo,
                    _ => true,
                };

                bool isActive = b.Id == active;
                bool isDone = b.Id == ToolId.Done;
                bool isHover = b.Id == hover && enabled;

                // 白底款：普通图标深灰、取消红、完成绿、激活绿底白图标
                Color iconColor = b.Id switch
                {
                    ToolId.Cancel => CancelIconColor,
                    ToolId.Done => DoneIconColor,
                    _ => enabled ? IconColor : IconMuted,
                };

                Color? backColor = null;
                if (isActive)
                    backColor = ActiveBack;
                else if (isHover)
                    backColor = HoverBack;

                var btnRect = b.Rect;
                btnRect.Inflate(-2, -2);

                if (backColor is not null)
                {
                    using var path = RoundedRect(btnRect, 6);
                    using var br = new SolidBrush(backColor.Value);
                    g.FillPath(br, path);
                }

                // 红叉绿勾线粗一点，白底上才压得住
                // 图标不撑满按钮：44 的热区里居中画 26（微信图标约 24，间距才显得开）
                var iconRect = new Rectangle(
                    b.Rect.X + (b.Rect.Width - IconSize) / 2,
                    b.Rect.Y + (b.Rect.Height - IconSize) / 2,
                    IconSize, IconSize);
                IconRenderer.Draw(g, b.Id, iconRect,
                    isActive && b.Id != ToolId.Cancel && b.Id != ToolId.Done ? Color.White : iconColor,
                    b.Id is ToolId.Cancel or ToolId.Done ? 2.3f : 2.0f);
            }
        }
        finally
        {
            g.Restore(state);
        }
    }

    public static GraphicsPath RoundedRect(Rectangle r, int radius)
    {
        var path = new GraphicsPath();
        int d = Math.Max(1, radius * 2);
        if (d > r.Width) d = r.Width;
        if (d > r.Height) d = r.Height;

        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}

