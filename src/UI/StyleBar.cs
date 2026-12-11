using System.Drawing.Drawing2D;

namespace Mq7.UI;

public enum StyleHitKind
{
    None = 0,
    Color,
    Width,
    /// <summary>空心/实心填充切换（矩形/椭圆/序号）。</summary>
    Fill,
}

public readonly record struct StyleHit(StyleHitKind Kind, int Index);

/// <summary>
/// 样式条：主工具条下方那根随当前工具变化的小条。
/// 主工具条选工具，样式条给这个工具的参数（颜色、线宽）。
/// 比「再点一次工具弹面板」好在：参数一直可见，不用靠记忆。
/// </summary>
public sealed class StyleBar
{
    public const int Height = 46;      // 跟着主工具条一起加高（52），两根条摆一起不成比例会显得歪
    public const int CornerRadius = 8;
    public const int SwatchSize = 22;
    public const int SwatchGap = 6;
    public const int PadX = 10;
    public const int SepMargin = 8;
    public const int WidthCell = 30;
    public const int CellHeight = 26;

    /// <summary>预设色板。深色工具条上用亮色才看得清。</summary>
    public static readonly Color[] Palette =
    {
        Color.FromArgb(255, 228, 30, 38),   // 红（默认）
        Color.FromArgb(255, 255, 149, 6),   // 橙
        Color.FromArgb(255, 255, 214, 10),  // 黄
        Color.FromArgb(255, 52, 199, 89),   // 绿
        Color.FromArgb(255, 50, 173, 230),  // 青
        Color.FromArgb(255, 10, 132, 255),  // 蓝
        Color.FromArgb(255, 175, 82, 222),  // 紫
        Color.FromArgb(255, 245, 245, 245), // 白
    };

    public static readonly float[] Widths = { 2f, 3.5f, 5.5f };

    private static readonly Color BackColor = Color.FromArgb(255, 44, 44, 42);
    private static readonly Color BorderColor = Color.FromArgb(255, 95, 94, 90);
    private static readonly Color SepColor = Color.FromArgb(255, 95, 94, 90);

    private readonly List<Rectangle> _swatches = new();
    private readonly List<Rectangle> _widthCells = new();
    private Rectangle _fillCell;
    private int _sepX;

    public int Width { get; }

    public StyleBar()
    {
        int x = PadX;
        foreach (var _ in Palette)
        {
            _swatches.Add(new Rectangle(x, (Height - SwatchSize) / 2, SwatchSize, SwatchSize));
            x += SwatchSize + SwatchGap;
        }

        x -= SwatchGap;
        x += SepMargin;
        _sepX = x;
        x += 1 + SepMargin;

        foreach (var _ in Widths)
        {
            _widthCells.Add(new Rectangle(x, (Height - CellHeight) / 2, WidthCell, CellHeight));
            x += WidthCell;
        }

        // 填充切换按钮（实心方块图标）
        x += SepMargin;
        _fillCell = new Rectangle(x, (Height - CellHeight) / 2, WidthCell, CellHeight);
        x += WidthCell;

        Width = x + PadX;
    }

    public StyleHit HitTest(Point p, Point origin)
    {
        var local = new Point(p.X - origin.X, p.Y - origin.Y);
        if (local.X < 0 || local.Y < 0 || local.X > Width || local.Y > Height)
            return new StyleHit(StyleHitKind.None, -1);

        for (int i = 0; i < _swatches.Count; i++)
        {
            var r = _swatches[i];
            r.Inflate(3, 3);
            if (r.Contains(local)) return new StyleHit(StyleHitKind.Color, i);
        }

        for (int i = 0; i < _widthCells.Count; i++)
        {
            if (_widthCells[i].Contains(local)) return new StyleHit(StyleHitKind.Width, i);
        }

        if (_fillCell.Contains(local)) return new StyleHit(StyleHitKind.Fill, 0);

        return new StyleHit(StyleHitKind.None, -1);
    }

    public bool Contains(Point p, Point origin)
    {
        var local = new Point(p.X - origin.X, p.Y - origin.Y);
        return local.X >= 0 && local.Y >= 0 && local.X <= Width && local.Y <= Height;
    }

