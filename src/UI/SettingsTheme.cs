using System.Drawing.Drawing2D;
using Mq7.Config;
using Microsoft.Win32;

namespace Mq7.UI;

/// <summary>
/// 设置页设计令牌：明暗双主题，跟随 Windows「应用模式」。
/// 主色只给保存按钮与选中态（chip / 开关 / 输入框聚焦），其余一律灰阶。
/// 字阶用 GraphicsUnit.Pixel，和高 DPI 下自绘布局的像素坐标一一对应。
/// </summary>
internal static class UiTheme
{
    private static bool DetectDark()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            if (key?.GetValue("AppsUseLightTheme") is int light)
                return light == 0;
        }
        catch { /* 读不到就按浅色 */ }
        return false;
    }

    public static readonly bool Dark = DetectDark();

    private static Color C(int light, int dark) => Color.FromArgb(255,
        Dark ? (dark >> 16 & 255) : (light >> 16 & 255),
        Dark ? (dark >> 8 & 255) : (light >> 8 & 255),
        Dark ? (dark & 255) : (light & 255));

    // 背景 / 卡片 / 描边
    public static readonly Color Back = C(0xF4F5F7, 0x121317);
    public static readonly Color Card = C(0xFFFFFF, 0x1D1E22);
    public static readonly Color Header = C(0xFFFFFF, 0x1D1E22);
    public static readonly Color Border = C(0xE9EAED, 0x34363C);
    public static readonly Color Input = C(0xFFFFFF, 0x26282E);
    public static readonly Color InputBorder = C(0xDCDDE1, 0x3A3D44);
    public static readonly Color Divider = C(0xEDEEF0, 0x2E3035);

    // 文字三级
    public static readonly Color Ink = C(0x18191B, 0xF2F3F5);
    public static readonly Color Sub = C(0x5B5F66, 0xA8ADB6);
    public static readonly Color Hint = C(0x8A8F98, 0x7A808A);

    // 主色 = 图标中间那个淡蓝 M（#96D2FA）。
    // 淡色当填充很好看，但拿去做描边/图标/小对勾会糊在白底上看不清，
    // 所以另配一个同色系加深版 AccentDeep 专供线条与图标，填充仍用原色。
    public static readonly Color Accent = C(0x96D2FA, 0xA6DCFC);
    public static readonly Color AccentDeep = C(0x2E93CF, 0x6FC4F5);
    public static readonly Color AccentSoft = C(0xDCF0FD, 0x23384A);
    /// <summary>淡蓝底上的文字色：底色永远是浅蓝，白字读不出来，固定用深色。</summary>
    public static readonly Color OnAccent = Color.FromArgb(255, 18, 38, 56);
    public static readonly Color OnTrack = Accent;
    public static readonly Color OffTrack = C(0xD9DCE2, 0x42454D);
    public static readonly Color Hover = C(0xF4F5F8, 0x282A31);

    // 字阶（像素）
    public static readonly Font TitleFont = new("Microsoft YaHei", 18, FontStyle.Bold, GraphicsUnit.Pixel);
    public static readonly Font CardFont = new("Microsoft YaHei", 15, FontStyle.Bold, GraphicsUnit.Pixel);
    public static readonly Font BodyFont = new("Microsoft YaHei", 13, FontStyle.Regular, GraphicsUnit.Pixel);
    public static readonly Font HintFont = new("Microsoft YaHei", 12, FontStyle.Regular, GraphicsUnit.Pixel);
    public static readonly Font OverlayFont = new("Consolas", 12, FontStyle.Bold, GraphicsUnit.Pixel);

    /// <summary>描边 1px + 极淡阴影（0 1px 2px / 0 8px 24px 的轻量近似）。</summary>
    public static void DrawCard(Graphics g, Rectangle r, int radius = 14)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var box = new Rectangle(r.X, r.Y, r.Width - 1, r.Height - 1);
        using (var path = ToolbarLayout.RoundedRect(box, radius))
        {
            // 两层内收的淡描边模拟扩散阴影，不越出控件边界，也不会被父容器裁掉
            if (!Dark)
            {
                using var sh = new Pen(Color.FromArgb(8, 0, 0, 0), 3f);
                g.DrawPath(sh, ToolbarLayout.RoundedRect(
                    new Rectangle(box.X + 1, box.Y + 2, box.Width - 2, box.Height - 2), radius));
            }
            using var fill = new SolidBrush(Card);
            g.FillPath(fill, path);
            using var pen = new Pen(Border, 1f);
            g.DrawPath(pen, path);
        }
    }

    public static void DrawText(Graphics g, string text, Font font, Color color, Point at)
    {
        TextRenderer.DrawText(g, text, font, at, color,
            TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.Left |
            TextFormatFlags.VerticalCenter);
    }

    public static void DrawText(Graphics g, string text, Font font, Color color, Rectangle box,
        TextFormatFlags flags = TextFormatFlags.NoPadding | TextFormatFlags.SingleLine |
                                TextFormatFlags.Left | TextFormatFlags.VerticalCenter)
        => TextRenderer.DrawText(g, text, font, box, color, flags);
}

