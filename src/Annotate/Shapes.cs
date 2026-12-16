using System.Drawing.Drawing2D;

namespace Mq7.Annotate;

public enum ShapeKind
{
    Rect,
    Ellipse,
    Arrow,
    Pen,
    Mosaic,
    Text,
    Number,
}

/// <summary>标注上的可拖动控制点。矩形类 8 个（四角 + 四边中点），箭头只有两端。</summary>
public enum ShapeHandle
{
    None,
    TopLeft,
    Top,
    TopRight,
    Right,
    BottomRight,
    Bottom,
    BottomLeft,
    Left,
    /// <summary>箭头起点。</summary>
    ArrowStart,
    /// <summary>箭头终点（箭头尖）。</summary>
    ArrowEnd,
}

/// <summary>
/// 标注对象。坐标一律是「选区局部坐标」（物理像素，原点＝选区左上角）。
/// 预览和烘图用同一套 Draw 调用：只要在 Graphics 上先做一次 Translate(-sel.Left, -sel.Top)，
/// 两边就完全一致 —— 这样不会出现「预览位置对、导出位置偏」。
///
/// 编辑能力：选中后可整体拖动，拖控制点改大小/方向。
/// 所有坐标操作都在局部坐标系里，互不干扰。
/// </summary>
public abstract class Shape
{
    public ShapeKind Kind { get; protected init; }

    /// <summary>标注主色。默认微信红。</summary>
    public Color Color { get; set; } = Color.FromArgb(255, 228, 30, 38);

    public float Width { get; set; } = 3f;

    /// <summary>
    /// 空心/实心。只有矩形、椭圆、序号支持（其它形状忽略赋值，恒为 false）。
    /// 放在基类是为了样式条和填充切换不用按类型分叉。
    /// </summary>
    public virtual bool IsFilled { get => false; set { } }

    public abstract RectangleF Bounds { get; }

    public abstract void Draw(Graphics g, Bitmap? source, Rectangle selectionOrigin);

    public abstract bool HitTest(PointF p, float tolerance);

    /// <summary>整体平移（局部坐标增量）。</summary>
    public abstract void Move(float dx, float dy);

    /// <summary>当前控制的控制点位置（用于画手柄 + 命中判定）。</summary>
    public abstract (ShapeHandle Kind, PointF Pos)[] Handles();

    /// <summary>把某个控制点拖到新位置。</summary>
    public abstract void DragHandle(ShapeHandle handle, PointF to);

    /// <summary>深拷贝（编辑前的快照，用于撤销）。</summary>
    public abstract Shape Clone();

    /// <summary>命中控制点：取距离容差内最近的一个。</summary>
    public ShapeHandle HitHandle(PointF p, float tolerance)
    {
        var best = ShapeHandle.None;
        float bestDist = tolerance;
        foreach (var (kind, pos) in Handles())
        {
            float dx = p.X - pos.X, dy = p.Y - pos.Y;
            float d = MathF.Sqrt(dx * dx + dy * dy);
            if (d <= bestDist)
            {
                bestDist = d;
                best = kind;
            }
        }
        return best;
    }

    protected Pen MakePen()
    {
        return new Pen(Color, Width)
        {
            LineJoin = LineJoin.Round,
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
        };
    }

    /// <summary>八个控制点的位置（矩形类形状共用）。</summary>
    protected static (ShapeHandle, PointF)[] RectHandles(RectangleF r)
    {
        float cx = r.X + r.Width / 2f;
        float cy = r.Y + r.Height / 2f;
        return new[]
        {
            (ShapeHandle.TopLeft,     new PointF(r.Left, r.Top)),
            (ShapeHandle.Top,         new PointF(cx, r.Top)),
            (ShapeHandle.TopRight,    new PointF(r.Right, r.Top)),
            (ShapeHandle.Right,       new PointF(r.Right, cy)),
            (ShapeHandle.BottomRight, new PointF(r.Right, r.Bottom)),
            (ShapeHandle.Bottom,      new PointF(cx, r.Bottom)),
            (ShapeHandle.BottomLeft,  new PointF(r.Left, r.Bottom)),
            (ShapeHandle.Left,        new PointF(r.Left, cy)),
        };
    }

