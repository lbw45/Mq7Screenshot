using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Microsoft.Win32;
// FrameworkReference WPF 后 Microsoft.Win32.SaveFileDialog（WPF 版）也可见了，这里明确用 WinForms 版
using SaveFileDialog = System.Windows.Forms.SaveFileDialog;
using Mq7.Config;
using Mq7.Core;
using Mq7.Ocr;
using Mq7.Translate;
using Mq7.UI;

namespace Mq7;

internal static class Program
{
    private const string MutexName = "Mq7Screenshot.SingleInstance.v1";

    /// <summary>
    /// 已运行的实例收到这个信号就打开设置窗口。
    /// 双击 exe 的语义就是「我要用这个软件」—— 不管它是否已在运行，都应该有窗口弹出来。
    /// </summary>
    public const string ShowSettingsEventName = "Mq7Screenshot.ShowSettings.v1";

    [STAThread]
    private static void Main(string[] args)
    {
        // 无交互自测：跑一遍抓屏/存盘/剪贴板/OCR/翻译，结果写 selftest.log
        if (args.Any(a => a.Equals("--selftest", StringComparison.OrdinalIgnoreCase)))
        {
            SelfTest.Run();
            return;
        }

        // 演示模式：摆好选区与标注后把整屏抓下来存成 demo.png，用于看界面效果
        if (args.Any(a => a.Equals("--demo", StringComparison.OrdinalIgnoreCase)))
        {
            RunDemo();
            return;
        }

        // 结果面板演示：真跑一次 OCR + 翻译，把面板抓成 demo-ocr.png
        if (args.Any(a => a.Equals("--demo-ocr", StringComparison.OrdinalIgnoreCase)))
        {
            RunDemoOcr();
            return;
        }

        // OCR 准确率基准：10 个合成场景 × 6 种预处理，算 CER 写 ocr-score.log
        if (args.Any(a => a.Equals("--ocr-score", StringComparison.OrdinalIgnoreCase)))
        {
            OcrScore.Run();
            return;
        }

        // 模型自检：--model-bootstrap（打印模型目录 + 迁移老位置 + 按需下载 + 加载）
        if (args.Any(a => a.Equals("--model-bootstrap", StringComparison.OrdinalIgnoreCase)))
        {
            RunModelBootstrap();
            return;
        }

        // 覆盖展示效果图：--overlay-demo <图片路径> [--tr]
        // 不截真实屏幕，直接把给定图片当底图跑一遍「覆盖识别」/「覆盖翻译」，渲染成 overlay-demo.png
        int ovIdx = Array.FindIndex(args, a => a.Equals("--overlay-demo", StringComparison.OrdinalIgnoreCase));
        if (ovIdx >= 0 && ovIdx + 1 < args.Length)
        {
            RunOverlayDemo(args[ovIdx + 1],
                args.Any(a => a.Equals("--tr", StringComparison.OrdinalIgnoreCase)),
                args.Any(a => a.Equals("--enhanced", StringComparison.OrdinalIgnoreCase)));
            return;
        }

        // 单图 OCR 对比：--ocr-test <图片路径>，系统引擎与 PP-OCR 各跑一遍写 ocr-test.log
        string? ocrTestPath = args.SkipWhile(a => !a.Equals("--ocr-test", StringComparison.OrdinalIgnoreCase))
            .Skip(1).FirstOrDefault();
        if (ocrTestPath is not null)
        {
            RunOcrTest(ocrTestPath);
            return;
        }

        // 翻译链体检：--translate-test <图片路径>，OCR + 真实引擎翻译各跑一遍写 translate-test.log
        string? trTestPath = args.SkipWhile(a => !a.Equals("--translate-test", StringComparison.OrdinalIgnoreCase))
            .Skip(1).FirstOrDefault();
        if (trTestPath is not null)
        {
            RunTranslateTest(trTestPath);
            return;
        }

        // OCR 预处理对比：把不同方案的识别结果写进 ocr-bench.log
        if (args.Any(a => a.Equals("--ocr-bench", StringComparison.OrdinalIgnoreCase)))
        {
            SelfTest.RunOcrBench();
            return;
        }

        // 图标总览：把 17 个工具图标画成大图存 icons.png，改完图标用它自查
        if (args.Any(a => a.Equals("--icons", StringComparison.OrdinalIgnoreCase)))
        {
            RunIconSheet();
            return;
        }

        // 字体探测：确认黑体到底叫什么名字、能不能用
        if (args.Any(a => a.Equals("--font-test", StringComparison.OrdinalIgnoreCase)))
        {
            RunFontTest();
            return;
        }

        // 图标验收图：17 个图标的真实尺寸一排 + 改动的两个放大，存 icon-accept.png
        if (args.Any(a => a.Equals("--icon-accept", StringComparison.OrdinalIgnoreCase)))
        {
            RunIconAccept();
            return;
        }

        // 设置窗口预览：渲染主窗口存 settings-demo.png
        if (args.Any(a => a.Equals("--settings-demo", StringComparison.OrdinalIgnoreCase)))
        {
            RunSettingsDemo();
            return;
        }
        var demoPageArg = args.FirstOrDefault(a => a.StartsWith("--settings-demo=", StringComparison.OrdinalIgnoreCase));
        if (demoPageArg is not null && int.TryParse(demoPageArg.AsSpan(16), out int demoPage))
        {
            RunSettingsDemoPage(demoPage);
            return;
        }

        // 导出应用图标为 .ico（托盘图形同一套绘制，给 exe 资源用）
        int iconArg = Array.FindIndex(args, a => a.Equals("--export-icon", StringComparison.OrdinalIgnoreCase));
        if (iconArg >= 0 && iconArg + 1 < args.Length)
        {
            IconFactory.ExportIco(args[iconArg + 1]);
            return;
        }

        // 图标候选方案对比：文字识别 / 翻译各三套，存 icon-variants.png
        if (args.Any(a => a.Equals("--icon-variants", StringComparison.OrdinalIgnoreCase)))
        {
            RunIconVariants();
            return;
        }

        using var mutex = new Mutex(true, MutexName, out bool isFirst);
        if (!isFirst)
        {
            // 已经在跑：把设置窗口叫出来，而不是弹个"已在运行"的对话框把人晾在那
            bool signaled = false;
            try
            {
                if (EventWaitHandle.TryOpenExisting(ShowSettingsEventName, out var ev))
                {
                    ev.Set();
                    ev.Dispose();
                    signaled = true;
                }
            }
            catch
            {
                // 打不开就退回旧文案
            }

            if (!signaled)
            {
                MessageBox.Show("Mq7 截图已经在运行了，看右下角托盘。", "Mq7 截图",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            return;
        }

        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        Application.ThreadException += (_, e) => ReportError(e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is Exception ex) ReportError(ex);
        };

        // 双击 exe = 打开设置窗口；开机自启带 --tray = 只进托盘（别每次开机都弹窗）
        bool quiet = args.Any(a => a.Equals("--tray", StringComparison.OrdinalIgnoreCase));
        Application.Run(new TrayApp(openSettingsOnStart: !quiet));
    }

    private static void ReportError(Exception ex)
    {
        try
        {
            string log = Path.Combine(AppContext.BaseDirectory, "error.log");
            File.AppendAllText(log, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {ex}\r\n\r\n");
        }
        catch { }

        try
        {
            MessageBox.Show("出错了：\r\n" + ex.Message, "Mq7 截图",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        catch { }
    }

    /// <summary>抓指定窗口自身的内容。比 BitBlt 抓屏可靠：不受遮挡、不受 Region 裁剪影响。</summary>
    private static Bitmap CaptureWindow(Form form)
    {
        var bmp = new Bitmap(Math.Max(1, form.Width), Math.Max(1, form.Height),
            System.Drawing.Imaging.PixelFormat.Format32bppRgb);
        using (var g = Graphics.FromImage(bmp))
        {
            IntPtr hdc = g.GetHdc();
            try
            {
                NativeMethods.PrintWindow(form.Handle, hdc, NativeMethods.PW_RENDERFULLCONTENT);
            }
            finally
            {
                g.ReleaseHdc(hdc);
            }
        }
        return bmp;
    }

    /// <summary>合成一张带中文段落的图，给 --demo-ocr 用（不含任何真实屏幕内容）。</summary>
    private static Bitmap MakeDemoTextImage()
    {
        var bmp = new Bitmap(880, 360, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
        using var g = Graphics.FromImage(bmp);
        g.Clear(Color.FromArgb(255, 32, 36, 46));
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;

        using var title = new Font("Microsoft YaHei", 22f, FontStyle.Bold, GraphicsUnit.Pixel);
        using var body = new Font("Microsoft YaHei", 19f, FontStyle.Regular, GraphicsUnit.Pixel);
        using var white = new SolidBrush(Color.FromArgb(255, 236, 238, 244));
        using var grey = new SolidBrush(Color.FromArgb(255, 168, 176, 192));

        g.DrawString("截图工具的两种输出方式", title, white, 36, 30);

        string[] lines =
        {
            "第一种是复制到剪贴板，可以直接粘进聊天窗口；",
            "第二种是自动保存成 PNG 文件，按时间戳命名，",
            "不用再手动选目录。两种可以同时生效。",
            "Text recognition extracts the characters first,",
            "then merges them back into paragraphs.",
            "文字识别会先提取选区里的字符，再按段落合并，",
        };

        int y = 84;
        foreach (var line in lines)
        {
            g.DrawString(line, body, grey, 36, y);
            y += 38;
        }

        return bmp;
    }

    /// <summary>
    /// 把 17 个工具图标画成一张大图，每个图标下面标名字和实际显示尺寸下的样子。
    /// 改图标时先跑这个，比从截图里裁来裁去准得多。
    /// </summary>
    private static void RunIconSheet()
    {
        var ids = Enum.GetValues<ToolId>().Where(i => i != ToolId.None).ToArray();

        const int big = 104;     // 大图单元
        int small = ToolbarLayout.ButtonSize - 4;   // 真实显示尺寸（按钮 38 − 左右各 2px 内边距）
        const int cols = 6;
        const int rowH = 104 + 46;

        int rows = (ids.Length + cols - 1) / cols;
        int width = cols * big + 40;

        using var sheet = new Bitmap(width, rows * rowH + 30, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
        using var g = Graphics.FromImage(sheet);

        g.Clear(Color.FromArgb(255, 44, 44, 42));
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;

        using var iconColor = new SolidBrush(Color.FromArgb(255, 211, 209, 199));
        using var labelFont = new Font("Microsoft YaHei", 13f, FontStyle.Regular, GraphicsUnit.Pixel);
        using var labelBrush = new SolidBrush(Color.FromArgb(255, 200, 198, 192));

        for (int k = 0; k < ids.Length; k++)
        {
            int r = k / cols, c = k % cols;
            int x = 20 + c * big;
            int y = 20 + r * rowH;

            // 大图：留 14px 边距，这样 24 单位的图标内容不会贴边
            IconRenderer.Draw(g, ids[k],
                new RectangleF(x + 14, y + 8, big - 28, big - 28),
                Color.FromArgb(255, 211, 209, 199), 2.0f);

            // 真实尺寸：贴在大图右下角，用来判断小尺寸下还能不能认
            IconRenderer.Draw(g, ids[k],
                new RectangleF(x + big - 26, y + big - 26, small, small),
                Color.FromArgb(255, 29, 158, 117), 2.0f);

            // 标签只取名称，去掉快捷键 —— 否则相邻两列会叠在一起看不清
            var label = ToolbarLayout.GetLabel(ids[k]);
            int sp = label.IndexOf("  ", StringComparison.Ordinal);
            if (sp > 0) label = label[..sp];

            g.DrawString(label, labelFont, labelBrush, x + 6, y + big + 2);
        }

        try
        {
            string path = Path.Combine(AppContext.BaseDirectory, "icons.png");
            sheet.Save(path, System.Drawing.Imaging.ImageFormat.Png);
        }
        catch { }
    }

    /// <summary>
    /// 图标候选对比：文字识别、翻译各三套方案，每个都画「大图 + 真实尺寸」。
    /// 用来看清小尺寸下到底哪套还认得出来。
    /// </summary>
    private static void RunIconVariants()
    {
        var groups = new (string Title, (string Id, string Name)[] Items)[]
        {
            ("文字识别", new[]
            {
                ("ocr1", "取景框 + 三条文字行"),
                ("ocr2", "文档 + 三条文字行"),
                ("ocr3", "粗直角 + 大 A（定稿）"),
            }),
            ("翻译", new[]
            {
                ("tr1", "大 A + 右下小文"),
                ("tr2", "无框 A / 文 对角"),
                ("tr3", "中左上 / A右下 + 弧角（定稿）"),
            }),
        };

        const int cell = 150;
        const int gap = 26;
        const int headerH = 44;
        int small = ToolbarLayout.ButtonSize - 4;

        int cols = 3;
        int width = 40 + cols * (cell + gap);
        int height = 20 + groups.Length * (headerH + cell + 46);

        using var sheet = new Bitmap(width, height, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
        using var g = Graphics.FromImage(sheet);
        g.Clear(Color.FromArgb(255, 44, 44, 42));
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;

        using var titleFont = new Font("Microsoft YaHei", 16f, FontStyle.Bold, GraphicsUnit.Pixel);
        using var nameFont = new Font("Microsoft YaHei", 12.5f, FontStyle.Regular, GraphicsUnit.Pixel);
        using var titleBrush = new SolidBrush(Color.FromArgb(255, 240, 240, 236));
        using var nameBrush = new SolidBrush(Color.FromArgb(255, 200, 198, 192));
        var iconColor = Color.FromArgb(255, 211, 209, 199);

        for (int gi = 0; gi < groups.Length; gi++)
        {
            int baseY = 20 + gi * (headerH + cell + 46);
            g.DrawString(groups[gi].Title, titleFont, titleBrush, 20, baseY);

            int rowY = baseY + headerH;
            for (int ci = 0; ci < groups[gi].Items.Length; ci++)
            {
                var (id, name) = groups[gi].Items[ci];
                int x = 20 + ci * (cell + gap);

                IconRenderer.DrawVariant(g, id, new RectangleF(x, rowY, cell, cell), iconColor, 2.0f);

                // 真实尺寸，摆在右上角
                IconRenderer.DrawVariant(g, id,
                    new RectangleF(x + cell - small, rowY + 4, small, small),
                    Color.FromArgb(255, 29, 158, 117), 2.0f);

                g.DrawString(name, nameFont, nameBrush, x, rowY + cell + 6);
            }
        }

        try
        {
            sheet.Save(Path.Combine(AppContext.BaseDirectory, "icon-variants.png"),
                System.Drawing.Imaging.ImageFormat.Png);
        }
        catch { }
    }

    /// <summary>字体探测：列出安全字体在系统里的实际注册名，并看能不能建出 Font 对象。</summary>
    private static void RunFontTest()
    {
        var log = new List<string>();

        try
        {
            using var col = new System.Drawing.Text.InstalledFontCollection();
            log.Add($"InstalledFontCollection 字体数: {col.Families.Length}");

            log.Add("--- 含 Sim / 黑 / 宋 / 仿 / 楷 ---");
            foreach (var f in col.Families)
            {
                if (f.Name.Contains("Sim") || f.Name.Contains("黑") || f.Name.Contains("宋")
                    || f.Name.Contains("仿") || f.Name.Contains("楷"))
                {
                    log.Add($"  '{f.Name}'");
                }
            }
        }
        catch (Exception ex)
        {
            log.Add("枚举字体失败: " + ex.Message);
        }

        log.Add("--- new Font 实测 ---");
        foreach (var name in new[] { "SimHei", "SimSun", "FangSong", "Microsoft YaHei" })
        {
            try
            {
                using var font = new Font(name, 10f, FontStyle.Bold, GraphicsUnit.Pixel);
                log.Add($"  ('{name}') -> Name='{font.Name}'  Family='{font.FontFamily.Name}'  Height={font.Height}");
            }
            catch (Exception ex)
            {
                log.Add($"  ('{name}') 异常: {ex.Message}");
            }
        }

        try
        {
            File.WriteAllLines(Path.Combine(AppContext.BaseDirectory, "font-test.log"),
                log, System.Text.Encoding.UTF8);
        }
        catch { }
    }

    /// <summary>设置窗口预览：显示主窗口、抓屏裁出窗口区域，存 settings-demo.png。</summary>
    private static void RunSettingsDemo()
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        var settings = Settings.Load();
        try
        {
            var form = new SettingsForm(settings)
            {
                StartPosition = FormStartPosition.Manual,
                Location = new Point(120, 20),
            };
            form.Show();
            // 演示截图要稳定：临时置顶，免得浏览器/播放器弹窗挡在前面（关窗即失效，不影响正常使用）
            form.TopMost = true;
            form.Activate();
            Application.DoEvents();
            System.Threading.Thread.Sleep(250);
            Application.DoEvents();

            var bounds = form.Bounds;
            using var full = ScreenCapture.CaptureVirtualScreen(
                new Rectangle(0, 0,
                    SystemInformation.VirtualScreen.Width + SystemInformation.VirtualScreen.X,
                    SystemInformation.VirtualScreen.Height + SystemInformation.VirtualScreen.Y),
                false);
            using var shot = full.Clone(new Rectangle(
                    bounds.X - SystemInformation.VirtualScreen.X,
                    bounds.Y - SystemInformation.VirtualScreen.Y,
                    bounds.Width, bounds.Height),
                full.PixelFormat);
            shot.Save(Path.Combine(AppContext.BaseDirectory, "settings-demo.png"),
                System.Drawing.Imaging.ImageFormat.Png);

            // 再截一张滚到底的图：内容区比窗口高，下半部分（识别与翻译）平时看不到
            form.ScrollContentToBottom();
            Application.DoEvents();
            System.Threading.Thread.Sleep(150);
            Application.DoEvents();
            using var bottom = ScreenCapture.CaptureVirtualScreen(
                new Rectangle(0, 0,
                    SystemInformation.VirtualScreen.Width + SystemInformation.VirtualScreen.X,
                    SystemInformation.VirtualScreen.Height + SystemInformation.VirtualScreen.Y),
                false);
            using var shot2 = bottom.Clone(new Rectangle(
                    bounds.X - SystemInformation.VirtualScreen.X,
                    bounds.Y - SystemInformation.VirtualScreen.Y,
                    bounds.Width, bounds.Height),
                bottom.PixelFormat);
            shot2.Save(Path.Combine(AppContext.BaseDirectory, "settings-demo-bottom.png"),
                System.Drawing.Imaging.ImageFormat.Png);

            form.Close();
        }
        catch (Exception ex)
        {
            try
            {
                File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "settings-demo-error.txt"), ex.ToString());
            }
            catch { }
        }
    }

    /// <summary>按页生成设置窗口截图（--settings-demo=N，N=0..3），给 README 用。</summary>
    private static void RunSettingsDemoPage(int page)
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        try
        {
            var form = new SettingsForm(Settings.Load())
            {
                StartPosition = FormStartPosition.Manual,
                Location = new Point(120, 20),
            };
            form.Show();
            form.DemoSelectPage(page);
            form.TopMost = true;
            form.Activate();
            Application.DoEvents();
            System.Threading.Thread.Sleep(250);
            Application.DoEvents();

            var bounds = form.Bounds;
            using var full = ScreenCapture.CaptureVirtualScreen(
                new Rectangle(0, 0,
                    SystemInformation.VirtualScreen.Width + SystemInformation.VirtualScreen.X,
                    SystemInformation.VirtualScreen.Height + SystemInformation.VirtualScreen.Y), false);
            using var shot = full.Clone(new Rectangle(
                    bounds.X - SystemInformation.VirtualScreen.X,
                    bounds.Y - SystemInformation.VirtualScreen.Y,
                    bounds.Width, bounds.Height), full.PixelFormat);
            shot.Save(Path.Combine(AppContext.BaseDirectory, $"settings-demo-{page}.png"),
                System.Drawing.Imaging.ImageFormat.Png);
            form.Close();
        }
        catch (Exception ex)
        {
            try { File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "settings-demo-error.txt"), ex.ToString()); }
            catch { }
        }
    }

    /// <summary>
    /// 图标验收图：上排把 17 个图标按**真实显示尺寸**排一行看整体一致不一致；
    /// 下排把「提取文字 / 识别并翻译」放大到 56 / 28 / 96 看细节。存 icon-accept.png。
    /// </summary>
    private static void RunIconAccept()
    {
        var ids = Enum.GetValues<ToolId>().Where(i => i != ToolId.None).ToArray();
        var focus = new[] { ToolId.Ocr, ToolId.Translate };

        var iconColor = Color.FromArgb(255, 211, 209, 199);
        var markColor = Color.FromArgb(255, 44, 44, 42);

        const int left = 24;
        const int step = 48;
        const int rowY = 60;

        int iconSmall = ToolbarLayout.ButtonSize - 4;   // 按钮内图标的真实像素（跟随工具条尺寸）
        int width = left * 2 + step * (ids.Length - 1) + iconSmall;
        int height = 250;

        using var sheet = new Bitmap(Math.Max(width, 520), height, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
        using var g = Graphics.FromImage(sheet);

        g.Clear(Color.FromArgb(255, 44, 44, 42));
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;

        using var labelFont = new Font("SimHei", 12f, FontStyle.Regular, GraphicsUnit.Pixel);
        using var labelBrush = new SolidBrush(Color.FromArgb(255, 175, 173, 166));
        using var markBrush = new SolidBrush(Color.FromArgb(255, 29, 158, 117));

        g.DrawString($"17 个图标 · 真实 {iconSmall}px（绿底 = 本次改动的两个）", labelFont, labelBrush, left, 22);

        for (int k = 0; k < ids.Length; k++)
        {
            float x = left + k * step;
            bool isFocus = focus.Contains(ids[k]);

            if (isFocus)
                g.FillRectangle(markBrush, x - 7, rowY - 7, iconSmall + 14, iconSmall + 14);

            IconRenderer.Draw(g, ids[k], new RectangleF(x, rowY, iconSmall, iconSmall),
                isFocus ? markColor : iconColor, 2.0f);
        }

        g.DrawString("放大：56 / 28 / 96", labelFont, labelBrush, left, 128);

        for (int i = 0; i < focus.Length; i++)
        {
            float x = left + i * 240;
            float y = 148;

            IconRenderer.Draw(g, focus[i], new RectangleF(x, y + 14, 56, 56), iconColor, 2.0f);
            IconRenderer.Draw(g, focus[i], new RectangleF(x + 82, y + 28, 28, 28), iconColor, 2.0f);
            IconRenderer.Draw(g, focus[i], new RectangleF(x + 132, y, 96, 96), iconColor, 2.0f);
        }

        try
        {
            sheet.Save(Path.Combine(AppContext.BaseDirectory, "icon-accept.png"),
                System.Drawing.Imaging.ImageFormat.Png);
        }
        catch { }
    }

    /// <summary>结果面板演示：真跑一次 OCR + 翻译，再把面板窗口抓成图。</summary>
    private static void RunDemoOcr()
    {
        string trace = Path.Combine(AppContext.BaseDirectory, "demo-ocr-trace.txt");
        void Trace(string msg)
        {
            try { File.AppendAllText(trace, $"{DateTime.Now:HH:mm:ss.fff} {msg}\r\n"); } catch { }
        }

        try
        {
            Trace("start");
            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            var settings = Settings.Load();
            var vs = NativeMethods.GetVirtualScreen();
            Trace($"vs={vs}");

            // 用合成文字图，避免把用户真实屏幕内容烤进示例图
            var crop = MakeDemoTextImage();
            Trace($"crop={crop.Width}x{crop.Height}");

            // 先单独跑一次 OCR，看清它到底给出几行（行结构是这次改动的核心）
            try
            {
                using var probe = (Bitmap)crop.Clone();
                var pr = SystemOcr.RecognizeAsync(probe, "zh-CN").GetAwaiter().GetResult();
                Trace($"ocr lines={pr.Lines.Count}");
                for (int k = 0; k < pr.Lines.Count && k < 12; k++)
                    Trace($"  [{k}] ({pr.Lines[k].Bounds.Top:0},{pr.Lines[k].Bounds.Left:0}) {pr.Lines[k].Text}");
                Trace($"  merged text has newline: {pr.Text.Contains('\n')}");
            }
            catch (Exception ex)
            {
                Trace("probe ocr fail: " + ex.Message);
            }

            var panel = new ResultPanel(crop, true, settings);
            panel.FormClosed += (_, _) => { Trace("panel closed"); MemoryTrimmer.Trim(); };
            panel.HandleDestroyed += (_, _) => Trace("panel handle destroyed");
            Trace("panel created");
            panel.Show();
            Trace($"panel shown bounds={panel.Bounds}");
            panel.Location = new Point(vs.X + 120, vs.Y + 120);

            var timer = new System.Windows.Forms.Timer { Interval = 10000 };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                Trace("timer fired");
                try
                {
                    Trace($"panel visible={panel.Visible} bounds={panel.Bounds} handle={panel.Handle != IntPtr.Zero}");
                    using var pc = CaptureWindow(panel);
                    pc.Save(Path.Combine(AppContext.BaseDirectory, "demo-ocr.png"),
                        System.Drawing.Imaging.ImageFormat.Png);
                    Trace($"saved {pc.Width}x{pc.Height}");
                }
                catch (Exception ex)
                {
                    Trace("shoot fail: " + ex.Message);
                }
                finally
                {
                    try { panel.Close(); } catch { }
                    Application.Exit();
                }
            };
            timer.Start();
            Trace("run loop");
            Application.Run();
            Trace("loop exited");
        }
        catch (Exception ex)
        {
            Trace("FATAL: " + ex);
        }
    }

    /// <summary>单图 OCR 对比：系统引擎与 PP-OCR 各跑一遍，逐行写 ocr-test.log（调试漏行/错字用）。
    /// 附带预处理变体矩阵（放大/反色/拉伸），用来找暗底小字的最优输入。</summary>
    private static void RunOcrTest(string imagePath)
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"图：{imagePath}");