/// <summary>圆角卡片容器。子控件用卡内相对坐标；卡片本身只负责底、描边、阴影。</summary>
internal sealed class SettingCard : Panel
{
    public SettingCard()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = UiTheme.Card;
    }

    protected override void OnPaint(PaintEventArgs e) => UiTheme.DrawCard(e.Graphics, ClientRectangle);
}

/// <summary>圆角滑块开关（40×22），右侧可跟 13px 文案。</summary>
internal sealed class ToggleSwitch : Control
{
    private bool _on;
    private bool _hover;

    /// <summary>用户拨动时触发（构造时给的初始值不算）。设置窗靠它做「改完立刻生效」。</summary>
    public event EventHandler? CheckedChanged;

    public bool Checked
    {
        get => _on;
        set
        {
            if (_on == value) return;
            _on = value;
            Invalidate();
            CheckedChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public ToggleSwitch(bool on)
    {
        _on = on;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = UiTheme.Card;
        Cursor = Cursors.Hand;
        Size = new Size(40, 22);
        Font = UiTheme.BodyFont;
    }

    protected override void OnClick(EventArgs e)
    {
        Checked = !Checked;
        base.OnClick(e);
    }

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var bg = new SolidBrush(BackColor)) g.FillRectangle(bg, ClientRectangle);

        var track = new Rectangle(0, 0, 40, 22);
        using (var path = ToolbarLayout.RoundedRect(track, 11))
        {
            using var fill = new SolidBrush(_on ? UiTheme.OnTrack : (_hover ? UiTheme.Sub : UiTheme.OffTrack));
            g.FillPath(fill, path);
        }
        int knobX = _on ? 22 : 4;
        using (var knob = new SolidBrush(Color.White))
            g.FillEllipse(knob, knobX, 3, 16, 16);
    }
}

/// <summary>工具栏按钮 chip：16px 单色线性图标 + 文字 + 选中对勾。</summary>
internal sealed class ChipButton : Control
{
    private bool _on;
    private bool _hover;

    public ToolId Tool { get; }

    /// <summary>用户点选时触发（构造时给的初始状态不算）。</summary>
    public event EventHandler? CheckedChanged;

    public bool Checked
    {
        get => _on;
        set
        {
            if (_on == value) return;
            _on = value;
            Invalidate();
            CheckedChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public ChipButton(ToolId tool, string text, bool on)
    {
        Tool = tool;
        Text = text;
        _on = on;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = UiTheme.Card;
        Cursor = Cursors.Hand;
        Font = UiTheme.BodyFont;
        Height = 40;
    }

    protected override void OnClick(EventArgs e)
    {
        Checked = !Checked;
        base.OnClick(e);
    }

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var bg = new SolidBrush(BackColor)) g.FillRectangle(bg, ClientRectangle);

        var box = new Rectangle(0, 0, Width - 1, Height - 1);
        using (var path = ToolbarLayout.RoundedRect(box, 10))
        {
            Color back = _on ? UiTheme.AccentSoft : (_hover ? UiTheme.Hover : UiTheme.Card);
            using var fill = new SolidBrush(back);
            g.FillPath(fill, path);
            using var pen = new Pen(_on ? UiTheme.AccentDeep : UiTheme.InputBorder, 1f);
            g.DrawPath(pen, path);
        }

        Color ink = _on ? UiTheme.Ink : UiTheme.Sub;
        IconRenderer.Draw(g, Tool,
            new RectangleF(12, (Height - 16) / 2f, 16, 16),
            _on ? UiTheme.AccentDeep : ink, 1.5f);

        UiTheme.DrawText(g, Text ?? "", Font, ink,
            new Rectangle(36, 0, Width - 70, Height));

        if (_on)
        {
            using var tick = new Pen(UiTheme.AccentDeep, 1.8f)
            {
                StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round,
            };
            float cx = Width - 22, cy = Height / 2f;
            g.DrawLines(tick, new[]
            {
                new PointF(cx - 4, cy),
                new PointF(cx - 1, cy + 3),
                new PointF(cx + 5, cy - 4),
            });
        }
    }
}

/// <summary>描边小按钮（浏览等次级操作）。</summary>
internal sealed class OutlineButton : Control
{
    private bool _hover;

