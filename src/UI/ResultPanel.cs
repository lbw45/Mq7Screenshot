using System.Drawing.Drawing2D;
using System.Text;
using Mq7.Config;
using Mq7.Core;
using Mq7.Ocr;
using Mq7.Translate;

namespace Mq7.UI;

/// <summary>浅色扁平文字按钮。系统 Button 在自绘面板里边框和留白都对不齐，所以自绘。</summary>
internal sealed class FlatButton : Control
{
    internal static readonly Color PanelBack = Color.FromArgb(255, 255, 255, 255);

    private static readonly Color Ink = Color.FromArgb(255, 26, 26, 26);
    private static readonly Color Primary = Color.FromArgb(255, 7, 193, 96);
    private static readonly Color PrimaryHover = Color.FromArgb(255, 6, 173, 86);
    private static readonly Color Outline = Color.FromArgb(255, 220, 220, 220);
    private static readonly Color OutlineHover = Color.FromArgb(255, 245, 245, 245);

    public bool IsPrimary { get; set; }

    private bool _shown = true;
    private bool _hover;

    /// <summary>
    /// 逻辑上的「要不要显示」。
    /// 不能直接读写 Control.Visible：父窗体还没 Show 的时候，Visible 的 getter 恒为 false，
    /// 拿它做排版判断会导致按钮全部跳过布局（曾经底部按钮整排消失）。
    /// </summary>
    public bool Shown
    {
        get => _shown;
        set
        {
            _shown = value;
            Visible = value;
        }
    }

    public FlatButton(string text)
    {
        Text = text;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw |
                 ControlStyles.SupportsTransparentBackColor, true);
        // 圆角以外露出的是这个颜色，跟面板底色一致，视觉上才是无缝的
        BackColor = PanelBack;
        ForeColor = Ink;
        Cursor = Cursors.Hand;
        Font = new Font("Microsoft YaHei", 13f, FontStyle.Regular, GraphicsUnit.Pixel);
        Height = 32;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;

        Color back, border, fg;
        bool drawBorder;

        if (!Enabled)
        {
            back = Color.FromArgb(255, 248, 248, 248);
            border = Color.FromArgb(255, 238, 238, 238);
            fg = Color.FromArgb(255, 190, 190, 190);
            drawBorder = true;
        }
        else if (IsPrimary)
        {
            back = _hover ? PrimaryHover : Primary;
            border = back;
            fg = Color.White;
            drawBorder = false;
        }
        else
        {
            back = _hover ? OutlineHover : PanelBack;
            border = _hover ? Color.FromArgb(255, 200, 200, 200) : Outline;
            fg = Ink;
            drawBorder = true;
        }

        using (var path = ToolbarLayout.RoundedRect(new Rectangle(0, 0, Width - 1, Height - 1), 5))
        {
            using (var brush = new SolidBrush(back))
                g.FillPath(brush, path);

            if (drawBorder)
            {
                using var pen = new Pen(border, 1f);
                g.DrawPath(pen, path);
            }
        }

        using var brushFg = new SolidBrush(fg);
        var size = g.MeasureString(Text, Font);
        g.DrawString(Text, Font, brushFg,
            (Width - size.Width) / 2f,
            (Height - size.Height) / 2f);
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
}

/// <summary>
/// 第二阶段的识字/翻译结果面板。
/// 布局照微信识图：**左边原图，右边识别文字，底部一排操作按钮**。
/// 这里是独立窗口（和工具条相反）：需要可选中、可滚动、能活的真实文本控件，
/// 而且冻结层此时已经卸掉，用户要能对着原图校对。
/// </summary>
public sealed class ResultPanel : Form
{
    private const int TitleHeight = 44;
    private const int BottomBarHeight = 60;
    private const int Pad = 16;
    private const int SplitterWidth = 1;
    private const int GapAfterSplitter = 18;
    private const int ImageMinWidth = 420;
    private const int ImageMaxWidth = 560;
    private const int TextMinWidth = 470;
    private const int TextMaxWidth = 700;
    private const int ContentMinHeight = 460;
    private const int ContentMaxHeight = 640;
    private const int TextPadV = 8;