        // det 框外扩像素可实验调节（模拟 unclip；暗底灰字裁太紧会掉笔画）
        string padEnv = Environment.GetEnvironmentVariable("MQ7_PPOCR_PAD") ?? "";
        if (int.TryParse(padEnv, out int pad)) Mq7.Ocr.PaddleOcr.DetPadPx = pad;
        if (Environment.GetEnvironmentVariable("MQ7_PPOCR_RECSTRETCH") == "1")
            Mq7.Ocr.PaddleOcr.RecStretch = true;

        foreach (var variant in new[] { "原图", "1.5x", "反色", "1.5x+反色", "2x+拉伸" })
        {
            using var src = new Bitmap(imagePath);
            using var img = PrepareVariant(src, variant);
            sb.AppendLine($"==== 变体 {variant}（{img.Width}x{img.Height}） ====");

            sb.AppendLine("-- 系统 --");
            try
            {
                // 变体已经预处理过，跳过系统引擎内部再加工
                var r = SystemOcr.RecognizeDirectAsync((Bitmap)img.Clone()).GetAwaiter().GetResult();
                foreach (var l in r.Lines)
                    sb.AppendLine($"  ({l.Bounds.Top:0},{l.Bounds.Left:0}) {l.Text}");
            }
            catch (Exception ex) { sb.AppendLine("  失败：" + ex.Message); }

            sb.AppendLine("-- PP-OCR --");
            try
            {
                if (PpocrModels.TryLoad())
                {
                    var r = PaddleOcr.RecognizeAsync((Bitmap)img.Clone(), "zh-CN").GetAwaiter().GetResult();
                    foreach (var l in r.Lines)
                        sb.AppendLine($"  ({l.Bounds.Top:0},{l.Bounds.Left:0}) {l.Text}");
                }
                else sb.AppendLine("  模型不可用");
            }
            catch (Exception ex) { sb.AppendLine("  失败：" + ex.Message); }
        }