    public OutlineButton(string text)
    {
        Text = text;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = UiTheme.Card;
        Cursor = Cursors.Hand;
        Font = UiTheme.BodyFont;
        Size = new Size(72, 40);
    }

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var bg = new SolidBrush(BackColor)) g.FillRectangle(bg, ClientRectangle);
        var box = new Rectangle(0, 0, Width - 1, Height - 1);
        using (var path = ToolbarLayout.RoundedRect(box, 10))
        {
            using var fill = new SolidBrush(_hover ? UiTheme.Hover : UiTheme.Card);
            g.FillPath(fill, path);
            using var pen = new Pen(UiTheme.InputBorder, 1f);
            g.DrawPath(pen, path);
        }
        UiTheme.DrawText(g, Text ?? "", Font, UiTheme.Ink, box,
            TextFormatFlags.NoPadding | TextFormatFlags.SingleLine |
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
    }
}

/// <summary>圆角输入框外壳：里面放原生 TextBox 保证输入体验，外壳负责 10px 圆角与聚焦描边。</summary>
internal sealed class OutlineTextBox : Control
{
    private readonly TextBox _inner;
    private bool _focused;

    public string TextValue
    {
        get => _inner.Text;
        set => _inner.Text = value ?? "";
    }

    public bool ReadOnly
    {
        get => _inner.ReadOnly;
        set => _inner.ReadOnly = value;
    }

    public OutlineTextBox()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = UiTheme.Card;
        _inner = new TextBox
        {
            BorderStyle = BorderStyle.None,
            BackColor = UiTheme.Input,
            ForeColor = UiTheme.Ink,
            Font = UiTheme.BodyFont,
            Location = new Point(11, 8),
            AutoSize = false,
        };
        _inner.GotFocus += (_, _) => { _focused = true; Invalidate(); };
        _inner.LostFocus += (_, _) => { _focused = false; Invalidate(); };
        Controls.Add(_inner);
        LayoutInner();
    }

    protected override void OnLayout(LayoutEventArgs e) { LayoutInner(); base.OnLayout(e); }

    private void LayoutInner()
    {
        if (Height <= 0 || Width <= 0) return;
        _inner.Location = new Point(11, (Height - 24) / 2);
        _inner.Size = new Size(Math.Max(1, Width - 22), 24);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var bg = new SolidBrush(BackColor)) g.FillRectangle(bg, ClientRectangle);
        var box = new Rectangle(0, 0, Width - 1, Height - 1);
        using (var path = ToolbarLayout.RoundedRect(box, 10))
        {
            using var fill = new SolidBrush(UiTheme.Input);
            g.FillPath(fill, path);
            using var pen = new Pen(_focused ? UiTheme.AccentDeep : UiTheme.InputBorder, _focused ? 1.5f : 1f);
            g.DrawPath(pen, path);
        }
    }
}

/// <summary>圆角下拉外壳：内核仍用原生 ComboBox（键盘/列表体验不变）。</summary>
internal sealed class OutlineCombo : Control
{
    private readonly ComboBox _inner;

    public System.Collections.IList Items => _inner.Items;
    public int SelectedIndex
    {
        get => _inner.SelectedIndex;
        set => _inner.SelectedIndex = value;
    }
    public object? SelectedItem => _inner.SelectedItem;
    public event EventHandler? SelectedIndexChanged
    {
        add => _inner.SelectedIndexChanged += value;
        remove => _inner.SelectedIndexChanged -= value;
    }

    public OutlineCombo()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = UiTheme.Card;
        _inner = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            FlatStyle = FlatStyle.Flat,
            BackColor = UiTheme.Input,
            ForeColor = UiTheme.Ink,
            Font = UiTheme.BodyFont,
            DrawMode = DrawMode.OwnerDrawFixed,
            ItemHeight = 24,
            Location = new Point(1, 1),
        };
        _inner.DrawItem += (_, e) =>
        {
            if (e.Index < 0) return;
            e.DrawBackground();
            bool selected = (e.State & DrawItemState.Selected) != 0;
            // 列表项一律正文色；只有选中项在弹出列表里反白，不出现主色蓝字
            var text = _inner.Items[e.Index]?.ToString() ?? "";
            TextRenderer.DrawText(e.Graphics, text, UiTheme.BodyFont, e.Bounds,
                selected ? UiTheme.Card : UiTheme.Ink,
                TextFormatFlags.NoPadding | TextFormatFlags.SingleLine |
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
        };
        Controls.Add(_inner);
        // 盖住原生 ComboBox 那块灰色下拉按钮，换成和设计语言一致的细线箭头。
        // 注意：Controls.Add 把控件放到 z-order 底层，必须 SetChildIndex(0) 提到最上层才盖得住。
        var arrow = new ComboArrow(_inner);
        Controls.Add(arrow);
        Controls.SetChildIndex(arrow, 0);
        LayoutInner();
    }

    protected override void OnLayout(LayoutEventArgs e) { LayoutInner(); base.OnLayout(e); }

    private void LayoutInner()
    {
        if (Width <= 0 || Height <= 0) return;
        _inner.Location = new Point(1, 1);
        _inner.Size = new Size(Math.Max(1, Width - 2), Math.Max(1, Height - 2));
        foreach (Control c in Controls)
            if (c is ComboArrow a)
                a.Bounds = new Rectangle(Width - 30, 1, 29, Height - 2);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var bg = new SolidBrush(BackColor)) g.FillRectangle(bg, ClientRectangle);
        var box = new Rectangle(0, 0, Width - 1, Height - 1);
        using (var path = ToolbarLayout.RoundedRect(box, 10))
        {
            using var fill = new SolidBrush(UiTheme.Input);
            g.FillPath(fill, path);
            using var pen = new Pen(UiTheme.InputBorder, 1f);
            g.DrawPath(pen, path);
        }
    }
}