    /// <summary>把矩形按控制点拖到新位置；拖过头会翻转而不是变成负宽高。</summary>
    protected static RectangleF ResizeRect(RectangleF r, ShapeHandle handle, PointF to)
    {
        float l = r.Left, t = r.Top, rt = r.Right, b = r.Bottom;

        switch (handle)
        {
            case ShapeHandle.TopLeft: l = to.X; t = to.Y; break;
            case ShapeHandle.Top: t = to.Y; break;
            case ShapeHandle.TopRight: rt = to.X; t = to.Y; break;
            case ShapeHandle.Right: rt = to.X; break;
            case ShapeHandle.BottomRight: rt = to.X; b = to.Y; break;
            case ShapeHandle.Bottom: b = to.Y; break;
            case ShapeHandle.BottomLeft: l = to.X; b = to.Y; break;
            case ShapeHandle.Left: l = to.X; break;
            default: return r;
        }

        return RectangleF.FromLTRB(
            Math.Min(l, rt), Math.Min(t, b),
            Math.Max(l, rt), Math.Max(t, b));
    }
}

public sealed class RectShape : Shape
{
    public RectShape()
    {
        Kind = ShapeKind.Rect;
    }

    public RectangleF Rect { get; set; }

    public bool IsEllipse { get; init; }

    /// <summary>实心填充（纯色盖住内容）。绘制中选样式，或选中已有图形后切换，均可撤销。</summary>
    public override bool IsFilled { get; set; }

    public override RectangleF Bounds => Rect;

    public override void Draw(Graphics g, Bitmap? source, Rectangle selectionOrigin)
    {
        var old = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;

        if (IsFilled)
        {
            using var brush = new SolidBrush(Color);
            if (IsEllipse) g.FillEllipse(brush, Rect);
            else g.FillRectangle(brush, Rect);
        }
        else
        {
            using var pen = MakePen();
            if (IsEllipse) g.DrawEllipse(pen, Rect);
            else g.DrawRectangle(pen, Rect.X, Rect.Y, Rect.Width, Rect.Height);
        }

        g.SmoothingMode = old;
    }

    public override bool HitTest(PointF p, float tolerance)
    {
        if (IsEllipse)
        {
            float cx = Rect.X + Rect.Width / 2f;
            float cy = Rect.Y + Rect.Height / 2f;
            float rx = Math.Max(1f, Rect.Width / 2f);
            float ry = Math.Max(1f, Rect.Height / 2f);
            float nx = (p.X - cx) / rx;
            float ny = (p.Y - cy) / ry;
            float d = nx * nx + ny * ny;
            float inner = Math.Max(0f, 1f - (tolerance * 2f / Math.Max(rx, ry)));
            return d <= 1.0f && d >= inner * inner;
        }

        var outer = RectangleF.Inflate(Rect, tolerance, tolerance);
        if (!outer.Contains(p)) return false;
        var innerRect = RectangleF.Inflate(Rect, -tolerance - Width, -tolerance - Width);
        return innerRect.Width <= 0 || innerRect.Height <= 0 || !innerRect.Contains(p);
    }

    public override void Move(float dx, float dy)
        => Rect = new RectangleF(Rect.X + dx, Rect.Y + dy, Rect.Width, Rect.Height);

    public override (ShapeHandle, PointF)[] Handles() => RectHandles(Rect);

    public override void DragHandle(ShapeHandle handle, PointF to) => Rect = ResizeRect(Rect, handle, to);

    public override Shape Clone() => new RectShape
    {
        Rect = Rect, IsEllipse = IsEllipse, IsFilled = IsFilled, Color = Color, Width = Width,
    };
}

public sealed class ArrowShape : Shape
{
    public ArrowShape()
    {
        Kind = ShapeKind.Arrow;
    }

    public PointF Start { get; set; }

    public PointF End { get; set; }