        string log = Path.Combine(AppContext.BaseDirectory, "ocr-test.log");
        File.WriteAllText(log, sb.ToString(), new System.Text.UTF8Encoding(false));
        Console.WriteLine("written: " + log);
    }

    /// <summary>
    /// 整条翻译链体检：--translate-test &lt;图片路径&gt;
    /// OCR（系统引擎）→ 段落合并 → 混合翻译（真实引擎链）→ 写 translate-test.log。
    /// 用来复盘「框里明明有英文却提示没有外文」这类问题：日志里能直接看到
    /// 识别出了哪些行、哪些行送去翻、哪些行被原样吐回（Echoed）。
    /// </summary>
    private static void RunTranslateTest(string imagePath)
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"图：{imagePath}");

        var swOcr = System.Diagnostics.Stopwatch.StartNew();
        using var bmp = new Bitmap(imagePath);
        // MQ7_OCR=ppocr → 用增强引擎（PP-OCR）量 OCR 耗时，跟设置页选「增强」时一致
        Mq7.Ocr.OcrResult ocr;
        if (Environment.GetEnvironmentVariable("MQ7_OCR")?.Equals("ppocr", StringComparison.OrdinalIgnoreCase) == true
            && PpocrModels.TryLoad())
        {
            sb.AppendLine("OCR 引擎：PP-OCR");
            // 模型常驻后第一次推理要建 session，先跑一次热身，避免把加载时间算进识别耗时
            PaddleOcr.RecognizeAsync((Bitmap)bmp.Clone(), "zh-CN").GetAwaiter().GetResult();
            swOcr.Restart();
            ocr = PaddleOcr.RecognizeAsync((Bitmap)bmp.Clone(), "zh-CN").GetAwaiter().GetResult();
        }
        else
        {
            sb.AppendLine("OCR 引擎：系统");
            ocr = SystemOcr.RecognizeAsync((Bitmap)bmp.Clone(), "zh-CN").GetAwaiter().GetResult();
        }
        swOcr.Stop();
        var lines = ocr.Lines.Where(l => !string.IsNullOrWhiteSpace(l.Text)).ToList();
        sb.AppendLine($"OCR 行数：{lines.Count}（{swOcr.ElapsedMilliseconds} ms）");
        foreach (var l in lines) sb.AppendLine("  " + l.Text);

        var merged = Mq7.Core.TranslationLayout.Merge(lines.Select(l => (l.Bounds, l.Text)).ToList());
        sb.AppendLine($"合并块数：{merged.Count}");
        foreach (var b in merged) sb.AppendLine("  [块] " + b.Text.Replace("\n", " ⏎ "));

        string joined = string.Join("\n", merged.Select(b => b.Text));
        // 默认按覆盖翻译的引擎顺序（MyMemory 优先、AI 兜底）量，跟用户实际点 Ctrl+T 一致。
        // MQ7_TR_TEST=mymemory 只走 MyMemory；MQ7_TR_ORDER=ai 换成 AI 优先（结果面板的顺序）
        string order = (Environment.GetEnvironmentVariable("MQ7_TR_ORDER") ?? "").ToLowerInvariant();
        bool onlyMm = Environment.GetEnvironmentVariable("MQ7_TR_TEST")
            ?.Equals("mymemory", StringComparison.OrdinalIgnoreCase) == true;

        ITranslator inner = onlyMm ? new ChainedTranslator(new MyMemoryTranslator())
            : order == "ai"
                ? new ChainedTranslator(new PollinationsTranslator(), new MyMemoryTranslator())
                : new ChainedTranslator(new MyMemoryTranslator(), new PollinationsTranslator());
        var translator = new TimingTranslator(new CachingTranslator(inner));

        var swTr = System.Diagnostics.Stopwatch.StartNew();
        var tr = MixedTranslator
            .TranslateAsync(joined, "zh-CN", translator, keepIdentifiers: false)
            .GetAwaiter().GetResult();
        swTr.Stop();

        sb.AppendLine(new string('-', 60));
        sb.AppendLine($"引擎：{(inner is ChainedTranslator c ? c.LastUsed : inner.Name)}");
        sb.AppendLine($"OCR {swOcr.ElapsedMilliseconds} ms / 翻译 {swTr.ElapsedMilliseconds} ms / " +
                      $"请求 {translator.Calls} 次 / 缓存命中 {CachingTranslator.Hits} 次");
        foreach (var t in translator.Trace) sb.AppendLine("    " + t);
        sb.AppendLine($"送翻 {tr.TranslatedSegments} 段 / 保留 {tr.KeptSegments} 段 / " +
                      $"失败 {tr.FailedSegments} 段 / 原样回显 {tr.EchoedSegments} 段");
        sb.AppendLine($"NothingToTranslate={tr.NothingToTranslate}");
        sb.AppendLine("---- 译文 ----");
        sb.AppendLine(tr.Text);

        // 再跑一遍同样的内容，验证会话内缓存（用户重复按 Ctrl+T 的情形）
        var sw2 = System.Diagnostics.Stopwatch.StartNew();
        var tr2 = MixedTranslator
            .TranslateAsync(joined, "zh-CN", translator, keepIdentifiers: false)
            .GetAwaiter().GetResult();
        sw2.Stop();
        sb.AppendLine(new string('-', 60));
        sb.AppendLine($"第二次（缓存）：{sw2.ElapsedMilliseconds} ms，结果一致={tr2.Text == tr.Text}");

        string log = Path.Combine(AppContext.BaseDirectory, "translate-test.log");
        File.WriteAllText(log, sb.ToString(), new System.Text.UTF8Encoding(false));
        Console.WriteLine("written: " + log);
    }

    /// <summary>
    /// 覆盖展示效果图：--overlay-demo &lt;图片路径&gt; [--tr]
    /// 把图片当冻结层跑一遍覆盖识别（或覆盖翻译），DrawToBitmap 出 overlay-demo.png。
    /// 用途：覆盖层的字号/位置到底对不对，只能看图，日志看不出来。
    /// </summary>
    /// <summary>
    /// `--model-bootstrap`：和托盘启动时**同一套**模型流程（老位置迁移 → 没有就下载 → 加载），
    /// 只是把气泡换成控制台输出。没有 GUI（或不想开托盘）时也能验证「首次运行自动下载」下到哪儿。
    /// </summary>
    private static void RunModelBootstrap()
    {
        try { Console.OutputEncoding = System.Text.Encoding.UTF8; } catch { }

        var settings = Settings.Load();
        Console.WriteLine($"识别引擎：{settings.OcrEngine}");
        Console.WriteLine($"保存目录：{settings.SaveDirectory}");
        Console.WriteLine($"模型目录：{PpocrModels.Dir}");
        Console.WriteLine($"迁移前已安装：{PpocrModels.Installed}");

        PpocrModels.MigrateLegacyIfNeeded();
        Console.WriteLine($"迁移后已安装：{PpocrModels.Installed}");

        if (!PpocrModels.Installed)
        {
            Console.WriteLine("开始下载…");
            Task.Run(() => PpocrModels.EnsureReadyAsync(msg => Console.WriteLine("  " + msg))).Wait();
        }

        Console.WriteLine($"最终已安装：{PpocrModels.Installed}  已加载：{PpocrModels.Ready}");
    }

    private static void RunOverlayDemo(string imagePath, bool translate, bool enhanced)
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        // 用真实配置（不是 new Settings()）：模型目录跟着「保存目录」走，
        // 不 Load 的话 Settings.Current 是 null，会去 exe 同目录找一个不存在的模型
        var settings = Settings.Load();
        if (enhanced) settings.OcrEngine = "enhanced";   // 按用户设置里的「增强识别」走 PP-OCR
        using var ov = new OverlayForm(settings);
        using var shot = ov.RunOverlayDemo(imagePath, translate);
        if (shot is null)
        {
            Console.WriteLine("rendering failed");
            return;
        }

        string name = (translate ? "overlay-demo-tr" : "overlay-demo") + (enhanced ? "-enh" : "") + ".png";
        string outPath = Path.Combine(AppContext.BaseDirectory, name);
        shot.Save(outPath, System.Drawing.Imaging.ImageFormat.Png);
        Console.WriteLine("written: " + outPath);

        // 顺带把识别出的块（位置/行高/文字）写一份，方便和原图核对字号与坐标
        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"引擎：{settings.OcrEngine}  图：{imagePath}  DPI缩放：{ov.LogicalScale:0.###}  " +
                      $"文本层控件：{ov.OverlayTextBoxCount}");
        sb.AppendLine("抓图诊断：" + ov.DiagnosticOverlay);
        foreach (var t in ov.LastOverlayTexts) sb.AppendLine("  " + t);
        File.WriteAllText(Path.Combine(AppContext.BaseDirectory,
            (translate ? "overlay-demo-tr" : "overlay-demo") + "-blocks.log"),
            sb.ToString(), new System.Text.UTF8Encoding(false));
    }

    /// <summary>记每次翻译请求的耗时（体检用）：--translate-test 靠它看出慢在哪一环。</summary>
    private sealed class TimingTranslator : Mq7.Translate.ITranslator
    {
        private readonly Mq7.Translate.ITranslator _inner;
        public TimingTranslator(Mq7.Translate.ITranslator inner) => _inner = inner;

        public string Name => _inner.Name;
        public int Calls { get; private set; }
        public List<string> Trace { get; } = new();

        public async Task<string> TranslateAsync(string text, string from, string to, CancellationToken ct = default)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                return await _inner.TranslateAsync(text, from, to, ct).ConfigureAwait(false);
            }
            finally
            {
                sw.Stop();
                Calls++;
                int lines = text.Count(ch => ch == '\n') + 1;
                Trace.Add($"{sw.ElapsedMilliseconds,6} ms  {lines} 行 {text.Length} 字  " +
                          $"{text.Replace("\n", " ⏎ ")[..Math.Min(56, text.Replace("\n", " ⏎ ").Length)]}");
            }
        }
    }

    /// <summary>测试用的预处理变体。</summary>
    private static Bitmap PrepareVariant(Bitmap src, string variant)
    {
        float scale = variant.StartsWith("1.5x") ? 1.5f : variant.StartsWith("2x") ? 2f : variant.StartsWith("3x") ? 3f : 1f;
        var bmp = new Bitmap((int)(src.Width * scale), (int)(src.Height * scale),
            System.Drawing.Imaging.PixelFormat.Format32bppRgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            g.DrawImage(src, 0, 0, bmp.Width, bmp.Height);
        }

        if (variant.Contains("拉伸"))
            Mq7.Ocr.Preprocess.StretchContrast(bmp);
        if (variant.Contains("反色"))
        {
            var data = bmp.LockBits(new Rectangle(0, 0, bmp.Width, bmp.Height),
                System.Drawing.Imaging.ImageLockMode.ReadWrite,
                System.Drawing.Imaging.PixelFormat.Format32bppRgb);
            unsafe
            {
                byte* p0 = (byte*)data.Scan0;
                for (int y = 0; y < bmp.Height; y++)
                {
                    byte* row = p0 + y * data.Stride;
                    for (int x = 0; x < bmp.Width; x++)
                    {
                        row[x * 4] = (byte)(255 - row[x * 4]);
                        row[x * 4 + 1] = (byte)(255 - row[x * 4 + 1]);
                        row[x * 4 + 2] = (byte)(255 - row[x * 4 + 2]);
                    }
                }
            }
            bmp.UnlockBits(data);
        }
        return bmp;
    }

    /// <summary>演示模式：把界面直接渲染成 demo.png，给人工看效果。</summary>
    private static void RunDemo()
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        var settings = Settings.Load();
        var overlay = new OverlayForm(settings);
        overlay.UseSyntheticBackdrop();
        overlay.ApplyDemoState();

        try
        {
            using var bmp = overlay.RenderScene();
            string path = Path.Combine(AppContext.BaseDirectory, "demo.png");
            bmp.Save(path, ImageFormat.Png);
        }
        catch (Exception ex)
        {
            try
            {
                File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "demo-error.txt"), ex.ToString());
            }
            catch { }
        }
    }
}

