using System.Drawing.Drawing2D;

namespace Mq7.Annotate;

/// <summary>
/// 标注集合 + 撤销/重做栈 + 当前选中项。上限 50 步，防止长时间截图吃内存。
///
/// 撤销用**命令栈**而不是"形状列表"：新增、删除、编辑（移动/缩放）都是一种命令，
/// 这样「画了三个框，又拖了第一个」时按 Ctrl+Z 会先撤销拖动，顺序才是对的。
/// </summary>
public sealed class ShapeEditor
{
    private const int MaxUndo = 50;

    private interface ICmd
    {
        void Undo(ShapeEditor owner);
        void Redo(ShapeEditor owner);
    }

    /// <summary>新增一条标注。</summary>
    private sealed class AddCmd : ICmd
    {
        public Shape Shape = null!;
        public void Undo(ShapeEditor o) => o._shapes.Remove(Shape);
        public void Redo(ShapeEditor o) => o._shapes.Add(Shape);
    }

    /// <summary>删除一条标注（记下原索引，重做时放回原位）。</summary>
    private sealed class RemoveCmd : ICmd
    {
        public Shape Shape = null!;
        public int Index;
        public void Undo(ShapeEditor o)
            => o._shapes.Insert(Math.Clamp(Index, 0, o._shapes.Count), Shape);
        public void Redo(ShapeEditor o) => o._shapes.Remove(Shape);
    }

    /// <summary>
    /// 编辑（移动/缩放）：保留 live 引用 + 前后两份快照。
    /// Undo/Redo 都只是把快照内容写回 live，所以可以反复来回撤。
    /// </summary>
    private sealed class EditCmd : ICmd
    {
        public Shape Live = null!;
        public Shape Before = null!;
        public Shape After = null!;

        public void Undo(ShapeEditor o) => CopyInto(Before, Live);
        public void Redo(ShapeEditor o) => CopyInto(After, Live);
    }

    private readonly List<Shape> _shapes = new();
    private readonly List<ICmd> _undo = new();
    private readonly List<ICmd> _redo = new();

    public IReadOnlyList<Shape> Shapes => _shapes;

    public bool IsEmpty => _shapes.Count == 0;

    public bool CanUndo => _undo.Count > 0;

    public bool CanRedo => _redo.Count > 0;

    /// <summary>拖动中的临时形状：不进栈，松手才提交。</summary>
    public Shape? Pending { get; set; }

    /// <summary>当前选中的标注（选中后显示控制点，可拖动/缩放/删除）。</summary>
    public Shape? Selected { get; set; }

    public void Commit(Shape shape)
    {
        _shapes.Add(shape);
        Push(new AddCmd { Shape = shape });
        Selected = null;
    }

    /// <summary>删除选中标注，返回是否删掉了东西。</summary>
    public bool DeleteSelected()
    {
        var s = Selected;
        if (s is null) return false;
        int idx = _shapes.IndexOf(s);
        if (idx < 0) return false;

        _shapes.RemoveAt(idx);
        Push(new RemoveCmd { Shape = s, Index = idx });
        Selected = null;
        return true;
    }

    /// <summary>记一次编辑前的快照（拖动开始时调）。</summary>
    public Shape? BeginEdit(Shape shape) => shape.Clone();

    /// <summary>拖动结束：几何真的变了才入栈（只点一下没挪动，别白占一步撤销）。</summary>
    public void EndEdit(Shape shape, Shape? before)
    {
        if (before is null) return;
        if (SameGeometry(shape, before))
        {
            Selected = shape;
            return;
        }
        Push(new EditCmd { Live = shape, Before = before, After = shape.Clone() });
        Selected = shape;
    }

    public bool Undo()
    {
        if (_undo.Count == 0) return false;
        var cmd = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        cmd.Undo(this);
        _redo.Add(cmd);
        if (Selected is not null && !_shapes.Contains(Selected)) Selected = null;
        return true;
    }

    public bool Redo()
    {
        if (_redo.Count == 0) return false;
        var cmd = _redo[^1];
        _redo.RemoveAt(_redo.Count - 1);
        cmd.Redo(this);
        _undo.Add(cmd);
        return true;
    }

    public void Clear()
    {
        _shapes.Clear();
        _undo.Clear();
        _redo.Clear();
        Pending = null;
        Selected = null;
    }

    public void Remove(Shape s)
    {
        if (!_shapes.Remove(s)) return;
        if (Selected == s) Selected = null;
    }

    /// <summary>下一个序号：取已有序号的最大值 +1（撤销删掉 3 号后再放，还是 3 号）。</summary>
    public int NextNumber()
    {
        int max = 0;
        foreach (var s in _shapes)
            if (s is NumberShape n && n.Number > max) max = n.Number;
        return max + 1;
    }

    /// <summary>画全部已提交的形状 + 正在拖的那个。</summary>
    public void DrawAll(Graphics g, Bitmap? source, Rectangle selectionOrigin)
    {
        foreach (var s in _shapes) s.Draw(g, source, selectionOrigin);
        Pending?.Draw(g, source, selectionOrigin);
    }