    public override RectangleF Bounds
    {
        get
        {
            float l = Math.Min(Start.X, End.X);
            float t = Math.Min(Start.Y, End.Y);
            return new RectangleF(l, t, Math.Abs(End.X - Start.X), Math.Abs(End.Y - Start.Y));
        }
    }

    /// <summary>
    /// 微信同款箭头：**尾端尖、往头越粗的楔形杆 + 正三角形箭头**（不是一根等宽线 + 三角）。
    /// 尺寸从微信截图逐像素量出来（默认线宽 3.5 时）：头长约 39（≈11×线宽）、头底宽约 25（≈0.65×头长）、
    /// 杆根粗约 10（≈2.9×线宽）、尾端几乎是一个点。头不跟箭头长短缩放，只按线宽定；
    /// 箭头短到放不下时再按长度的一半收。
    /// </summary>
    public override void Draw(Graphics g, Bitmap? source, Rectangle selectionOrigin)
    {
        var old = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;

        double len = Math.Sqrt(Math.Pow(End.X - Start.X, 2) + Math.Pow(End.Y - Start.Y, 2));
        if (len < 2)
        {
            g.SmoothingMode = old;
            return;
        }

        float angle = (float)Math.Atan2(End.Y - Start.Y, End.X - Start.X);
        float dx = (float)Math.Cos(angle), dy = (float)Math.Sin(angle);
        float nx = -dy, ny = dx;   // 垂直于轴

        float headLen = Math.Min(Width * 11f, (float)len * 0.5f);
        float headHalf = headLen * 0.325f;                   // 底宽 ≈ 0.65 × 头长
        float shaftHalf = Math.Min(Width * 1.45f, headHalf * 0.85f);
        float tailHalf = Math.Min(Width * 0.25f, shaftHalf * 0.5f);

        // 杆的末端压进三角底一点点，避免抗锯齿在接口处露缝
        float baseT = (float)len - headLen + 0.6f;
        float bx = Start.X + dx * baseT;
        float by = Start.Y + dy * baseT;

        using var brush = new SolidBrush(Color);

        // 楔形杆：尾部细、越往头越宽
        g.FillPolygon(brush, new[]
        {
            new PointF(Start.X + nx * tailHalf, Start.Y + ny * tailHalf),
            new PointF(bx + nx * shaftHalf, by + ny * shaftHalf),
            new PointF(bx - nx * shaftHalf, by - ny * shaftHalf),
            new PointF(Start.X - nx * tailHalf, Start.Y - ny * tailHalf),
        });

        // 正三角形头
        g.FillPolygon(brush, new[]
        {
            new PointF(End.X, End.Y),
            new PointF(bx + nx * headHalf, by + ny * headHalf),
            new PointF(bx - nx * headHalf, by - ny * headHalf),
        });

        g.SmoothingMode = old;
    }

    public override bool HitTest(PointF p, float tolerance)
    {
        return DistanceToSegment(p, Start, End) <= tolerance + Width;
    }

    public override void Move(float dx, float dy)
    {
        Start = new PointF(Start.X + dx, Start.Y + dy);
        End = new PointF(End.X + dx, End.Y + dy);
    }

    public override (ShapeHandle, PointF)[] Handles() => new[]
    {
        (ShapeHandle.ArrowStart, Start),
        (ShapeHandle.ArrowEnd, End),
    };

    public override void DragHandle(ShapeHandle handle, PointF to)
    {
        if (handle == ShapeHandle.ArrowStart) Start = to;
        else if (handle == ShapeHandle.ArrowEnd) End = to;
    }

    public override Shape Clone() => new ArrowShape
    {
        Start = Start, End = End, Color = Color, Width = Width,
    };

    private static float DistanceToSegment(PointF p, PointF a, PointF b)
    {
        float dx = b.X - a.X, dy = b.Y - a.Y;
        float lenSq = dx * dx + dy * dy;
        if (lenSq <= 0.0001f) return Dist(p, a);
        float t = ((p.X - a.X) * dx + (p.Y - a.Y) * dy) / lenSq;
        t = Math.Clamp(t, 0f, 1f);
        return Dist(p, new PointF(a.X + t * dx, a.Y + t * dy));
    }