    private static readonly Color Surface = Color.FromArgb(255, 255, 255, 255);
    private static readonly Color TitleBar = Color.FromArgb(255, 250, 250, 250);
    private static readonly Color EditorBack = Color.FromArgb(255, 255, 255, 255);
    private static readonly Color Divider = Color.FromArgb(255, 234, 234, 234);
    private static readonly Color Ink = Color.FromArgb(255, 26, 26, 26);
    private static readonly Color Muted = Color.FromArgb(255, 138, 138, 138);
    private static readonly Color BorderLine = Color.FromArgb(255, 224, 224, 224);

    private readonly Bitmap _image;
    private readonly bool _wantTranslate;
    private readonly Settings _settings;

    private readonly TextBox _originBox;
    private readonly TextBox _transBox;
    private readonly Label _status;
    private readonly FlatButton _btnCopyOrigin;
    private readonly FlatButton _btnCopyTrans;
    private readonly FlatButton _btnCopyBoth;
    private readonly FlatButton _btnSaveText;
    private readonly FlatButton _btnTranslate;
    private readonly FlatButton _btnRecapture;

    private string _recognized = "";
    private string _translated = "";
    private string _titleText = "文字识别";

    private Rectangle _previewBounds;
    private bool _busy;
    private bool _dragging;
    private Point _dragOrigin;

    public event Action? RecaptureRequested;

    public ResultPanel(Bitmap image, bool wantTranslate, Settings settings)
    {
        _image = image;
        _wantTranslate = wantTranslate;
        _settings = settings;

        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        BackColor = Surface;
        AutoScaleMode = AutoScaleMode.None;
        DoubleBuffered = true;

        // 窗口按微信识图那个量级来：景深更大、留白更多，小截图也不缩成一条
        int imgW = Math.Clamp(image.Width, ImageMinWidth, ImageMaxWidth);
        int textW = Math.Clamp(image.Width, TextMinWidth, TextMaxWidth);
        int contentH = Math.Clamp(image.Height, ContentMinHeight, ContentMaxHeight);

        int width = Pad * 2 + imgW + SplitterWidth + GapAfterSplitter + textW;
        int height = TitleHeight + contentH + BottomBarHeight;

        // 屏幕装不下就先缩图列、再缩文字列，最后才让内容高度让步 —— 窗口不能顶到屏幕外面
        NativeMethods.GetCursorPos(out var cursor);
        var wa = Screen.FromPoint(new Point(cursor.X, cursor.Y)).WorkingArea;

        if (width > wa.Width - 60)
        {
            int avail = wa.Width - 60;
            imgW = Math.Min(imgW, Math.Max(ImageMinWidth, avail * 2 / 5));
            textW = Math.Max(TextMinWidth, avail - Pad * 2 - imgW - SplitterWidth - GapAfterSplitter);
            width = Pad * 2 + imgW + SplitterWidth + GapAfterSplitter + textW;
        }

        if (height > wa.Height - 60)
        {
            contentH = Math.Max(200, wa.Height - 60 - TitleHeight - BottomBarHeight);
            height = TitleHeight + contentH + BottomBarHeight;
        }

        int textX = Pad + imgW + SplitterWidth + GapAfterSplitter;
        int textTop = TitleHeight + TextPadV;
        int textH = contentH - TextPadV * 2;

        _originBox = MakeTextBox(new Rectangle(textX, textTop, textW, textH));
        _transBox = MakeTextBox(new Rectangle(textX, textTop, textW, textH));
        _transBox.Visible = false;

        _status = new Label
        {
            Text = "识别中…",
            ForeColor = Muted,
            Font = new Font("Microsoft YaHei", 12.5f, FontStyle.Regular, GraphicsUnit.Pixel),
            AutoSize = false,
            BackColor = Surface,
            TextAlign = ContentAlignment.MiddleLeft,
        };

        _btnCopyOrigin = MakeButton("复制原文");
        _btnCopyTrans = MakeButton("复制译文");
        _btnCopyBoth = MakeButton("复制全文");
        _btnCopyBoth.IsPrimary = true;
        _btnSaveText = MakeButton("保存文本");
        _btnTranslate = MakeButton("翻译");
        _btnRecapture = MakeButton("重新框选");

        // 三个复制按钮都读控件里的当前内容 —— 用户改过的错字要跟着走
        _btnCopyOrigin.Click += (_, _) => CopyText(BoxText(_originBox), "已复制原文");
        _btnCopyTrans.Click += (_, _) => CopyText(BoxText(_transBox), "已复制译文");
        _btnCopyBoth.Click += (_, _) =>
        {
            string origin = BoxText(_originBox);
            string trans = BoxText(_transBox);
            string both = string.IsNullOrWhiteSpace(trans)
                ? origin
                : origin + "\r\n\r\n" + trans;
            CopyText(both, "已复制全文");
        };
        _btnSaveText.Click += (_, _) => SaveTextFile();
        _btnTranslate.Click += async (_, _) => await RunTranslateAsync();
        _btnRecapture.Click += (_, _) =>
        {
            RecaptureRequested?.Invoke();
            Close();
        };

        Controls.AddRange(new Control[]
        {
            _originBox, _transBox, _status,
            _btnCopyOrigin, _btnCopyTrans, _btnCopyBoth, _btnSaveText, _btnTranslate, _btnRecapture,
        });

        Bounds = new Rectangle(0, 0, width, height);
        _previewBounds = new Rectangle(Pad, TitleHeight, imgW, contentH);
        UpdateButtonStates();
        LayoutButtons(width, height);
        ApplyRoundedRegion();
        PositionNearCursor(width, height);

        // 文本内边距（上 5 / 左 6 / 右扣掉滚动条）
        ApplyEditRect(_originBox);
        ApplyEditRect(_transBox);
    }