/// <summary>托盘常驻 + 热键 + 串起 OverlayForm 与 ResultPanel。</summary>
internal sealed class TrayApp : ApplicationContext
{
    private readonly Settings _settings;
    private readonly HotkeyManager _hotkey = new();
    private readonly HotkeyManager _pinHotkey = new();
    private readonly NotifyIcon _tray;
    private OverlayForm? _overlay;
    private SettingsForm? _settingsForm;
    private readonly List<PinWindow> _pins = new();

    /// <summary>监听「第二实例双击了 exe」的信号，收到就弹设置窗口。</summary>
    private readonly EventWaitHandle _showSettingsEvent;
    private Thread? _signalThread;

    // ---- 首次运行预下载增强识别模型（2026-12-10 用户指定：首次打开就下） ----
    /// <summary>下载进度文案。后台线程写，UI 定时器读（NotifyIcon 的文字只能在 UI 线程改）。</summary>
    private volatile string _modelTip = "";
    /// <summary>0 = 进行中，1 = 成功，2 = 失败。</summary>
    private volatile int _modelDone;
    private System.Windows.Forms.Timer? _modelTipTimer;
    private bool _modelDownloadStarted;

    /// <summary>
    /// 首次运行就把增强识别模型下好（约 6 MB），存到保存页选的保存目录下 models\。
    /// 后台下、不挡启动；托盘文字上显示百分比，完成/失败各弹一次气泡。
    /// 失败不重试也不唠叨 —— 用户真去识别时还会再试一次（最差也能回退系统识别）。
    /// </summary>
    private void StartFirstRunModelDownload()
    {
        if (_modelDownloadStarted) return;
        if (!string.Equals(_settings.OcrEngine, "enhanced", StringComparison.OrdinalIgnoreCase)) return;
        if (PpocrModels.Installed) return;
        _modelDownloadStarted = true;

        _tray.ShowBalloonTip(4000, "正在下载增强识别模型",
            "首次运行自动准备（约 6 MB），存到保存目录下 models\\，不影响截图。",
            ToolTipIcon.Info);

        _modelTipTimer = new System.Windows.Forms.Timer { Interval = 400 };
        _modelTipTimer.Tick += (_, _) =>
        {
            int done = _modelDone;
            if (done == 1 || done == 2)
            {
                _modelTipTimer?.Stop();
                _modelTipTimer?.Dispose();
                _modelTipTimer = null;
                _modelTip = "";
                _tray.Text = "Mq7 截图";
                if (done == 1)
                    _tray.ShowBalloonTip(4000, "增强识别模型已就绪",
                        "识别走 PP-OCR 增强档。模型在：" + PpocrModels.Dir, ToolTipIcon.Info);
                else
                    _tray.ShowBalloonTip(5000, "增强识别模型没能下载",
                        "网络不通时会自动回退系统识别，不影响使用；下次启动会再试。",
                        ToolTipIcon.Warning);
                return;
            }
            var tip = _modelTip;
            _tray.Text = tip.Length > 0 ? tip : "Mq7 截图";
        };
        _modelTipTimer.Start();

        _ = Task.Run(async () =>
        {
            bool ok = await PpocrModels.EnsureReadyAsync(msg =>
            {
                // 托盘文字上限约 63 字符，超了会被系统截断
                _modelTip = msg.Length > 58 ? msg[..58] : msg;
            });
            _modelDone = ok ? 1 : 2;
        });
    }

