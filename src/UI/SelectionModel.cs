namespace Mq7.UI;

public enum GripKind
{
    None = 0,
    Left,
    Right,
    Top,
    Bottom,
    TopLeft,
    TopRight,
    BottomLeft,
    BottomRight,
    Inside,
}

/// <summary>
/// 选区几何。所有坐标都是「冻结层客户区坐标」= 物理像素，原点在虚拟屏幕左上角。
/// 这里只算几何，不持有拖拽状态 —— 拖拽状态在 OverlayForm 里。
/// </summary>
public sealed class SelectionModel
{
    public Rectangle Rect { get; set; } = Rectangle.Empty;

    public bool HasSelection => Rect.Width >= 2 && Rect.Height >= 2;

    public void Clear() => Rect = Rectangle.Empty;

    /// <summary>命中测试。grip 建议 8*scale，太小不好点，太大会吃掉内部拖动区。</summary>
    public GripKind HitTest(Point p, int grip)
    {
        if (!HasSelection) return GripKind.None;

        // 手柄优先于内部：离边不超过 grip 就认为是手柄
        bool nearL = Math.Abs(p.X - Rect.Left) <= grip;
        bool nearR = Math.Abs(p.X - Rect.Right) <= grip;
        bool nearT = Math.Abs(p.Y - Rect.Top) <= grip;
        bool nearB = Math.Abs(p.Y - Rect.Bottom) <= grip;

        bool inX = p.X >= Rect.Left - grip && p.X <= Rect.Right + grip;
        bool inY = p.Y >= Rect.Top - grip && p.Y <= Rect.Bottom + grip;

        if (nearL && nearT) return GripKind.TopLeft;
        if (nearR && nearT) return GripKind.TopRight;
        if (nearL && nearB) return GripKind.BottomLeft;
        if (nearR && nearB) return GripKind.BottomRight;
        if (nearL && inY) return GripKind.Left;
        if (nearR && inY) return GripKind.Right;
        if (nearT && inX) return GripKind.Top;
        if (nearB && inX) return GripKind.Bottom;

        if (Rect.Contains(p)) return GripKind.Inside;
        return GripKind.None;
    }

    /// <summary>
    /// 从 anchor 拖到 current 得到矩形。
    /// square=true（Shift）时锁 1:1，以主轴长度为准。
    /// </summary>
    public static Rectangle RectFromDrag(Point anchor, Point current, bool square)
    {
        int x1 = anchor.X, y1 = anchor.Y, x2 = current.X, y2 = current.Y;

        if (square)
        {
            int dx = x2 - x1;
            int dy = y2 - y1;
            int side = Math.Max(Math.Abs(dx), Math.Abs(dy));
            x2 = x1 + (dx < 0 ? -side : side);
            y2 = y1 + (dy < 0 ? -side : side);
        }

        int left = Math.Min(x1, x2);
        int top = Math.Min(y1, y2);
        int w = Math.Abs(x2 - x1);
        int h = Math.Abs(y2 - y1);
        return new Rectangle(left, top, w, h);
    }

    /// <summary>
    /// 拖某个手柄改大小。fixedCorner 是对角锚点（拖动过程中不动的那一点）。
    /// </summary>
    public static Rectangle ResizeFrom(GripKind grip, Rectangle original, Point fixedCorner, Point current, bool square)
    {
        int l = original.Left, t = original.Top, r = original.Right, b = original.Bottom;

        switch (grip)
        {
            case GripKind.Left: l = current.X; break;
            case GripKind.Right: r = current.X; break;
            case GripKind.Top: t = current.Y; break;
            case GripKind.Bottom: b = current.Y; break;
            case GripKind.TopLeft: l = current.X; t = current.Y; break;
            case GripKind.TopRight: r = current.X; t = current.Y; break;
            case GripKind.BottomLeft: l = current.X; b = current.Y; break;
            case GripKind.BottomRight: r = current.X; b = current.Y; break;
            default: return original;
        }

        var res = Rectangle.FromLTRB(Math.Min(l, r), Math.Min(t, b), Math.Max(l, r), Math.Max(t, b));

        if (square && res.Width > 0 && res.Height > 0)
        {
            int side = Math.Max(res.Width, res.Height);
            // 让变化的那条边决定大小，锚点那一侧保持不动
            int nl = fixedCorner.X <= res.Left ? res.Left : res.Right - side;
            int nt = fixedCorner.Y <= res.Top ? res.Top : res.Bottom - side;
            res = new Rectangle(nl, nt, side, side);
        }

        return res;
    }

    /// <summary>夹到允许范围内（虚拟屏幕）。</summary>
    public static Rectangle Clamp(Rectangle r, Rectangle limit)
    {
        if (r.Width <= 0 || r.Height <= 0) return Rectangle.Empty;

        int l = Math.Max(r.Left, limit.Left);
        int t = Math.Max(r.Top, limit.Top);
        int rr = Math.Min(r.Right, limit.Right);
        int bb = Math.Min(r.Bottom, limit.Bottom);

        if (rr <= l || bb <= t) return Rectangle.Empty;
        return Rectangle.FromLTRB(l, t, rr, bb);
    }
}