    /// <summary>
    /// 右侧文案框。**可编辑**：OCR 难免认错，用户要能直接改错字再复制出去玩，
    /// 所以这里不是 ReadOnly —— 复制/保存/翻译都读控件当前内容，不读 OCR 的原始结果。
    /// </summary>
    private static TextBox MakeTextBox(Rectangle bounds) => new()
    {
        Bounds = bounds,
        Multiline = true,
        ReadOnly = false,
        ScrollBars = ScrollBars.Vertical,
        BorderStyle = BorderStyle.None,
        BackColor = EditorBack,
        ForeColor = Ink,
        Font = new Font("Microsoft YaHei", 15.5f, FontStyle.Regular, GraphicsUnit.Pixel),
        WordWrap = true,
        ShortcutsEnabled = true,
    };

    /// <summary>
    /// 控件里的文本才是唯一真源 —— 用户可能已经改过字，
    /// 复制、保存、再翻译都必须读这里，不能再用 OCR 的 _recognized。
    /// </summary>
    private static string BoxText(TextBox tb) => tb.Text.Replace("\r\n", "\n").TrimEnd();

    /// <summary>
    /// 给多行编辑框设文本格式化矩形。
    /// 上边距不够第一行会被裁掉半个字；右边要扣掉滚动条的 17px，否则文字被滚动条压住。
    /// </summary>
    private static void ApplyEditRect(TextBox tb)
    {
        if (tb.Width <= 0 || tb.Height <= 0) return;
        NativeMethods.SetEditInnerRect(tb, Rectangle.FromLTRB(
            8,
            10, // 原来是 6，首行字的上沿会被切掉一小截（15.5px 字高，ascent 需要 8~10）
            Math.Max(40, tb.Width - 26),
            Math.Max(20, tb.Height - 10)));
    }

    private static FlatButton MakeButton(string text) => new(text);

    /// <summary>
    /// WinForms 的多行 TextBox 只认 \r\n，单独一个 \n 不会换行（会直接连成一段）。
    /// 内部一律用 \n 存，灌给控件和写到剪贴板/文件时再转。
    /// </summary>
    private static string ToCrLf(string s) => s.Replace("\r\n", "\n").Replace("\n", "\r\n");

    private void ApplyRoundedRegion()
    {
        try
        {
            using var path = ToolbarLayout.RoundedRect(new Rectangle(0, 0, Width, Height), 10);
            Region = new Region(path);
        }
        catch { }
    }

    private void PositionNearCursor(int width, int height)
    {
        NativeMethods.GetCursorPos(out var pt);
        var screen = Screen.FromPoint(new Point(pt.X, pt.Y));
        var wa = screen.WorkingArea;

        int x = pt.X + 16;
        int y = pt.Y + 16;
        if (x + width > wa.Right) x = Math.Max(wa.Left, wa.Right - width);
        if (y + height > wa.Bottom) y = Math.Max(wa.Top, wa.Bottom - height);

        Location = new Point(x, y);
    }