    public TrayApp(bool openSettingsOnStart)
    {
        _settings = Settings.Load();
        // 老版本模型在 exe 同目录 → 先搬到「保存目录下 models\」，避免白下 6 MB
        PpocrModels.MigrateLegacyIfNeeded();
        _showSettingsEvent = new EventWaitHandle(false, EventResetMode.AutoReset, Program.ShowSettingsEventName);

        var menu = BuildMenu();
        _tray = new NotifyIcon
        {
            Icon = IconFactory.CreateAppIcon(),
            Text = "Mq7 截图",
            Visible = true,
            ContextMenuStrip = menu,
        };
        // 双击托盘图标 = 打开设置窗口（和双击 exe 一致）；截图请走热键或右键菜单
        _tray.DoubleClick += (_, _) => ShowSettings();

        _hotkey.Pressed += StartCapture;
        if (!RegisterHotkey())
        {
            _tray.ShowBalloonTip(6000, "热键没能注册",
                $"{(string.IsNullOrWhiteSpace(_settings.Hotkey) ? "（空）" : _settings.Hotkey)} 被别的软件占了，" +
                "请右键托盘图标选「截取屏幕」，或到设置里换键。",
                ToolTipIcon.Warning);
        }

        // 贴剪贴板热键（默认 F3，可在 settings.json 里改 PinHotkey，留空禁用）
        if (!string.IsNullOrWhiteSpace(_settings.PinHotkey)
            && Settings.TryParseHotkey(_settings.PinHotkey, out uint pinMods, out uint pinVk))
        {
            _pinHotkey.Pressed += PinClipboard;
            if (!_pinHotkey.Register(pinMods, pinVk, out _))
            {
                _tray.ShowBalloonTip(6000, "贴图热键没能注册",
                    $"{_settings.PinHotkey} 被别的软件占了，贴剪贴板请走托盘菜单，「贴图热键」可在 settings.json 里换。",
                    ToolTipIcon.Warning);
            }
        }

        _tray.ShowBalloonTip(3000, "Mq7 截图已就绪",
            $"按 {_settings.Hotkey} 开始截图；双击托盘图标打开设置。",
            ToolTipIcon.Info);

        // 首次运行：增强识别的模型直接预下载（用户 2026-12-10 指定），
        // 落在「保存」页选的保存目录下 models\，后台做、不挡启动
        StartFirstRunModelDownload();

        // 后台线程守着「第二实例双击了 exe」的信号 —— 收到就把设置窗口叫到前台
        _signalThread = new Thread(WatchShowSettingsSignal)
        {
            IsBackground = true,
            Name = "Mq7.ShowSettingsSignal",
        };
        _signalThread.Start();

        // 双击 exe 的预期是「弹出窗口」，不是「无声地进托盘」
        if (openSettingsOnStart) ShowSettings();

        // 启动抖动结束（托盘/热键/JIT 都热好了）做一次裁剪，
        // 让常驻占用一开始就落在低位，而不是等着第一次截图才降
        var startupTrim = new System.Windows.Forms.Timer { Interval = 5000 };
        startupTrim.Tick += (_, _) =>
        {
            startupTrim.Stop();
            startupTrim.Dispose();
            MemoryTrimmer.Trim();
        };
        startupTrim.Start();

        // 增强识别模型闲置 5 分钟就卸掉（ONNX 两个 session 常驻很重：实测跑一次 OCR
        // 峰值能到 180MB+ WS，模型不卸载的话这些也降不回去）。
        // 用户下次点识别时 Ready 会自动重新加载，最多多等一两秒，功能不受影响；
        // 托盘工具 99% 时间在睡觉，这部分内存不该一直占着。
        // 增强识别模型闲置 5 分钟就卸掉（ONNX 两个 session 常驻很重：实测跑一次 OCR
        // 峰值能到 180MB+ WS，模型不卸载的话这些也降不回去）。
        // 用户下次点识别时 Ready 会自动重新加载，最多多等一两秒，功能不受影响；
        // 托盘工具 99% 时间在睡觉，这部分内存不该一直占着。
        var idleUnload = new System.Windows.Forms.Timer { Interval = 15_000 };
        idleUnload.Tick += (_, _) =>
        {
            if (!PaddleOcr.IsReady) return;
            if (PaddleOcr.IdleFor < IdleUnloadAfter()) return;

            _ = Task.Run(() =>
            {
                try
                {
                    PaddleOcr.Unload();
                    MemoryTrimmer.Trim();
                }
                catch { }
            });
        };
        idleUnload.Start();

        // 闲置多久后卸载增强识别模型。默认 5 分钟；自测可用环境变量缩短
        static TimeSpan IdleUnloadAfter() =>
            int.TryParse(Environment.GetEnvironmentVariable("MQ7_IDLE_UNLOAD_SEC"), out int sec) && sec > 0
                ? TimeSpan.FromSeconds(sec)
                : TimeSpan.FromMinutes(5);
    }