/// <summary>盖住原生下拉箭头方块；点击时打开内核 ComboBox 的列表。</summary>
internal sealed class ComboArrow : Control
{
    private readonly ComboBox _owner;
    private bool _hover;

    public ComboArrow(ComboBox owner)
    {
        _owner = owner;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = UiTheme.Input;
        Cursor = Cursors.Hand;
    }

    protected override void OnClick(EventArgs e)
    {
        _owner.DroppedDown = !_owner.DroppedDown;
        base.OnClick(e);
    }

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var box = new Rectangle(0, 0, Width - 1, Height - 1);
        // 用和外壳一样的圆角矩形盖住原生灰按钮：底色一致，只描右半边，接缝处不留竖线
        using (var path = ToolbarLayout.RoundedRect(box, 10))
        {
            using var fill = new SolidBrush(_hover ? UiTheme.Hover : UiTheme.Input);
            g.FillPath(fill, path);
            var clip = g.Save();
            g.SetClip(new Rectangle(Width / 2, 0, Width / 2 + 1, Height));
            using var border = new Pen(UiTheme.InputBorder, 1f);
            g.DrawPath(border, path);
            g.Restore(clip);
        }
        using var pen = new Pen(UiTheme.Sub, 1.4f)
        {
            StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round,
        };
        float cx = Width / 2f, cy = Height / 2f;
        g.DrawLines(pen, new[]
        {
            new PointF(cx - 4, cy - 1.5f), new PointF(cx, cy + 2.5f), new PointF(cx + 4, cy - 1.5f),
        });
    }
}

/// <summary>
/// 快捷键键帽输入框：按 token 画浅灰键帽（圆角 6 + 内阴影），右侧「重新录制」描边按钮。
/// 点框或按钮进入录制态；Esc 清空；组合键按下去即写入。
/// </summary>
internal sealed class KeycapHotkeyBox : Control
{
    private const int ButtonW = 96;
    private bool _recording;
    private bool _hoverBox;
    private bool _hoverBtn;

    private string _hotkey = "";

    /// <summary>录制到新键（或 Esc 清空）时触发。设置窗靠它做「改完立刻生效」。</summary>
    public event EventHandler? HotkeyChanged;