    private void LayoutButtons(int width, int height)
    {
        // 顺序固定，只排可见的；整排居中，跟微信一致
        var order = new[]
        {
            _btnTranslate, _btnCopyOrigin, _btnCopyTrans, _btnCopyBoth, _btnSaveText, _btnRecapture,
        };
        var buttons = new List<FlatButton>();
        foreach (var b in order)
        {
            if (b.Shown) buttons.Add(b);
        }
        if (buttons.Count == 0) return;

        int gap = 8;
        int totalW = buttons.Sum(TextWidth) + gap * (buttons.Count - 1);
        int x = Math.Max(Pad, (width - totalW) / 2);
        int y = height - BottomBarHeight + (BottomBarHeight - 32) / 2;

        foreach (var b in buttons)
        {
            int w = TextWidth(b);
            b.Bounds = new Rectangle(x, y, w, 32);
            x += w + gap;
        }

        // 状态文字塞在按钮左边；空间不够就不显示，别盖住按钮
        int statusW = Math.Max(0, ((width - totalW) / 2) - Pad - 8);
        _status.Bounds = new Rectangle(Pad, y, statusW, 32);
        _status.Visible = statusW > 70;
    }
    private static int TextWidth(FlatButton b)
    {
        var s = TextRenderer.MeasureText(b.Text, b.Font);
        return s.Width + 24;
    }

    protected override async void OnShown(EventArgs e)
    {
        base.OnShown(e);
        Activate();
        await RunOcrAsync();
    }

    private async Task RunOcrAsync()
    {
        if (_busy) return;
        _busy = true;
        SetStatus("识别中…");
        UpdateButtonStates();

        try
        {
            OcrResult? result = null;
            string engineNote = "";

            // 增强档（PP-OCR）：模型没就绪就现场下载（6 MB），失败自动回退系统引擎
            if (string.Equals(_settings.OcrEngine, "enhanced", StringComparison.OrdinalIgnoreCase))
            {
                bool ppReady = await Task.Run(() => PpocrModels.Ready);
                if (!ppReady)
                {
                    SetStatus("增强识别：准备模型…");
                    ppReady = await PpocrModels.EnsureReadyAsync(msg => SetStatus(msg));
                }

                if (ppReady)
                {
                    result = await CloneAndRun(bmp => PaddleOcr.RecognizeAsync(bmp, _settings.OcrLanguage));
                    engineNote = "，增强";
                }
                else
                {
                    engineNote = "（增强模型不可用，已回退系统识别）";
                }
            }

            result ??= await RunSystemOcrAsync(engineNote);

            // OCR 可能要好几秒，期间面板可能已被关掉 —— 不能再摸已释放的控件
            if (IsDisposed || !IsHandleCreated) return;

            // 用逐行文本，不用合并段落后的版本 —— 右侧要和原图一行对一行。
            // （result.Text 会把相邻行拼成一整段，跟原图对不上。）
            _recognized = string.Join("\n", result.Lines.Select(l => l.Text.TrimEnd()).Where(t => t.Length > 0));
            _originBox.Text = ToCrLf(_recognized);

            if (string.IsNullOrWhiteSpace(_recognized))
            {
                SetStatus("没认出文字，试试框大一点");
                return;
            }

            SetStatus($"识别完成（{result.Lines.Count} 行{engineNote}）· 文字可改");
        }
        catch (Exception ex)
        {
            _originBox.Text = "识别失败：" + ex.Message;
            SetStatus("识别失败");
            return;
        }
        finally
        {
            _busy = false;
            if (!IsDisposed && IsHandleCreated) UpdateButtonStates();
        }

        if (_wantTranslate)
        {
            await RunTranslateAsync();
        }
    }

    /// <summary>后台线程不能和 UI 线程同时碰同一个 Bitmap —— GDI+ 不是线程安全的，
    /// 会抛 "Object is currently in use elsewhere"。所以给 OCR 一份克隆，用完即弃。</summary>
    private async Task<OcrResult> CloneAndRun(Func<Bitmap, Task<OcrResult>> run)
    {
        var snapshot = (Bitmap)_image.Clone();
        try
        {
            return await run(snapshot);
        }
        finally
        {
            snapshot.Dispose();
        }
    }