    private void WatchShowSettingsSignal()
    {
        while (_showSettingsEvent.WaitOne())
        {
            try
            {
                // 信号来自别的进程，必须切回 UI 线程再开窗口
                _tray.ContextMenuStrip?.BeginInvoke(() => ShowSettings());
            }
            catch
            {
                // 退出中就随它去
            }
        }
    }

    private bool RegisterHotkey()
    {
        if (!_settings.TryParseHotkey(out uint mods, out uint vk)) return false;
        return _hotkey.Register(mods, vk, out _);
    }

    /// <summary>把剪贴板里的图片钉到屏幕（F3 / 托盘菜单）。没有图片时提示。</summary>
    private void PinClipboard()
    {
        Bitmap? bmp = null;
        try
        {
            if (!Clipboard.ContainsImage())
            {
                _tray.ShowBalloonTip(2500, "贴图",
                    "剪贴板里没有图片。先复制一张图（Ctrl+C），再按 F3 贴到屏幕。",
                    ToolTipIcon.Info);
                return;
            }

            // GetImage 返回的是剪贴板自己的位图，贴图窗口会持有并释放它，这里克隆一份断开关联
            using var src = Clipboard.GetImage();
            if (src is null)
            {
                _tray.ShowBalloonTip(2500, "贴图", "剪贴板图片读取失败。", ToolTipIcon.Info);
                return;
            }

            var pin = new PinWindow(new Bitmap(src), _settings);
            pin.FormClosed += (_, _) =>
            {
                _pins.Remove(pin);
                MemoryTrimmer.Trim();
            };
            _pins.Add(pin);
            pin.Show();
        }
        catch (Exception ex)
        {
            bmp?.Dispose();
            _tray.ShowBalloonTip(3000, "贴图失败", ex.Message, ToolTipIcon.Error);
            MemoryTrimmer.Trim();
        }
    }