    private static float Dist(PointF a, PointF b)
    {
        float dx = a.X - b.X, dy = a.Y - b.Y;
        return (float)Math.Sqrt(dx * dx + dy * dy);
    }
}

public sealed class PenShape : Shape
{
    public PenShape()
    {
        Kind = ShapeKind.Pen;
    }

    public List<PointF> Points { get; } = new();

    public override RectangleF Bounds
    {
        get
        {
            if (Points.Count == 0) return RectangleF.Empty;
            float minX = float.MaxValue, minY = float.MaxValue;
            float maxX = float.MinValue, maxY = float.MinValue;
            foreach (var p in Points)
            {
                if (p.X < minX) minX = p.X;
                if (p.Y < minY) minY = p.Y;
                if (p.X > maxX) maxX = p.X;
                if (p.Y > maxY) maxY = p.Y;
            }
            return RectangleF.FromLTRB(minX, minY, maxX, maxY);
        }
    }

    public override void Draw(Graphics g, Bitmap? source, Rectangle selectionOrigin)
    {
        if (Points.Count < 2) return;
        var old = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var pen = MakePen();
        g.DrawLines(pen, Points.ToArray());
        g.SmoothingMode = old;
    }

    public override bool HitTest(PointF p, float tolerance)
    {
        for (int i = 1; i < Points.Count; i++)
        {
            if (ArrowShapeDistance(p, Points[i - 1], Points[i]) <= tolerance + Width) return true;
        }
        return false;
    }

    public override void Move(float dx, float dy)
    {
        for (int i = 0; i < Points.Count; i++)
            Points[i] = new PointF(Points[i].X + dx, Points[i].Y + dy);
    }

    public override (ShapeHandle, PointF)[] Handles() => RectHandles(Bounds);

    /// <summary>画笔按控制点缩放：按比例把每个采样点映射到新矩形（保持笔画形状）。</summary>
    public override void DragHandle(ShapeHandle handle, PointF to)
    {
        var b = Bounds;
        if (b.Width < 1 || b.Height < 1) return;
        var target = ResizeRect(b, handle, to);
        if (target.Width < 2 || target.Height < 2) return;

        float sx = target.Width / b.Width;
        float sy = target.Height / b.Height;
        for (int i = 0; i < Points.Count; i++)
        {
            Points[i] = new PointF(
                target.X + (Points[i].X - b.X) * sx,
                target.Y + (Points[i].Y - b.Y) * sy);
        }
    }

    public override Shape Clone()
    {
        var c = new PenShape { Color = Color, Width = Width };
        c.Points.AddRange(Points);
        return c;
    }

    private static float ArrowShapeDistance(PointF p, PointF a, PointF b)
    {
        float dx = b.X - a.X, dy = b.Y - a.Y;
        float lenSq = dx * dx + dy * dy;
        if (lenSq <= 0.0001f) return MathF.Sqrt((p.X - a.X) * (p.X - a.X) + (p.Y - a.Y) * (p.Y - a.Y));
        float t = Math.Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy) / lenSq, 0f, 1f);
        float cx = a.X + t * dx, cy = a.Y + t * dy;
        return MathF.Sqrt((p.X - cx) * (p.X - cx) + (p.Y - cy) * (p.Y - cy));
    }
}

public sealed class MosaicShape : Shape
{
    public MosaicShape()
    {
        Kind = ShapeKind.Mosaic;
    }

    public RectangleF Rect { get; set; }

    public int BlockSize { get; set; } = 14;

    public override RectangleF Bounds => Rect;

