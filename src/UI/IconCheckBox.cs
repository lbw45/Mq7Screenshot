using System.Drawing.Drawing2D;

namespace Mq7.UI;

/// <summary>
/// 带工具图标的多选框：复选框 + 16px 矢量小图标 + 名称。
///
/// 为什么自绘：原生 CheckBox 无法在勾选框和文字之间塞东西，想把「图标 + 名称」排在一起
/// 只能自己画。图标直接复用工具条那套 <see cref="IconRenderer"/>，改图标时两处自动一致。
/// </summary>
internal sealed class IconCheckBox : CheckBox
{
    private const int BoxSize = 14;
    private const int IconSize = 18;
    private const int IconLeft = 22;
    private const int TextLeft = 46;
    private const int RowHeight = 28;

    private static readonly Color Accent = Color.FromArgb(255, 7, 193, 96);
    private static readonly Color BoxBack = Color.FromArgb(255, 250, 250, 251);
    private static readonly Color BoxBorder = Color.FromArgb(255, 196, 198, 201);

    private readonly Color _dim;
    private bool _hover;

    public ToolId Tool { get; }

    public IconCheckBox(ToolId tool, string text, bool isChecked, Color fore, Color dim, Color back)
    {
        Tool = tool;
        Text = text;
        Checked = isChecked;
        ForeColor = fore;
        _dim = dim;

        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);

        // 必须是不透明底色：靠透明背景 + 自绘的话，每次 Invalidate 都没人擦底色，
        // 文字和图标会一层层叠上去（实测会糊成一团黑块）。
        BackColor = back;
        Cursor = Cursors.Hand;
        Font = new Font("Microsoft YaHei", 9.5f);
        AutoSize = false;
        Size = new Size(TextLeft + TextRenderer.MeasureText(text, Font).Width + 12, RowHeight);
    }

    protected override void OnCheckedChanged(EventArgs e)
    {
        base.OnCheckedChanged(e);
        Invalidate();
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        _hover = true;
        Invalidate();
        base.OnMouseEnter(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        _hover = false;
        Invalidate();
        base.OnMouseLeave(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;

        // 每次重绘先擦干净底色，否则文字/图标会叠画
        using (var bg = new SolidBrush(BackColor))
            g.FillRectangle(bg, ClientRectangle);

        // 勾了用正文色，没勾用灰 —— 一眼能看出哪些按钮现在是不显示的；悬停时变绿提示可点
        var fg = Checked ? ForeColor : (_hover ? Accent : _dim);

        // ---- 勾选框 ----
        var box = new Rectangle(0, (Height - BoxSize) / 2, BoxSize, BoxSize);

        using (var path = ToolbarLayout.RoundedRect(box, 3))
        {
            using (var brush = new SolidBrush(Checked ? Accent : BoxBack))
                g.FillPath(brush, path);

            if (!Checked)
            {
                using var pen = new Pen(BoxBorder, 1.2f);
                g.DrawPath(pen, path);
            }
        }

        if (Checked)
        {
            using var tick = new Pen(Color.White, 1.9f)
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round,
                LineJoin = LineJoin.Round,
            };
            g.DrawLines(tick, new[]
            {
                new PointF(box.X + 2.6f, box.Y + 7.4f),
                new PointF(box.X + 5.8f, box.Y + 10.4f),
                new PointF(box.X + 11.4f, box.Y + 4.2f),
            });
        }

        // ---- 工具图标 ----
        IconRenderer.Draw(g, Tool,
            new RectangleF(IconLeft, (Height - IconSize) / 2f, IconSize, IconSize),
            fg, 2.0f);

        // ---- 名称 ----
        var textSize = TextRenderer.MeasureText(Text, Font);
        var textAt = new Point(TextLeft, (Height - textSize.Height) / 2);
        TextRenderer.DrawText(g, Text, Font, textAt, fg,
            TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.Left);
    }
}