    public string Hotkey
    {
        get => _hotkey;
        private set
        {
            if (_hotkey == value) return;
            _hotkey = value;
            Invalidate();
            HotkeyChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public KeycapHotkeyBox(string hotkey)
    {
        _hotkey = hotkey ?? "";
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = UiTheme.Card;
        Cursor = Cursors.Hand;
        Height = 40;
        Font = UiTheme.BodyFont;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        bool inBtn = e.X >= Width - ButtonW;
        if (inBtn != _hoverBtn || (!inBtn && e.X < Width - ButtonW) != _hoverBox)
        {
            _hoverBtn = inBtn;
            _hoverBox = !inBtn;
            Invalidate();
        }
        base.OnMouseMove(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        _hoverBtn = _hoverBox = false;
        Invalidate();
        base.OnMouseLeave(e);
    }

    protected override void OnClick(EventArgs e)
    {
        _recording = true;
        Focus();
        Invalidate();
        base.OnClick(e);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (!_recording) return base.ProcessCmdKey(ref msg, keyData);

        var mods = keyData & Keys.Modifiers;
        var key = keyData & Keys.KeyCode;
        if (key == Keys.Escape)
        {
            Hotkey = "";
            _recording = false;
            Invalidate();
            return true;
        }
        if (key is Keys.ControlKey or Keys.Menu or Keys.ShiftKey or Keys.LWin or Keys.RWin)
            return true;

        bool hasMod = mods != Keys.None;
        bool standalone = key is >= Keys.F1 and <= Keys.F24
            or Keys.PrintScreen or Keys.Insert or Keys.Space or Keys.Home or Keys.End;
        if (!hasMod && !standalone) return base.ProcessCmdKey(ref msg, keyData);

        var parts = new List<string>();
        if (mods.HasFlag(Keys.Control)) parts.Add("Ctrl");
        if (mods.HasFlag(Keys.Alt)) parts.Add("Alt");
        if (mods.HasFlag(Keys.Shift)) parts.Add("Shift");
        if (mods.HasFlag(Keys.LWin) || mods.HasFlag(Keys.RWin)) parts.Add("Win");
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
        Hotkey = string.Join("+", parts);
        _recording = false;
        Invalidate();
        return true;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var bg = new SolidBrush(BackColor)) g.FillRectangle(bg, ClientRectangle);

        int inputW = Width - ButtonW - 12;
        var input = new Rectangle(0, 0, inputW, Height - 1);
        using (var path = ToolbarLayout.RoundedRect(input, 10))
        {
            using var fill = new SolidBrush(UiTheme.Input);
            g.FillPath(fill, path);
            using var pen = new Pen(_recording ? UiTheme.AccentDeep : UiTheme.InputBorder,
                _recording ? 1.5f : 1f);
            g.DrawPath(pen, path);
        }

        if (_recording)
        {
            UiTheme.DrawText(g, "请按下组合键…", UiTheme.HintFont, UiTheme.Hint,
                new Rectangle(14, 0, inputW - 24, Height));
        }
        else if (Hotkey.Length == 0)
        {
            UiTheme.DrawText(g, "未设置", UiTheme.HintFont, UiTheme.Hint,
                new Rectangle(14, 0, inputW - 24, Height));
        }
        else
        {
            // token 按 + 拆开，每个画成一枚键帽。
            // y 必须按当前高度动态居中：125% DPI 下控件实际高度会被放大到 50，
            // 固定 y=9（按 40 高算的居中值）就会整体偏上（用户实测键帽全顶着）。
            float x = 14f;
            int capY = (Height - 22) / 2;
            var tokens = Hotkey.Split('+');
            for (int i = 0; i < tokens.Length; i++)
            {
                var size = TextRenderer.MeasureText(tokens[i], UiTheme.OverlayFont);
                int w = Math.Max(24, size.Width + 14);
                if (x + w > inputW - 10) break;
                var cap = new Rectangle((int)x, capY, w, 22);
                using (var path = ToolbarLayout.RoundedRect(cap, 6))
                {
                    using var fill = new SolidBrush(
                        Color.FromArgb(255, UiTheme.Dark ? 58 : 231, UiTheme.Dark ? 61 : 234,
                            UiTheme.Dark ? 68 : 238));
                    g.FillPath(fill, path);
                    using var pen = new Pen(UiTheme.InputBorder, 1f);
                    g.DrawPath(pen, path);
                }
                // 键帽文字必须块内水平居中：默认 Left 会让字贴在灰块左侧（用户反馈"没和字体居中"）
                UiTheme.DrawText(g, tokens[i], UiTheme.OverlayFont, UiTheme.Ink,
                    cap, TextFormatFlags.NoPadding | TextFormatFlags.SingleLine |
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                x += w + 5;
                if (i < tokens.Length - 1 && x < inputW - 12)
                {
                    UiTheme.DrawText(g, "+", UiTheme.HintFont, UiTheme.Hint,
                        new Rectangle((int)x - 3, 0, 10, Height));
                    x += 8;
                }
            }
        }

        var btn = new Rectangle(Width - ButtonW, 0, ButtonW - 1, Height - 1);
        using (var path = ToolbarLayout.RoundedRect(btn, 10))
        {
            using var fill = new SolidBrush(_hoverBtn ? UiTheme.Hover : UiTheme.Card);
            g.FillPath(fill, path);
            using var pen = new Pen(UiTheme.InputBorder, 1f);
            g.DrawPath(pen, path);
        }
        UiTheme.DrawText(g, "重新录制", UiTheme.BodyFont, UiTheme.Ink, btn);
    }
}

/// <summary>自绘标题栏：分组标签 + 页面标题 + 细线窗控按钮 + 底部分割线。</summary>
internal sealed class SettingsHeader : Control
{
    private const int ButtonW = 44;
    private int _hover = -1; // 0 min, 1 max, 2 close

    public SettingsHeader()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = UiTheme.Header;
        Height = 56;
        Dock = DockStyle.Top;
    }

    private Rectangle BtnAt(int i) => new(Width - (3 - i) * ButtonW, 0, ButtonW, Height);

    private int HitAt(Point p)
    {
        for (int i = 0; i < 3; i++)
            if (BtnAt(i).Contains(p)) return i;
        return -1;
    }

    public bool IsButtonArea(Point p) => HitAt(p) >= 0;

    /// <summary>
    /// 标题栏是子控件，WM_NCHITTEST 先打到它身上。这里**不能**返回 HTCAPTION ——
    /// 系统会把 SC_MOVE 发给这个子控件，它不是顶级窗口，拖动完全无效（实测窗口纹丝不动）。
    /// 正确做法：非按钮区返回 HTTRANSPARENT，让命中测试穿透到父窗体，
    /// 由 Form.WndProc 的 HTCAPTION 分支接管拖动；按钮区返回 HTCLIENT 保证点击照常。
    /// </summary>
    protected override void WndProc(ref Message m)
    {
        const int WM_NCHITTEST = 0x0084;
        const int HTCLIENT = 1, HTTRANSPARENT = -1;

        if (m.Msg == WM_NCHITTEST)
        {
            int raw = m.LParam.ToInt32();
            Point p = PointToClient(new Point(raw & 0xFFFF, raw >> 16));
            m.Result = IsButtonArea(p) ? (IntPtr)HTCLIENT : (IntPtr)HTTRANSPARENT;
            return;
        }
        base.WndProc(ref m);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        int hit = HitAt(e.Location);
        if (hit != _hover) { _hover = hit; Invalidate(); }
        base.OnMouseMove(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        if (_hover != -1) { _hover = -1; Invalidate(); }
        base.OnMouseLeave(e);
    }

    protected override void OnClick(EventArgs e)
    {
        if (_hover < 0) return;
        var form = FindForm();
        if (form is null) return;
        if (_hover == 0) form.WindowState = FormWindowState.Minimized;
        else if (_hover == 1) form.WindowState = form.WindowState == FormWindowState.Maximized
            ? FormWindowState.Normal : FormWindowState.Maximized;
        else form.Close();
        base.OnClick(e);
    }

    protected override void OnDoubleClick(EventArgs e)
    {
        if (_hover < 0)
        {
            var form = FindForm();
            if (form is not null)
                form.WindowState = form.WindowState == FormWindowState.Maximized
                    ? FormWindowState.Normal : FormWindowState.Maximized;
        }
        base.OnDoubleClick(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var bg = new SolidBrush(BackColor)) g.FillRectangle(bg, ClientRectangle);

        // 标题栏左侧放应用图标（与托盘/exe 同一套绘制：深色圆角块 + 取景框 + 绿勾 + 淡蓝 M）
        IconFactory.DrawAt(g, 12, 15, 26);

        UiTheme.DrawText(g, "Mq7 截图", UiTheme.HintFont, UiTheme.Hint,
            new Rectangle(46, 8, 220, 18));
        UiTheme.DrawText(g, "设置", UiTheme.TitleFont, UiTheme.Ink,
            new Rectangle(46, 24, 220, 26));

        for (int i = 0; i < 3; i++)
        {
            var r = BtnAt(i);
            if (_hover == i)
            {
                using var hb = new SolidBrush(i == 2 ? Color.FromArgb(255, 250, 81, 81) : UiTheme.Hover);
                g.FillRectangle(hb, r);
            }
            using var pen = new Pen(i == 2 && _hover == 2 ? Color.White : UiTheme.Sub, 1.3f)
            {
                StartCap = LineCap.Round, EndCap = LineCap.Round,
            };
            float cx = r.X + r.Width / 2f, cy = r.Y + r.Height / 2f;
            if (i == 0)
                g.DrawLine(pen, cx - 5, cy + 2, cx + 5, cy + 2);
            else if (i == 1)
            {
                g.DrawRectangle(pen, cx - 5, cy - 5, 10, 10);
                g.DrawLine(pen, cx - 5, cy - 2, cx + 5, cy - 2);
            }
            else
            {
                g.DrawLine(pen, cx - 5, cy - 5, cx + 5, cy + 5);
                g.DrawLine(pen, cx + 5, cy - 5, cx - 5, cy + 5);
            }
        }

        using var line = new Pen(UiTheme.Divider, 1f);
        g.DrawLine(line, 0, Height - 1, Width, Height - 1);
    }
}

/// <summary>
/// 底部吸附条：白底 + 上分割线。
/// **这里不再放「保存 / 取消」** —— 设置窗是即时生效的，拨一下开关就已经落盘，
/// 所以底栏只负责把这件事讲清楚，不留任何需要用户点的按钮。
/// </summary>
internal sealed class SettingsActionBar : Control
{
    public SettingsActionBar()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = UiTheme.Header;
        Height = 52;
        Dock = DockStyle.Bottom;
        Cursor = Cursors.Default;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var bg = new SolidBrush(BackColor)) g.FillRectangle(bg, ClientRectangle);
        using (var line = new Pen(UiTheme.Divider, 1f))
            g.DrawLine(line, 0, 0, Width, 0);

        // 左边一个小对勾，右边一句话 —— 不留按钮，避免用户以为还得点一次
        int cy = Height / 2;
        var dot = new Rectangle(24, cy - 9, 18, 18);
        using (var fill = new SolidBrush(UiTheme.AccentSoft))
            g.FillEllipse(fill, dot);
        using (var pen = new Pen(UiTheme.AccentDeep, 1.8f)
               { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
        {
            g.DrawLines(pen, new[]
            {
                new PointF(dot.X + 4.8f, dot.Y + 9.2f),
                new PointF(dot.X + 7.8f, dot.Y + 12.4f),
                new PointF(dot.X + 13.6f, dot.Y + 5.6f),
            });
        }

        UiTheme.DrawText(g, "改动即时生效，不用点保存 —— 关掉窗口就行",
            UiTheme.BodyFont, UiTheme.Hint,
            new Rectangle(dot.Right + 10, 0, Math.Max(10, Width - dot.Right - 34), Height));
    }
}

/// <summary>
/// 左侧导航栏（Fluent 设置风格）：持续可见的主导航（UX-050），选中项左侧
/// 3px 主色竖条 + 高亮底明确当前位置（UX-051），顶级项 ≤ 5-7（UX-053）。
/// </summary>
internal sealed class NavigationRail : Control
{
    public event Action<int>? ItemSelected;

    private readonly (string Name, Action<Graphics, Rectangle> DrawIcon)[] _items;
    private int _selected;
    private int _hover = -1;

    public NavigationRail((string Name, Action<Graphics, Rectangle> DrawIcon)[] items)
    {
        _items = items;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = UiTheme.Header;
        Font = UiTheme.BodyFont;
        Width = 172;
        Height = items.Length * 48 + 16;
        Cursor = Cursors.Hand;
    }

    public void SelectItem(int index)
    {
        _selected = index;
        Invalidate();
    }

    private Rectangle ItemRect(int i) => new(8, 8 + i * 48, Width - 16, 44);

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        int h = Hit(e.Location);
        if (h != _hover) { _hover = h; Invalidate(); }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        _hover = -1;
        Invalidate();
        base.OnMouseLeave(e);
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        int h = Hit(e.Location);
        if (h >= 0 && h != _selected)
        {
            _selected = h;
            Invalidate();
            ItemSelected?.Invoke(h);
        }
    }

    private int Hit(Point p)
    {
        for (int i = 0; i < _items.Length; i++)
            if (ItemRect(i).Contains(p)) return i;
        return -1;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var bg = new SolidBrush(BackColor)) g.FillRectangle(bg, ClientRectangle);

        for (int i = 0; i < _items.Length; i++)
        {
            var r = ItemRect(i);
            bool sel = i == _selected;

            if (sel || i == _hover)
            {
                using var path = ToolbarLayout.RoundedRect(r, 8);
                using var fill = new SolidBrush(sel ? UiTheme.Hover : Color.FromArgb(255, UiTheme.Hover));
                g.FillPath(fill, path);
            }

            // 选中态：左缘 3px 主色竖条 —— 不只靠底色表达当前位置（UX-003）
            if (sel)
            {
                var bar = new Rectangle(r.X, r.Y + 8, 3, r.Height - 16);
                using var accent = new SolidBrush(UiTheme.AccentDeep);
                g.FillRectangle(accent, bar);
            }

            var iconBox = new Rectangle(r.X + 14, r.Y + (r.Height - 20) / 2, 20, 20);
            _items[i].DrawIcon(g, iconBox);

            UiTheme.DrawText(g, _items[i].Name, UiTheme.BodyFont,
                sel ? UiTheme.Ink : UiTheme.Hint,
                new Rectangle(iconBox.Right + 10, r.Y, r.Width - iconBox.Width - 20, r.Height));
        }
    }
}

/// <summary>
/// 功能条快捷键自定义列表：每行 = 工具图标 + 名称 + 右侧键帽录制框。
/// 图标直接复用工具条 IconRenderer，所见即所得（工具条上是这个图标，这里还是它）。
/// </summary>
internal sealed class ToolHotkeyList : Control
{
    public const int RowHeight = 44;
    public const int RowGap = 6;
    private const int BoxW = 236;

