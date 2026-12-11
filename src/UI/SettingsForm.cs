using System.Drawing.Drawing2D;
using Mq7.Config;
using Mq7.Ocr;

namespace Mq7.UI;

/// <summary>
/// 设置主窗口：标题栏 56 / 可滚动内容区 / 底部说明条。
/// 四张圆角卡片按语义分区；所有控件右缘对齐同一条基准线。
/// **改动即时生效**：任何控件一变就写进 settings.json 并通过 Saved 事件通知
/// TrayApp 重注册热键、重建托盘菜单 —— 没有「保存」按钮，也没有「取消」。
/// </summary>
public sealed class SettingsForm : Form
{
    private readonly Settings _settings;

    /// <summary>任意设置改动并成功落盘后触发（在 UI 线程上）。</summary>
    public event Action? Saved;

    /// <summary>构造期间控件初始化会触发各种变更事件，这时候还不能写配置。</summary>
    private bool _ready;

    private readonly SettingsHeader _header = new();
    private readonly SettingsActionBar _bar = new();
    private readonly Panel _scroll = new();
    private readonly NavigationRail _nav;
    private readonly Panel _pageHotkeys = new();
    private readonly Panel _pageTools = new();
    private readonly Panel _pageSave = new();
    private readonly Panel _pageOcr = new();
    private readonly ToolHotkeyList _toolKeys;

    private readonly KeycapHotkeyBox _hotkeyBox;
    private readonly List<(ToolId Id, ChipButton Chip)> _toolChips = new();
    private readonly OutlineTextBox _saveDir;
    private readonly OutlineTextBox _nameFormat;
    private readonly ToggleSwitch _autoSave;
    private readonly ToggleSwitch _copyClip;
    private readonly ToggleSwitch _addAppName;
    private readonly ToggleSwitch _launchOnStartup;
    private readonly OutlineCombo _ocrLang;
    private readonly OutlineCombo _ocrEngine;
    private readonly OutlineCombo _trTarget;
    private readonly OutlineCombo _trEngine;
    private readonly ToggleSwitch _translateOverlay;
    private readonly ToggleSwitch _ocrOverlay;
    private readonly ColorSwatchRow _swatchRow;

    /// <summary>可配置显隐的工具条按钮（「取消」「完成」永远在，不列进来）。
    /// 顺序与工具条 ToolId 顺序一致；分组只改变摆位，不改变启用顺序。</summary>
    private static readonly (ToolId Id, string Name, int Group)[] ConfigurableTools =
    {
        (ToolId.Rect, "矩形", 0), (ToolId.Ellipse, "椭圆", 0), (ToolId.Arrow, "箭头", 0),
        (ToolId.Pen, "画笔", 0), (ToolId.Text, "文字", 0), (ToolId.Mosaic, "马赛克", 0),
        (ToolId.Number, "序号", 0),
        (ToolId.Ocr, "文字识别", 1), (ToolId.Translate, "识别并翻译", 1),
        (ToolId.Pin, "贴图", 1), (ToolId.SaveAs, "另存", 1), (ToolId.Save, "存盘", 1),
        (ToolId.Copy, "复制", 1), (ToolId.Picker, "取色", 1),
        // 撤销/重做在工具条最右（取消的左边），设置页也放到最后一组
        (ToolId.Undo, "撤销", 2), (ToolId.Redo, "重做", 2),
    };

    // 布局常量：所有间距 8 的倍数；卡片内左右 24，卡片间 24，字段间 12。
    // CardX 从左导航栏（172）右侧起，给内容区让位。
    private const int NavW = 172;
    private const int CardX = NavW + 24;
    private const int CardW = 712;
    private const int PadL = 24;
    private const int RightEdge = 688;             // 卡片内右缘（CardW - 24）
    private const int FieldW = RightEdge - PadL;   // 664

