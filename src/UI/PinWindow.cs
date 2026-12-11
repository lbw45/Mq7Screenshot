using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Mq7.Config;
using Mq7.Core;

namespace Mq7.UI;

/// <summary>
/// 贴图（固定到屏幕）悬浮窗。参考主流截图工具的贴图功能：
/// - 无边框、置顶、不进任务栏，**显示时不抢焦点**（不打断你正在做的事）；
/// - 按住任意位置拖动；滚轮以光标为锚点缩放（10%~800%），Ctrl+滚轮调透明度；
/// - 鼠标停留时右上角浮出关闭按钮，右下角显示当前倍率；
/// - 双击关闭、Esc 关闭、Ctrl+C 复制、Ctrl+S 另存；
/// - 右键菜单：复制 / 另存 / 100% / 透明度 / 置顶开关 / 关闭。
/// 可以同时钉多张，位图由本窗口持有，关闭时释放。
/// </summary>
public sealed class PinWindow : Form
{
    private const int BtnSize = 26;      // 右上角关闭按钮
    private const int BtnMargin = 6;
    private const float MinZoom = 0.1f;
    private const float MaxZoom = 8f;
    private const float ZoomStep = 0.1f;

    private readonly Bitmap _bmp;
    private readonly Settings _settings;

    private float _zoom = 1f;
    private bool _dragging;
    private Point _dragCursorStart;
    private Point _dragWindowStart;
    private bool _hoverClose;
    private bool _showHud;               // 悬停时显示按钮/倍率
    private bool _pinnedTop = true;
    private string? _hudText;

    public PinWindow(Bitmap bmp, Settings settings)
    {
        _bmp = bmp;
        _settings = settings;

        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        AutoScaleMode = AutoScaleMode.None;
        DoubleBuffered = true;
        BackColor = Color.FromArgb(255, 24, 24, 26);
        KeyPreview = true;
        Text = "Mq7 贴图";

        // 放到光标附近但别贴边
        var cursor = Cursor.Position;
        var size = SizeForZoom(1f);
        int x = cursor.X - size.Width / 2;
        int y = cursor.Y - size.Height / 2;
        var wa = Screen.FromPoint(cursor).WorkingArea;
        x = Math.Clamp(x, wa.Left, Math.Max(wa.Left, wa.Right - size.Width));
        y = Math.Clamp(y, wa.Top, Math.Max(wa.Top, wa.Bottom - size.Height));
        Bounds = new Rectangle(x, y, size.Width, size.Height);

        BuildMenu();
    }