    private readonly List<(ToolId Id, string Name, KeycapHotkeyBox Box)> _rows = new();

    /// <summary>任意一行的快捷键被重新录制时触发（设置窗靠它做「改完立刻生效」）。</summary>
    public event EventHandler? Changed;

    public ToolHotkeyList(Settings settings)
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = UiTheme.Card;
        Font = UiTheme.BodyFont;

        foreach (var (id, name, _) in Settings.DefaultToolHotkeys)
        {
            var box = new KeycapHotkeyBox(settings.GetToolHotkey(id))
            {
                Width = BoxW,
                BackColor = UiTheme.Card,
            };
            box.HotkeyChanged += (_, _) => Changed?.Invoke(this, EventArgs.Empty);
            _rows.Add((id, name, box));
            Controls.Add(box);
        }

        Height = _rows.Count * (RowHeight + RowGap) + 8;
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        Relayout();
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (Visible) Relayout();
    }

    private void Relayout()
    {
        int right = Width - 24;
        for (int i = 0; i < _rows.Count; i++)
            _rows[i].Box.Location = new Point(right - BoxW, 8 + i * (RowHeight + RowGap));
    }

    /// <summary>收集全部自定义热键（含恢复默认后的空串 = 禁用）。</summary>
    public Dictionary<string, string> Collect()
    {
        var dict = new Dictionary<string, string>();
        foreach (var (id, _, box) in _rows)
            dict[id.ToString()] = box.Hotkey.Trim();
        return dict;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var bg = new SolidBrush(BackColor)) g.FillRectangle(bg, ClientRectangle);