    public SettingsForm(Settings settings)
    {
        _settings = settings;

        Text = "Mq7 截图 · 设置";
        Icon = IconFactory.CreateAppIcon();   // 任务栏显示统一图标（不设就是系统默认的灰框，很丑）
        FormBorderStyle = FormBorderStyle.None;   // 自绘标题栏
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = true;
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = UiTheme.Back;
        ForeColor = UiTheme.Ink;
        Font = UiTheme.BodyFont;
        AutoScaleMode = AutoScaleMode.None;
        ClientSize = new Size(944, 880);
        MinimumSize = new Size(944, 560);
        MaximumSize = new Size(int.MaxValue, int.MaxValue);

        // Dock 顺序：后加的先占边 —— 底栏、标题栏先落位，导航占左，滚动区填剩余
        _scroll.Dock = DockStyle.Fill;
        _scroll.BackColor = UiTheme.Back;
        _scroll.AutoScroll = true;

        // 四个分组面板：全部塞进滚动区，靠导航切换 Visible
        // 页面宽度用固定值：构造时 _scroll 还没布局（ClientSize 是默认 200），
        // 若按它设宽度，卡片会被 WS_CLIPCHILDREN 裁到只剩一条（实测卡片只剩 ~150px 宽）
        foreach (var pg in new[] { _pageHotkeys, _pageTools, _pageSave, _pageOcr })
        {
            pg.Location = new Point(0, 0);
            pg.Size = new Size(744, 1400);   // 视口 772 - 垂直滚动条 17 ≈ 755，744 留余量不出水平滚动条
            pg.BackColor = UiTheme.Back;
            _scroll.Controls.Add(pg);
        }

        // 导航栏：Dock=Left 在标题栏之下、底栏之上（Dock 布局按集合倒序分配）
        _nav = new NavigationRail(new (string, Action<Graphics, Rectangle>)[]
        {
            ("快捷键", (g, r) => DrawNavIcon(g, NavIconKind.Hotkeys, r)),
            ("工具栏", (g, r) => DrawNavIcon(g, NavIconKind.Toolbar, r)),
            ("保存", (g, r) => DrawNavIcon(g, NavIconKind.Save, r)),
            ("识别与翻译", (g, r) => DrawNavIcon(g, NavIconKind.Ocr, r)),
        })
        {
            Dock = DockStyle.Left,
        };
        _nav.ItemSelected += SwitchPage;

        Controls.Add(_scroll);
        Controls.Add(_nav);
        Controls.Add(_header);
        Controls.Add(_bar);
        _nav.SelectItem(0);
        SwitchPage(0);

        // ---- 页 ① 快捷键：全局热键 + 功能条快捷键自定义 ----
        var cHot = AddCard(_pageHotkeys, 24, 104);
        AddTitle(cHot, "全局热键");
        AddHint(cHot, PadL, 48, "点击输入框按下组合键，Esc 清空", 210);
        _hotkeyBox = new KeycapHotkeyBox(_settings.Hotkey)
        {
            Location = new Point(234, 32),
            Size = new Size(346, 40),
        };
        cHot.Controls.Add(_hotkeyBox);

        var cToolKeys = AddCard(_pageHotkeys, 152, 780);
        AddTitle(cToolKeys, "功能条快捷键");
        AddHint(cToolKeys, 240, 22, "对应工具条上各按钮的键盘快捷键，点击右侧录制；清空 = 禁用", 400);
        _toolKeys = new ToolHotkeyList(_settings)
        {
            Location = new Point(0, 54),
            Width = CardW,
        };
        cToolKeys.Controls.Add(_toolKeys);

        // ---- 页 ② 工具栏按钮：三组 chip，组间 1px 分割线 + 10px ----
        int chipY = 54;
        var cTools = AddCard(_pageTools, 24, 400);
        AddTitle(cTools, "工具栏按钮");
        AddHint(cTools, RightEdge - 340, 24, "点击切换显示状态，按钮在工具栏上的顺序与下方一致", 340);

        var visible = _settings.GetVisibleTools();
        for (int group = 0; group < 3; group++)
        {
            var tools = ConfigurableTools.Where(t => t.Group == group).ToArray();
            int rows = (int)Math.Ceiling(tools.Length / 3.0);
            const int chipW = 213, gapX = 12, gapY = 8;

            for (int i = 0; i < tools.Length; i++)
            {
                var (id, name, _) = tools[i];
                bool on = visible is null || visible.Contains(id);
                var chip = new ChipButton(id, name, on)
                {
                    Location = new Point(PadL + (i % 3) * (chipW + gapX),
                        chipY + (i / 3) * (40 + gapY)),
                    Size = new Size(chipW, 40),
                };
                cTools.Controls.Add(chip);
                _toolChips.Add((id, chip));
            }

            chipY += rows * 40 + (rows - 1) * gapY;
            if (group < 2)
            {
                cTools.Controls.Add(new Panel
                {
                    Location = new Point(PadL, chipY + 5),
                    Size = new Size(FieldW, 1),
                    BackColor = UiTheme.Divider,
                });
                chipY += 21;   // 5 线上留白 + 1 线 + 10 间距 + 5 下留白
            }
        }
        cTools.Height = chipY + 24;

        // ---- 工具栏页：默认标注颜色（用户指定 —— 在设置里选好，
        // 之后每次框选标注的边框都用它；样式条选色同样会写回这个配置）----
        chipY += 10;
        AddLabel(cTools, PadL, chipY + 4, "框选边框颜色");
        AddHint(cTools, 190, chipY + 4, "框选画面时的选区边框指示色（不影响标注颜色，标注色在样式条里换）", 480);
        _swatchRow = new ColorSwatchRow(Config.Settings.ParseColor(_settings.SelectionBorderColor)
                                        ?? Color.White)
        {
            Location = new Point(PadL, chipY + 30),
        };
        _swatchRow.ColorChanged += c =>
        {
            _settings.SelectionBorderColor = Config.Settings.ToHex(c);
            _settings.Save();   // 立即生效：下次框选的边框就是新颜色
        };
        cTools.Controls.Add(_swatchRow);
        cTools.Height = chipY + 30 + _swatchRow.Height + 20;

        // ---- 页 ③ 保存与启动：四行设置行 ----
        // 高度 370：四行（54 + 76×3）+ 末行竖排双开关到 ~354，高度不够会把末行截掉
        var cSave = AddCard(_pageSave, 24, 430);
        AddTitle(cSave, "保存与启动");

        int row = 54;
        // 标题行：标签 + 说明在左，两个按钮在右；输入框独占下一整行 —— 路径长也能完整显示
        AddLabel(cSave, PadL, row + 2, "保存目录");
        AddHint(cSave, 130, row + 2, "截图写入此文件夹", 130);
        var pick = new OutlineButton("选择文件夹")
        {
            Location = new Point(RightEdge - 160, row),
            Size = new Size(88, 40),   // 五个字 72 装不下
        };
        pick.Click += (_, _) => PickFolder();
        cSave.Controls.Add(pick);
        var browse = new OutlineButton("浏览") { Location = new Point(RightEdge - 72, row), Size = new Size(72, 40) };
        browse.Click += (_, _) => OpenSaveFolder();
        cSave.Controls.Add(browse);
        _saveDir = AddInput(cSave, PadL, row + 30, FieldW, _settings.SaveDirectory);

        row += 76;
        AddLabel(cSave, PadL, row + 2, "文件名");
        AddHint(cSave, PadL, row + 24, "(yyyy-MM-dd_HHmmss) 会替换成截图时间", 300);
        _nameFormat = AddInput(cSave, RightEdge - 320, row + 12, 320, _settings.FileNameFormat);

        row += 76;
        AddLabel(cSave, PadL, row + 2, "文件名前缀");
        // 说明放右侧独立列：原来在标签下方 300 宽，会把开关顶部盖掉一截
        _addAppName = AddToggle(cSave, 141, row + 10, "加窗口程序名", _settings.FileNameAddAppName);
        AddHint(cSave, 400, row + 2, "文件名带上所截窗口的程序名，", 276);
        AddHint(cSave, 400, row + 22, "如 WeChat_Shot_2026-12-08_1737.png", 276);

        row += 76;
        AddLabel(cSave, PadL, row + 2, "启动与剪贴板");
        // 三个开关竖排，每个右侧紧跟一句人话说明（原来只有一个含糊的"开机静默进托盘"）
        _autoSave = AddToggle(cSave, 141, row + 10, "自动保存", _settings.AutoSave);
        AddHint(cSave, 400, row + 14, "截图完成后自动写入保存目录", 276);
        _copyClip = AddToggle(cSave, 141, row + 48, "复制剪贴板", _settings.CopyToClipboard);
        AddHint(cSave, 400, row + 52, "截图同时进剪贴板，Ctrl+V 即可粘贴", 276);
        _launchOnStartup = AddToggle(cSave, 141, row + 86, "开机自启", StartupHelper.IsEnabled());
        AddHint(cSave, 400, row + 90, "登录 Windows 后静默进托盘，随按随截", 276);

        // ---- 页 ④ 识别与翻译 ----
        int colW = (FieldW - 12) / 2; // 326
        var cOcr = AddCard(_pageOcr, 24, 440);
        AddTitle(cOcr, "识别与翻译");

        int orow = 54;
        AddLabel(cOcr, PadL, orow, "识别语言");
        AddLabel(cOcr, PadL + colW + 12, orow, "翻译成");
        _ocrLang = AddCombo(cOcr, PadL, orow + 24, colW, new Dictionary<string, string>
        {
            ["中文优先"] = "zh-CN", ["English"] = "en-US",
        }, _settings.OcrLanguage);
        _trTarget = AddCombo(cOcr, PadL + colW + 12, orow + 24, colW, new Dictionary<string, string>
        {
            ["中文"] = "zh-CN", ["English"] = "en",
        }, _settings.TranslateTarget);

        orow += 88;
        AddLabel(cOcr, PadL, orow, "识别引擎");
        _ocrEngine = AddCombo(cOcr, PadL, orow + 24, FieldW, new Dictionary<string, string>
        {
            ["系统识别（0 MB，最快）"] = "system",
            ["增强识别（默认，更准）"] = "enhanced",
        }, _settings.OcrEngine);

        orow += 76;
        AddLabel(cOcr, PadL, orow, "翻译引擎");
        _trEngine = AddCombo(cOcr, PadL, orow + 24, FieldW, new Dictionary<string, string>
        {
            ["AI 翻译（默认，质量优先）"] = "ai",
            ["自动（覆盖翻译走极速通道）"] = "auto",
            ["仅 MyMemory（经典引擎）"] = "mymemory",
        }, _settings.TranslateEngine);

        orow += 76;
        var overlayHint = new Label
        {
            Text = "增强识别首次自动下载约 6 MB，存在「保存」页的保存目录下 models\\；缺模型自动回退系统识别",
            Location = new Point(PadL, orow + 4),
            Size = new Size(FieldW, 24),
            ForeColor = UiTheme.Hint,
            BackColor = UiTheme.Card,
            Font = UiTheme.HintFont,
        };
        cOcr.Controls.Add(overlayHint);

        // 覆盖展示的两个开关挪到卡片底部（用户指定）：竖排对齐保存页风格，每个配一句明确说明
        orow += 44;
        _translateOverlay = AddToggle(cOcr, 141, orow, "翻译覆盖", _settings.TranslateOverlay);
        AddHint(cOcr, 400, orow + 4, "译文贴在截图原位置，不弹结果小窗", 320);
        _ocrOverlay = AddToggle(cOcr, 141, orow + 40, "识别覆盖", _settings.OcrOverlay);
        AddHint(cOcr, 400, orow + 44, "识别文字贴在截图原位置，不弹结果小窗", 320);


        AcceptButton = null;   // 自绘按钮不是 IButtonControl，Esc 在 ProcessCmdKey 里处理
        CancelButton = null;

        // ---- 即时生效：任何控件一变就落盘，不再有「保存」按钮 ----
        // 文本类用 TextChanged 会每敲一个字写一次盘，所以只认「改完」的时机：
        // 输入框走 Leave，开关/下拉/热键框走各自的变更事件。
        _autoSave.CheckedChanged += (_, _) => ApplySettings();
        _copyClip.CheckedChanged += (_, _) => ApplySettings();
        _addAppName.CheckedChanged += (_, _) => ApplySettings();
        _launchOnStartup.CheckedChanged += (_, _) => ApplySettings();
        _translateOverlay.CheckedChanged += (_, _) => ApplySettings();
        _ocrOverlay.CheckedChanged += (_, _) => ApplySettings();

        _ocrLang.SelectedIndexChanged += (_, _) => ApplySettings();
        _ocrEngine.SelectedIndexChanged += (_, _) => ApplySettings();
        _trTarget.SelectedIndexChanged += (_, _) => ApplySettings();
        _trEngine.SelectedIndexChanged += (_, _) => ApplySettings();

        _hotkeyBox.HotkeyChanged += (_, _) => ApplySettings();
        _toolKeys.Changed += (_, _) => ApplySettings();
        foreach (var (_, chip) in _toolChips) chip.CheckedChanged += (_, _) => ApplySettings();

        _saveDir.Leave += (_, _) => ApplySettings();
        _nameFormat.Leave += (_, _) => ApplySettings();

        _ready = true;   // 到这里控件都就位了，之后的变更才算用户操作
    }

