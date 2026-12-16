using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Mq7.Annotate;
using Mq7.Config;
using Mq7.Core;
using Mq7.Ocr;
using Mq7.Translate;

namespace Mq7.UI;

/// <summary>
/// 全屏冻结层。整条截图链路都在这里：
/// 抓屏 → 铺满虚拟屏幕 → 拖框 → 标注 → 工具条 → 出货。
/// 所有交互坐标一律用 GetCursorPos 的物理像素，不信任 WinForms 的逻辑坐标。
/// </summary>
public sealed class OverlayForm : Form
{
    private enum DragMode
    {
        None,
        Create,
        Move,
        Resize,
        Draw,
        ToolbarDrag,
        /// <summary>拖动选中的标注本体（整体平移）。</summary>
        MoveShape,
        /// <summary>拖动选中标注的控制点（改大小/方向）。</summary>
        ShapeHandle,
    }

    private readonly Settings _settings;
    private Bitmap _frozen;
    private readonly Rectangle _virtualRect;
    private readonly SelectionModel _sel = new();
    private readonly ShapeEditor _editor = new();
    private readonly ToolbarLayout _toolbar;
    private readonly StyleBar _styleBar = new();

    // 当前标注样式：新建的形状都用这套；改了会写回 settings.json
    private Color _strokeColor = Color.FromArgb(255, 228, 30, 38);
    private Color _selectionBorderColor = Color.White;   // 框选边框：独立于标注色（样式条换色不影响它）
    private float _strokeWidth = 3.5f;
    private bool _fillEnabled;   // 矩形/椭圆的实心填充（样式条切换，会话内记忆）
    private Point _styleBarOrigin;
    private StyleHit _styleHover = new(StyleHitKind.None, -1);

    private Point _toolbarOrigin;
    private ToolId _activeTool = ToolId.None;
    private ToolId _hover = ToolId.None;

    // 工具条抓取条拖动：用户拖动产生的偏移；选区一变就复位到默认位置
    private Point _toolbarOffset;
    private Point _toolbarDragStartOffset;
    private Point _toolbarDragStart;
    private Rectangle _lastToolbarSelRect;

    private DragMode _mode = DragMode.None;
    private GripKind _grip = GripKind.None;
    private Point _dragStart;
    private Point _dragAnchor;
    private Rectangle _rectAtDragStart;

    // ---- 标注编辑（选中后拖动/缩放）----
    private ShapeHandle _shapeHandle = ShapeHandle.None;
    private Shape? _editSnapshot;       // 拖动开始时的快照，松手时入撤销栈
    private PointF _shapeDragLast;      // 上一次的局部坐标，用于算增量

    // ---- 智能选区（UIA，悬停探测元素矩形）----
    // 探测时要把本窗口短暂隐藏，让 UIA 打到真实屏幕；冻结图与真实屏幕像素一致，肉眼无感
    private Rectangle _smartRect;                     // 高亮矩形（客户区物理坐标）
    private int _smartProbing;                        // 0=空闲，1=查询中（防并发）
    private Point _lastProbePt = new(-9999, -9999);   // 上次发起查询的鼠标位置
    private Rectangle _smartCandidate;                // 按下时所在的高亮矩形（单击=采纳，拖拽=手动框）
    private Point _smartPinnedPt = new(-9999, -9999); // Tab 切父级后钉住的鼠标位置，附近不重探

    private TextBox? _textInput;
    private TextShape? _textTarget;

    private string? _toast;
    private System.Windows.Forms.Timer? _toastTimer;

    // 按钮悬浮提示：鼠标停 320ms 才显示，划过去不闪
    private ToolId _tipTool = ToolId.None;
    private readonly System.Windows.Forms.Timer _tipTimer = new() { Interval = 320 };

    /// <summary>出货意图。具体落地由订阅方处理（复制 / 存盘 / 另存为）。</summary>
    public enum FinishIntent
    {
        Copy,
        Save,
        CopyAndSave,
        SaveAs,
    }

    /// <summary>出货：(位图, 意图)。位图所有权交给订阅方。</summary>
    public event Action<Bitmap, FinishIntent>? Finished;

    /// <summary>要识字：(位图, 是否顺便翻译)。位图所有权交给订阅方。</summary>
    public event Action<Bitmap, bool>? OcrRequested;

    /// <summary>固定到屏幕：位图所有权交给订阅方（贴图窗口负责释放）。</summary>
    public event Action<Bitmap>? Pinned;

    /// <summary>本次截图来源窗口的程序名（文件名前缀用）。Finish/Pinned 前解析，null = 取不到或已关闭该功能。</summary>
    public string? SourceAppName { get; private set; }

    /// <summary>
    /// 取「选区中心点」所在顶层窗口的程序名。选区跨窗口时以中心为准 ——
    /// 智能选区/单窗口截图下中心点必然落在目标窗口内。
    /// </summary>
    private void ResolveSourceAppName()
    {
        SourceAppName = null;
        if (!_settings.FileNameAddAppName || !_sel.HasSelection) return;

        var screen = new Point(
            _sel.Rect.Left + _sel.Rect.Width / 2 + _virtualRect.X,
            _sel.Rect.Top + _sel.Rect.Height / 2 + _virtualRect.Y);
        SourceAppName = SmartSelector.GetAppShortNameAt(screen, Handle);
    }

    public OverlayForm(Settings settings)
    {
        _settings = settings;
        _toolbar = new ToolbarLayout(settings.GetVisibleTools());

        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        AutoScaleMode = AutoScaleMode.None;
        DoubleBuffered = true;
        KeyPreview = true;
        Cursor = Cursors.Cross;
        BackColor = Color.Black;
        Opacity = 0.0; // 定位完成后再显示，避免右上角闪一下

        _virtualRect = NativeMethods.GetVirtualScreen();
        _frozen = ScreenCapture.CaptureVirtualScreen(_virtualRect, settings.CaptureCursor);
        SmartSelector.Reset();

        // 初始就把窗口尺寸设成位图尺寸，OnShown 里再按物理坐标精确定位
        Bounds = new Rectangle(0, 0, _frozen.Width, _frozen.Height);

        _strokeColor = Config.Settings.ParseColor(_settings.AnnotationColor) ?? StyleBar.Palette[0];
        _selectionBorderColor = Config.Settings.ParseColor(_settings.SelectionBorderColor) ?? Color.White;
        _strokeWidth = Math.Clamp(_settings.AnnotationWidth, 1.5f, 8f);

        _tipTimer.Tick += (_, _) =>
        {
            _tipTimer.Stop();
            if (_hover != ToolId.None)
            {
                _tipTool = _hover;
                Invalidate();
            }
        };
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);

        // 绕开 WinForms 的 DPI 逻辑缩放：直接按物理像素钉住窗口
        NativeMethods.SetWindowPos(
            Handle,
            NativeMethods.HWND_TOPMOST,
            _virtualRect.X,
            _virtualRect.Y,
            _virtualRect.Width,
            _virtualRect.Height,
            0);