        for (int i = 0; i < _rows.Count; i++)
        {
            int y = 8 + i * (RowHeight + RowGap);
            var (id, name, _) = _rows[i];

            // 工具图标：与工具条完全同一套 IconRenderer
            var iconBox = new Rectangle(24, y + (RowHeight - 22) / 2, 22, 22);
            IconRenderer.Draw(g, id, iconBox, UiTheme.Ink, 1.8f);

            UiTheme.DrawText(g, name, UiTheme.BodyFont, UiTheme.Ink,
                new Rectangle(iconBox.Right + 12, y, Width - iconBox.Width - 300, RowHeight));

            if (i < _rows.Count - 1)
            {
                using var sep = new Pen(UiTheme.InputBorder, 1f);
                g.DrawLine(sep, 24, y + RowHeight + RowGap / 2, Width - 24, y + RowHeight + RowGap / 2);
            }
        }
    }
}


/// <summary>
/// 默认标注颜色选择行：8 个圆点 = 样式条同一套 Palette；点选即触发 ColorChanged，
/// 由设置窗写入 Settings.AnnotationColor 并落盘 —— 覆盖层每次启动都读它做默认标注色。
/// </summary>
internal sealed class ColorSwatchRow : Control
{
    public event Action<Color>? ColorChanged;