    public void Draw(Graphics g, Point origin, Color color, float width, bool filled,
                     StyleHit hover, StyleHit active)
    {
        var state = g.Save();
        try
        {
            g.TranslateTransform(origin.X, origin.Y);
            g.SmoothingMode = SmoothingMode.AntiAlias;

            var outer = new Rectangle(0, 0, Width, Height);
            using (var path = ToolbarLayout.RoundedRect(outer, CornerRadius))
            using (var back = new SolidBrush(BackColor))
            using (var border = new Pen(BorderColor, 1f))
            {
                g.FillPath(back, path);
                g.DrawPath(border, path);
            }

            // 色块
            for (int i = 0; i < _swatches.Count; i++)
            {
                var r = _swatches[i];
                var c = Palette[i];
                bool selected = SameColor(c, color);

                if (hover.Kind == StyleHitKind.Color && hover.Index == i)
                {
                    using var halo = new Pen(Color.FromArgb(120, 255, 255, 255), 2f);
                    g.DrawEllipse(halo, r.X - 3, r.Y - 3, r.Width + 6, r.Height + 6);
                }

                using (var fill = new SolidBrush(c))
                    g.FillEllipse(fill, r);

                if (selected)
                {
                    using var ring = new Pen(Color.White, 2.2f);
                    g.DrawEllipse(ring, r.X - 3, r.Y - 3, r.Width + 6, r.Height + 6);
                }
                else if (c.GetBrightness() > 0.85f)
                {
                    // 白色块在深底上要有一圈暗边，否则看不出边界
                    using var edge = new Pen(Color.FromArgb(255, 120, 120, 118), 1f);
                    g.DrawEllipse(edge, r.X, r.Y, r.Width - 1, r.Height - 1);
                }
            }

            // 分隔线
            using (var sep = new Pen(SepColor, 1f))
                g.DrawLine(sep, _sepX, (Height - 18) / 2f, _sepX, (Height + 18) / 2f);

            // 线宽档位：圆点直径即粗细
            for (int i = 0; i < _widthCells.Count; i++)
            {
                var cell = _widthCells[i];
                bool selected = Math.Abs(Widths[i] - width) < 0.2f;

                if (hover.Kind == StyleHitKind.Width && hover.Index == i)
                {
                    using var path = ToolbarLayout.RoundedRect(
                        new Rectangle(cell.X + 2, cell.Y + 2, cell.Width - 4, cell.Height - 4), 5);
                    using var br = new SolidBrush(Color.FromArgb(255, 61, 61, 59));
                    g.FillPath(br, path);
                }

                float d = 4f + i * 3.5f; // 4 / 7.5 / 11
                float cx = cell.X + cell.Width / 2f;
                float cy = cell.Y + cell.Height / 2f;

                if (selected)
                {
                    using var ring = new Pen(Color.White, 1.8f);
                    float rr = d / 2f + 5f;
                    g.DrawEllipse(ring, cx - rr, cy - rr, rr * 2, rr * 2);
                }

                using var dot = new SolidBrush(selected ? Color.White : Color.FromArgb(255, 200, 198, 192));
                g.FillEllipse(dot, cx - d / 2f, cy - d / 2f, d, d);
            }

            // 填充切换：实心方块图标；当前为实心时白圈高亮
            {
                var cell = _fillCell;
                bool selected = filled;

                if (hover.Kind == StyleHitKind.Fill)
                {
                    using var path = ToolbarLayout.RoundedRect(
                        new Rectangle(cell.X + 2, cell.Y + 2, cell.Width - 4, cell.Height - 4), 5);
                    using var br = new SolidBrush(Color.FromArgb(255, 61, 61, 59));
                    g.FillPath(br, path);
                }

                float s = 12f;
                float cx = cell.X + cell.Width / 2f;
                float cy = cell.Y + cell.Height / 2f;
                var box = new RectangleF(cx - s / 2f, cy - s / 2f, s, s);
                using (var fillBr = new SolidBrush(filled ? Color.White : Color.FromArgb(255, 200, 198, 192)))
                    g.FillRectangle(fillBr, box);

                if (selected)
                {
                    using var ring = new Pen(Color.White, 1.8f);
                    float rr = s / 2f + 5f;
                    g.DrawRectangle(ring, cx - rr, cy - rr, rr * 2f, rr * 2f);
                }
            }
        }
        finally
        {
            g.Restore(state);
        }
    }

    private static bool SameColor(Color a, Color b)
        => Math.Abs(a.R - b.R) <= 6 && Math.Abs(a.G - b.G) <= 6 && Math.Abs(a.B - b.B) <= 6;

    public static int IndexOfWidth(float w)
    {
        int best = 0;
        float diff = float.MaxValue;
        for (int i = 0; i < Widths.Length; i++)
        {
            float d = Math.Abs(Widths[i] - w);
            if (d < diff) { diff = d; best = i; }
        }
        return best;
    }
}