    /// <summary>贴图不该抢焦点，否则截图完正在输入的窗口会被打断。</summary>
    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            const int CS_DROPSHADOW = 0x00020000;
            var cp = base.CreateParams;
            cp.ClassStyle |= CS_DROPSHADOW;   // 无边框窗口也有一点投影，不至于和背景糊在一起
            return cp;
        }
    }

    private Size SizeForZoom(float zoom)
    {
        int w = Math.Max(24, (int)Math.Round(_bmp.Width * zoom));
        int h = Math.Max(24, (int)Math.Round(_bmp.Height * zoom));
        return new Size(w, h);
    }

    // ============================ 绘制 ============================

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;

        // 1:1 时用最近邻，像素不发虚；缩放时用双三次，缩图好看
        g.InterpolationMode = Math.Abs(_zoom - 1f) < 0.001f
            ? InterpolationMode.NearestNeighbor
            : InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.DrawImage(_bmp, new Rectangle(0, 0, Width, Height));

        if (_showHud) DrawHud(g);
    }

    private void DrawHud(Graphics g)
    {
        var old = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;

        // 右上角关闭按钮：圆形，悬停在上面变红
        var btn = CloseButtonRect();
        using (var back = new SolidBrush(_hoverClose
                   ? Color.FromArgb(240, 232, 64, 64)
                   : Color.FromArgb(190, 20, 20, 22)))
        {
            g.FillEllipse(back, btn);
        }
        using (var pen = new Pen(Color.FromArgb(220, 255, 255, 255), 1.6f)
               {
                   StartCap = LineCap.Round, EndCap = LineCap.Round,
               })
        {
            float pad = 8f;
            g.DrawLine(pen, btn.Left + pad, btn.Top + pad, btn.Right - pad, btn.Bottom - pad);
            g.DrawLine(pen, btn.Right - pad, btn.Top + pad, btn.Left + pad, btn.Bottom - pad);
        }

        // 右下角倍率/透明度提示
        // ⚠️ 这里**绝不能**写 `using var f = UiTheme.HintFont` —— 那是全局共享的静态字体，
        // 一旦被 Dispose，之后所有用它绘制的窗口（含本窗口下一次重绘）都会抛
        // "Parameter is not valid"，贴图窗口直接渲染成红叉。共享字体一律不 Dispose。
        var f = UiTheme.HintFont;
        string text = _hudText ?? $"{(int)Math.Round(_zoom * 100)}%";
        var size = g.MeasureString(text, f);
        var pad2 = new SizeF(8, 4);
        var box = new RectangleF(
            Width - size.Width - pad2.Width * 2 - 6,
            Height - size.Height - pad2.Height * 2 - 6,
            size.Width + pad2.Width * 2,
            size.Height + pad2.Height * 2);
        using (var path = ToolbarLayout.RoundedRect(Rectangle.Round(box), 5))
        using (var back = new SolidBrush(Color.FromArgb(190, 20, 20, 22)))
            g.FillPath(back, path);
        using (var fg = new SolidBrush(Color.FromArgb(235, 255, 255, 255)))
            g.DrawString(text, f, fg, box.X + pad2.Width, box.Y + pad2.Height);

        g.SmoothingMode = old;
    }

    private Rectangle CloseButtonRect()
        => new(Width - BtnSize - BtnMargin, BtnMargin, BtnSize, BtnSize);

    // ============================ 鼠标 ============================

    protected override void OnMouseEnter(EventArgs e)
    {
        _showHud = true;
        Invalidate();
        base.OnMouseEnter(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        _showHud = false;
        _hoverClose = false;
        _hudText = null;
        Cursor = Cursors.Default;
        Invalidate();
        base.OnMouseLeave(e);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);

        if (_dragging)
        {
            var now = Cursor.Position;
            Location = new Point(
                _dragWindowStart.X + (now.X - _dragCursorStart.X),
                _dragWindowStart.Y + (now.Y - _dragCursorStart.Y));
            return;
        }

        bool overClose = CloseButtonRect().Contains(e.Location);
        if (overClose != _hoverClose)
        {
            _hoverClose = overClose;
            Cursor = overClose ? Cursors.Hand : Cursors.SizeAll;
            Invalidate();
        }
        else if (!_hoverClose && Cursor != Cursors.SizeAll)
        {
            Cursor = Cursors.SizeAll;   // 提示「按哪儿都能拖」
        }
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;

        if (CloseButtonRect().Contains(e.Location))
        {
            Close();
            return;
        }

        _dragging = true;
        _dragCursorStart = Cursor.Position;
        _dragWindowStart = Location;
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        _dragging = false;

        if (e.Button != MouseButtons.Left) return;

        // 双击关闭：自己算，不依赖 WinForms 的 DoubleClick ——
        // ShowWithoutActivation 的贴图窗口第一下点击常被「激活」吃掉，DoubleClick 不可靠（实测不触发）。
        int now = Environment.TickCount;
        if (now - _lastClickTick <= SystemInformation.DoubleClickTime
            && Math.Abs(e.X - _lastClickPt.X) <= 5
            && Math.Abs(e.Y - _lastClickPt.Y) <= 5)
        {
            _lastClickTick = 0;
            Close();
            return;
        }
        _lastClickTick = now;
        _lastClickPt = e.Location;
    }

    private int _lastClickTick;
    private Point _lastClickPt;

    /// <summary>滚轮：默认缩放；按住 Ctrl 调透明度（10% 一档）。</summary>
    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);

        if (ModifierKeys.HasFlag(Keys.Control))
        {
            double next = Math.Clamp(Opacity + (e.Delta > 0 ? 0.1 : -0.1), 0.2, 1.0);
            Opacity = next;
            _hudText = $"透明度 {(int)Math.Round(next * 100)}%";
            Invalidate();
            return;
        }

        float oldZoom = _zoom;
        float newZoom = Math.Clamp(
            _zoom + (e.Delta > 0 ? ZoomStep : -ZoomStep), MinZoom, MaxZoom);
        if (Math.Abs(newZoom - oldZoom) < 0.0001f) return;

        // 以光标下的那个图像点为锚：缩完它还在光标底下，手感才对
        var screen = PointToScreen(e.Location);
        float imgX = e.X / oldZoom;
        float imgY = e.Y / oldZoom;

        _zoom = newZoom;
        var size = SizeForZoom(newZoom);
        int nx = (int)Math.Round(screen.X - imgX * newZoom);
        int ny = (int)Math.Round(screen.Y - imgY * newZoom);
        Bounds = new Rectangle(nx, ny, size.Width, size.Height);

        _hudText = $"{(int)Math.Round(_zoom * 100)}%";
        Invalidate();
    }

    // ============================ 键盘 ============================

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);

        if (e.KeyCode == Keys.Escape || e.KeyCode == Keys.Delete) { Close(); return; }
        if (e.Control && e.KeyCode == Keys.C) { CopyToClipboard(); e.SuppressKeyPress = true; return; }
        if (e.Control && e.KeyCode == Keys.S) { SaveAs(); e.SuppressKeyPress = true; return; }
        if (e.KeyCode == Keys.D0 || e.KeyCode == Keys.NumPad0)
        {
            SetZoom(1f);
            e.SuppressKeyPress = true;
        }
    }

    // ============================ 菜单 ============================

    private void BuildMenu()
    {
        var menu = new ContextMenuStrip { ShowImageMargin = false };
        // 用独立字体实例：ToolStrip 被 Dispose 时会释放自己的 Font，
        // 若挂的是 UiTheme 的共享静态字体，别的窗口就会拿到已释放的字体而崩。
        menu.Font = new Font("Microsoft YaHei", 13f, GraphicsUnit.Pixel);

        var copy = new ToolStripMenuItem("复制图片");
        copy.Click += (_, _) => CopyToClipboard();
        menu.Items.Add(copy);

        var save = new ToolStripMenuItem("另存为…");
        save.Click += (_, _) => SaveAs();
        menu.Items.Add(save);

        menu.Items.Add(new ToolStripSeparator());

        var reset = new ToolStripMenuItem("实际大小 100%");
        reset.Click += (_, _) => SetZoom(1f);
        menu.Items.Add(reset);

        var opacity = new ToolStripMenuItem("透明度");
        foreach (int p in new[] { 100, 90, 80, 70, 50 })
        {
            int val = p;
            var item = new ToolStripMenuItem($"{p}%") { Checked = p == 100 };
            item.Click += (_, _) =>
            {
                Opacity = val / 100.0;
                foreach (ToolStripMenuItem other in opacity.DropDownItems) other.Checked = false;
                item.Checked = true;
            };
            opacity.DropDownItems.Add(item);
        }
        menu.Items.Add(opacity);

        var onTop = new ToolStripMenuItem("总在最前") { Checked = _pinnedTop, CheckOnClick = true };
        onTop.CheckedChanged += (_, _) =>
        {
            _pinnedTop = onTop.Checked;
            TopMost = _pinnedTop;
        };
        menu.Items.Add(onTop);

        menu.Items.Add(new ToolStripSeparator());

        var close = new ToolStripMenuItem("关闭贴图");
        close.Click += (_, _) => Close();
        menu.Items.Add(close);

        ContextMenuStrip = menu;
    }

    /// <summary>
    /// 缩放并保持窗口中心不动。zoom 会被夹到 [MinZoom, MaxZoom]。
    /// internal 但带 ForTest 名字，只给自测用（真实交互走滚轮，锚点是光标）。
    /// </summary>
    private void SetZoom(float zoom)
    {
        var center = new Point(Left + Width / 2, Top + Height / 2);
        _zoom = Math.Clamp(zoom, MinZoom, MaxZoom);
        var size = SizeForZoom(_zoom);
        Location = new Point(center.X - size.Width / 2, center.Y - size.Height / 2);
        Size = size;
        _hudText = $"{(int)Math.Round(_zoom * 100)}%";
        Invalidate();
    }

    /// <summary>仅供自测：按给定倍率缩放。</summary>
    internal void ZoomToForTest(float zoom) => SetZoom(zoom);

    private void CopyToClipboard()
    {
        if (ClipboardWriter.CopyImage(_bmp)) FlashHud("已复制");
        else FlashHud("复制失败");
    }

    private void SaveAs()
    {
        try
        {
            using var dlg = new SaveFileDialog
            {
                Filter = "PNG 图片|*.png",
                FileName = FileSaver.PreviewName(_settings.FileNameFormat),
                InitialDirectory = Directory.Exists(_settings.SaveDirectory)
                    ? _settings.SaveDirectory
                    : Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
                OverwritePrompt = true,
            };
            if (dlg.ShowDialog(this) == DialogResult.OK)
            {
                _bmp.Save(dlg.FileName, ImageFormat.Png);
                FlashHud("已保存");
            }
        }
        catch
        {
            FlashHud("保存失败");
        }
    }

    private void FlashHud(string text)
    {
        _hudText = text;
        _showHud = true;
        Invalidate();
        var t = new System.Windows.Forms.Timer { Interval = 1200 };
        t.Tick += (_, _) =>
        {
            t.Stop();
            t.Dispose();
            _hudText = null;
            if (!ClientRectangle.Contains(PointToClient(Cursor.Position))) _showHud = false;
            Invalidate();
        };
        t.Start();
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        base.OnFormClosed(e);
        try { ContextMenuStrip?.Dispose(); } catch { }
        try { _bmp.Dispose(); } catch { }
    }
}