    // ---- 布局小工具 ----

    private SettingCard AddCard(Control page, int top, int height)
    {
        var card = new SettingCard
        {
            Location = new Point(24, top),
            Size = new Size(CardW, height),
        };
        page.Controls.Add(card);
        return card;
    }

    private void SwitchPage(int index)
    {
        _pageHotkeys.Visible = index == 0;
        _pageTools.Visible = index == 1;
        _pageSave.Visible = index == 2;
        _pageOcr.Visible = index == 3;
        // 每页高度不同，滚动范围跟着页走，滚到顶
        int h = index switch
        {
            0 => 152 + 780 + 24,   // 全局热键 + 功能条快捷键列表
            1 => 24 + 470 + 24,
            2 => 24 + 430 + 24,
            _ => 24 + 440 + 24,
        };
        // 切页必须彻底重置滚动：WinForms 的 AutoScroll 靠「移动子控件」实现滚动，
        // 旧页滚到底后子控件被移上去，直接设 AutoScrollPosition=0 会被后续布局覆盖，
        // 新页就显示在半空中（用户实测：工具栏页卡片上方空一大块）。
        // 关掉 AutoScroll → 强制所有页面回到原点 → 再开，才是可靠的重置。
        _scroll.AutoScroll = false;
        foreach (var pg in new[] { _pageHotkeys, _pageTools, _pageSave, _pageOcr })
            pg.Location = new Point(0, 0);
        _scroll.AutoScrollMinSize = new Size(0, h);
        _scroll.AutoScroll = true;
        _scroll.Invalidate(true);
    }