    /// <summary>
    /// 必须从**原图**采样再放回，不能从已模糊的层采样 —— 否则糊成一片灰。
    /// 两次缩放都用 NearestNeighbor，才保得住方块感。
    /// </summary>
    public override void Draw(Graphics g, Bitmap? source, Rectangle selectionOrigin)
    {
        var dest = Rectangle.Round(Rect);
        if (dest.Width < 2 || dest.Height < 2) return;

        if (source is null)
        {
            // 没有原图就退化成灰色方块，至少遮得住
            using var b = new SolidBrush(Color.FromArgb(210, 90, 90, 90));
            g.FillRectangle(b, dest);
            return;
        }

        // 局部坐标 → 原图坐标
        var srcRect = new Rectangle(
            dest.X + selectionOrigin.X,
            dest.Y + selectionOrigin.Y,
            dest.Width,
            dest.Height);

        // 夹到原图范围内
        srcRect.Intersect(new Rectangle(0, 0, source.Width, source.Height));
        if (srcRect.Width < 2 || srcRect.Height < 2) return;

        int block = Math.Max(2, BlockSize);
        int bw = Math.Max(1, srcRect.Width / block);
        int bh = Math.Max(1, srcRect.Height / block);

        var oldInterp = g.InterpolationMode;
        var oldPixel = g.PixelOffsetMode;

        using var small = new Bitmap(bw, bh, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
        using (var g2 = Graphics.FromImage(small))
        {
            g2.InterpolationMode = InterpolationMode.NearestNeighbor;
            g2.PixelOffsetMode = PixelOffsetMode.Half;
            g2.DrawImage(source, new Rectangle(0, 0, bw, bh), srcRect, GraphicsUnit.Pixel);
        }

        g.InterpolationMode = InterpolationMode.NearestNeighbor;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        g.DrawImage(small, dest);
        g.InterpolationMode = oldInterp;
        g.PixelOffsetMode = oldPixel;
    }

    public override bool HitTest(PointF p, float tolerance) => Rect.Contains(p);

    public override void Move(float dx, float dy)
        => Rect = new RectangleF(Rect.X + dx, Rect.Y + dy, Rect.Width, Rect.Height);

    public override (ShapeHandle, PointF)[] Handles() => RectHandles(Rect);

    public override void DragHandle(ShapeHandle handle, PointF to) => Rect = ResizeRect(Rect, handle, to);

    public override Shape Clone() => new MosaicShape
    {
        Rect = Rect, BlockSize = BlockSize, Color = Color, Width = Width,
    };
}

public sealed class TextShape : Shape
{    public TextShape()
    {
        Kind = ShapeKind.Text;
    }

    public PointF Origin { get; set; }

    public string Text { get; set; } = "";

    public float FontSize { get; set; } = 18f;

    public string FontFamily { get; set; } = "Microsoft YaHei";

    public override RectangleF Bounds
    {
        get
        {
            var size = Measure();
            return new RectangleF(Origin.X, Origin.Y, size.Width, size.Height);
        }
    }

    private SizeF Measure()
    {
        if (string.IsNullOrEmpty(Text)) return SizeF.Empty;
        using var f = MakeFont();
        using var bmp = new Bitmap(1, 1);
        using var g = Graphics.FromImage(bmp);
        return g.MeasureString(Text, f);
    }

    private Font MakeFont()
    {
        try
        {
            return new Font(FontFamily, FontSize, FontStyle.Bold, GraphicsUnit.Pixel);
        }
        catch
        {
            return new Font("Microsoft YaHei", FontSize, FontStyle.Bold, GraphicsUnit.Pixel);
        }
    }

    public override void Draw(Graphics g, Bitmap? source, Rectangle selectionOrigin)
    {
        if (string.IsNullOrEmpty(Text)) return;
        var old = g.TextRenderingHint;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        using var f = MakeFont();
        using var brush = new SolidBrush(Color);
        g.DrawString(Text, f, brush, Origin);
        g.TextRenderingHint = old;
    }

    public override bool HitTest(PointF p, float tolerance)
    {
        var b = Bounds;
        return RectangleF.Inflate(b, tolerance, tolerance).Contains(p);
    }

    public override void Move(float dx, float dy)
        => Origin = new PointF(Origin.X + dx, Origin.Y + dy);

    public override (ShapeHandle, PointF)[] Handles() => RectHandles(Bounds);