    private ContextMenuStrip BuildMenu()
    {
        var menu = new ContextMenuStrip { ShowImageMargin = false };
        // 每个菜单用**自己的** Font 实例：ToolStrip 被 Dispose 时会连带释放它，
        // 若复用同一份静态字体，重建菜单后别的窗口/控件就会拿到已释放的字体
        // （症状：Graphics.MeasureString 抛 "Parameter is not valid."）。
        // 因为随菜单一起 Dispose，所以也不会漏 GDI 句柄。
        menu.Font = new Font("Microsoft YaHei", 13f, GraphicsUnit.Pixel);

        var capture = new ToolStripMenuItem($"截取屏幕    {_settings.Hotkey}")
        {
            Font = new Font("Microsoft YaHei", 13f, FontStyle.Bold, GraphicsUnit.Pixel),
        };
        capture.Click += (_, _) => StartCapture();

        var pinClip = new ToolStripMenuItem($"贴图（剪贴板）    {_settings.PinHotkey}");
        pinClip.Click += (_, _) => PinClipboard();

        var openDir = new ToolStripMenuItem("打开保存目录");
        openDir.Click += (_, _) => OpenFolder(_settings.SaveDirectory);

        var settingsItem = new ToolStripMenuItem("设置...")
        {
            Font = new Font("Microsoft YaHei", 13f, FontStyle.Bold, GraphicsUnit.Pixel),
        };
        settingsItem.Click += (_, _) => ShowSettings();

        var openCfg = new ToolStripMenuItem("编辑配置文件（高级）");
        openCfg.Click += (_, _) => OpenFile(Settings.FilePath);

        var startup = new ToolStripMenuItem("开机自启") { CheckOnClick = true, Checked = StartupHelper.IsEnabled() };
        startup.CheckedChanged += (_, _) =>
        {
            bool ok = StartupHelper.SetEnabled(startup.Checked);
            if (!ok)
            {
                startup.Checked = StartupHelper.IsEnabled();
                _tray.ShowBalloonTip(3000, "没能修改开机自启", "可能被安全软件拦了。", ToolTipIcon.Warning);
            }
            else
            {
                _settings.LaunchOnStartup = startup.Checked;
                _settings.Save();
            }
        };

        var about = new ToolStripMenuItem("关于");
        about.Click += (_, _) => MessageBox.Show(
            "Mq7 截图 1.0\r\n\r\n" +
            "热键截图 · 深色标注工具条 · 剪贴板 + 自动存盘\r\n" +
            "Ctrl+D 文字识别    Ctrl+T 识别并翻译\r\n\r\n" +
            "配置和日志都在程序同目录，不写注册表、不写用户目录。",
            "Mq7 截图", MessageBoxButtons.OK, MessageBoxIcon.Information);

        var exit = new ToolStripMenuItem("退出");
        exit.Click += (_, _) => ExitApp();

        menu.Items.Add(capture);
        menu.Items.Add(pinClip);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(settingsItem);
        menu.Items.Add(openDir);
        menu.Items.Add(openCfg);
        menu.Items.Add(startup);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(about);
        menu.Items.Add(exit);

        return menu;
    }

    /// <summary>打开设置窗口（单实例）。保存成功后重注册热键、重建托盘菜单。</summary>
    private void ShowSettings()
    {
        if (_settingsForm is not null)
        {
            try { _settingsForm.Activate(); } catch { }
            return;
        }

        var form = new SettingsForm(_settings);
        form.Saved += () =>
        {
            // 热键可能变了：先重注册；失败就弹气泡提示（别静默，用户会以为坏了）
            if (!RegisterHotkey())
            {
                _tray.ShowBalloonTip(6000, "热键没能注册",
                    $"{_settings.Hotkey} 被别的软件占了，去设置里换一个。",
                    ToolTipIcon.Warning);
            }

            // 菜单上显示着热键文字，重建一次让它跟上
            var old = _tray.ContextMenuStrip;
            _tray.ContextMenuStrip = BuildMenu();
            old?.Dispose();

            // 切回「系统识别」= 明确不用增强档了，立刻把模型卸掉（约 20MB），别等闲置超时
            bool enhanced = string.Equals(_settings.OcrEngine, "enhanced", StringComparison.OrdinalIgnoreCase);
            if (!enhanced && PaddleOcr.IsReady)
                _ = Task.Run(() => { try { PaddleOcr.Unload(); MemoryTrimmer.Trim(); } catch { } });
        };
        form.FormClosed += (_, _) => { _settingsForm = null; MemoryTrimmer.Trim(); };
        _settingsForm = form;
        form.Show();
    }