    private enum NavIconKind { Hotkeys, Toolbar, Save, Ocr }

    /// <summary>导航图标：优先复用工具条 IconRenderer，所见即所得；没有的就现画。</summary>
    private static void DrawNavIcon(Graphics g, NavIconKind kind, Rectangle r)
    {
        ToolId? tool = kind switch
        {
            NavIconKind.Toolbar => ToolId.Rect,     // 矩形框 = 工具栏
            NavIconKind.Save => ToolId.Save,        // 下载托盘 = 保存
            NavIconKind.Ocr => ToolId.Ocr,          // 取景框 A = 识别
            _ => null,
        };
        if (tool is not null)
        {
            IconRenderer.Draw(g, tool.Value, r, UiTheme.Hint, 1.8f);
            return;
        }
        // 快捷键：一枚键帽（圆角矩形 + 内部短线）
        using var pen = new Pen(UiTheme.Hint, 1.8f) { LineJoin = LineJoin.Round };
        using var path = ToolbarLayout.RoundedRect(new Rectangle(r.X + 1, r.Y + 4, r.Width - 2, r.Height - 8), 5);
        g.DrawPath(pen, path);
        g.DrawLine(pen, r.X + 6, r.Y + r.Height / 2 + 1, r.X + r.Width - 10, r.Y + r.Height / 2 + 1);
        g.FillRectangle(pen.Brush, r.X + 6, r.Y + 9, 5, 4);
    }