    /// <summary>系统引擎路径。语言包都没有时给出指引并返回空结果。</summary>
    private async Task<OcrResult> RunSystemOcrAsync(string note)
    {
        if (!SystemOcr.IsAvailable)
        {
            _originBox.Text = "这台电脑没有安装 OCR 语言包。\r\n\r\n" +
                              "去「设置 → 时间和语言 → 语言和区域」给中文加上「光学字符识别」，" +
                              "或者改用内置增强识别。";
            SetStatus("无 OCR 语言包");
            return new OcrResult();
        }

        return await CloneAndRun(bmp => Task.Run(() => SystemOcr.RecognizeAsync(bmp, _settings.OcrLanguage)));
    }

    private async Task RunTranslateAsync()
    {
        if (_busy) return;
        // 用框里的当前内容翻 —— 用户可能刚把认错的字改对了，翻译得跟着改
        string source = BoxText(_originBox);
        if (string.IsNullOrWhiteSpace(source))
        {
            SetStatus("先要有识别结果");
            return;
        }

        _busy = true;
        SetStatus("翻译中…");
        UpdateButtonStates();

        try
        {
            string target = MixedTranslator.NormalizeLanguage(_settings.TranslateTarget);
            SetTitle("文字识别 · " + (target == MixedTranslator.Chinese ? "只翻外文" : "译成英文"));

            // 引擎链：结果面板是「要读、要复制」的场景，**质量优先** —— 默认 AI 先、MyMemory 兜底。
            // （覆盖翻译那边相反：极速优先，见 OverlayForm.DoOcrOverlay 的注释）
            // 外面套会话内缓存，重复内容不再发请求
            ITranslator translator;
            string engine = _settings.TranslateEngine ?? "auto";
            var ai = new PollinationsTranslator();
            var mm = new MyMemoryTranslator();
            translator = new CachingTranslator(
                engine.Equals("mymemory", StringComparison.OrdinalIgnoreCase) ? mm
                : new ChainedTranslator(ai, mm));

            var result = await MixedTranslator.TranslateAsync(source, target, translator,
                onProgress: (d, t) =>
                {
                    if (IsDisposed || !IsHandleCreated || t <= 0) return;
                    try
                    {
                        BeginInvoke(new Action(() =>
                        {
                            if (!IsDisposed && IsHandleCreated)
                                SetStatus(d == 0 ? $"翻译中…共 {t} 行" : $"翻译中… {d}/{t} 行");
                        }));
                    }
                    catch { /* 窗体已关 */ }
                });

            if (IsDisposed || !IsHandleCreated) return; // 翻译要几秒，期间面板可能已关

            if (result.NothingToTranslate)
            {
                // 全是中文（或纯数字），没什么可翻的 —— 别硬塞一段重复内容进译文栏
                _translated = "";
                ShowTranslated();
                SetStatus(result.KeptSegments > 0 ? "这段里没有外文，原文已保留" : "没有可翻译的内容");
            }
            else if (result.FailedSegments >= result.TranslatedSegments)
            {
                // 全部失败（AI + MyMemory 都没通）—— 原样输出看起来像"没翻译"，必须如实说
                _translated = "";
                ShowTranslated();
                SetStatus("翻译服务不可用（网络或限流），原文已保留");
            }
            else
            {
                _translated = result.Text;
                ShowTranslated();
                string used = TranslatorInfo.Engine(translator);
                // 原样回显的段不算「已翻译」—— 否则界面上明明还是英文，状态却说翻了多少段
                int done = result.TranslatedSegments - result.FailedSegments - result.EchoedSegments;
                SetStatus(result.FailedSegments > 0
                    ? $"已翻译 {done} 段，{result.FailedSegments} 段失败（{used}）"
                    : result.EchoedSegments > 0
                        ? $"已翻译 {done} 段，{result.EchoedSegments} 段翻不动（{used}）"
                        : $"已翻译 {done} 段外文（{used}）");
            }
        }
        catch (Exception ex)
        {
            _translated = "";
            ShowTranslated();
            SetStatus(ex.Message.Length > 34 ? ex.Message[..34] : ex.Message);
        }
        finally
        {
            _busy = false;
            if (!IsDisposed && IsHandleCreated) UpdateButtonStates();
        }
    }