    /// <summary>
    /// 画选中态：虚线包围框 + 控制点。
    /// 刻意用**蓝色**——选区的 8 个手柄是白底灰边，两者挨在一起时颜色区分才不会看混。
    /// 坐标是选区局部坐标，调用方已经 Translate 过。
    /// </summary>
    public void DrawSelection(Graphics g)
    {
        var s = Selected;
        if (s is null) return;

        const float box = 7f;
        var accent = Color.FromArgb(255, 64, 140, 240);

        var b = s.Bounds;
        if (b.Width > 0 && b.Height > 0)
        {
            using var frame = new Pen(Color.FromArgb(225, 64, 140, 240), 1f)
            {
                DashStyle = DashStyle.Dash,
                DashPattern = new[] { 3f, 3f },
            };
            g.DrawRectangle(frame, b.X, b.Y, b.Width, b.Height);
        }

        foreach (var (_, pos) in s.Handles())
        {
            var r = new RectangleF(pos.X - box / 2, pos.Y - box / 2, box, box);
            using (var fill = new SolidBrush(Color.White))
                g.FillRectangle(fill, r);
            using var edge = new Pen(accent, 1.4f);
            g.DrawRectangle(edge, r.X, r.Y, r.Width, r.Height);
        }
    }

    /// <summary>从后往前找命中（后画的在上面）。</summary>
    public Shape? HitTestTop(PointF p, float tolerance)
    {
        for (int i = _shapes.Count - 1; i >= 0; i--)
        {
            if (_shapes[i].HitTest(p, tolerance)) return _shapes[i];
        }
        return null;
    }

    /// <summary>
    /// 宽容命中：先按图形精确命中，不行再看是否落在包围盒里。
    /// 空心矩形/椭圆只有边线能精确命中，点内部选不中会很别扭 —— 这一层补上。
    /// </summary>
    public Shape? HitTestLoose(PointF p, float tolerance, float pad = 4f)
    {
        var exact = HitTestTop(p, tolerance);
        if (exact is not null) return exact;

        for (int i = _shapes.Count - 1; i >= 0; i--)
        {
            var b = _shapes[i].Bounds;
            if (b.Width <= 0 || b.Height <= 0) continue;
            if (RectangleF.Inflate(b, pad, pad).Contains(p)) return _shapes[i];
        }
        return null;
    }

    private void Push(ICmd cmd)
    {
        _undo.Add(cmd);
        while (_undo.Count > MaxUndo) _undo.RemoveAt(0);
        _redo.Clear();
    }

    /// <summary>把快照内容写回活对象（两者类型相同）。</summary>
    private static void CopyInto(Shape from, Shape to)
    {
        to.Color = from.Color;
        to.Width = from.Width;
        switch (from)
        {
            case RectShape r when to is RectShape t:
                t.Rect = r.Rect;
                t.IsFilled = r.IsFilled;
                break;
            case MosaicShape m when to is MosaicShape t:
                t.Rect = m.Rect;
                t.BlockSize = m.BlockSize;
                break;
            case ArrowShape a when to is ArrowShape t:
                t.Start = a.Start;
                t.End = a.End;
                break;
            case PenShape p when to is PenShape t:
                t.Points.Clear();
                t.Points.AddRange(p.Points);
                break;
            case TextShape x when to is TextShape t:
                t.Origin = x.Origin;
                t.Text = x.Text;
                t.FontSize = x.FontSize;
                t.FontFamily = x.FontFamily;
                break;
            case NumberShape n when to is NumberShape t:
                t.Center = n.Center;
                t.Number = n.Number;
                t.Radius = n.Radius;
                t.IsFilled = n.IsFilled;
                break;
        }
    }

    /// <summary>几何是否一致（判断这次拖动是否真的改了东西）。</summary>
    private static bool SameGeometry(Shape a, Shape b)
    {
        var ra = a.Bounds;
        var rb = b.Bounds;
        bool sameBox = Math.Abs(ra.X - rb.X) <= 0.5f && Math.Abs(ra.Y - rb.Y) <= 0.5f &&
                       Math.Abs(ra.Width - rb.Width) <= 0.5f && Math.Abs(ra.Height - rb.Height) <= 0.5f;

        // 箭头可能反向但包围盒不变，单独比端点
        if (a is ArrowShape aa && b is ArrowShape ab)
            return sameBox
                && Math.Abs(aa.Start.X - ab.Start.X) <= 0.5f && Math.Abs(aa.Start.Y - ab.Start.Y) <= 0.5f
                && Math.Abs(aa.End.X - ab.End.X) <= 0.5f && Math.Abs(aa.End.Y - ab.End.Y) <= 0.5f;

        // 填充切换（矩形/椭圆/序号）不改包围盒，单独比一次（基类虚属性，非填充形状恒 false）
        if (a.IsFilled != b.IsFilled)
            return false;

        // 文字改字号时包围盒可能刚好一样（同宽同高），比一次字号
        if (a is TextShape ta && b is TextShape tb)
            return sameBox && Math.Abs(ta.FontSize - tb.FontSize) <= 0.3f;

        return sameBox;
    }
}