    /// <summary>拖字体的控制点 = 改字号（按高度比例），同时保持左上角跟随。</summary>
    public override void DragHandle(ShapeHandle handle, PointF to)
    {
        var b = Bounds;
        if (b.Height < 2) return;
        var target = ResizeRect(b, handle, to);
        if (target.Height < 6 || target.Width < 4) return;

        float ratio = target.Height / b.Height;
        FontSize = Math.Clamp(FontSize * ratio, 8f, 400f);
        Origin = new PointF(target.X, target.Y);
    }

    public override Shape Clone() => new TextShape
    {
        Origin = Origin, Text = Text, FontSize = FontSize,
        FontFamily = FontFamily, Color = Color, Width = Width,
    };
}

/// <summary>
/// 序号标注：实心圆气泡 + 白色粗体数字，做步骤说明用。
/// 工具保持激活时每点一次自动递增（1、2、3…），复用通用编辑（选中/移动/缩放）。
/// 缩放按半径等比（控制点拖动改半径/字号，不变形）。
/// </summary>
public sealed class NumberShape : Shape
{
    public NumberShape()
    {
        Kind = ShapeKind.Number;
    }

    /// <summary>圆心（局部坐标）。</summary>
    public PointF Center { get; set; }

    /// <summary>序号，从 1 开始。</summary>
    public int Number { get; set; } = 1;

    /// <summary>圆的半径（像素）。</summary>
    public float Radius { get; set; } = 16f;

    public override bool IsFilled { get; set; } = true;   // 序号默认实心（空心是补充形态）

    public override RectangleF Bounds => new(
        Center.X - Radius, Center.Y - Radius, Radius * 2f, Radius * 2f);

    private Font MakeFont()
    {
        // 数字高度约占直径的 55%，看起来饱满
        float px = Math.Max(9f, Radius * 1.1f);
        return new Font("Microsoft YaHei", px, FontStyle.Bold, GraphicsUnit.Pixel);
    }

    public override void Draw(Graphics g, Bitmap? source, Rectangle selectionOrigin)
    {
        var old = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;

        var rect = new RectangleF(Center.X - Radius, Center.Y - Radius, Radius * 2f, Radius * 2f);

        // 实心：色块底 + 白边 + 白字；空心：描边圆 + 色字（白字在浅背景上会看不见）
        if (IsFilled)
        {
            using (var fill = new SolidBrush(Color))
                g.FillEllipse(fill, rect);
            using (var edge = new Pen(Color.FromArgb(200, 255, 255, 255), Math.Max(1.5f, Width * 0.5f)))
                g.DrawEllipse(edge, rect);
            string text = Number.ToString();
            using var f = MakeFont();
            using var white = new SolidBrush(Color.White);
            var size = g.MeasureString(text, f);
            g.DrawString(text, f, white,
                Center.X - size.Width / 2f + 1f,
                Center.Y - size.Height / 2f + 1f);
        }
        else
        {
            using (var pen = MakePen())
                g.DrawEllipse(pen, rect);
            string text = Number.ToString();
            using var f = MakeFont();
            using var ink = new SolidBrush(Color);
            var size = g.MeasureString(text, f);
            g.DrawString(text, f, ink,
                Center.X - size.Width / 2f,
                Center.Y - size.Height / 2f);
        }

        g.SmoothingMode = old;
    }

    public override bool HitTest(PointF p, float tolerance)
        => RectangleF.Inflate(Bounds, tolerance, tolerance).Contains(p);

    public override void Move(float dx, float dy)
        => Center = new PointF(Center.X + dx, Center.Y + dy);

    public override (ShapeHandle, PointF)[] Handles() => RectHandles(Bounds);

    /// <summary>缩放 = 按包围盒对角距离改半径，保持圆形不变形。</summary>
    public override void DragHandle(ShapeHandle handle, PointF to)
    {
        var b = Bounds;
        var target = ResizeRect(b, handle, to);
        float radius = Math.Min(target.Width, target.Height) / 2f;
        if (radius < 6f) return;
        Radius = radius;
        Center = new PointF(target.X + target.Width / 2f, target.Y + target.Height / 2f);
    }

    public override Shape Clone() => new NumberShape
    {
        Center = Center, Number = Number, Radius = Radius,
        Color = Color, Width = Width, IsFilled = IsFilled,
    };
}