    private void StartCapture()
    {
        if (_overlay is not null)
        {
            try { _overlay.Activate(); } catch { }
            return;
        }

        try
        {
            var overlay = new OverlayForm(_settings);
            overlay.Finished += OnFinished;
            overlay.OcrRequested += OnOcrRequested;
            overlay.Pinned += OnPinned;
            overlay.FormClosed += (_, _) =>
            {
                _overlay = null;
                MemoryTrimmer.Trim(); // 截图会话结束，冻结图/位图页还给系统
            };
            _overlay = overlay;
            overlay.Show();
        }
        catch (Exception ex)
        {
            _overlay = null;
            MessageBox.Show("截图失败：" + ex.Message, "Mq7 截图",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void OnFinished(Bitmap bmp, OverlayForm.FinishIntent intent)
    {
        bool keepBitmap = false;   // 交给后台保存线程时置 true，由它自己 Dispose
        try
        {
            // 用户关了自动存盘时，「完成」只复制不落盘
            if (intent == OverlayForm.FinishIntent.CopyAndSave && !_settings.AutoSave)
                intent = OverlayForm.FinishIntent.Copy;

            bool copy = intent switch
            {
                OverlayForm.FinishIntent.Copy => true,
                OverlayForm.FinishIntent.CopyAndSave => true,
                OverlayForm.FinishIntent.Save => false,
                OverlayForm.FinishIntent.SaveAs => _settings.CopyToClipboard,
                _ => false,
            };

            if (intent == OverlayForm.FinishIntent.SaveAs)
            {
                var appName = _overlay?.SourceAppName;
                using var dlg = new SaveFileDialog
                {
                    Filter = "PNG 图片|*.png",
                    FileName = FileSaver.PreviewName(_settings.FileNameFormat, appName),
                    InitialDirectory = Directory.Exists(_settings.SaveDirectory)
                        ? _settings.SaveDirectory
                        : Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
                    OverwritePrompt = true,
                };
                if (dlg.ShowDialog() == DialogResult.OK)
                {
                    try { bmp.Save(dlg.FileName, ImageFormat.Png); }
                    catch { }
                }
            }

            if (copy) ClipboardWriter.CopyImage(bmp);   // 剪贴板必须 STA，留在 UI 线程

            bool save = intent is OverlayForm.FinishIntent.Save or OverlayForm.FinishIntent.CopyAndSave;
            string tip = copy ? "已复制到剪贴板" : "";

            if (save)
            {
                // PNG 编码 + 写盘是大图耗时的大头（几百毫秒级），挪后台，别让「完成」按钮手感变钝。
                // 位图所有权一起转过去：finally 里先不释放，等保存完再放。
                keepBitmap = true;
                string dir = _settings.SaveDirectory;
                string fmt = _settings.FileNameFormat;
                string? app = _overlay?.SourceAppName;
                _ = Task.Run(() =>
                {
                    string? path = null;
                    try { path = FileSaver.SavePng(bmp, dir, fmt, app); }
                    catch { }
                    finally { try { bmp.Dispose(); } catch { } }

                    string line = (tip.Length > 0 ? tip + "，" : "") + (path is not null ? "已存盘" : "存盘失败");
                    try
                    {
                        _tray.ContextMenuStrip?.BeginInvoke(() =>
                            _tray.ShowBalloonTip(1500, "Mq7 截图", line, ToolTipIcon.None));
                    }
                    catch { }
                });
            }
            else if (tip.Length > 0)
            {
                _tray.ShowBalloonTip(1500, "Mq7 截图", tip, ToolTipIcon.None);
            }
        }
        finally
        {
            if (!keepBitmap) { try { bmp.Dispose(); } catch { } }
        }
    }

    private void OnOcrRequested(Bitmap bmp, bool translate)
    {
        ResultPanel? panel = null;
        panel = new ResultPanel(bmp, translate, _settings);
        panel.RecaptureRequested += () =>
        {
            // 让当前面板先关掉，再重新开一轮截图
            try { panel?.BeginInvoke(new Action(StartCapture)); } catch { }
        };
        panel.Show();
    }

    /// <summary>
    /// 固定到屏幕：开一个置顶贴图悬浮窗。可以同时钉多张，位图由各自窗口持有并在关闭时释放。
    /// </summary>
    private void OnPinned(Bitmap bmp)
    {
        try
        {
            var pin = new PinWindow(bmp, _settings);
            pin.FormClosed += (_, _) =>
            {
                _pins.Remove(pin);
                MemoryTrimmer.Trim();   // 贴图关了就把位图页还给系统
            };
            _pins.Add(pin);
            pin.Show();
        }
        catch (Exception ex)
        {
            try { bmp.Dispose(); } catch { }
            _tray.ShowBalloonTip(3000, "贴图失败", ex.Message, ToolTipIcon.Error);
            MemoryTrimmer.Trim();
        }
    }

    private static void OpenFolder(string dir)
    {
        try
        {
            Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
        }
        catch { }
    }

    private static void OpenFile(string path)
    {
        try
        {
            if (!File.Exists(path)) return;
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
        }
        catch { }
    }

    private void ExitApp()
    {
        try
        {
            _tray.Visible = false;
            _hotkey.Dispose();
            _pinHotkey.Dispose();
            _tray.Dispose();
            _overlay?.Close();

            // 贴图窗口跟着一起退，别留一堆孤儿悬浮窗
            foreach (var pin in _pins.ToArray())
            {
                try { pin.Close(); } catch { }
            }
            _pins.Clear();
        }
        catch { }
        ExitThread();
    }
}

/// <summary>开机自启走 HKCU 的 Run 键（不需要管理员）。</summary>
internal static class StartupHelper
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "Mq7Screenshot";

    public static bool IsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, false);
            var val = key?.GetValue(ValueName) as string;
            return !string.IsNullOrEmpty(val);
        }
        catch
        {
            return false;
        }
    }

    public static bool SetEnabled(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, true);
            if (key is null) return false;

            if (enabled)
            {
                string exe = Path.Combine(AppContext.BaseDirectory, "Mq7Screenshot.exe");
                // --tray：开机自启只安静进托盘，别每次开机都弹设置窗口
                key.SetValue(ValueName, $"\"{exe}\" --tray");
            }
            else
            {
                key.DeleteValue(ValueName, false);
            }
            return true;
        }
        catch
        {
            return false;
        }
    }
}

/// <summary>应用图标用代码画：深色圆角块 + 白色取景框 + 绿色对勾。
/// 托盘和 exe 图标共用这一套绘制，保证两处长得一模一样。</summary>
internal static class IconFactory
{
    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr hIcon);

    /// <summary>核心绘制：从 (0,0) 起画 size×size。调用方自己负责清底色/定位。</summary>
    private static void DrawCore(Graphics g, int size)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;

        float s = size / 32f;

        using (var path = ToolbarLayout.RoundedRect(new Rectangle(0, 0, size - 1, size - 1), (int)(7 * s)))
        using (var back = new SolidBrush(Color.FromArgb(255, 44, 44, 42)))
        {
            g.FillPath(back, path);
        }

        float m = 7 * s;
        float len = 5.5f * s;

        // 取景框的四个角
        using (var pen = new Pen(Color.White, Math.Max(2f, 2.6f * s)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
        {
            g.DrawLines(pen, new[] { new PointF(m, m + len), new PointF(m, m), new PointF(m + len, m) });
            g.DrawLines(pen, new[] { new PointF(size - m - len, m), new PointF(size - m, m), new PointF(size - m, m + len) });
            g.DrawLines(pen, new[] { new PointF(m, size - m - len), new PointF(m, size - m), new PointF(m + len, size - m) });
        }

        // 右下角用绿色对勾代替第四个角标：暗示「完成」
        using var accent = new Pen(Color.FromArgb(255, 29, 158, 117), Math.Max(2.2f, 3f * s))
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round,
        };
        g.DrawLines(accent, new[]
        {
            new PointF(size - m - len, size - m - 1 * s),
            new PointF(size - m - len * 0.42f, size - m + 2.2f * s),
            new PointF(size - m + 0.5f * s, size - m - len + 1 * s),
        });

        // 中心淡蓝色大写 M：用矢量线段画，不依赖任何字体文件（图标烘焙成 PNG 也没有字体授权问题）
        using var em = new Pen(Color.FromArgb(255, 150, 210, 250), Math.Max(2f, 2.6f * s))
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round,
        };
        float mx = 10.5f * s, my = 12.5f * s, mw = 11 * s, mh = 8.5f * s;
        g.DrawLines(em, new[]
        {
            new PointF(mx, my + mh),
            new PointF(mx, my),
            new PointF(mx + mw / 2f, my + mh * 0.78f),
            new PointF(mx + mw, my),
            new PointF(mx + mw, my + mh),
        });
    }

    /// <summary>把图标直接画到目标 Graphics 的指定位置（标题栏用，和托盘/exe 同一套图形）。</summary>
    public static void DrawAt(Graphics g, int x, int y, int size)
    {
        var state = g.Save();
        try
        {
            g.TranslateTransform(x, y);
            DrawCore(g, size);
        }
        finally
        {
            g.Restore(state);
        }
    }

    public static Icon CreateAppIcon(int size = 32)
    {
        using var bmp = new Bitmap(size, size);
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(Color.Transparent);
            DrawCore(g, size);
        }

        IntPtr h = bmp.GetHicon();
        try
        {
            using var tmp = Icon.FromHandle(h);
            return (Icon)tmp.Clone();
        }
        finally
        {
            DestroyIcon(h);
        }
    }

    /// <summary>
    /// 导出标准 .ico（含 16/24/32/48/64/128/256 七档），供 exe 资源使用。
    /// 每档直接画对应像素，不做位图拉伸 —— 小尺寸才不会糊成一团。
    /// </summary>
    public static void ExportIco(string path)
    {
        int[] sizes = { 16, 24, 32, 48, 64, 128, 256 };
        var images = new List<byte[]>();
        foreach (int size in sizes)
        {
            using var bmp = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp)) DrawCore(g, size);
            using var ms = new MemoryStream();
            bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png);  // Vista+ ico 允许内嵌 PNG
            images.Add(ms.ToArray());
        }

        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write);
        using var w = new BinaryWriter(fs);
        w.Write((ushort)0);           // reserved
        w.Write((ushort)1);           // type = icon
        w.Write((ushort)sizes.Length);

        int offset = 6 + 16 * sizes.Length;
        for (int i = 0; i < sizes.Length; i++)
        {
            w.Write((byte)(sizes[i] == 256 ? 0 : sizes[i]));   // 0 = 256
            w.Write((byte)(sizes[i] == 256 ? 0 : sizes[i]));
            w.Write((byte)0);         // 调色板数
            w.Write((byte)0);         // reserved
            w.Write((ushort)1);       // planes
            w.Write((ushort)32);      // bpp
            w.Write((uint)images[i].Length);
            w.Write((uint)offset);
            offset += images[i].Length;
        }
        foreach (var img in images) w.Write(img);
    }
}