    private static void AddTitle(Control card, string text)
    {
        card.Controls.Add(new Label
        {
            Text = text, Location = new Point(PadL, 18), Size = new Size(240, 24),
            Font = UiTheme.CardFont, ForeColor = UiTheme.Ink, BackColor = UiTheme.Card,
        });
    }

    private static void AddLabel(Control card, int x, int y, string text)
    {
        card.Controls.Add(new Label
        {
            Text = text, Location = new Point(x, y), AutoSize = true,
            Font = UiTheme.BodyFont, ForeColor = UiTheme.Ink, BackColor = UiTheme.Card,
        });
    }

    private static void AddHint(Control card, int x, int y, string text, int width)
    {
        card.Controls.Add(new Label
        {
            Text = text, Location = new Point(x, y), Size = new Size(width, 20),
            Font = UiTheme.HintFont, ForeColor = UiTheme.Hint, BackColor = UiTheme.Card,
        });
    }

    private static OutlineTextBox AddInput(Control card, int x, int y, int width, string value)
    {
        var box = new OutlineTextBox { Location = new Point(x, y), Size = new Size(width, 40) };
        box.TextValue = value;
        card.Controls.Add(box);
        return box;
    }

    private static ToggleSwitch AddToggle(Control card, int x, int y, string text, bool on)
    {
        var sw = new ToggleSwitch(on) { Location = new Point(x, y) };
        card.Controls.Add(sw);
        card.Controls.Add(new Label
        {
            Text = text, Location = new Point(x + 48, y - 1), AutoSize = true,
            Font = UiTheme.BodyFont, ForeColor = UiTheme.Ink, BackColor = UiTheme.Card,
        });
        return sw;
    }