        Opacity = 1.0;
        Activate();
        Capture = true;
        Focus();
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        base.OnFormClosed(e);
        try { _toastTimer?.Dispose(); } catch { }
        try { _frozen.Dispose(); } catch { }
        try { _textInput?.Dispose(); } catch { }
        try { ClearOverlayTextBoxes(); } catch { }
    }

    // ============================ 坐标 ============================

    /// <summary>屏幕物理坐标 → 客户区物理坐标。</summary>
    private Point ToClientPhysical()
    {
        if (!NativeMethods.GetCursorPos(out var pt)) return Point.Empty;
        return new Point(pt.X - _virtualRect.X, pt.Y - _virtualRect.Y);
    }

    private Rectangle ClientRect => new(0, 0, _frozen.Width, _frozen.Height);

    private int GripSize => 10;

    /// <summary>手柄 → 方向光标（主流截图工具同款：边缘可拖、内部可移，光标明示）。</summary>
    private static Cursor CursorForGrip(GripKind grip) => grip switch
    {
        GripKind.TopLeft or GripKind.BottomRight => Cursors.SizeNWSE,
        GripKind.TopRight or GripKind.BottomLeft => Cursors.SizeNESW,
        GripKind.Left or GripKind.Right => Cursors.SizeWE,
        GripKind.Top or GripKind.Bottom => Cursors.SizeNS,
        GripKind.Inside => Cursors.SizeAll,
        _ => Cursors.Cross,
    };

    /// <summary>按当前模式/悬停位置更新光标。只在变化时赋值，避免每帧重设。</summary>
    private void UpdateCursorFor(Point p)
    {
        Cursor desired;
        switch (_mode)
        {
            case DragMode.Move: desired = Cursors.SizeAll; break;
            case DragMode.MoveShape: desired = Cursors.SizeAll; break;
            case DragMode.ShapeHandle: desired = CursorForShapeHandle(_shapeHandle); break;
            case DragMode.Resize: desired = CursorForGrip(_grip); break;
            case DragMode.Create:
            case DragMode.Draw: desired = Cursors.Cross; break;
            default:
                // 空闲时：优先反映"能拖控制点/能拖标注"，其次才是选区手柄
                var shapeCursor = IdleShapeCursor(p);
                if (shapeCursor is not null) { desired = shapeCursor; break; }

                // 手里有工具且落在选区内部：这一下是起新笔（或选中旧标注的线），
                // 给十字而不是「能拖选区」的 SizeAll —— 不然看着像已经选中了什么
                if (_activeTool != ToolId.None && _sel.HasSelection
                    && _sel.HitTest(p, GripSize) == GripKind.Inside)
                {
                    desired = Cursors.Cross;
                    break;
                }

                desired = _sel.HasSelection
                    ? CursorForGrip(_sel.HitTest(p, GripSize))
                    : Cursors.Cross;
                break;
        }
        if (Cursor != desired) Cursor = desired;
    }

    /// <summary>
    /// 空闲态下的光标：落在选中标注的控制点/本体上 → 对应手柄光标；
    /// 拿着工具时，鼠标**悬停在别的标注的线**上也给 SizeAll —— 告诉用户「点这里会选中它」，
    /// 而空心的内部不给提示（内部点下去是起新笔）。
    /// </summary>
    private Cursor? IdleShapeCursor(Point p)
    {
        if (!_sel.HasSelection) return null;
        var local = new PointF(p.X - _sel.Rect.Left, p.Y - _sel.Rect.Top);

        var sel = _editor.Selected;
        if (sel is not null)
        {
            var handle = sel.HitHandle(local, HandleHitSize);
            if (handle != ShapeHandle.None) return CursorForShapeHandle(handle);

            bool onStroke = sel.HitTest(local, 6f);
            if (onStroke) return Cursors.SizeAll;

            // 没拿工具时，空心图形点内部也能选它；有工具时内部留给「起新笔」
            if (_activeTool == ToolId.None &&
                RectangleF.Inflate(sel.Bounds, 4f, 4f).Contains(local))
                return Cursors.SizeAll;
        }

        // 有工具：只有精确踩到某个标注的线才算「可以点它」
        if (_activeTool != ToolId.None)
            return _editor.HitTestTop(local, 6f) is not null ? Cursors.SizeAll : null;

        // 没拿工具：宽松命中（含空心内部）都提示
        return _editor.HitTestLoose(local, 6f) is not null ? Cursors.SizeAll : null;
    }

    /// <summary>箭头两端用十字（方向和长度都能改），矩形类按控制点方向给缩放光标。</summary>
    private static Cursor CursorForShapeHandle(ShapeHandle handle) => handle switch
    {
        ShapeHandle.TopLeft or ShapeHandle.BottomRight => Cursors.SizeNWSE,
        ShapeHandle.TopRight or ShapeHandle.BottomLeft => Cursors.SizeNESW,
        ShapeHandle.Left or ShapeHandle.Right => Cursors.SizeWE,
        ShapeHandle.Top or ShapeHandle.Bottom => Cursors.SizeNS,
        ShapeHandle.ArrowStart or ShapeHandle.ArrowEnd => Cursors.Cross,
        _ => Cursors.SizeAll,
    };

    // ============================ 鼠标 ============================

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (IsDisposed) return;   // 双击出货关窗后迟到的按下，别碰已释放的 _frozen
        if (_textInput is not null) CommitTextInput();

        // 有译文块时，点在可选中文本上 → 交给 TextBox 处理（拖选/复制）；
        // 点在空白/其它区域才收起。参考主流截图工具的覆盖识别交互。
        if (_overlayBlocks is not null)
        {
            bool onText = _overlayTextBoxes.Any(tb =>
            {
                var screen = tb.PointToScreen(Point.Empty);
                var r = new Rectangle(screen.X, screen.Y, tb.Width, tb.Height);
                return r.Contains(Cursor.Position);
            });
            if (!onText)
            {
                _overlayBlocks = null;
                ClearOverlayTextBoxes();
                Invalidate();
            }
            else
            {
                // 让 TextBox 拿到鼠标消息：不继续处理工具条/选区逻辑
                return;
            }
        }

        // 开始操作就把悬浮提示收掉
        _tipTimer.Stop();
        _tipTool = ToolId.None;
        _hover = ToolId.None;

        var p = ToClientPhysical();

        // 0) 工具条抓取条：按住拖动整个功能条（Snipaste 同款）
        if (_sel.HasSelection && _toolbarOrigin != Point.Empty &&
            _toolbar.IsGripHit(p, _toolbarOrigin))
        {
            _mode = DragMode.ToolbarDrag;
            _toolbarDragStart = p;
            _toolbarDragStartOffset = _toolbarOffset;
            return;
        }

        // 1) 工具条优先
        if (_sel.HasSelection && _toolbarOrigin != Point.Empty)
        {
            var hit = _toolbar.HitTest(p, _toolbarOrigin);
            if (hit != ToolId.None)
            {
                HandleToolClick(hit);
                return;
            }
            // 点在工具条矩形内但没命中按钮 → 吞掉
            var tb = new Rectangle(_toolbarOrigin, new Size(_toolbar.Width, ToolbarLayout.Height));
            if (tb.Contains(p)) return;
        }

        // 2) 样式条（颜色 / 线宽）
        if (_sel.HasSelection && _styleBarOrigin != Point.Empty &&
            _styleBar.Contains(p, _styleBarOrigin))
        {
            ApplyStyleHit(_styleBar.HitTest(p, _styleBarOrigin));
            return;
        }

        // 3) 已有选区：手柄 / 内部
        if (_sel.HasSelection)
        {
            var grip = _sel.HitTest(p, GripSize);

            if (grip is not GripKind.None and not GripKind.Inside)
            {
                _mode = DragMode.Resize;
                _grip = grip;
                _rectAtDragStart = _sel.Rect;
                _dragAnchor = p;
                return;
            }

            if (grip == GripKind.Inside)
            {
                if (_activeTool != ToolId.None)
                {
                    // 手里有工具（微信同款）：
                    //   踩到旧标注的**线**或它的控制点 → 选中它（可拖、可缩放、能改样式）；
                    //   点在空心**内部**或空白 → 照常起新笔（框里还能再画箭头）。
                    // 之前一刀切「有工具就起新笔」，导致旧标注必须先取消工具才选得回来。
                    if (TryBeginShapeEdit(p, exactOnly: true)) return;
                    BeginDraw(p);
                    return;
                }

                // 没拿工具时：先看是否点在标注上（选中/移动/拖控制点），否则才移动选区
                if (TryBeginShapeEdit(p)) return;
                _mode = DragMode.Move;
                _dragStart = p;
                _rectAtDragStart = _sel.Rect;
                return;
            }

            // 框外面重新拉 → 工具和样式条都收掉
            _sel.Clear();
            _editor.Clear();
            _activeTool = ToolId.None;
            UpdateToolbarOrigin();
        }

        // 智能选区：单击 = 采纳高亮矩形（MouseUp 里判定），拖拽 = 照常手动拉框
        _smartCandidate = _smartRect.Contains(p) ? _smartRect : Rectangle.Empty;
        if (!_sel.HasSelection) _smartRect = Rectangle.Empty;

        _mode = DragMode.Create;
        _dragStart = p;
        _sel.Rect = new Rectangle(p.X, p.Y, 0, 0);
        Invalidate();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (IsDisposed) return;
        var p = ToClientPhysical();
        UpdateCursorFor(p);

        switch (_mode)
        {
            case DragMode.Create:
            {
                bool square = ModifierKeys.HasFlag(Keys.Shift);
                var r = SelectionModel.RectFromDrag(_dragStart, p, square);
                _sel.Rect = SelectionModel.Clamp(r, ClientRect);
                UpdateToolbarOrigin();
                Invalidate();
                return;
            }

            case DragMode.MoveShape:
            {
                var sel = _editor.Selected;
                if (sel is null) return;
                var local = new PointF(p.X - _sel.Rect.Left, p.Y - _sel.Rect.Top);
                float dx = local.X - _shapeDragLast.X;
                float dy = local.Y - _shapeDragLast.Y;
                if (dx != 0 || dy != 0)
                {
                    sel.Move(dx, dy);
                    _shapeDragLast = local;
                    Invalidate();
                }
                return;
            }

            case DragMode.ShapeHandle:
            {
                var sel = _editor.Selected;
                if (sel is null) return;
                var local = new PointF(p.X - _sel.Rect.Left, p.Y - _sel.Rect.Top);
                // Shift = 等比（对角控制点同时改宽高）
                if (ModifierKeys.HasFlag(Keys.Shift) && _shapeHandle is ShapeHandle.TopLeft
                    or ShapeHandle.TopRight or ShapeHandle.BottomLeft or ShapeHandle.BottomRight)
                {
                    local = SquareHandlePoint(sel, _shapeHandle, local);
                }
                sel.DragHandle(_shapeHandle, local);
                Invalidate();
                return;
            }

            case DragMode.Move:
            {
                int nx = _rectAtDragStart.Left + (p.X - _dragStart.X);
                int ny = _rectAtDragStart.Top + (p.Y - _dragStart.Y);
                var moved = new Rectangle(nx, ny, _rectAtDragStart.Width, _rectAtDragStart.Height);
                // 允许越界一点点，再夹回来
                _sel.Rect = ClampAllowPartial(moved, ClientRect);
                UpdateToolbarOrigin();
                Invalidate();
                return;
            }

            case DragMode.Resize:
            {
                bool square = ModifierKeys.HasFlag(Keys.Shift);
                var bank = _rectAtDragStart;

                // 对角锚点：拖哪个手柄，对面那个角就不动
                Point anchor = _grip switch
                {
                    GripKind.Left or GripKind.TopLeft or GripKind.BottomLeft => new Point(bank.Right, 0),
                    GripKind.Right or GripKind.TopRight or GripKind.BottomRight => new Point(bank.Left, 0),
                    _ => new Point(bank.Left, 0),
                };
                Point anchorY = _grip switch
                {
                    GripKind.Top or GripKind.TopLeft or GripKind.TopRight => new Point(0, bank.Bottom),
                    GripKind.Bottom or GripKind.BottomLeft or GripKind.BottomRight => new Point(0, bank.Top),
                    _ => new Point(0, bank.Top),
                };
                var fixedCorner = new Point(anchor.X, anchorY.Y);

                var r = SelectionModel.ResizeFrom(_grip, bank, fixedCorner, p, square);
                _sel.Rect = ClampAllowPartial(r, ClientRect);
                UpdateToolbarOrigin();
                Invalidate();
                return;
            }

            case DragMode.Draw:
            {
                UpdateDraw(p);
                Invalidate();
                return;
            }

            case DragMode.ToolbarDrag:
            {
                _toolbarOffset = new Point(
                    _toolbarDragStartOffset.X + p.X - _toolbarDragStart.X,
                    _toolbarDragStartOffset.Y + p.Y - _toolbarDragStart.Y);
                UpdateToolbarOrigin();
                Invalidate();
                return;
            }

            default:
            {
                // 只更新 hover 态
                ToolId newHover = ToolId.None;
                if (_sel.HasSelection && _toolbarOrigin != Point.Empty)
                {
                    var tb = new Rectangle(_toolbarOrigin, new Size(_toolbar.Width, ToolbarLayout.Height));
                    if (tb.Contains(p)) newHover = _toolbar.HitTest(p, _toolbarOrigin);
                }

                var newStyleHover = (_sel.HasSelection && _styleBarOrigin != Point.Empty)
                    ? _styleBar.HitTest(p, _styleBarOrigin)
                    : new StyleHit(StyleHitKind.None, -1);

                if (newHover != _hover || newStyleHover != _styleHover)
                {
                    _hover = newHover;
                    _styleHover = newStyleHover;
                    UpdateTooltip();
                    Invalidate();
                }

                // 智能选区探测（节流 + 防并发）
                MaybeProbeSmartRect(p);
                return;
            }
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (IsDisposed) return;   // 双击出货关窗后迟到的抬起，别再跑标注收尾/UpdateToolbarOrigin
        var p = ToClientPhysical();

        switch (_mode)
        {
            case DragMode.Create:
            {
                var r = SelectionModel.Clamp(_sel.Rect, ClientRect);
                if (r.Width < 3 || r.Height < 3)
                {
                    // 原地单击没拖：若有悬停高亮的元素矩形，直接采纳为选区（微信智能选区行为）
                    if (_smartCandidate.Width > 0 && _smartCandidate.Contains(p))
                    {
                        _sel.Rect = _smartCandidate;
                        UpdateToolbarOrigin();
                    }
                    else
                    {
                        _sel.Clear();
                        _editor.Clear();
                    }
                    _smartCandidate = Rectangle.Empty;
                }
                else
                {
                    _sel.Rect = r;
                    UpdateToolbarOrigin();
                }
                break;
            }

            case DragMode.MoveShape:
            case DragMode.ShapeHandle:
                // 松手才入撤销栈：拖动过程中不产生一步撤销
                if (_editor.Selected is not null)
                    _editor.EndEdit(_editor.Selected, _editSnapshot);
                _editSnapshot = null;
                _shapeHandle = ShapeHandle.None;
                UpdateToolbarOrigin();
                break;

            case DragMode.Move:
            case DragMode.Resize:
                UpdateToolbarOrigin();
                break;

            case DragMode.Draw:
                EndDraw(p);
                UpdateToolbarOrigin();
                break;

            case DragMode.ToolbarDrag:
                UpdateToolbarOrigin();
                break;
        }

        _mode = DragMode.None;
        _grip = GripKind.None;
        UpdateCursorFor(p);
        Invalidate();
    }

    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        base.OnMouseDoubleClick(e);
        if (IsDisposed) return;
        // 双击 = 复制出货（微信行为）。只在双击不在工具条/选区内画图时生效
        if (!_sel.HasSelection) return;
        var p = ToClientPhysical();
        var tb = new Rectangle(_toolbarOrigin, new Size(_toolbar.Width, ToolbarLayout.Height));
        if (tb.Contains(p)) return;
        if (_sel.Rect.Contains(p) && _activeTool != ToolId.None && _mode == DragMode.Draw) return;

        // 双击落在标注（本体/控制点）上 = 编辑手势，**无动作**：
        // 单击才是选中。不然双击标注会先出货关窗，随后到达的 MouseUp
        // 还在跑标注收尾、访问已释放的 _frozen，直接崩（18:18 的报错就是它）。
        if (IsPointOnAnnotatedShape(p)) return;

        Finish(FinishIntent.CopyAndSave);
    }

    /// <summary>只读探测：这个点是否落在任何标注的本体或控制点上（不改变选中状态）。</summary>
    private bool IsPointOnAnnotatedShape(Point p)
    {
        var local = ToSelectionLocal(p);
        if (_editor.Selected is { } sel &&
            sel.HitHandle(local, HandleHitSize) != ShapeHandle.None) return true;
        return _editor.HitTestLoose(local, 6f) is not null;
    }

    // ============================ 拖拽辅助 ============================

    // ============================ 智能选区（UIA） ============================

    private void MaybeProbeSmartRect(Point p)
    {
        if (_sel.HasSelection || _textInput is not null || _mode != DragMode.None) return;
        if (_smartProbing != 0) return;

        // 只在鼠标真实移动时探测。绝不能「定时重探」——那会让空高亮状态下
        // 一直发查询，v1 还会连带隐显窗口造成整屏闪烁。
        bool moved = Math.Abs(p.X - _lastProbePt.X) >= 8 || Math.Abs(p.Y - _lastProbePt.Y) >= 8;
        if (!moved) return;

        // Tab 切到父级后钉住：鼠标没挪远就别重探，否则高亮立刻被子元素覆盖回去
        if (Math.Abs(p.X - _smartPinnedPt.X) < 24 && Math.Abs(p.Y - _smartPinnedPt.Y) < 24) return;

        BeginProbe(p, parent: false);
    }

    /// <summary>
    /// 后台探测。参考主流实现：全程不隐藏自己（否则整屏闪烁），
    /// SmartSelector 内部走「Z 序找种子窗口 → UIA 树按点查找」，覆盖窗在场也无所谓。
    /// </summary>
    private void BeginProbe(Point clientPt, bool parent)
    {
        if (Interlocked.Exchange(ref _smartProbing, 1) == 1) return;

        _lastProbePt = clientPt;
        if (parent) _smartPinnedPt = clientPt;

        var screenPt = new Point(clientPt.X + _virtualRect.X, clientPt.Y + _virtualRect.Y);
        var selfHwnd = Handle; // 别在后台线程碰 Control.Handle

        Task.Run(() => parent
                ? SmartSelector.ParentRectAt(screenPt)
                : SmartSelector.ElementRectAt(screenPt, selfHwnd))
            .ContinueWith(t =>
            {
                _smartProbing = 0;
                if (IsDisposed || !IsHandleCreated) return;

                Rectangle? hit = null;
                if (!t.IsFaulted && t.Result is Rectangle r)
                {
                    var client = new Rectangle(
                        r.X - _virtualRect.X, r.Y - _virtualRect.Y, r.Width, r.Height);
                    client.Intersect(ClientRect);
                    if (client.Width >= 8 && client.Height >= 8) hit = client;
                }

                var next = (hit ?? (parent ? _smartRect : Rectangle.Empty));
                if (next != _smartRect)
                {
                    _smartRect = next;
                    Invalidate();
                }
            }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    private static Rectangle ClampAllowPartial(Rectangle r, Rectangle limit)
    {
        if (r.Width < 1 || r.Height < 1) return Rectangle.Empty;

        int l = Math.Max(r.Left, limit.Left);
        int t = Math.Max(r.Top, limit.Top);
        int rr = Math.Min(r.Right, limit.Right);
        int bb = Math.Min(r.Bottom, limit.Bottom);
        if (rr <= l || bb <= t) return r;
        return Rectangle.FromLTRB(l, t, rr, bb);
    }

    private void UpdateToolbarOrigin()
    {
        if (!_sel.HasSelection)
        {
            _toolbarOrigin = Point.Empty;
            _styleBarOrigin = Point.Empty;
            return;
        }

        int tw = _toolbar.Width;
        int th = ToolbarLayout.Height;
        // 样式条跟主工具条一起算高度，否则翻上去时会漏掉它
        int blockH = th + (NeedsStyleBar ? StyleBarGap + StyleBar.Height : 0);
        var r = _sel.Rect;

        // 水平居中于选区；小选区对齐左边，避免把工具条甩到选区外
        int x = r.Width < 120 ? r.Left : r.Left + (r.Width - tw) / 2;
        int y = r.Bottom + 8;

        if (y + blockH > _frozen.Height)
        {
            int above = r.Top - 8 - blockH;
            y = above >= 0 ? above : Math.Max(0, _frozen.Height - blockH);
        }

        x = Math.Clamp(x, 0, Math.Max(0, _frozen.Width - tw));
        y = Math.Clamp(y, 0, Math.Max(0, _frozen.Height - blockH));

        // 用户用抓取条拖过工具条：选区一变（新建/移动/调整）就复位到默认位置
        if (_sel.Rect != _lastToolbarSelRect)
        {
            _toolbarOffset = Point.Empty;
            _lastToolbarSelRect = _sel.Rect;
        }
        else if (_toolbarOffset != Point.Empty)
        {
            x = Math.Clamp(x + _toolbarOffset.X, 0, Math.Max(0, _frozen.Width - tw));
            y = Math.Clamp(y + _toolbarOffset.Y, 0, Math.Max(0, _frozen.Height - blockH));
        }

        _toolbarOrigin = new Point(x, y);

        // 样式条：主工具条正下方，水平居中于主工具条
        int sx = x + (tw - _styleBar.Width) / 2;
        sx = Math.Clamp(sx, 0, Math.Max(0, _frozen.Width - _styleBar.Width));
        _styleBarOrigin = NeedsStyleBar
            ? new Point(sx, y + th + StyleBarGap)
            : Point.Empty;
    }

    private const int StyleBarGap = 6;

    /// <summary>哪些工具需要样式条。马赛克用的是块大小，没有颜色概念。</summary>
    /// <summary>
    /// 哪些情况要显示样式条：画形工具激活中（调下一个的样式），
    /// 或选中了某个标注（直接改它 —— 主流截图工具同款交互；只看工具开关的话，
    /// 用户画完再选中想改填充，样式条根本不出现，就会觉得"选了没效果"）。
    /// </summary>
    private bool NeedsStyleBar => _activeTool is ToolId.Rect or ToolId.Ellipse
        or ToolId.Arrow or ToolId.Pen or ToolId.Text or ToolId.Number
        || _editor.Selected is not null;

    /// <summary>填充按钮的显示状态：优先反映选中形状的当前值，没有选中才看开关。</summary>
    private bool StyleBarFilled => _editor.Selected is { } sel ? sel.IsFilled : _fillEnabled;

    // ============================ 标注编辑 ============================

    /// <summary>
    /// 按下时尝试进入标注编辑：① 选中标注的控制点 → 拖控制点；② 命中标注本体 → 选中并整体移动。
    /// <paramref name="exactOnly"/> = true 时只认**精确命中**（空心形状只认它的线），
    /// 空心内部不算 —— 拿着工具时点内部要起新笔（微信同款：框里能再画箭头）。
    /// 返回 false = 没点在标注上，交给调用方走原来的逻辑（移动选区/画画）。
    /// </summary>
    private bool TryBeginShapeEdit(Point p, bool exactOnly = false)
    {
        if (!_sel.HasSelection) return false;

        var local = new PointF(p.X - _sel.Rect.Left, p.Y - _sel.Rect.Top);

        // ① 先判控制点（要在本体之前：控制点常在边界上，会被本体命中抢走）
        var sel = _editor.Selected;
        if (sel is not null)
        {
            var handle = sel.HitHandle(local, HandleHitSize);
            if (handle != ShapeHandle.None)
            {
                _mode = DragMode.ShapeHandle;
                _shapeHandle = handle;
                _editSnapshot = _editor.BeginEdit(sel);
                _shapeDragLast = local;
                return true;
            }
        }

        // ② 再判本体：没拿工具时点在空心图形内部也算（别逼着人对准线）；
        //    手里有工具时只认线（exactOnly），内部留给「起新笔」
        var hit = exactOnly
            ? _editor.HitTestTop(local, 6f)
            : _editor.HitTestLoose(local, 6f);
        if (hit is not null)
        {
            _editor.Selected = hit;
            _mode = DragMode.MoveShape;
            _editSnapshot = _editor.BeginEdit(hit);
            _shapeDragLast = local;
            UpdateToolbarOrigin();   // 选中后样式条要出现（改选中标注的样式）
            Invalidate();
            return true;
        }

        // ③ 点在空白处：取消选中，让调用方去移动选区
        if (sel is not null)
        {
            _editor.Selected = null;
            UpdateToolbarOrigin();   // 样式条跟着消失
            Invalidate();
        }
        return false;
    }

    /// <summary>控制点的视觉尺寸和命中半径（屏幕上都是同一套物理像素）。</summary>
    private const float ShapeHandleSize = 7f;
    private const float HandleHitSize = 9f;

    /// <summary>
    /// Shift 拖四角时保持宽高比：取位移较大的那一边做基准，另一边按原比例推出来。
    /// 对角始终钉住不动。
    /// </summary>
    private static PointF SquareHandlePoint(Shape shape, ShapeHandle handle, PointF to)
    {
        var b = shape.Bounds;
        if (b.Width < 1 || b.Height < 1) return to;

        // 对角（不动的那个角）
        float anchorX = handle is ShapeHandle.TopLeft or ShapeHandle.BottomLeft ? b.Right : b.Left;
        float anchorY = handle is ShapeHandle.TopLeft or ShapeHandle.TopRight ? b.Bottom : b.Top;

        float w = Math.Abs(to.X - anchorX);
        float h = Math.Abs(to.Y - anchorY);
        if (w < 2 || h < 2) return to;

        // 以变化更大的方向为准
        if (w / b.Width >= h / b.Height)
            h = w * b.Height / b.Width;
        else
            w = h * b.Width / b.Height;

        return new PointF(
            anchorX + Math.Sign(to.X - anchorX) * w,
            anchorY + Math.Sign(to.Y - anchorY) * h);
    }

    // ============================ 工具 ============================

    private void HandleToolClick(ToolId id)
    {
        switch (id)
        {
            case ToolId.Rect:
            case ToolId.Ellipse:
            case ToolId.Arrow:
            case ToolId.Pen:
            case ToolId.Mosaic:
            case ToolId.Text:
            case ToolId.Number:
                // 粘性：再点一次同一个工具就退出
                _activeTool = _activeTool == id ? ToolId.None : id;
                if (_activeTool == ToolId.None) _editor.Pending = null;
                // 工具变了，样式条可能要出现或消失 → 重新算位置
                UpdateToolbarOrigin();
                break;

            case ToolId.Undo:
                if (!_editor.Undo()) Toast("没有可撤销的标注");
                break;

            case ToolId.Redo:
                if (!_editor.Redo()) Toast("没有可重做的标注");
                break;

            case ToolId.Ocr:
                // 覆盖模式：识别出的文字块直接贴在截图原位置（不弹结果面板）
                if (_settings.OcrOverlay) DoOcrOverlay(translate: false);
                else DoOcr(false);
                return;

            case ToolId.Translate:
                // 覆盖模式：译文直接贴在截图内容上，不开结果小窗
                if (_settings.TranslateOverlay) DoOcrOverlay(translate: true);
                else DoOcr(true);
                return;

            case ToolId.Pin:
            {
                // 固定到屏幕：把当前选区（含标注）烘成位图，交给托盘层开一个贴图悬浮窗
                Bitmap pinned;
                try
                {
                    ResolveSourceAppName();
                    pinned = RenderSelection();
                }
                catch
                {
                    Toast("生成贴图失败");
                    break;
                }
                Hide();
                Pinned?.Invoke(pinned);
                Close();
                return;
            }

            case ToolId.SaveAs:
                Finish(FinishIntent.SaveAs);
                return;

            case ToolId.Save:
                Finish(FinishIntent.Save);
                return;

            case ToolId.Copy:
                Finish(FinishIntent.Copy);
                return;

            case ToolId.Picker:
                PickColor();
                break;

            case ToolId.Cancel:
                Close();
                return;

            case ToolId.Done:
                Finish(FinishIntent.CopyAndSave);
                return;
        }

        Invalidate();
    }

    /// <summary>
    /// 改颜色/粗细时，如果当前选中了某条标注就直接改它（主流截图工具同款），
    /// 否则只更新"下次画用的样式"。改动也记一步撤销。
    /// </summary>
    private void ApplyStyleToSelected(Action<Shape> apply)
    {
        var sel = _editor.Selected;
        if (sel is null) return;
        var snap = _editor.BeginEdit(sel);
        apply(sel);
        _editor.EndEdit(sel, snap);
        Invalidate();
    }

    private void ApplyStyleHit(StyleHit hit)
    {
        switch (hit.Kind)
        {
            case StyleHitKind.Color when hit.Index >= 0 && hit.Index < StyleBar.Palette.Length:
                _strokeColor = StyleBar.Palette[hit.Index];
                _settings.AnnotationColor = Config.Settings.ToHex(_strokeColor);
                _settings.Save();
                ApplyStyleToSelected(shape => shape.Color = _strokeColor);
                Toast("颜色 " + _settings.AnnotationColor);
                break;

            case StyleHitKind.Width when hit.Index >= 0 && hit.Index < StyleBar.Widths.Length:
                _strokeWidth = StyleBar.Widths[hit.Index];
                _settings.AnnotationWidth = _strokeWidth;
                _settings.Save();
                ApplyStyleToSelected(shape => shape.Width = _strokeWidth);
                Toast($"线宽 {_strokeWidth:0.#}");
                break;

            case StyleHitKind.Fill:
                _fillEnabled = !_fillEnabled;
                ApplyStyleToSelected(shape => shape.IsFilled = _fillEnabled);
                Toast(_fillEnabled ? "实心填充" : "空心轮廓");
                break;
        }

        Invalidate();
    }

    private static bool IsShapeTool(ToolId id) => id
        is ToolId.Rect or ToolId.Ellipse or ToolId.Arrow or ToolId.Pen or ToolId.Mosaic or ToolId.Text
        or ToolId.Number;

    // ============================ 画标注 ============================

    /// <summary>
    /// 客户区坐标 → 选区局部坐标。
    /// 标注对象存的一律是局部坐标，绘制预览时 +选区原点、导出时不用变换。
    /// 交互时拿到的鼠标坐标是客户区的，必须先转 —— 忘了转就是整体偏移一个选区左上角。
    /// </summary>
    private Point ToSelectionLocal(Point p)
        => new(p.X - _sel.Rect.Left, p.Y - _sel.Rect.Top);

    private void BeginDraw(Point p)
    {
        // 开始画新的就把旧的选中甩掉（不然控制点还挂在老形状上，像没画出来）
        if (_editor.Selected is not null) _editor.Selected = null;

        if (_activeTool == ToolId.Text)
        {
            StartTextInput(p);
            return;
        }

        // 序号：点击即放置，不拖拽；工具保持激活，连着点自动 1、2、3…
        if (_activeTool == ToolId.Number)
        {
            var n = ToSelectionLocal(p);
            _editor.Commit(new NumberShape
            {
                Center = n,
                Number = _editor.NextNumber(),
                Radius = 15f + _strokeWidth,
                Color = _strokeColor,
                Width = _strokeWidth,
                IsFilled = _fillEnabled,
            });
            Invalidate();
            return;
        }

        _mode = DragMode.Draw;
        var local = ToSelectionLocal(p);
        _dragStart = local; // 注意：Draw 模式下 _dragStart 是局部坐标，其他模式下是客户区坐标
        _editor.Pending = CreateShape(_activeTool, local, local);
    }

    private void UpdateDraw(Point p)
    {
        var s = _editor.Pending;
        if (s is null) return;

        var q = ToSelectionLocal(p);

        switch (s)
        {
            case RectShape r:
            {
                var rect = SelectionModel.RectFromDrag(_dragStart, q, ModifierKeys.HasFlag(Keys.Shift));
                r.Rect = new RectangleF(rect.X, rect.Y, rect.Width, rect.Height);
                break;
            }
            case ArrowShape a:
                a.End = q;
                break;
            case PenShape pen:
                pen.Points.Add(q);
                break;
            case MosaicShape m:
            {
                var rect = SelectionModel.RectFromDrag(_dragStart, q, false);
                m.Rect = new RectangleF(rect.X, rect.Y, rect.Width, rect.Height);
                break;
            }
        }
    }

    private void EndDraw(Point p)
    {
        var s = _editor.Pending;
        _editor.Pending = null;
        if (s is null) return;

        // 太小的形状当误触丢掉
        var b = s.Bounds;
        bool tooSmall = s switch
        {
            PenShape pen => pen.Points.Count < 2,
            _ => b.Width < 3 || b.Height < 3,
        };
        if (tooSmall) return;

        _editor.Commit(s);
    }

    private Shape CreateShape(ToolId tool, Point a, Point b)
    {
        var color = _strokeColor;
        float width = _strokeWidth;

        switch (tool)
        {
            case ToolId.Ellipse:
                return new RectShape { IsEllipse = true, Rect = new RectangleF(a.X, a.Y, 0, 0), Color = color, Width = width, IsFilled = _fillEnabled };
            case ToolId.Arrow:
                return new ArrowShape { Start = a, End = b, Color = color, Width = width };
            case ToolId.Pen:
            {
                var pen = new PenShape { Color = color, Width = width };
                pen.Points.Add(a);
                return pen;
            }
            case ToolId.Mosaic:
                return new MosaicShape { Rect = new RectangleF(a.X, a.Y, 0, 0), Color = color };
            default:
                return new RectShape { Rect = new RectangleF(a.X, a.Y, 0, 0), Color = color, Width = width, IsFilled = _fillEnabled };
        }
    }

    // ============================ 文字输入 ============================

    private float PhysicalToLogicalScale()
    {
        // 窗口客户区逻辑宽 vs 物理宽
        int logicalW = Math.Max(1, ClientSize.Width);
        return _frozen.Width / (float)logicalW;
    }

    private void StartTextInput(Point p)
    {
        float scale = PhysicalToLogicalScale();

        // 标注对象存局部坐标；TextBox 是真控件，要用客户区坐标（再除以 DPI 缩放）
        _textTarget = new TextShape
        {
            Origin = ToSelectionLocal(p),
            Color = _strokeColor,
            FontSize = 26f + _strokeWidth * 1.5f,
        };
        _textInput = new TextBox
        {
            BorderStyle = BorderStyle.FixedSingle,
            BackColor = Color.FromArgb(255, 44, 44, 42),
            ForeColor = Color.White,
            Font = new Font("Microsoft YaHei", Math.Max(8f, 15f / scale), FontStyle.Bold),
            Width = (int)(360 / scale),
            Height = (int)(34 / scale),
            Left = (int)(p.X / scale),
            Top = (int)(p.Y / scale),
            ImeMode = ImeMode.On,
        };
        _textInput.KeyDown += TextInput_KeyDown;
        Controls.Add(_textInput);
        _textInput.Focus();
    }

    private void TextInput_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Enter)
        {
            e.SuppressKeyPress = true;
            CommitTextInput();
        }
        else if (e.KeyCode == Keys.Escape)
        {
            e.SuppressKeyPress = true;
            CancelTextInput();
        }
    }

    private void CommitTextInput()
    {
        if (_textInput is null || _textTarget is null) return;

        string text = _textInput.Text;
        // 先抓住引用再取消：CancelTextInput 会把 _textTarget 置 null，
        // 之后再用它就空引用了（这条曾经让「按回车提交文字」直接弹错）。
        var target = _textTarget;

        CancelTextInput();

        if (string.IsNullOrWhiteSpace(text)) return;

        target.Text = text;
        _editor.Commit(target);
        Invalidate();
    }

    private void CancelTextInput()
    {
        if (_textInput is not null)
        {
            try
            {
                Controls.Remove(_textInput);
                _textInput.Dispose();
            }
            catch { }
            _textInput = null;
        }
        _textTarget = null;
    }

    // ============================ 键盘 ============================

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (_textInput is not null) return;

        bool ctrl = e.Control;

        if (ctrl && e.KeyCode == Keys.A)
        {
            _sel.Rect = ClientRect;
            _editor.Clear();
            UpdateToolbarOrigin();
            Invalidate();
            e.SuppressKeyPress = true;
            return;
        }

        switch (e.KeyCode)
        {
            case Keys.Delete:
            case Keys.Back:
                // 删掉选中的标注（可 Ctrl+Z 撤销）
                if (_editor.Selected is not null)
                {
                    _editor.DeleteSelected();
                    Invalidate();
                    e.SuppressKeyPress = true;
                    return;
                }
                break;

            case Keys.Escape:
                if (_overlayBlocks is not null)
                {
                    // 覆盖展示中：Esc 先收起可选中文本层，不直接关窗口
                    _overlayBlocks = null;
                    ClearOverlayTextBoxes();
                    Invalidate();
                    e.SuppressKeyPress = true;
                    return;
                }
                if (_editor.Selected is not null) { _editor.Selected = null; Invalidate(); }
                else if (_editor.Pending is not null) { _editor.Pending = null; _mode = DragMode.None; Invalidate(); }
                else Close();
                e.SuppressKeyPress = true;
                return;

            case Keys.Tab:
                // 智能选区：切到更大一层的容器（控件 → 窗口）
                if (!_sel.HasSelection && _smartRect.Width > 0 && _smartProbing == 0 && _textInput is null)
                {
                    var anchor = _lastProbePt.X < 0 ? _smartRect.Location : _lastProbePt;
                    BeginProbe(anchor, parent: true);
                    e.SuppressKeyPress = true;
                }
                return;

            case Keys.Enter:
                if (_sel.HasSelection) { Finish(FinishIntent.CopyAndSave); e.SuppressKeyPress = true; }
                return;
        }

        // 工具/动作快捷键：从设置表匹配（设置页可自定义），匹配到就执行
        string pressed = HotkeyFromKeys(e);
        if (pressed.Length > 0)
        {
            foreach (var (id, _, _) in Settings.DefaultToolHotkeys)
            {
                var hk = _settings.GetToolHotkey(id);
                if (hk.Length > 0 && hk.Equals(pressed, StringComparison.OrdinalIgnoreCase))
                {
                    switch (id)
                    {
                        case ToolId.Copy: Finish(FinishIntent.Copy); break;
                        case ToolId.SaveAs: Finish(FinishIntent.SaveAs); break;
                        default: HandleToolClick(id); break;
                    }
                    e.SuppressKeyPress = true;
                    return;
                }
            }
        }
    }

    /// <summary>
    /// 把按键事件规范化成与设置页录制器一致的键串（"Ctrl+R"、"N"、"PrtSc"…）。
    /// Enter/Esc/Tab 等固定键返回空 —— 它们不参与工具热键。
    /// </summary>
    private static string HotkeyFromKeys(KeyEventArgs e)
    {
        var key = e.KeyCode;
        if (key is Keys.ControlKey or Keys.Menu or Keys.ShiftKey or Keys.LWin or Keys.RWin)
            return "";
        if (key is Keys.Escape or Keys.Enter or Keys.Tab or Keys.Back or Keys.Delete)
            return "";

        bool standalone = key is >= Keys.F1 and <= Keys.F24
            or Keys.PrintScreen or Keys.Insert or Keys.Space or Keys.Home or Keys.End;
        if (!e.Control && !e.Alt && !e.Shift && !standalone)
        {
            // 无修饰：只认字母和数字单键
            if (key is >= Keys.A and <= Keys.Z) return key.ToString();
            if (key is >= Keys.D0 and <= Keys.D9) return ((char)('0' + (key - Keys.D0))).ToString();
            return "";
        }

        var parts = new List<string>();
        if (e.Control) parts.Add("Ctrl");
        if (e.Alt) parts.Add("Alt");
        if (e.Shift) parts.Add("Shift");
        parts.Add(key switch
        {
            >= Keys.A and <= Keys.Z => key.ToString(),
            >= Keys.D0 and <= Keys.D9 => ((char)('0' + (key - Keys.D0))).ToString(),
            >= Keys.F1 and <= Keys.F24 => key.ToString(),
            Keys.PrintScreen => "PrtSc",
            Keys.Space => "Space",
            Keys.Insert => "Insert",
            Keys.Home => "Home",
            Keys.End => "End",
            _ => key.ToString(),
        });
        return string.Join("+", parts);
    }

    private void SetTool(ToolId id)
    {
        if (!_sel.HasSelection) return;
        _activeTool = _activeTool == id ? ToolId.None : id;
        UpdateToolbarOrigin();
        Invalidate();
    }

    // ============================ 出货 ============================

    private void Finish(FinishIntent action)
    {
        if (!_sel.HasSelection)
        {
            Toast("先框选一块区域");
            return;
        }

        Bitmap bmp;
        try
        {
            ResolveSourceAppName();
            bmp = RenderSelection();
        }
        catch
        {
            Toast("生成图片失败");
            return;
        }

        Hide();
        Finished?.Invoke(bmp, action);
        Close();
    }

    /// <summary>把选区裁出来并把标注烘进位图。预览和导出走的是同一套 Draw。</summary>
    private Bitmap RenderSelection()
    {
        var r = _sel.Rect;
        var dest = new Bitmap(Math.Max(1, r.Width), Math.Max(1, r.Height), PixelFormat.Format32bppRgb);
        try
        {
            using (var g = Graphics.FromImage(dest))
            {
                g.InterpolationMode = InterpolationMode.NearestNeighbor;
                g.PixelOffsetMode = PixelOffsetMode.Half;
                g.DrawImage(_frozen, new Rectangle(0, 0, r.Width, r.Height), r, GraphicsUnit.Pixel);

                // 标注存的是选区局部坐标，而输出位图的原点就是选区左上角 → 直接画，不要再变换。
                // （曾经写成 TranslateTransform(-r.Left, -r.Top)，导出结果会整体偏移。）
                _editor.DrawAll(g, _frozen, r);
            }
        }
        catch
        {
            dest.Dispose();
            throw;
        }
        return dest;
    }

    private void DoOcr(bool translate)
    {
        if (!_sel.HasSelection)
        {
            Toast("先框选一块区域");
            return;
        }

        Bitmap bmp;
        try
        {
            bmp = RenderSelection();
        }
        catch
        {
            Toast("生成图片失败");
            return;
        }

        Hide();
        OcrRequested?.Invoke(bmp, translate);
        Close();
    }

    // ---- 覆盖翻译：译文贴在截图原位置 ----

    private bool _overlayBusy;

    /// <summary>
    /// 覆盖译文块：位置 + 文字 + 估计的原图底色/对比字色 + 理想字号。
    /// SourceLineHeight 是该块对应 OCR 行的原始像素高度 —— 用它拟合字号，
    /// 让覆盖文字和截图里的字一样大（不是拍脑袋 clamp 到 9~26）。
    /// </summary>
    private sealed class OverlayBlock
    {
        public RectangleF Rect;
        public string Text = "";
        public Color Back;
        public Color Fore;
        public float IdealPx;
        public float SourceLineHeight;

        /// <summary>文字提取：一行一个块、不换行（换行就等于把原文重新折行，位置和字号全对不上）。
        /// 覆盖翻译：译文长度和原文不同，必须允许换行。</summary>
        public bool Wrap = true;

        /// <summary>原始 OCR 文本。字号要靠它反解（译文长度不同，不能拿它当尺子）。</summary>
        public string SrcText = "";

        /// <summary>原文字形墨迹宽度（物理像素）。0 = 直接用 Rect.Width。字号按它反解。</summary>
        public float InkWidth;

        /// <summary>原文字形墨迹高度（物理像素）。0 = 直接用 Rect.Height。拉丁行靠它反解字号。</summary>
        public float InkHeight;

        /// <summary>最终用上的字号（逻辑像素），诊断用。</summary>
        public int UsedFontPx;

        /// <summary>最终选中的字族，诊断用。</summary>
        public string UsedFontFamily = "";
    }

    private List<OverlayBlock>? _overlayBlocks;

    /// <summary>
    /// 覆盖展示的可选中文本层：每块一个真 TextBox（I-beam 光标、能拖选、Ctrl+C 复制）。
    /// 参考截图工具的主流做法——译文不是画死的位图，而是一层真实文本控件。
    /// </summary>
    private readonly List<TextBox> _overlayTextBoxes = new();

    /// <summary>
    /// 逐块算出「和原文文字一样大」的字号（逻辑像素）。
    /// 两条判据按内容分工，这是踩过坑之后的结论：
    ///   · 含中文的行 → **按墨迹宽度反解**。汉字宽度恰好等于 1em 且与字体无关，
    ///     同一串文字宽度随字号单调，二分就能还原原字号。
    ///   · 纯拉丁的行 → **按墨迹高度反解**。拉丁字母在雅黑/黑体之间宽度差异很大，
    ///     用宽度会偏 1~2px；而"字高 / 字号"基本是个常数（有下伸部 ≈0.86，无下伸部 ≈0.70）。
    /// 都算不出来才退回 OCR 行高 ×0.82 —— 检测框对小字有高度下限，只能兜底。
    /// </summary>
    private static (int Px, string Family)[] ComputeFonts(IReadOnlyList<OverlayBlock> blocks, float scale)
    {
        float s = Math.Max(0.1f, scale);
        var raw = new int[blocks.Count];
        for (int i = 0; i < blocks.Count; i++)
        {
            var b = blocks[i];
            float fallbackSrc = b.SourceLineHeight > 0 ? b.SourceLineHeight : b.IdealPx;
            int fallbackPx = Math.Max(8, (int)Math.Round(fallbackSrc * 0.82f / s));
            if (string.IsNullOrWhiteSpace(b.SrcText))
            {
                raw[i] = fallbackPx;
                continue;
            }

            float targetW = (b.InkWidth > 0 ? b.InkWidth : b.Rect.Width) / s;
            float inkH = (b.InkHeight > 0 ? b.InkHeight : b.Rect.Height) / s;

            int px;
            if (ContainsCjk(b.SrcText))
            {
                // 汉字宽度恰好 1em、与字体无关 → 宽度反解最准，别再拿高度掺和
                px = FitFontPxByWidth(b.SrcText, targetW, fallbackPx);
            }
            else
            {
                // 纯拉丁：宽度反解保证「排出来和原文一样宽」（视觉上最显眼的就是这一条），
                // 高度反解补正字宽差异带来的整体偏差。按 2:1 加权，脚优先。
                int byW = FitFontPxByWidth(b.SrcText, targetW, fallbackPx);
                int byH = EstimatePxByInkHeight(inkH, b.SrcText);
                px = byH > 0 ? (int)Math.Round((byW * 2 + byH) / 3.0) : byW;
            }
            raw[i] = Math.Max(8, px);
        }

        // 抖动吸附（±1px）：同样的字不同行算成 16/17 交替，看着就是「一行一个字号」
        var sorted = raw.OrderBy(v => v).ToArray();
        int median = sorted[sorted.Length / 2];
        for (int i = 0; i < raw.Length; i++)
            if (Math.Abs(raw[i] - median) <= 1) raw[i] = median;

        var result = new (int, string)[blocks.Count];
        for (int i = 0; i < blocks.Count; i++) result[i] = (raw[i], OverlayFontFamily);
        return result;
    }

    /// <summary>按墨迹高度反解字号（只对纯拉丁文本可靠）。</summary>
    private static int EstimatePxByInkHeight(float inkHeight, string text)
    {
        if (inkHeight <= 2f) return 0;
        // 有下伸部（g/j/p/q/y 等）时墨迹从字母上缘一直到底缘 ≈0.86em；
        // 没有下伸部时只有上缘到基线 ≈0.70em。实测黑体 13px：9px / 11px。
        bool descender = text.Any(c => "gjpqyQJ,;()[]{}|$@".Contains(c));
        float ratio = descender ? 0.86f : 0.70f;
        return Math.Max(8, (int)Math.Round(inkHeight / ratio));
    }

    /// <summary>
    /// 是否含汉字/假名（**不含**全角标点 U+FF00~FFEF）。
    /// 以前写成 c &gt;= 0x2E80 就把全角「－」「，」也算中文，
    /// 纯拉丁行因此误走宽度分支（字号偏大一号）。
    /// </summary>
    private static bool ContainsCjk(string text) =>
        text.Any(c => (c >= 0x3040 && c <= 0x30FF) ||     // 平假名/片假名
                      (c >= 0x3400 && c <= 0x4DBF) ||     // 扩展 A
                      (c >= 0x4E00 && c <= 0x9FFF) ||     // 基本汉字
                      (c >= 0xF900 && c <= 0xFAFF));      // 兼容汉字

    /// <summary>覆盖层统一用的字族（雅黑：中文 UI 最常见，字形和截图原文字最接近）。</summary>
    private const string OverlayFontFamily = "Microsoft YaHei";

    private const TextFormatFlags OverlayMeasureFlags =
        TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;

    /// <summary>
    /// 在给定的 OCR 框里找出**真正的墨迹范围**（bmp 坐标），并顺便采样原文字颜色。
    /// PP-OCR 的检测框经过 unclip 膨胀，且对小字有下限：13px 的字可能得到一个 20px 高的框，
    /// 拿框高当字号会把小字放大、把只含大写字母的标题缩小。墨迹范围才是可信依据。
    /// inkColor 取「明显偏离背景」那批像素的均值 —— 覆盖上去的字色才和原文一致
    /// （之前用推算的高对比色，原文字是 #D8D8D8 却盖成近白，一眼就能看出是贴上去的）。
    /// </summary>
    private static Rectangle MeasureInkBox(Bitmap bmp, Rectangle box, Color bg, out Color inkColor)
    {
        inkColor = Color.Empty;
        box.Intersect(new Rectangle(0, 0, bmp.Width, bmp.Height));
        if (box.Width <= 0 || box.Height <= 0) return Rectangle.Empty;

        int minX = int.MaxValue, minY = int.MaxValue, maxX = -1, maxY = -1;
        // 按「偏离底色的程度」分桶（每桶 32），最后取最高有量的那桶均值 = 最纯的墨迹色。
        // 直接对全部墨迹像素求均值会被抗锯齿过渡像素拉暗（实测 214 的字被采成 177）。
        const int Buckets = 24;
        var sumR = new long[Buckets];
        var sumG = new long[Buckets];
        var sumB = new long[Buckets];
        var cnt = new int[Buckets];
        BitmapData? d = null;
        try
        {
            if (Image.GetPixelFormatSize(bmp.PixelFormat) == 32)
            {
                d = bmp.LockBits(box, ImageLockMode.ReadOnly, bmp.PixelFormat);
                unsafe
                {
                    for (int y = 0; y < box.Height; y++)
                    {
                        var p = (byte*)((byte*)d.Scan0 + y * d.Stride);
                        for (int x = 0; x < box.Width; x++)
                        {
                            int i = x * 4;
                            int r = p[i + 2], g = p[i + 1], b = p[i];
                            int diff = Math.Abs(r - bg.R) + Math.Abs(g - bg.G) + Math.Abs(b - bg.B);
                            if (diff < 90) continue;   // 和底色接近 → 是背景
                            if (x < minX) minX = x;
                            if (x > maxX) maxX = x;
                            if (y < minY) minY = y;
                            if (y > maxY) maxY = y;
                            int bi2 = Math.Min(Buckets - 1, diff / 32);
                            sumR[bi2] += r; sumG[bi2] += g; sumB[bi2] += b; cnt[bi2]++;
                        }
                    }
                }
            }
            else
            {
                for (int y = 0; y < box.Height; y++)
                    for (int x = 0; x < box.Width; x++)
                    {
                        var c = bmp.GetPixel(box.X + x, box.Y + y);
                        int diff = Math.Abs(c.R - bg.R) + Math.Abs(c.G - bg.G) + Math.Abs(c.B - bg.B);
                        if (diff < 90) continue;
                        if (x < minX) minX = x;
                        if (x > maxX) maxX = x;
                        if (y < minY) minY = y;
                        if (y > maxY) maxY = y;
                        int bi2 = Math.Min(Buckets - 1, diff / 32);
                        sumR[bi2] += c.R; sumG[bi2] += c.G; sumB[bi2] += c.B; cnt[bi2]++;
                    }
            }
        }
        catch { return Rectangle.Empty; }
        finally
        {
            if (d is not null) try { bmp.UnlockBits(d); } catch { }
        }

        if (maxX < 0 || maxY < 0) return Rectangle.Empty;

        // 从「最纯」往下找第一个有足够像素的桶
        for (int b2 = Buckets - 1; b2 >= 0; b2--)
        {
            if (cnt[b2] < 4) continue;
            inkColor = Color.FromArgb((int)(sumR[b2] / cnt[b2]), (int)(sumG[b2] / cnt[b2]),
                                      (int)(sumB[b2] / cnt[b2]));
            break;
        }
        return new Rectangle(box.X + minX, box.Y + minY, maxX - minX + 1, maxY - minY + 1);
    }

    private static int MeasureTextWidth(string text, int px, string family = OverlayFontFamily)
    {
        using var f = new Font(family, px, FontStyle.Regular, GraphicsUnit.Pixel);
        return TextRenderer.MeasureText(text, f, new Size(int.MaxValue, int.MaxValue),
            OverlayMeasureFlags | TextFormatFlags.SingleLine).Width;
    }

    /// <summary>
    /// 用「原文墨迹宽度」反解字号：同一串文字在固定字体下宽度随字号单调增长，
    /// 所以二分找最接近的 px 就能还原截图原本的字号，和 OCR 框高无关。
    /// 这是唯一能同时应付 13px 正文、24px 标题、中英混排的可靠办法。
    /// </summary>
    private static int FitFontPxByWidth(string text, float targetWidth, int fallbackPx,
                                        string family = OverlayFontFamily,
                                        int minPx = 8, int maxPx = 60)
    {
        if (string.IsNullOrWhiteSpace(text) || targetWidth <= 4f) return fallbackPx;

        int lo = minPx, hi = maxPx, best = fallbackPx;
        float bestErr = float.MaxValue;
        while (lo <= hi)
        {
            int mid = (lo + hi) / 2;
            int w = MeasureTextWidth(text, mid, family);
            float err = Math.Abs(w - targetWidth);
            if (err < bestErr) { bestErr = err; best = mid; }
            if (w < targetWidth) lo = mid + 1;
            else hi = mid - 1;
        }
        return best;
    }

    private void CreateOverlayTextBoxes()
    {
        ClearOverlayTextBoxes();
        if (_overlayBlocks is null || _overlayBlocks.Count == 0) return;

        float scale = PhysicalToLogicalScale();
        // 注意：ClientRect 是**物理**像素（_frozen 的尺寸），控件用逻辑坐标，
        // 所以这里换算成逻辑尺寸；再和 ClientSize 取大 —— 建句柄之前 ClientSize 会是 0，
        // 只用它会把框宽压成 8px、字号被一路缩小（自测里就踩过）。
        int clientW = Math.Max(16, Math.Max(ClientSize.Width,
            (int)Math.Round(_frozen.Width / Math.Max(0.1f, scale))));
        int clientH = Math.Max(16, Math.Max(ClientSize.Height,
            (int)Math.Round(_frozen.Height / Math.Max(0.1f, scale))));

        // ---- 全图统一字号（关键）----
        // 字号 + 字族：逐块用「原文墨迹宽度反解」，再把 ±1px 的抖动吸附到中位数。
        var resolved = ComputeFonts(_overlayBlocks, scale);

        for (int bi = 0; bi < _overlayBlocks.Count; bi++)
        {
            var blk = _overlayBlocks[bi];
            if (string.IsNullOrWhiteSpace(blk.Text)) continue;

            // 物理坐标 → 控件用的逻辑坐标（和 StartTextInput 同一套换算）
            var rect = new RectangleF(
                blk.Rect.X / scale, blk.Rect.Y / scale,
                blk.Rect.Width / scale, blk.Rect.Height / scale);

            int startPx = Math.Max(8, resolved[bi].Px);
            string family = resolved[bi].Family;

            // 宽度：**先想办法把框加宽，而不是缩字号**。
            // 以前框宽 = OCR 框宽 + 4，而 OCR 框是紧贴墨迹的，同一句话用雅黑排出来
            // 常宽出几个像素，于是那一行被 MakeFitFont 悄悄缩小一号 —— 又一行一个字号。
            // 现在允许向右扩到选区边界（同一行里扩宽不会遮住别的内容）。
            int maxW = Math.Max(8, clientW - 2 - (int)Math.Round(rect.X));
            int naturalW = Math.Max(8, (int)Math.Round(rect.Width) + 5);
            int availH = Math.Max(8, (int)Math.Round(rect.Height) + 4);

            var font = new Font(family, startPx, FontStyle.Regular, GraphicsUnit.Pixel);
            int boxW;
            if (blk.Wrap)
            {
                // 译文块：长度和原文不同，本来就靠换行+缩字号，宽度守住原框
                boxW = Math.Min(naturalW, maxW);
                var fitted = MakeFitFont(blk.Text, startPx, boxW, availH, wrap: true, family);
                font.Dispose();
                font = fitted;
            }
            else
            {
                // 提取文字：保持字号，必要时把框往右扩
                int needW = TextRenderer.MeasureText(blk.Text, font, new Size(int.MaxValue, int.MaxValue),
                    OverlayMeasureFlags | TextFormatFlags.SingleLine).Width;
                boxW = Math.Min(Math.Max(naturalW, needW + 6), maxW);
                if (boxW < needW + 6)
                {
                    // 顶到选区右边界还装不下，只能缩字号
                    var fitted = MakeFitFont(blk.Text, startPx, boxW, availH, wrap: false, family);
                    font.Dispose();
                    font = fitted;
                }
            }
            if (boxW < 8) boxW = 8;

            // 单行模式不换行 → 框高只要装得下一行，再垂直居中对齐原文字
            int boxH = blk.Wrap
                ? Math.Max(availH, font.Height + 2)
                : Math.Max(font.Height + 2, Math.Min(availH, font.Height + 6));
            int boxY = (int)Math.Round(rect.Y) - (boxH - (int)Math.Round(rect.Height)) / 2;
            boxY = Math.Max(0, Math.Min(boxY, Math.Max(0, clientH - boxH)));

            var boxLogical = new Rectangle(
                Math.Max(0, (int)Math.Round(rect.X) - 1), boxY, boxW, Math.Max(8, boxH));

            var tb = new TextBox
            {
                Text = blk.Text,
                ReadOnly = true,
                Multiline = true,
                BorderStyle = BorderStyle.None,
                BackColor = blk.Back,
                ForeColor = blk.Fore,
                Font = font,
                Bounds = boxLogical,
                Cursor = Cursors.IBeam,
                // 左对齐：居中会让短文本漂到框中间，和原文位置完全对不上
                TextAlign = HorizontalAlignment.Left,
                WordWrap = blk.Wrap,
                ShortcutsEnabled = true,     // Ctrl+C / Ctrl+A 等原生快捷键可用
                TabStop = false,
            };
            // 记真字号（em px）：Font.Height 是行高（≈em×1.35），以前拿它当字号，
            // 日志一直显示 23px 让人以为 17px 没生效，白查一轮。
            blk.UsedFontPx = (int)Math.Round(font.Size);
            blk.UsedFontFamily = family;
            // 只读 TextBox 默认仍可选中文字；保证点进去不是十字移动光标
            _overlayTextBoxes.Add(tb);
            Controls.Add(tb);
            tb.BringToFront();
        }
    }

    /// <summary>
    /// 从 <paramref name="startPx"/> 往下找能装下的最大字号。
    /// 不换行时按宽度卡；换行时按「给这个宽度要折成多高」卡。
    /// </summary>
    private static Font MakeFitFont(string text, int startPx, int availW, int availH, bool wrap,
                                    string family = OverlayFontFamily)
    {
        const TextFormatFlags MeasureFlags = OverlayMeasureFlags;

        for (int px = startPx; px >= 8; px--)
        {
            var f = new Font(family, px, FontStyle.Regular, GraphicsUnit.Pixel);
            bool fits;
            if (wrap)
            {
                var sz = TextRenderer.MeasureText(text, f, new Size(availW, int.MaxValue),
                    MeasureFlags | TextFormatFlags.WordBreak);
                fits = sz.Height <= availH + 2;
            }
            else
            {
                var sz = TextRenderer.MeasureText(text, f, new Size(int.MaxValue, int.MaxValue),
                    MeasureFlags | TextFormatFlags.SingleLine);
                fits = sz.Width <= availW;
            }
            if (fits) return f;
            f.Dispose();
        }

        return new Font(family, 8, FontStyle.Regular, GraphicsUnit.Pixel);
    }

    private void ClearOverlayTextBoxes()
    {
        foreach (var tb in _overlayTextBoxes)
        {
            try { Controls.Remove(tb); } catch { }
            try { tb.Dispose(); } catch { }
        }
        _overlayTextBoxes.Clear();
    }

    /// <summary>
    /// 覆盖模式翻译：不关浮层，原地 OCR + 翻译，把有变化的行画成译文卡片
    /// 盖在原文字位置上。点任意处收起。
    /// </summary>
    private async void DoOcrOverlay(bool translate)
    {
        if (!_sel.HasSelection)
        {
            Toast("先框选一块区域");
            return;
        }
        if (_overlayBusy) return;

        Bitmap bmp;
        try
        {
            bmp = RenderSelection();
        }
        catch
        {
            Toast("生成图片失败");
            return;
        }

        _overlayBusy = true;
        _overlayBlocks = null;
        ClearOverlayTextBoxes();
        Toast("识别中…");
        Invalidate();

        try
        {
            // 1) OCR（引擎选择与结果面板一致：增强优先，缺模型回退系统）
            bool enhanced = string.Equals(_settings.OcrEngine, "enhanced", StringComparison.OrdinalIgnoreCase);
            OcrResult ocr;
            if (enhanced)
            {
                bool ready = await Task.Run(() => PpocrModels.Ready);
                if (!ready)
                {
                    Toast("准备增强模型…");
                    ready = await PpocrModels.EnsureReadyAsync(Toast);
                }
                if (ready)
                    ocr = await Task.Run(() => PaddleOcr.RecognizeAsync((Bitmap)bmp.Clone(), _settings.OcrLanguage));
                else
                    ocr = await Task.Run(() => SystemOcr.RecognizeAsync((Bitmap)bmp.Clone(), _settings.OcrLanguage));
            }
            else
            {
                ocr = await Task.Run(() => SystemOcr.RecognizeAsync((Bitmap)bmp.Clone(), _settings.OcrLanguage));
            }

            var lines = ocr.Lines.Where(l => !string.IsNullOrWhiteSpace(l.Text)).ToList();
            if (IsDisposed || !IsHandleCreated) return; // 等待期间窗口已关（async void 不能摸已释放窗体）
            if (lines.Count == 0)
            {
                Toast("没认出文字");
                return;
            }

            // 3) 智能合并：行 → 段落块，按钮短标签保持独立。
            //    合并后按块翻译，译文块才不会一行一个碎片。
            var merged = TranslationLayout.Merge(lines.Select(l => (l.Bounds, l.Text)).ToList());

            var blocks = new List<OverlayBlock>();
            var origin = _sel.Rect.Location;

            if (!translate)
            {
                // 提取文字的覆盖展示：**一行一块，不合并段落**。
                // 合并成段落块再贴回原位置必然是歪的：块矩形是几行的并集，
                // 文字却被拼成一行塞进去 → 换行、居中、字号跟着块走，跟原文完全对不上。
                // 逐行贴，矩形就是那一行本身，字号就是那一行的高度。
                foreach (var l in lines)
                {
                    var lr = l.Bounds;
                    if (lr.IsEmpty || lr.Width <= 0) continue;
                    // 底色用 OCR 框（含留白）估：框内字形像素占比小，颜色更接近纯背景
                    Color bg = TranslationLayout.EstimateBackground(bmp, lr);
                    // **位置和字号都以字形墨迹范围为准**，不用 OCR 框：
                    // 检测框被 unclip 膨胀过、小字还有高度下限，拿它当尺子必然偏。
                    // 扫描范围外扩 3px，避免框把字形切掉导致宽度偏小。
                    var scan = Rectangle.Round(lr);
                    scan.Inflate(3, 2);
                    var ink = MeasureInkBox(bmp, scan, bg, out var inkColor);
                    var use = ink.IsEmpty ? lr : ink;
                    string text = l.Text.Trim();
                    blocks.Add(new OverlayBlock
                    {
                        Rect = new RectangleF(origin.X + use.X, origin.Y + use.Y, use.Width, use.Height),
                        Text = text,
                        SrcText = text,
                        Back = bg,
                        // 字色直接取原文采样值：覆盖上去才像「原生替换」而不是贴了个新字
                        Fore = inkColor.IsEmpty ? TranslationLayout.ContrastTextColor(bg) : inkColor,
                        IdealPx = Math.Clamp(use.Height * 0.9f, 9f, 40f),
                        SourceLineHeight = lr.Height,
                        InkWidth = use.Width,
                        InkHeight = use.Height,
                        Wrap = false,     // 一行文字就是不换行
                    });
                }

                if (blocks.Count == 0)
                {
                    Toast("没认出文字");
                    return;
                }
                _overlayBlocks = blocks;
                CreateOverlayTextBoxes();
                Toast($"识别出 {blocks.Count} 行，文字可选中复制；点空白处收起");
                Invalidate();
                return;
            }

            // 4) 翻译（引擎链与结果面板一致；MixedTranslator 保证块数对齐、同语言块原样）
            string target = MixedTranslator.NormalizeLanguage(_settings.TranslateTarget);
            ITranslator translator;
            var ai = new PollinationsTranslator();
            var mm = new MyMemoryTranslator();
            // 覆盖翻译的引擎顺序：
            //   自动（默认） → **MyMemory 先、AI 兜底**。实测同样内容 MyMemory 4.3 s、AI 11.9 s
            //                  （出汉字越多 LLM 越慢）。覆盖翻译是「扫一眼就走」，快 3 倍更要紧。
            //   ai          → AI 优先（段落译文更通顺，代价是慢 2~3 倍）
            //   mymemory    → 只用 MyMemory（不碰 AI）
            string engine = _settings.TranslateEngine ?? "auto";
            translator = new CachingTranslator(
                engine.Equals("mymemory", StringComparison.OrdinalIgnoreCase) ? mm
                : engine.Equals("ai", StringComparison.OrdinalIgnoreCase) ? new ChainedTranslator(ai, mm)
                : new ChainedTranslator(mm, ai));

            string joined = string.Join("\n", merged.Select(b => b.Text));
            // keepIdentifiers=false：覆盖翻译的目的是替换 UI 文字，单词按钮标签（Settings/File）
            // 也要翻；文字提取（结果面板）才需要防标识符乱翻
            var tr = await MixedTranslator.TranslateAsync(joined, target, translator, keepIdentifiers: false,
                onProgress: (d, t2) =>
                {
                    // 进度回主线程再弹提示（合成/翻译都在后台线程，直接动界面会崩）
                    if (IsDisposed || !IsHandleCreated || t2 <= 0) return;
                    try
                    {
                        BeginInvoke(new Action(() =>
                        {
                            if (!IsDisposed && IsHandleCreated)
                                Toast(d == 0 ? $"翻译中…共 {t2} 行" : $"翻译中… {d}/{t2} 行");
                        }));
                    }
                    catch { /* 窗体已关 */ }
                });

            if (IsDisposed || !IsHandleCreated) return; // 翻译要几秒，期间窗口可能已被关掉

            if (tr.NothingToTranslate)
            {
                Toast(tr.EchoedSegments > 0
                    ? $"识别到 {tr.EchoedSegments} 行英文但翻不动，原文保留"
                    : "没有外文，原文保留");
                return;
            }

            // 5) 逐块比对：译文和原文不一样的块 → 估计原图底色，译文「原生替换」上去
            var outLines = tr.Text.Replace("\r\n", "\n").Split('\n');
            for (int i = 0; i < merged.Count && i < outLines.Length; i++)
            {
                string translated = outLines[i].Trim();
                string original = merged[i].Text.Trim();
                if (translated.Length == 0 || translated == original) continue;
                if (merged[i].Rect.IsEmpty || merged[i].Rect.Width <= 0) continue;

                var localRect = merged[i].Rect;
                // 底色从选区位图上采样（bmp 的原点 = 选区左上角，localRect 正好是其局部坐标）
                Color bg = TranslationLayout.EstimateBackground(bmp, localRect);
                // 原始墨迹宽度只有单行块才有意义（多行段落是几行的并集，宽度对不上）
                bool singleLine = merged[i].Text.IndexOf('\n') < 0 &&
                                  localRect.Height <= merged[i].MedianLineHeight * 1.6f;
                var inkScan = Rectangle.Round(localRect);
                inkScan.Inflate(3, 2);
                Color inkColor = Color.Empty;
                var ink = singleLine
                    ? MeasureInkBox(bmp, inkScan, bg, out inkColor)
                    : Rectangle.Empty;
                blocks.Add(new OverlayBlock
                {
                    Rect = new RectangleF(origin.X + localRect.X, origin.Y + localRect.Y,
                        localRect.Width, localRect.Height),
                    Text = translated,
                    SrcText = singleLine ? merged[i].Text.Trim() : "",
                    Back = bg,
                    Fore = inkColor.IsEmpty ? TranslationLayout.ContrastTextColor(bg) : inkColor,
                    IdealPx = Math.Clamp(merged[i].MedianLineHeight * 0.82f, 9f, 26f),
                    SourceLineHeight = merged[i].MedianLineHeight,
                    // 单行块：墨迹宽高就是译文的排版参考（宽度反解字号才准）
                    InkWidth = ink.IsEmpty ? 0f : ink.Width,
                    InkHeight = ink.IsEmpty ? 0f : ink.Height,
                });
            }

            if (blocks.Count == 0)
            {
                // 三种「没翻出来」要分开说：
                // ① 服务挂了 ② 服务正常但把原文吐回（文件名/标识符无解）③ 真的没有外文
                // 曾经把 ①② 都报成「没有外文，原文保留」，用户看到满屏英文直接以为坏了。
                Toast(tr.FailedSegments > 0 ? "翻译服务不可用，原文保留"
                    : tr.EchoedSegments > 0 ? $"识别到 {tr.EchoedSegments} 行英文但翻不动，原文保留"
                    : "没有外文，原文保留");
                return;
            }

            _overlayBlocks = blocks;
            CreateOverlayTextBoxes();
            if (tr.FailedSegments > 0)
                Toast($"部分块翻译失败（{tr.FailedSegments}），已保留原文");
            Invalidate();
        }
        catch (Exception ex)
        {
            Toast(ex.Message.Length > 20 ? ex.Message[..20] : ex.Message);
        }
        finally
        {
            _overlayBusy = false;
            bmp.Dispose();
            if (!IsDisposed && IsHandleCreated) Invalidate();
        }
    }

    /// <summary>
    /// 画覆盖块（没有文本层控件时的兜底路径）：底色填成原图估计底色，
    /// 字号规则与 CreateOverlayTextBoxes 完全一致——全图一个基准字号、左对齐、
    /// 提取文字单行不换行。两条路径规则必须一样，否则兜底时又变回「乱七八糟」。
    /// </summary>
    private void DrawOverlayBlocks(Graphics g)
    {
        if (_overlayBlocks is null) return;
        // 文字已由真实 TextBox 控件呈现（可选中/复制/I-beam 光标），
        // GDI 绘制这条路径只在没有控件时（如 demo 渲染）兜底，避免画两遍重影
        if (_overlayTextBoxes.Count > 0) return;

        float scale = PhysicalToLogicalScale();
        var client = ClientRect;

        // 字号规则与文本层路径共用同一套（宽度反解 + 抖动吸附），否则兜底时又变回「乱」
        var resolved = ComputeFonts(_overlayBlocks, scale);

        for (int bi = 0; bi < _overlayBlocks.Count; bi++)
        {
            var blk = _overlayBlocks[bi];
            if (string.IsNullOrWhiteSpace(blk.Text)) continue;
            var rect = blk.Rect;
            int startPx = Math.Max(8, resolved[bi].Px);
            string family = resolved[bi].Family;

            // 擦除边距：clamp(min(w,h)×0.15, 2, 6)+1 —— 同款
            float margin = Math.Clamp(Math.Min(rect.Width, rect.Height) * 0.15f, 2f, 6f) + 1f;
            var box = Rectangle.Round(RectangleF.Inflate(rect, margin, margin));

            int pad = 2;
            var textBox = new Rectangle(box.X + pad, box.Y + pad, box.Width - pad * 2, box.Height - pad * 2);

            Font? font = null;
            try
            {
                if (blk.Wrap)
                {
                    // 译文块：按给定宽度折行，装不下才缩字号
                    font = MakeFitFont(blk.Text, startPx, textBox.Width, textBox.Height, wrap: true, family);
                }
                else
                {
                    // 提取文字：先加宽到装得下，实在顶到边界才缩字号（绝不无谓缩字）
                    var probe = new Font(family, startPx, FontStyle.Regular, GraphicsUnit.Pixel);
                    int needW = TextRenderer.MeasureText(blk.Text, probe, new Size(int.MaxValue, int.MaxValue),
                        OverlayMeasureFlags | TextFormatFlags.SingleLine).Width;
                    probe.Dispose();
                    int boxW = Math.Max(box.Width, needW + pad * 2 + 4);
                    box.Width = Math.Min(boxW, Math.Max(box.Width, client.Right - box.X));
                    textBox = new Rectangle(box.X + pad, box.Y + pad,
                        Math.Max(8, box.Width - pad * 2), Math.Max(8, box.Height - pad * 2));
                    font = MakeFitFont(blk.Text, startPx, textBox.Width, textBox.Height, wrap: false, family);
                }

                box.Intersect(client);
                if (box.Width < 8 || box.Height < 8) continue;

                using (var back = new SolidBrush(blk.Back))
                    g.FillRectangle(back, box);

                // 左对齐 + 垂直居中：和文本层控件的排版一致，短文本不会漂到框中间
                var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding;
                flags |= blk.Wrap ? TextFormatFlags.WordBreak | TextFormatFlags.HorizontalCenter
                                  : TextFormatFlags.SingleLine;
                TextRenderer.DrawText(g, blk.Text, font, textBox, blk.Fore, flags);
            }
            finally
            {
                font?.Dispose();

            }
        }
    }

    private void PickColor()
    {
        var p = ToClientPhysical();
        if (p.X < 0 || p.Y < 0 || p.X >= _frozen.Width || p.Y >= _frozen.Height) return;

        var c = _frozen.GetPixel(p.X, p.Y);
        string hex = $"#{c.R:X2}{c.G:X2}{c.B:X2}";
        ClipboardWriter.CopyText(hex);
        Toast($"已复制 {hex}");
        Invalidate();
    }

    private void UpdateTooltip()
    {
        _tipTimer.Stop();
        _tipTool = ToolId.None;

        if (_hover == ToolId.None) return;

        _tipTimer.Interval = 320;
        _tipTimer.Start();
    }

    private void Toast(string msg)
    {
        _toast = msg;
        _toastTimer?.Dispose();
        _toastTimer = new System.Windows.Forms.Timer { Interval = 1600 };
        _toastTimer.Tick += (_, _) =>
        {
            _toast = null;
            _toastTimer?.Stop();
            Invalidate();
        };
        _toastTimer.Start();
        Invalidate();
    }

    // ============================ 演示（截图前的视觉自检用） ============================

    // 给 --selftest 用的测试入口（标注坐标回归测试）
    internal SelectionModel Selection => _sel;

    internal ShapeEditor Editor => _editor;

    internal Bitmap RenderSelectionImage() => RenderSelection();

    /// <summary>物理→逻辑的缩放比（诊断用）。</summary>
    internal float LogicalScale => PhysicalToLogicalScale();

    /// <summary>当前文本层控件数（诊断用）。</summary>
    internal int OverlayTextBoxCount => _overlayTextBoxes.Count;

    /// <summary>最近一次覆盖展示的块文字（诊断用：--overlay-demo 打印出来核对 OCR 结果）。</summary>
    internal string[] LastOverlayTexts =>
        _overlayBlocks?.Select(b => $"{b.Rect.X:0},{b.Rect.Y:0} {b.Rect.Width:0}x{b.Rect.Height:0}  " +
                                   $"墨迹宽={(b.InkWidth > 0 ? b.InkWidth : b.Rect.Width):0}  " +
                                   $"源行高={b.SourceLineHeight:0} 字号={b.UsedFontPx}px " +
                                   $"字族={b.UsedFontFamily}  {b.Text}").ToArray()
        ?? Array.Empty<string>();

    /// <summary>
    /// 把给定图片当冻结层、框选整张图、跑一次覆盖展示，然后把自己渲染成位图。
    /// 给 `--overlay-demo` 用：不依赖真实屏幕，能稳定回看覆盖效果（字号/位置对不对）。
    /// </summary>
    internal Bitmap? RunOverlayDemo(string imagePath, bool translate, int timeoutMs = 90000)
    {
        using (var src = new Bitmap(imagePath))
        {
            var frozen = new Bitmap(src.Width, src.Height, PixelFormat.Format32bppRgb);
            using (var g = Graphics.FromImage(frozen)) g.DrawImage(src, 0, 0, src.Width, src.Height);
            try { _frozen.Dispose(); } catch { }
        _frozen = frozen;
        }

        // 和 OnShown 完全一样：窗口按**物理像素**钉尺寸，让 WinForms 自己去缩放，
        // 这样 PhysicalToLogicalScale() 才是真实的（125% DPI 下 =1.25），否则测不出偏移。
        // 透明度的坑：构造函数里 Opacity = 0 会把 AllowTransparency 拉成 true，
        // 句柄一旦带上 WS_EX_LAYERED，**子控件就永远不绘制**（改回 Opacity=1 也去不掉样式）。
        // 所以两个都要清：先把 AllowTransparency 关掉，再把 Opacity 置 1，最后才建句柄。
        AllowTransparency = false;
        Opacity = 1.0;
        _ = Handle;
        // 必须真的 Show()：子控件（文本层）只在父窗体**可见**时才创建句柄、才绘制。
        // 以前只用 SetWindowPos 显示，窗体 Visible 仍是 false → 三个 TextBox 句柄全无、
        // 渲染图里当然一个字都没有（诊断里写的就是「句柄=无 可见=False」）。
        Show();
        Capture = false;   // OnShown 里为真实截图设了 Capture=true，demo 不需要（会抢鼠标）
        Application.DoEvents();
        // Show() 后 OnShown 已把窗口撑成整屏，这里钉回图片尺寸。
        // 必须用 WinForms 的属性设：裸 SetWindowPos 会被随后的布局流程覆盖回去，
        // 于是 PhysicalToLogicalScale() 算出 0.396，整层文字按错比例铺满全屏。
        ClientSize = new Size(_frozen.Width, _frozen.Height);
        Location = Point.Empty;
        TopMost = true;
        Application.DoEvents();

        _sel.Rect = new Rectangle(0, 0, _frozen.Width, _frozen.Height);

        // 没有消息循环时 await 之后的续跑会落到线程池线程，控件跨线程创建会渲染成乱文字
        // （实测画出 "Controls created on" 碎片）。给 demo 装上 WinForms 同步上下文，
        // 续跑由下面的 DoEvents 泵回来，和真实运行（Application.Run）一致。
        var prevCtx = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
        try
        {
            DoOcrOverlay(translate);

            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                Application.DoEvents();
                if (!_overlayBusy && _overlayBlocks is not null) break;
                Thread.Sleep(20);
            }
            Application.DoEvents();
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(prevCtx);
        }

        // 出图前把提示条摘掉：demo 的选框 = 整张图，提示条无处可躲，
        // 会正好盖住最后一行识别结果，干扰「字对不对」的判断。
        _toast = null;
        _toastTimer?.Stop();
        Invalidate();
        Application.DoEvents();

        // 抓两张候选：
        //   A) DrawToBitmap —— 会走 WM_PRINT，但 **EDIT 控件（TextBox）不一定响应**，
        //      实测文本层经常整个不见（画面里只剩冻结层原图）。
        //   B) 从屏幕直接抓 —— 窗口已 TOPMOST 钉在 (0,0)，尺寸就是 _frozen 的物理尺寸。
        // 用「和冻结层的差异像素数」选更可信的那张：文本层真上屏了，必然大量像素不同。
        // 这个数字本身也是判据——差异只有几千 = 那几个控件根本没画出来。
        var drawn = GrabViaDrawToBitmap();
        var copied = GrabViaScreen();
        int dDrawn = DiffPixelCount(drawn, _frozen);
        int dCopied = copied is null ? -1 : DiffPixelCount(copied, _frozen);
        DiagnosticOverlay = $"DrawToBitmap 差异={dDrawn}px  屏幕抓取差异={dCopied}px  " +
                            $"（文本层控件={_overlayTextBoxes.Count}）\n  窗口状态：{WindowDiagnostics()}";

        Bitmap shot;
        if (copied is not null && dCopied > dDrawn)
        {
            drawn.Dispose();
            shot = copied;
        }
        else
        {
            copied?.Dispose();
            shot = drawn;
        }

        Hide();
        return shot;
    }

    /// <summary>上一次 --overlay-demo 的抓图诊断（写进日志，判断文本层是否真的上了屏）。</summary>
    internal string DiagnosticOverlay = "";

    /// <summary>窗口/子控件状态（诊断用：分层位 + 每个文本层的句柄/可见/位置）。</summary>
    internal string WindowDiagnostics()
    {
        const int GWL_EXSTYLE = -20;
        const int WS_EX_LAYERED = 0x00080000;
        long ex = 0;
        try
        {
            if (IsHandleCreated)
                ex = GetWindowLongPtr(Handle, GWL_EXSTYLE).ToInt64();
        }
        catch { }
        bool layered = (ex & WS_EX_LAYERED) != 0;

        var parts = new List<string>
        {
            $"LAYERED={(layered ? "是（子控件不会绘制）" : "否")}",
            $"AllowTransparency={AllowTransparency}",
            $"Opacity={Opacity:0.##}",
        };
        for (int i = 0; i < _overlayTextBoxes.Count; i++)
        {
            var tb = _overlayTextBoxes[i];
            parts.Add($"控件{i}: 句柄={(tb.IsHandleCreated ? "有" : "无")} 可见={tb.Visible} " +
                      $"位置={tb.Left},{tb.Top} {tb.Width}x{tb.Height} 字号={tb.Font.Size:0.#}px");
        }
        return string.Join("  ", parts);
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

    /// <summary>走 WM_PRINT 渲染（子控件是否被画出来取决于控件自己，TextBox 常常不响应）。</summary>
    private Bitmap GrabViaDrawToBitmap()
    {
        var logical = ClientSize;
        var shot = new Bitmap(Math.Max(1, logical.Width), Math.Max(1, logical.Height),
            PixelFormat.Format32bppRgb);
        using (var g = Graphics.FromImage(shot)) g.Clear(Color.Black);
        DrawToBitmap(shot, new Rectangle(0, 0, shot.Width, shot.Height));

        float sc = PhysicalToLogicalScale();
        if (sc > 1.01f)
        {
            var big = new Bitmap(_frozen.Width, _frozen.Height, PixelFormat.Format32bppRgb);
            using (var g = Graphics.FromImage(big))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(shot, 0, 0, big.Width, big.Height);
            }
            shot.Dispose();
            shot = big;
        }
        return shot;
    }

    /// <summary>直接从屏幕抓 (0,0,_frozen 尺寸)——真窗口真可见时才抓得到子控件。</summary>
    private Bitmap? GrabViaScreen()
    {
        try
        {
            var bmp = new Bitmap(_frozen.Width, _frozen.Height, PixelFormat.Format32bppRgb);
            using var g = Graphics.FromImage(bmp);
            g.CopyFromScreen(0, 0, 0, 0, bmp.Size, CopyPixelOperation.SourceCopy);
            return bmp;
        }
        catch { return null; }
    }

    /// <summary>两图不同的像素个数（诊断用；尺寸不同时按重叠区域比）。</summary>
    private static int DiffPixelCount(Bitmap? a, Bitmap b)
    {
        if (a is null) return -1;
        int w = Math.Min(a.Width, b.Width), h = Math.Min(a.Height, b.Height);
        var ra = new Rectangle(0, 0, w, h);
        BitmapData? da = null, db = null;
        int diff = 0;
        try
        {
            da = a.LockBits(ra, ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
            db = b.LockBits(ra, ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
            unsafe
            {
                for (int y = 0; y < h; y++)
                {
                    var pa = (int*)((byte*)da.Scan0 + y * da.Stride);
                    var pb = (int*)((byte*)db.Scan0 + y * db.Stride);
                    for (int x = 0; x < w; x++)
                        if ((pa[x] & 0x00FFFFFF) != (pb[x] & 0x00FFFFFF)) diff++;
                }
            }
        }
        catch { return -1; }
        finally
        {
            if (da is not null) try { a!.UnlockBits(da); } catch { }
            if (db is not null) try { b.UnlockBits(db); } catch { }
        }
        return diff;
    }

    /// <summary>
    /// 自测用：把 <paramref name="drawnPx"/> 号字真正渲染出来的宽度当目标，
    /// 看「宽度反解」能不能把这个字号原样算回来（回归护栏：字号一漂就报错）。
    /// </summary>
    internal static int TestResolveFontPx(string text, int drawnPx) =>
        FitFontPxByWidth(text, MeasureTextWidth(text, drawnPx), drawnPx);

    /// <summary>
    /// 自测用：手里拿着工具时，旧标注的两种落点行为（微信同款）：
    ///   ① 踩在旧方框的**线**上 → 选中它（可拖、可缩放）
    ///   ② 点在空心**内部** → 不选中，直接起新箭头
    /// 回归护栏（用户实测）：之前要么「框内画不了箭头」，要么「有工具就选不回旧框」。
    /// </summary>
    internal bool TestDrawOverExisting()
    {
        _sel.Rect = new Rectangle(100, 100, 400, 200);
        _editor.Clear();
        // 局部坐标 (40,40,200,120) → 屏幕 (140..340, 140..260)
        var rect = new RectShape { Rect = new RectangleF(40, 40, 200, 120), Width = 3f };
        _editor.Commit(rect);
        _activeTool = ToolId.Arrow;

        // ① 线上（上边中点）
        var onStroke = new Point(240, 140);
        bool selOnStroke = _sel.HitTest(onStroke, GripSize) == GripKind.Inside
                           && TryBeginShapeEdit(onStroke, exactOnly: true)
                           && ReferenceEquals(_editor.Selected, rect)
                           && _mode == DragMode.MoveShape;
        _mode = DragMode.None;
        _editor.Selected = null;

        // ② 空心内部（中心）
        var interior = new Point(240, 200);
        bool skippedOld = !TryBeginShapeEdit(interior, exactOnly: true);
        if (skippedOld) BeginDraw(interior);
        bool drewArrow = _editor.Pending is ArrowShape && _editor.Selected is null;

        _editor.Pending = null;
        _editor.Clear();
        _activeTool = ToolId.None;
        _mode = DragMode.None;
        return selOnStroke && skippedOld && drewArrow;
    }

    /// <summary>
    /// 走一遍「覆盖识别文本层」：验证译文块会生成真实可选中 TextBox
    /// （I-beam 光标 / ReadOnly 但可选中复制 / 字号按源 OCR 行高拟合），并验证收起会清干净。
    /// </summary>
    internal bool TestOverlayTextLayer()
    {
        _sel.Rect = new Rectangle(100, 100, 400, 200);
        _overlayBlocks = new List<OverlayBlock>
        {
            new OverlayBlock
            {
                Rect = new RectangleF(120, 120, 300, 24),
                Text = "这是一段可选择复制的译文",
                Back = Color.White,
                Fore = Color.Black,
                IdealPx = 20f,
                SourceLineHeight = 22f,
            },
        };
        CreateOverlayTextBoxes();
        if (_overlayTextBoxes.Count != 1) return false;

        var tb = _overlayTextBoxes[0];
        bool ok = tb.ReadOnly
                  && tb.Text == "这是一段可选择复制的译文"
                  && tb.Cursor == Cursors.IBeam
                  && tb.Font.Height > 0;   // 字号已按源行高设置（非 0）

        _overlayBlocks = null;
        ClearOverlayTextBoxes();
        return ok && _overlayTextBoxes.Count == 0;
    }

    /// <summary>
    /// 走一遍「开始输入 → 填字 → 提交」，给 --selftest 用。
    /// 这里以前会空引用（提交前先取消了，而取消会把目标置 null）。
    /// </summary>
    internal bool TestTextCommit(Point p, string text)
    {
        StartTextInput(p);
        if (_textInput is null) return false;

        _textInput.Text = text;
        int before = _editor.Shapes.Count;
        CommitTextInput();

        if (_textInput is not null || _textTarget is not null) return false;
        if (_editor.Shapes.Count != before + 1) return false;

        return _editor.Shapes[^1] is TextShape t
               && t.Text == text
               && t.Origin == new PointF(ToSelectionLocal(p).X, ToSelectionLocal(p).Y);
    }

    /// <summary>
    /// 把冻结层换成一张合成的「假桌面」，给 --demo 生成可公开的界面图用。
    /// 否则 demo.png 里会带用户真实桌面和聊天内容。
    /// </summary>
    internal void UseSyntheticBackdrop()
    {
        int w = _frozen.Width;
        int h = _frozen.Height;
        var bmp = new Bitmap(w, h, PixelFormat.Format32bppRgb);

        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.FromArgb(255, 26, 30, 38));

            // 网格
            using (var gp = new Pen(Color.FromArgb(255, 34, 39, 49), 1f))
            {
                for (int x = 0; x < w; x += 48) g.DrawLine(gp, x, 0, x, h);
                for (int y = 0; y < h; y += 48) g.DrawLine(gp, 0, y, w, y);
            }

            // 一个「窗口」
            var win = new Rectangle(Math.Max(20, w / 2 - 700), Math.Max(20, h / 2 - 400), 1400, 800);
            using (var wp = ToolbarLayout.RoundedRect(win, 14))
            using (var wb = new SolidBrush(Color.FromArgb(255, 32, 36, 46)))
                g.FillPath(wb, wp);

            var bar = new Rectangle(win.X, win.Y, win.Width, 44);
            using (var tb = new SolidBrush(Color.FromArgb(255, 42, 47, 58)))
                g.FillRectangle(tb, bar);

            using (var dot = new SolidBrush(Color.FromArgb(255, 90, 96, 110)))
            {
                g.FillEllipse(dot, bar.X + 16, bar.Y + 16, 12, 12);
                g.FillEllipse(dot, bar.X + 36, bar.Y + 16, 12, 12);
                g.FillEllipse(dot, bar.X + 56, bar.Y + 16, 12, 12);
            }

            // 「文字行」占位
            var rnd = new Random(7);
            using (var line = new SolidBrush(Color.FromArgb(255, 52, 58, 72)))
            {
                int y = win.Y + 80;
                while (y < win.Y + win.Height - 60)
                {
                    int lw = (int)(win.Width * (0.35 + rnd.NextDouble() * 0.5));
                    g.FillRectangle(line, win.X + 40, y, lw, 12);
                    y += 34;
                }
            }

            // 侧栏
            var side = new Rectangle(win.X + win.Width - 300, win.Y + 44, 300, win.Height - 44);
            using (var sb = new SolidBrush(Color.FromArgb(255, 38, 43, 54)))
                g.FillRectangle(sb, side);
        }

        _frozen.Dispose();
        _frozen = bmp;
    }

    /// <summary>
    /// 给 --demo 用：摆一个固定选区、塞几种标注、点亮一个工具，方便抓一张图看效果。
    /// 不影响正常流程。
    /// </summary>
    internal void ApplyDemoState()
    {
        int w = Math.Min(900, _frozen.Width - 80);
        int h = Math.Min(500, _frozen.Height - 80);
        var r = new Rectangle((_frozen.Width - w) / 2 - 60, (_frozen.Height - h) / 2 - 60, w, h);
        _sel.Rect = r;

        var red = StyleBar.Palette[0];
        var orange = StyleBar.Palette[1];
        var yellow = StyleBar.Palette[2];
        var green = StyleBar.Palette[3];
        var blue = StyleBar.Palette[5];

        _editor.Commit(new RectShape
        {
            Rect = new RectangleF(48, 70, 250, 110),
            Color = red,
            Width = 4f,
        });

        _editor.Commit(new RectShape
        {
            IsEllipse = true,
            Rect = new RectangleF(340, 70, 230, 110),
            Color = yellow,
            Width = 4f,
        });

        _editor.Commit(new ArrowShape
        {
            Start = new PointF(320, 300),
            End = new PointF(560, 190),
            Color = green,
            Width = 4f,
        });

        var pen = new PenShape { Color = blue, Width = 5f };
        for (int i = 0; i <= 40; i++)
        {
            double t = i / 40.0;
            pen.Points.Add(new PointF(
                640 + (float)(Math.Sin(t * Math.PI * 2) * 60),
                120 + (float)(t * 90)));
        }
        _editor.Commit(pen);

        _editor.Commit(new MosaicShape
        {
            Rect = new RectangleF(48, 330, 210, 110),
            BlockSize = 12,
        });

        _editor.Commit(new TextShape
        {
            Origin = new PointF(300, 360),
            Text = "Mq7 截图 · 标注示例",
            FontSize = 30f,
            Color = red,
        });

        _activeTool = ToolId.Rect;
        _hover = ToolId.Ocr;
        // 演示图里把悬浮提示也摆出来（用户举的例子：悬浮箭头标注）
        _tipTool = ToolId.Arrow;

        // 顺便选中一个标注，让 demo 图能看出「选中后可以拖动/缩放」的控制点样式
        _editor.Selected = _editor.Shapes.FirstOrDefault(s => s is RectShape);
        UpdateToolbarOrigin();
        Invalidate();
    }

    // ============================ 绘制 ============================

    protected override void OnPaint(PaintEventArgs e)
    {
        DrawScene(e.Graphics);
    }

    /// <summary>
    /// 把整个场景（冻结图 + 遮罩 + 标注 + 工具条）画到一张位图。
    /// --demo 用，也方便以后做「导出预览」。
    /// 注意别用 BitBlt 抓自己的窗口 —— 分层窗口抓出来是全黑。
    /// </summary>
    internal Bitmap RenderScene()
    {
        var bmp = new Bitmap(_frozen.Width, _frozen.Height, PixelFormat.Format32bppRgb);
        using (var g = Graphics.FromImage(bmp))
        {
            DrawScene(g);
        }
        return bmp;
    }

    private void DrawScene(Graphics g)
    {

        // 1) 冻结的整屏位图（1:1，按位图自身尺寸画，不按 ClientSize —— 后者是逻辑值）
        g.InterpolationMode = InterpolationMode.NearestNeighbor;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        g.DrawImage(_frozen, new Rectangle(0, 0, _frozen.Width, _frozen.Height));

        // 2) 遮罩：把「当前选中区域」之外压暗（微信同款）——
        //    · 已拉框：挖掉用户选区
        //    · 未拉框但悬停探测到推荐元素：挖掉推荐区域，只让它保持正常亮度，
        //      其余部分压暗 —— 用户一眼就能看清推荐截哪块，不用靠绿框去猜。
        Rectangle dimKeep = _sel.HasSelection ? _sel.Rect : (_smartRect.Width > 0 ? _smartRect : Rectangle.Empty);
        if (dimKeep != Rectangle.Empty)
        {
            using var path = new GraphicsPath();
            path.AddRectangle(ClientRect);
            path.AddRectangle(dimKeep);
            using var mask = new SolidBrush(Color.FromArgb(110, 0, 0, 0));
            g.FillPath(mask, path);
        }

        // 2.5) 智能选区高亮：还没拉框时悬停探测到的 UIA 元素矩形
        if (!_sel.HasSelection && _smartRect.Width > 0)
            DrawSmartRect(g);

        // 3) 标注（与导出共用同一套坐标变换）
        //    预览时画布是整屏坐标，局部坐标 → 世界坐标要 **加** 选区原点；
        //    导出时画布已经是选区大小的位图，所以要 **减**。符号反了就是整体偏移。
        if (_sel.HasSelection && (!_editor.IsEmpty || _editor.Pending is not null))
        {
            var state = g.Save();
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TranslateTransform(_sel.Rect.Left, _sel.Rect.Top);
            _editor.DrawAll(g, _frozen, _sel.Rect);
            _editor.DrawSelection(g);   // 选中态：虚线框 + 控制点（不参与导出）
            g.Restore(state);
        }

        // 3.5) 覆盖译文块（盖在标注之上、选区边框之下）
        DrawOverlayBlocks(g);

        // 4) 选区边框 + 手柄
        if (_sel.HasSelection)
            DrawSelection(g);

        // 5) 尺寸标签
        if (_sel.HasSelection)
            DrawSizeLabel(g);

        // 6) 工具条
        if (_sel.HasSelection && _toolbarOrigin != Point.Empty)
        {
            _toolbar.Draw(g, _toolbarOrigin, _hover, _activeTool, _editor.CanUndo, _editor.CanRedo);
        }

        // 6.5) 样式条（画形工具激活或选中标注时出现）
        if (_sel.HasSelection && _styleBarOrigin != Point.Empty)
        {
            _styleBar.Draw(g, _styleBarOrigin, _strokeColor, _strokeWidth, StyleBarFilled, _styleHover,
                new StyleHit(StyleHitKind.None, -1));
        }

        // 7) 无选区时的操作提示
        if (!_sel.HasSelection && _toast is null)
        {
            DrawHint(g);
        }

        // 8) 按钮悬浮提示（鼠标停在按钮上才出现，移开就没了）
        if (_tipTool != ToolId.None && _sel.HasSelection && _toolbarOrigin != Point.Empty)
        {
            DrawTooltip(g, _tipTool);
        }

        // 9) 临时提示条
        if (_toast is not null)
            DrawToast(g, _toast);
    }

    private void DrawTooltip(Graphics g, ToolId id)
    {
        var rel = _toolbar.GetButtonBounds(id);
        if (rel.IsEmpty) return;

        string text = ToolbarLayout.GetLabel(id);
        if (string.IsNullOrEmpty(text)) return;

        var btn = new Rectangle(
            _toolbarOrigin.X + rel.X,
            _toolbarOrigin.Y + rel.Y,
            rel.Width,
            rel.Height);

        using var font = new Font("Microsoft YaHei", 12.5f, FontStyle.Regular, GraphicsUnit.Pixel);
        var size = g.MeasureString(text, font);
        int w = (int)size.Width + 16;
        int h = (int)size.Height + 10;

        int x = btn.X + btn.Width / 2 - w / 2;

        // 有样式条时，提示要落到样式条下面，否则会把它盖住
        int y = _styleBarOrigin != Point.Empty
            ? _styleBarOrigin.Y + StyleBar.Height + 6
            : btn.Bottom + 8;

        if (y + h > _frozen.Height)
        {
            // 下面放不下就翻到工具条上方
            int above = _toolbarOrigin.Y - h - 8;
            y = above >= 0 ? above : btn.Top - h - 8;
        }

        x = Math.Clamp(x, 0, Math.Max(0, _frozen.Width - w));
        y = Math.Clamp(y, 0, Math.Max(0, _frozen.Height - h));

        var box = new Rectangle(x, y, w, h);

        var old = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var path = ToolbarLayout.RoundedRect(box, 6))
        using (var back = new SolidBrush(Color.FromArgb(242, 44, 44, 42)))
        using (var border = new Pen(Color.FromArgb(255, 95, 94, 90), 1f))
        {
            g.FillPath(back, path);
            g.DrawPath(border, path);
        }
        g.SmoothingMode = old;

        using var fg = new SolidBrush(Color.FromArgb(255, 236, 236, 232));
        g.DrawString(text, font, fg, x + 8, y + 5);
    }

    private void DrawSelection(Graphics g)
    {
        var old = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.None;

        // 选区边框 = 设置页选的「框选边框颜色」，独立于标注色（样式条换标注色不影响它）。
        // 外圈对比边按边框亮度自适应：浅色边框配黑边、深色边框配白边，任何背景都看得清。
        var r0 = _sel.Rect;
        int luma = (_selectionBorderColor.R * 299 + _selectionBorderColor.G * 587 +
                    _selectionBorderColor.B * 114) / 1000;
        var contrast = luma > 128 ? Color.FromArgb(255, 40, 40, 40) : Color.White;
        using (var contrastPen = new Pen(contrast, 1f))
            g.DrawRectangle(contrastPen, r0.X - 2, r0.Y - 2, r0.Width + 4, r0.Height + 4);
        using (var accent = new Pen(_selectionBorderColor, 2f))
            g.DrawRectangle(accent, r0.X, r0.Y, r0.Width, r0.Height);

        // 8 个手柄：白底 + 深色描边，在任何背景上都看得见
        int s = 6;
        int half = s / 2;
        var r = _sel.Rect;
        var points = new[]
        {
            new Point(r.Left, r.Top),
            new Point(r.Left + r.Width / 2, r.Top),
            new Point(r.Right, r.Top),
            new Point(r.Left, r.Top + r.Height / 2),
            new Point(r.Right, r.Top + r.Height / 2),
            new Point(r.Left, r.Bottom),
            new Point(r.Left + r.Width / 2, r.Bottom),
            new Point(r.Right, r.Bottom),
        };

        using var fill = new SolidBrush(Color.White);
        using var edge = new Pen(Color.FromArgb(210, 60, 60, 60), 1f);
        foreach (var p in points)
        {
            var box = new Rectangle(p.X - half, p.Y - half, s, s);
            g.FillRectangle(fill, box);
            g.DrawRectangle(edge, box);
        }

        g.SmoothingMode = old;
    }

    private void DrawSizeLabel(Graphics g)
    {
        var r = _sel.Rect;
        string text = $"{r.Width} × {r.Height}";
        using var font = new Font("Consolas", 12f, FontStyle.Regular, GraphicsUnit.Pixel);
        var size = g.MeasureString(text, font);
        int w = (int)size.Width + 14;
        int h = (int)size.Height + 8;

        int x = r.Left;
        int y = r.Top - h - 4;
        if (y < 0) y = r.Top + 4; // 顶到屏幕边就放里面
        x = Math.Clamp(x, 0, Math.Max(0, _frozen.Width - w));

        var box = new Rectangle(x, y, w, h);
        using var path = ToolbarLayout.RoundedRect(box, 5);
        using var back = new SolidBrush(Color.FromArgb(230, 44, 44, 42));
        using var fg = new SolidBrush(Color.FromArgb(255, 235, 235, 230));
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.FillPath(back, path);
        g.DrawString(text, font, fg, x + 7, y + 4);
    }

    private void DrawHint(Graphics g)
    {
        const string text = "拖动框选 / 点击高亮区域    ·    Tab 切换更大区域    ·    Esc 取消";
        using var font = new Font("Microsoft YaHei", 13f, FontStyle.Regular, GraphicsUnit.Pixel);
        var size = g.MeasureString(text, font);
        int w = (int)size.Width + 24;
        int h = (int)size.Height + 14;
        int x = (_frozen.Width - w) / 2;
        int y = _frozen.Height / 2 - h / 2;

        var box = new Rectangle(x, y, w, h);
        using var path = ToolbarLayout.RoundedRect(box, 8);
        using var back = new SolidBrush(Color.FromArgb(210, 30, 30, 28));
        using var fg = new SolidBrush(Color.FromArgb(255, 230, 230, 226));
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.FillPath(back, path);
        g.DrawString(text, font, fg, x + 12, y + 7);
    }

    /// <summary>智能选区高亮：只画品牌绿描边，不加底色（微信同款，画面保持原色）。</summary>
    private void DrawSmartRect(Graphics g)
    {
        var r = _smartRect;
        using (var pen = new Pen(Color.FromArgb(230, 7, 193, 96), 2f))
            g.DrawRectangle(pen, r.X + 1, r.Y + 1, r.Width - 2, r.Height - 2);
    }

    private void DrawToast(Graphics g, string text)
    {
        using var font = new Font("Microsoft YaHei", 13f, FontStyle.Regular, GraphicsUnit.Pixel);
        var size = g.MeasureString(text, font);
        int w = (int)size.Width + 24;
        int h = (int)size.Height + 14;

        int cx, cy;
        if (_overlayBlocks is { Count: > 0 } && _sel.HasSelection)
        {
            // 覆盖展示态：提示条**绝不压在被识别出来的文字上**。
            // 选框上方放得下就放上面，否则放下面，再不行才贴屏幕底部。
            // （demo 里没有工具栏，以前会落到画面正中，把最后一行文字整个盖住。）
            var sel = _sel.Rect;
            cx = sel.X + sel.Width / 2 - w / 2;
            cy = sel.Y - h - 10;
            if (cy < 0) cy = sel.Bottom + 10;
            if (cy + h > _frozen.Height) cy = Math.Max(0, _frozen.Height - h);
        }
        else if (_sel.HasSelection && _toolbarOrigin != Point.Empty)
        {
            cx = _toolbarOrigin.X + _toolbar.Width / 2 - w / 2;
            cy = _toolbarOrigin.Y - h - 8;
            if (cy < 0) cy = _toolbarOrigin.Y + ToolbarLayout.Height + 8;
        }
        else
        {
            cx = (_frozen.Width - w) / 2;
            cy = _frozen.Height / 2;
        }
        cx = Math.Clamp(cx, 0, Math.Max(0, _frozen.Width - w));

        var box = new Rectangle(cx, cy, w, h);
        using var path = ToolbarLayout.RoundedRect(box, 8);
        using var back = new SolidBrush(Color.FromArgb(235, 44, 44, 42));
        using var fg = new SolidBrush(Color.White);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.FillPath(back, path);
        g.DrawString(text, font, fg, cx + 12, cy + 7);
    }
}