    private readonly List<Rectangle> _dots = new();
    private Color _current;
    private int _hover = -1;

    private const int Dot = 26;
    private const int Gap = 10;

    public ColorSwatchRow(Color current)
    {
        _current = current;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = UiTheme.Card;
        Cursor = Cursors.Hand;
        Height = Dot + 12;
        Width = StyleBar.Palette.Length * (Dot + Gap) + Gap;
    }

    public void SetCurrent(Color c)
    {
        _current = c;
        Invalidate();
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        _dots.Clear();
        for (int i = 0; i < StyleBar.Palette.Length; i++)
            _dots.Add(new Rectangle(Gap + i * (Dot + Gap), 6, Dot, Dot));
        Invalidate();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        int h = Hit(e.Location);
        if (h != _hover) { _hover = h; Invalidate(); }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        _hover = -1;
        Invalidate();
        base.OnMouseLeave(e);
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        int h = Hit(e.Location);
        if (h >= 0)
        {
            _current = StyleBar.Palette[h];
            Invalidate();
            ColorChanged?.Invoke(_current);
        }
    }

    private int Hit(Point p)
    {
        for (int i = 0; i < _dots.Count; i++)
            if (_dots[i].Contains(p)) return i;
        return -1;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var bg = new SolidBrush(BackColor)) g.FillRectangle(bg, ClientRectangle);

        for (int i = 0; i < _dots.Count; i++)
        {
            var color = StyleBar.Palette[i];
            var d = _dots[i];
            bool sel = color == _current;

            if (i == _hover) d.Inflate(2, 2);
            using (var path = ToolbarLayout.RoundedRect(d, Dot / 2))
            using (var fill = new SolidBrush(color))
                g.FillPath(fill, path);

            // 当前色：深色卡上描一圈强调色边（白边在浅卡上看不见）
            using (var edge = new Pen(sel ? UiTheme.AccentDeep : UiTheme.InputBorder, sel ? 2.2f : 1f))
                g.DrawEllipse(edge, d);

            if (sel)
            {
                using var check = new Pen(Color.White, 2.2f)
                {
                    StartCap = LineCap.Round,
                    EndCap = LineCap.Round,
                };
                int cx = d.X + d.Width / 2, cy = d.Y + d.Height / 2;
                g.DrawLine(check, cx - 5, cy, cx - 1, cy + 4);
                g.DrawLine(check, cx - 1, cy + 4, cx + 6, cy - 4);
            }
        }
    }
}