    private static OutlineCombo AddCombo(Control card, int x, int y, int width,
        Dictionary<string, string> items, string selectedValue)
    {
        var cb = new OutlineCombo { Location = new Point(x, y), Size = new Size(width, 40) };
        int selected = -1;
        foreach (var (k, v) in items)
        {
            cb.Items.Add(new ComboItem(k, v));
            if (v.Equals(selectedValue, StringComparison.OrdinalIgnoreCase))
                selected = cb.Items.Count - 1;
        }
        if (selected >= 0) cb.SelectedIndex = selected;
        card.Controls.Add(cb);
        return cb;
    }

    /// <summary>演示模式用：切到指定页（0~3），用于给 README 生成每页截图。</summary>
    public void DemoSelectPage(int index)
    {
        if (index < 0 || index > 3) return;
        _nav.SelectItem(index);
        SwitchPage(index);
    }

    /// <summary>演示模式用：把内容区滚到底，方便一次截全上下两部分。</summary>
    public void ScrollContentToBottom()
        => _scroll.AutoScrollPosition = new Point(0, Math.Max(0, _scroll.AutoScrollMinSize.Height - _scroll.ClientSize.Height));

    /// <summary>标题栏拖动 + 四边拉伸：无边框窗必须自己把 WM_NCHITTEST 还回去。</summary>
    protected override void WndProc(ref Message m)
    {
        const int WM_NCHITTEST = 0x0084;
        const int HTCLIENT = 1, HTCAPTION = 2;
        const int HTLEFT = 10, HTRIGHT = 11, HTTOP = 12, HTTOPLEFT = 13,
                  HTTOPRIGHT = 14, HTBOTTOM = 15, HTBOTTOMLEFT = 16, HTBOTTOMRIGHT = 17;

        if (m.Msg == WM_NCHITTEST)
        {
            int raw = m.LParam.ToInt32();
            Point p = PointToClient(new Point(raw & 0xFFFF, raw >> 16));
            const int grip = 8;
            bool left = p.X < grip, right = p.X >= Width - grip;
            bool top = p.Y < grip, bottom = p.Y >= Height - grip;

            if (top && left) { m.Result = (IntPtr)HTTOPLEFT; return; }
            if (top && right) { m.Result = (IntPtr)HTTOPRIGHT; return; }
            if (bottom && left) { m.Result = (IntPtr)HTBOTTOMLEFT; return; }
            if (bottom && right) { m.Result = (IntPtr)HTBOTTOMRIGHT; return; }
            if (left) { m.Result = (IntPtr)HTLEFT; return; }
            if (right) { m.Result = (IntPtr)HTRIGHT; return; }
            if (top) { m.Result = (IntPtr)HTTOP; return; }
            if (bottom) { m.Result = (IntPtr)HTBOTTOM; return; }

            if (p.Y < _header.Height)
            {
                m.Result = _header.IsButtonArea(p) ? (IntPtr)HTCLIENT : (IntPtr)HTCAPTION;
                return;
            }
        }
        base.WndProc(ref m);
    }