    /// <summary>有译文时把右侧文字区拆成上下两栏（原文 / 译文），没有就整块给原文。</summary>
    private void ShowTranslated()
    {
        bool has = !string.IsNullOrWhiteSpace(_translated);
        _transBox.Visible = has;
        _transBox.Text = ToCrLf(_translated);
        UpdateButtonStates();

        int textX = _originBox.Left;
        int textW = _originBox.Width;
        int textTop = TitleHeight + TextPadV;
        int textH = _previewBounds.Height - TextPadV * 2;

        if (has)
        {
            int half = (textH - 26) / 2;
            _originBox.Bounds = new Rectangle(textX, textTop, textW, half);
            _transBox.Bounds = new Rectangle(textX, textTop + half + 26, textW, half);
        }
        else
        {
            _originBox.Bounds = new Rectangle(textX, textTop, textW, textH);
        }

        ApplyEditRect(_originBox);
        ApplyEditRect(_transBox);

        LayoutButtons(Width, Height);
        Invalidate();
    }

    private void SetTitle(string text)
    {
        _titleText = text;
        Invalidate(CloseButtonRect);
    }

    private void SetStatus(string text)
    {
        if (IsDisposed) return;
        if (InvokeRequired)
        {
            BeginInvoke(new Action(() => SetStatus(text)));
            return;
        }
        _status.Text = text;
    }

    private void UpdateButtonStates()
    {
        bool hasOrigin = !string.IsNullOrWhiteSpace(BoxText(_originBox));
        bool hasTrans = !string.IsNullOrWhiteSpace(BoxText(_transBox));
        bool idle = !_busy;

        _btnCopyOrigin.Enabled = hasOrigin && idle;
        _btnCopyTrans.Enabled = hasTrans && idle;
        _btnCopyBoth.Enabled = hasOrigin && idle;
        _btnSaveText.Enabled = hasOrigin && idle;
        _btnTranslate.Enabled = hasOrigin && idle;
        _btnRecapture.Enabled = idle;

        _btnCopyTrans.Shown = _wantTranslate && hasTrans;
        // 有译文也保留入口 —— 用户改完原文能再翻一次，文案跟着变
        _btnTranslate.Shown = _wantTranslate;
        _btnTranslate.Text = hasTrans ? "重新翻译" : "翻译";

        // 按钮文案变了宽度就变，得重排一次（句柄还没建时由构造函数末尾统一排）
        if (IsHandleCreated) LayoutButtons(Width, Height);
    }