    /// <summary>Esc 关闭（设置是即时生效的，没有「取消」这一步值得拦）。</summary>
    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Escape)
        {
            // 快捷键录制中 Esc 是「清空热键」，不能抢成关窗口
            if (ActiveControl is KeycapHotkeyBox) return base.ProcessCmdKey(ref msg, keyData);
            Close();
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    private void PickFolder()
    {
        using var dlg = new FolderBrowserDialog
        {
            SelectedPath = _saveDir.TextValue,
            ShowNewFolderButton = true,
        };
        if (dlg.ShowDialog(this) == DialogResult.OK)
        {
            _saveDir.TextValue = dlg.SelectedPath;
            ApplySettings();   // 选完目录就生效，不用等焦点离开
        }
    }

    /// <summary>「浏览」：在资源管理器里打开当前保存目录，看已经截过的图。</summary>
    private void OpenSaveFolder()
    {

        try
        {
            string dir = _saveDir.TextValue.Trim();
            if (dir.Length == 0)
            {
                MessageBox.Show(this, "先填写保存目录，或者点「选择文件夹」选一个。", "Mq7 截图",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            Directory.CreateDirectory(dir);   // 目录还没建就先建（截图时也会建）
            // 不能 WaitForInputIdle：explorer 把打开文件夹的任务转交给 shell 进程后自己退出，
            // WaitForInputIdle 必抛 "没有图形界面"（之前误报过打不开文件夹）
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{dir}\""));
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"打不开文件夹：{ex.Message}", "Mq7 截图",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    /// <summary>
    /// 把控件当前值收进 Settings 并立刻落盘 —— 没有保存按钮，任何改动都走这里。
    /// 校验不过（热键认不出、同一快捷键指给两个工具）就原样返回 false、不写盘；
    /// <paramref name="quiet"/> 用于关窗时的最后一次兜底提交，那时候不弹提示。
    /// </summary>
    private bool ApplySettings(bool quiet = false)
    {
        if (!_ready) return false;

        // 热键：非空就必须能解析，不然重注册会失败、用户以为软件坏了
        string hotkey = _hotkeyBox.Hotkey.Trim();
        if (hotkey.Length > 0)
        {
            var probe = new Settings { Hotkey = hotkey };
            if (!probe.TryParseHotkey(out _, out _))
            {
                if (!quiet)
                    MessageBox.Show(this, $"热键 \"{hotkey}\" 不认识，改成类似 Ctrl+Alt+A 的组合。",
                        "Mq7 截图", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
        }

        // 工具快捷键：同一键串给了两个工具就不落盘（否则按下去不知道该听谁的）
        var toolKeys = _toolKeys.Collect();
        var dup = toolKeys
            .Where(kv => kv.Value.Length > 0)
            .GroupBy(kv => kv.Value, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault(gr => gr.Count() > 1);
        if (dup is not null)
        {
            if (!quiet)
            {
                var names = dup.Select(kv =>
                    Settings.DefaultToolHotkeys.FirstOrDefault(t => t.Id.ToString() == kv.Key).Name);
                MessageBox.Show(this,
                    $"快捷键 {dup.Key} 被指给了多个工具：{string.Join("、", names)}。\r\n请改成不同的键。",
                    "Mq7 截图", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            return false;
        }

        _settings.Hotkey = hotkey;

        // 工具条：全勾 = 空串（全部显示）；一个没勾也允许，但取消/完成永远在
        var chosen = _toolChips.Where(t => t.Chip.Checked).Select(t => t.Id).ToHashSet();
        _settings.SetVisibleTools(chosen, ConfigurableTools.Length);

        // 模型跟着「保存目录」走：改目录前先记住旧的模型根，存完把已下好的模型搬过去
        string oldModelRoot = Settings.Current?.ModelRoot ?? "";

        _settings.SaveDirectory = _saveDir.TextValue.Trim();
        _settings.FileNameFormat = _nameFormat.TextValue.Trim();
        _settings.AutoSave = _autoSave.Checked;
        _settings.CopyToClipboard = _copyClip.Checked;
        _settings.FileNameAddAppName = _addAppName.Checked;

        // 开机自启：真去改注册表，改不动就明确说出来（别静默失败，用户会以为勾了就生效）
        bool wantStartup = _launchOnStartup.Checked;
        bool startupOk = true;
        if (wantStartup != StartupHelper.IsEnabled())
            startupOk = StartupHelper.SetEnabled(wantStartup);

        // 以注册表的实际状态回写，避免配置和系统对不上
        _settings.LaunchOnStartup = StartupHelper.IsEnabled();

        _settings.OcrLanguage = ComboValue(_ocrLang.SelectedItem);
        _settings.OcrEngine = ComboValue(_ocrEngine.SelectedItem);
        _settings.TranslateTarget = ComboValue(_trTarget.SelectedItem);
        _settings.TranslateEngine = ComboValue(_trEngine.SelectedItem);
        _settings.TranslateOverlay = _translateOverlay.Checked;
        _settings.OcrOverlay = _ocrOverlay.Checked;
        _settings.ToolHotkeys = toolKeys;

        _settings.Save();

        // 保存目录变了 → 把已下好的识别模型搬到新目录（6 MB，别让用户白下一次）
        if (oldModelRoot.Length > 0) PpocrModels.Relocate(oldModelRoot, _settings.ModelRoot);

        // 选了「增强识别」但模型还没有 → 后台悄悄补下，别等用户第一次识别才卡几秒
        if (string.Equals(_settings.OcrEngine, "enhanced", StringComparison.OrdinalIgnoreCase)
            && !PpocrModels.Installed)
        {
            _ = Task.Run(() => PpocrModels.EnsureReadyAsync(null));
        }

        Saved?.Invoke();

        if (!startupOk && !quiet)
        {
            MessageBox.Show(this,
                "其他设置都存好了，但开机自启没能修改 —— 可能被安全软件拦了，\n" +
                "可以稍后从托盘右键菜单里再试一次。",
                "Mq7 截图", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        return true;
    }

    /// <summary>输入框改完直接点 × 不会触发 Leave —— 关窗时再兜底提交一次。</summary>
    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        ApplySettings(quiet: true);
        base.OnFormClosing(e);
    }

    private static string ComboValue(object? item)
        => item is ComboItem ci ? ci.Value : "";

    /// <summary>显示名 + 实际值 的下拉项。</summary>
    private sealed record ComboItem(string Text, string Value)
    {
        public override string ToString() => Text;
    }
}