    private void CopyText(string text, string okMessage)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        if (ClipboardWriter.CopyText(ToCrLf(text))) SetStatus(okMessage);
        else SetStatus("复制失败，剪贴板被占用");
    }

    private void SaveTextFile()
    {
        string origin = BoxText(_originBox);
        string trans = BoxText(_transBox);
        if (string.IsNullOrWhiteSpace(origin)) return;

        try
        {
            string dir = string.IsNullOrWhiteSpace(_settings.SaveDirectory)
                ? AppContext.BaseDirectory
                : _settings.SaveDirectory;
            Directory.CreateDirectory(dir);

            string stem = "Text_" + DateTime.Now.ToString("yyyy-MM-dd_HHmmss");
            string path = Path.Combine(dir, stem + ".txt");
            int n = 1;
            while (File.Exists(path))
            {
                path = Path.Combine(dir, $"{stem}_{n}.txt");
                n++;
                if (n > 999) break;
            }

            var sb = new StringBuilder();
            sb.AppendLine("【原文】");
            sb.AppendLine(ToCrLf(origin));
            if (!string.IsNullOrWhiteSpace(trans))
            {
                sb.AppendLine();
                sb.AppendLine("【译文】");
                sb.AppendLine(ToCrLf(trans));
            }

            // 带 BOM，双击用记事本打开不乱码
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(true));
            SetStatus("已保存到 " + Path.GetFileName(path));
        }
        catch (Exception ex)
        {
            SetStatus("保存失败：" + ex.Message);
        }
    }

    private static string PrettyLang(string code) => code switch
    {
        "zh-CN" or "zh-Hans" or "zh" => "中",
        "en" => "英",
        _ => code,
    };

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Escape)
        {
            Close();
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    // 无边框窗口的拖动与关闭
    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button == MouseButtons.Left && e.Y < TitleHeight)
        {
            _dragging = true;
            _dragOrigin = e.Location;
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_dragging)
        {
            Left += e.X - _dragOrigin.X;
            Top += e.Y - _dragOrigin.Y;
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        _dragging = false;
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        if (CloseButtonRect.Contains(e.Location)) Close();
    }

    private Rectangle CloseButtonRect =>
        new(Width - Pad - 18, (TitleHeight - 18) / 2, 18, 18);

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;

        using (var bg = new SolidBrush(Surface))
            g.FillRectangle(bg, ClientRectangle);

        // 标题栏
        using (var br = new SolidBrush(TitleBar))
            g.FillRectangle(br, 0, 0, Width, TitleHeight);

        using (var pen = new Pen(Divider, 1f))
            g.DrawLine(pen, 0, TitleHeight - 0.5f, Width, TitleHeight - 0.5f);

        // 标题自绘（用 Label 在标题栏上会有底色不齐，抓窗口时还会留残影）
        using (var font = new Font("Microsoft YaHei", 14f, FontStyle.Regular, GraphicsUnit.Pixel))
        using (var fg = new SolidBrush(Ink))
        {
            var size = g.MeasureString(_titleText, font);
            g.DrawString(_titleText, font, fg, Pad, (TitleHeight - size.Height) / 2f);
        }

        // 关闭按钮
        var close = CloseButtonRect;

        // 标题栏右侧的「可直接编辑」提示 —— 不用 Label：Label 有底色，抓窗口会留残影
        using (var hintFont = new Font("Microsoft YaHei", 12f, FontStyle.Regular, GraphicsUnit.Pixel))
        using (var hintBrush = new SolidBrush(Muted))
        {
            const string hintText = "可直接编辑";
            var hs = g.MeasureString(hintText, hintFont);
            float hx = close.X - 14 - hs.Width;
            if (hx > Pad + 140) // 标题够短才画，别糊在标题上
                g.DrawString(hintText, hintFont, hintBrush, hx, (TitleHeight - hs.Height) / 2f);
        }
        using (var pen = new Pen(Color.FromArgb(255, 160, 160, 160), 1.6f)
               { StartCap = LineCap.Round, EndCap = LineCap.Round })
        {
            g.DrawLine(pen, close.X + 4, close.Y + 4, close.Right - 4, close.Bottom - 4);
            g.DrawLine(pen, close.Right - 4, close.Y + 4, close.X + 4, close.Bottom - 4);
        }

        // 左侧原图
        DrawPreview(g);

        // 图片与文字之间的竖分隔线
        int sepX = _previewBounds.Right + GapAfterSplitter / 2;
        using (var pen = new Pen(Divider, SplitterWidth))
            g.DrawLine(pen, sepX, TitleHeight + 12, sepX, TitleHeight + _previewBounds.Height - 12);

        // 有译文时，右侧上下两栏之间加一条横分隔线
        if (_transBox.Visible)
        {
            using var pen = new Pen(Divider, 1f);
            int y = _transBox.Top - 13;
            g.DrawLine(pen, _originBox.Left, y, _originBox.Right, y);
        }

        // 底栏上边线
        using (var pen = new Pen(Divider, 1f))
            g.DrawLine(pen, 0, Height - BottomBarHeight + 0.5f, Width, Height - BottomBarHeight + 0.5f);

        // 窗口外框（无边框窗体，白底贴白底时会糊成一片，得有条边；跟着圆角走）
        using (var path = ToolbarLayout.RoundedRect(new Rectangle(0, 0, Width - 1, Height - 1), 10))
        using (var pen = new Pen(BorderLine, 1f))
            g.DrawPath(pen, path);
    }

    private void DrawPreview(Graphics g)
    {
        var box = _previewBounds;

        // 图像区本身是白的，只有图片本身带一条浅边 —— 不再是深色大底板
        using (var back = new SolidBrush(Surface))
            g.FillRectangle(back, box);

        var dst = FitInside(_image.Size, box);
        var old = g.InterpolationMode;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.DrawImage(_image, dst);
        g.InterpolationMode = old;

        using var border = new Pen(Color.FromArgb(255, 226, 226, 226), 1f);
        g.DrawRectangle(border, dst.X, dst.Y, dst.Width - 1, dst.Height - 1);
    }

    private static Rectangle FitInside(Size src, Rectangle box)
    {
        if (src.Width <= 0 || src.Height <= 0) return box;

        float scale = Math.Min(box.Width / (float)src.Width, box.Height / (float)src.Height);
        int w = Math.Max(1, (int)(src.Width * scale));
        int h = Math.Max(1, (int)(src.Height * scale));
        return new Rectangle(box.X + (box.Width - w) / 2, box.Y + (box.Height - h) / 2, w, h);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        base.OnFormClosed(e);
        try { _image.Dispose(); } catch { }
    }
}
