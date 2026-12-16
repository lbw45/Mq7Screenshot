using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Reflection;
using System.Text;
using Mq7.Annotate;
using Mq7.Config;
using Mq7.Core;
using Mq7.Ocr;
using Mq7.Translate;
using Mq7.UI;

namespace Mq7;

/// <summary>
/// 无交互自测：跑一遍抓屏 → 存盘 → 剪贴板 → OCR → 翻译，把结果写进 selftest.log。
/// 用法：Mq7Screenshot.exe --selftest
/// UI 之外的链路都能被它覆盖，改完代码先跑这个再手动试截图。
/// </summary>
internal static class SelfTest
{
    public static void Run()
    {
        var log = new StringBuilder();
        log.AppendLine($"Mq7 截图 自测  {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        log.AppendLine(new string('-', 60));

        int pass = 0, fail = 0;
        void Step(string name, bool ok, string detail = "")
        {
            if (ok) pass++; else fail++;
            log.AppendLine($"[{(ok ? " OK " : "FAIL")}] {name}{(detail.Length > 0 ? "  →  " + detail : "")}");
        }

        // 1) 虚拟屏幕
        Rectangle vs = Rectangle.Empty;
        try
        {
            vs = NativeMethods.GetVirtualScreen();
            Step("取虚拟屏幕矩形", vs.Width > 0 && vs.Height > 0, $"{vs.X},{vs.Y} {vs.Width}×{vs.Height}");
        }
        catch (Exception ex)
        {
            Step("取虚拟屏幕矩形", false, ex.Message);
        }

        // 2) 抓屏
        Bitmap? shot = null;
        try
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            shot = ScreenCapture.CaptureVirtualScreen(vs, false);
            sw.Stop();
            bool sizeOk = shot.Width == vs.Width && shot.Height == vs.Height;
            bool blank = IsNearlyUniform(shot);
            Step("GDI 抓屏", sizeOk && !blank,
                $"{shot.Width}×{shot.Height} 用时 {sw.ElapsedMilliseconds} ms" +
                (blank ? "  ← 整张是同一颜色，疑似黑屏/抓屏失效" : ""));
        }
        catch (Exception ex)
        {
            Step("GDI 抓屏", false, ex.Message);
        }

        // 3) 裁中间一块并落盘
        string? savedPath = null;
        if (shot is not null)
        {
            try
            {
                int cw = Math.Min(900, shot.Width);
                int ch = Math.Min(500, shot.Height);
                var cropRect = new Rectangle((shot.Width - cw) / 2, (shot.Height - ch) / 2, cw, ch);
                using var crop = shot.Clone(cropRect, PixelFormat.Format32bppRgb);
                savedPath = FileSaver.SavePng(crop, Path.Combine(Path.GetTempPath(), "mq7-selftest"),
                    "selftest_{yyyyMMdd_HHmmss}");
                Step("裁图并落盘", savedPath is not null, savedPath ?? "返回 null");
            }
            catch (Exception ex)
            {
                Step("裁图并落盘", false, ex.Message);
            }
        }

        // 4) 剪贴板
        if (shot is not null)
        {
            try
            {
                bool ok = ClipboardWriter.CopyImage(shot);
                bool hasImage = Clipboard.ContainsImage();
                Step("写剪贴板（PNG + DIB）", ok && hasImage, ok ? "已写入" : "写入失败");
            }
            catch (Exception ex)
            {
                Step("写剪贴板（PNG + DIB）", false, ex.Message);
            }
        }

        // 5) OCR 语言包
        var langs = SystemOcr.AvailableLanguages();
        Step("枚举 OCR 语言包", langs.Count > 0, langs.Count > 0 ? string.Join(", ", langs) : "系统没有任何 OCR 语言包");
        string picked = SystemOcr.PickLanguage("zh-CN");
        log.AppendLine($"      选中的语言：{(picked.Length > 0 ? picked : "（无）")}");

        // 6) OCR 识别一张自造的文字图（确定性最高）
        try
        {
            using var probe = MakeTextProbe();
            var r = SystemOcr.RecognizeAsync(probe, "zh-CN").GetAwaiter().GetResult();
            var text = r.Text.Replace("\r", " ").Replace("\n", " / ");
            bool ok = r.Text.Contains("Mq7") || r.Text.Contains("截图") || r.Text.Contains("文字");
            Step("OCR 识别（合成文字图）", ok, $"{r.Lines.Count} 行：{text}");
        }
        catch (Exception ex)
        {
            Step("OCR 识别（合成文字图）", false, ex.ExceptionMessage());
        }

        // 7) OCR 识别真实屏幕
        if (shot is not null)
        {
            try
            {
                int cw = Math.Min(1200, shot.Width);
                int ch = Math.Min(400, shot.Height);
                using var crop = shot.Clone(new Rectangle(0, 0, cw, ch), PixelFormat.Format32bppRgb);
                var r = SystemOcr.RecognizeAsync(crop, "zh-CN").GetAwaiter().GetResult();
                Step("OCR 识别（屏幕左上角）", true, $"{r.Lines.Count} 行，{r.Text.Length} 字");
            }
            catch (Exception ex)
            {
                Step("OCR 识别（屏幕左上角）", false, ex.ExceptionMessage());
            }
        }

        // 8) 翻译 英 → 中
        var tr = new MyMemoryTranslator();
        try
        {
            var t = tr.TranslateAsync("hello world", "en", "zh-CN").GetAwaiter().GetResult();
            Step("翻译 英→中", t.Length > 0, $"\"hello world\" → \"{t}\"");
        }
        catch (Exception ex)
        {
            Step("翻译 英→中", false, ex.Message);
        }

        // 9) 翻译 中 → 英
        try
        {
            var t = tr.TranslateAsync("你好世界", "zh-CN", "en").GetAwaiter().GetResult();
            Step("翻译 中→英", t.Length > 0, $"\"你好世界\" → \"{t}\"");
        }
        catch (Exception ex)
        {
            Step("翻译 中→英", false, ex.Message);
        }

        // 10) 语言判定
        bool zhOk = LangDetector.LooksChinese("这是一段中文");
        bool enOk = !LangDetector.LooksChinese("this is english");
        Step("语言判定", zhOk && enOk, $"中文→{(zhOk ? "zh" : "en")}，英文→{(enOk ? "en" : "zh")}");

        // 11) 标注坐标：导出路径（局部坐标应直接落在输出位图上）
        // 12) 标注坐标：预览路径（局部坐标 + 选区原点 = 整屏坐标）
        // 这两项是为了防「标注整体偏移一个选区左上角」的回归 —— 那个 bug 当时只在手动操作时暴露。
        try
        {
            var settings = Settings.Load();
            using var ov = new OverlayForm(settings);
            ov.UseSyntheticBackdrop();

            var sel = new Rectangle(100, 100, 400, 300);
            ov.Selection.Rect = sel;
            ov.Editor.Commit(new RectShape
            {
                Rect = new RectangleF(50, 50, 100, 60),
                Color = Color.FromArgb(255, 228, 30, 38),
                Width = 6f,
            });

            using (var exported = ov.RenderSelectionImage())
            {
                bool atLocal = HasRedNear(exported, 50, 50);
                Step("标注坐标·导出", atLocal,
                    atLocal ? $"输出位图 {exported.Width}×{exported.Height}，红框左上角在 (50,50)"
                            : "红框没出现在 (50,50)，导出发生了偏移");
            }

            using (var scene = ov.RenderScene())
            {
                bool atPreview = HasRedNear(scene, sel.Left + 50, sel.Top + 50);
                Step("标注坐标·预览", atPreview,
                    atPreview ? $"整屏 {scene.Width}×{scene.Height}，红框左上角在 ({sel.Left + 50},{sel.Top + 50})"
                              : "红框没出现在选区原点 + (50,50)，预览发生了偏移");
            }

        // 13) 文字标注提交（以前这里空引用，点文字工具按回车直接弹错）
            var clickAt = new Point(sel.Left + 120, sel.Top + 200);
            bool textOk = ov.TestTextCommit(clickAt, "测试文字");
            Step("文字标注提交", textOk,
                textOk ? "提交后形状已入库、输入框已清理"
                       : "提交失败或坐标不对");
        }
        catch (Exception ex)
        {
            Step("标注坐标", false, ex.ExceptionMessage());
        }

        // 14) 混排翻译：中文行必须原样保留，只有外文行送去翻，且**行数一一对应**
        try
        {
            var fake = new EchoTranslator();
            var mixed = "第一行是中文\nSecond line in English\n第三行也是中文";
            var r = MixedTranslator.TranslateAsync(mixed, "zh-CN", fake).GetAwaiter().GetResult();

            var outLines = r.Text.Replace("\r\n", "\n").Split('\n');
            bool linesMatch = outLines.Length == 3;
            bool line0 = linesMatch && outLines[0] == "第一行是中文";
            bool line1 = linesMatch && outLines[1].Contains("[en->zh-CN]");
            bool line2 = linesMatch && outLines[2] == "第三行也是中文";
            bool countOk = r.TranslatedSegments == 1;

            Step("混排翻译·只翻外文", linesMatch && line0 && line1 && line2 && countOk,
                linesMatch && line0 && line1 && line2
                    ? "3 行进 3 行出，中文行原样、外文行被翻"
                    : $"行数={outLines.Length}(需 3) 中文0={line0} 外文={line1} 中文2={line2}");
        }
        catch (Exception ex)
        {
            Step("混排翻译·只翻外文", false, ex.ExceptionMessage());
        }

        // 15) 全中文时不产生无意义的重复译文
        try
        {
            var fake = new EchoTranslator();
            var r = MixedTranslator.TranslateAsync("这整段都是中文。\n没有外文。", "zh-CN", fake).GetAwaiter().GetResult();
            Step("混排翻译·全中文不翻", r.NothingToTranslate,
                r.NothingToTranslate ? "判定为无需翻译，译文区不会重复一遍原文"
                                     : $"仍然翻了 {r.TranslatedSegments} 行");
        }
        catch (Exception ex)
        {
            Step("混排翻译·全中文不翻", false, ex.ExceptionMessage());
        }

        // 15b) 行内混排：中文行里的多词英文标识符要单独翻，中文原样、行数不变
        try
        {
            var r = MixedTranslator.TranslateAsync(
                "Clipboard_Screenshot.png 为什么还是有这么多文件\n掉了", "zh-CN", new TokenTranslator())
                .GetAwaiter().GetResult();
            var ls = r.Text.Split('\n');
            bool ok = r.Text.Contains("剪贴板截图") && !r.Text.Contains("Clipboard_Screenshot")
                      && r.Text.Contains("为什么还是有这么多文件") && ls.Length == 2;
            Step("混排翻译·行内标识符", ok,
                ok ? "文件名已翻、中文保留、行数一致"
                   : $"结果={r.Text.Replace("\n", " / ")}");
        }
        catch (Exception ex)
        {
            Step("混排翻译·行内标识符", false, ex.ExceptionMessage());
        }

        // 16) OCR 结果要逐行给出，不能把相邻行合并成一段（右侧要和原图一行对一行）
        try
        {
            using var probe = MakeTextProbe();
            var r = SystemOcr.RecognizeAsync(probe, "zh-CN").GetAwaiter().GetResult();
            bool hasLines = r.Lines.Count > 0;
            bool merged = r.Text.Contains('\n') && r.Lines.Count == 1;
            Step("OCR 逐行输出", hasLines && !merged,
                hasLines ? $"{r.Lines.Count} 行，界面按行显示" : "没识别到行");
        }
        catch (Exception ex)
        {
            Step("OCR 逐行输出", false, ex.ExceptionMessage());
        }

        // 17) OCR 英数混合：中文引擎会把 "68.1 MB" 的 68 整个吃掉，双引擎取优后要能拼回来
        try
        {
            using var probe2 = MakeAsciiProbe();

            // 单独看两个引擎各自认成什么，方便判断是不是挑优逻辑选错了
            var zhR = SystemOcr.RecognizeSingleAsync(probe2, "zh-Hans-CN").GetAwaiter().GetResult();
            var enR = SystemOcr.RecognizeSingleAsync(probe2, "en-US").GetAwaiter().GetResult();
            var autoR = SystemOcr.RecognizeAsync(probe2, "zh-CN").GetAwaiter().GetResult();

            bool hasName = autoR.Text.Contains("q7") || autoR.Text.Contains("Q7");
            bool hasSize = autoR.Text.Contains("68");

            log.AppendLine($"      zh: {zhR.Text.Replace('\n', '|')}");
            log.AppendLine($"      en: {enR.Text.Replace('\n', '|')}");
            log.AppendLine($"      选中: {autoR.Language}");

            Step("OCR 英数识别", hasName && hasSize,
                hasName && hasSize
                    ? $"引擎 {autoR.Language}，文件名和 68.1 MB 都认全了"
                    : $"引擎 {autoR.Language}，名称={hasName} 体积={hasSize}，实际：{autoR.Text.Replace('\n', '|')}");
        }
        catch (Exception ex)
        {
            Step("OCR 英数识别", false, ex.ExceptionMessage());
        }

        // 18) 两张相同内容的卡片上下排：用户实际场景里第二张卡片被整个漏掉过
        try
        {
            using var probe2 = MakeTwoCardsProbe();
            var r = SystemOcr.RecognizeAsync(probe2, "zh-CN").GetAwaiter().GetResult();

            int nameCount = CountOccurrences(r.Text, "q7") + CountOccurrences(r.Text, "Q7");
            int sizeCount = CountOccurrences(r.Text, "68");

            Step("OCR 双卡片不漏", nameCount >= 2 && sizeCount >= 2,
                $"识别出 {r.Lines.Count} 行，文件名×{nameCount}、体积×{sizeCount}；{r.Text.Replace('\n', '|')}");
        }
        catch (Exception ex)
        {
            Step("OCR 双卡片不漏", false, ex.ExceptionMessage());
        }

        // 19) 设置数据层：VisibleTools 往返 + 工具条按配置过滤（主窗口的底层逻辑）
        try
        {
            var s = new Settings { VisibleTools = "Rect,Arrow,Ocr" };
            var vis = s.GetVisibleTools();
            bool parseOk = vis is { Count: 3 };

            // 过滤后：三个在、别的注销类不在、取消/完成永远在
            var layout = new ToolbarLayout(vis);
            bool hasRect = layout.Buttons.Any(b => b.Id == ToolId.Rect);
            bool hasOcr = layout.Buttons.Any(b => b.Id == ToolId.Ocr);
            bool noPen = layout.Buttons.All(b => b.Id != ToolId.Pen);
            bool keepCancel = layout.Buttons.Any(b => b.Id == ToolId.Cancel);
            bool keepDone = layout.Buttons.Any(b => b.Id == ToolId.Done);

            // null = 全部显示（18 个：Rect..Done，含新增的序号）
            var all = new ToolbarLayout(null);
            bool fullCount = all.Buttons.Count == 18;

            // 撤销/重做必须紧挨「取消」并在「另存」右侧（用户指定：叉的左边、另存的右边）
            int iUndo = all.Buttons.FindIndex(b => b.Id == ToolId.Undo);
            int iRedo = all.Buttons.FindIndex(b => b.Id == ToolId.Redo);
            int iCancel = all.Buttons.FindIndex(b => b.Id == ToolId.Cancel);
            int iSaveAs = all.Buttons.FindIndex(b => b.Id == ToolId.SaveAs);
            bool undoOrder = iUndo > iSaveAs && iRedo == iUndo + 1 && iCancel == iRedo + 1;

            // 加高以后按钮不能溢出条外（Height = ButtonSize + 2*PaddingY 的约束）
            bool fitsHeight = ToolbarLayout.ButtonSize + ToolbarLayout.PaddingY * 2 == ToolbarLayout.Height
                              && all.Buttons.All(b => b.Rect.Y >= 0 && b.Rect.Bottom <= ToolbarLayout.Height);
            // 全量写回要变成空串（= 全部显示）
            s.SetVisibleTools(Enum.GetValues<ToolId>().Where(i => i != ToolId.None).ToHashSet(), 18);
            bool fullReset = s.VisibleTools.Length == 0;

            bool ok19 = parseOk && hasRect && hasOcr && noPen && keepCancel && keepDone
                        && fullCount && fullReset && undoOrder && fitsHeight;

            Step("设置数据层", ok19,
                ok19
                    ? "CSV 往返 ✓、过滤 ✓、取消/完成保留 ✓、全量复位 ✓、撤销重做在取消左边 ✓、按钮不溢出 ✓"
                    : $"parse={parseOk} rect={hasRect} ocr={hasOcr} noPen={noPen} keep={keepCancel}/{keepDone} count18={fullCount} reset={fullReset} undoOrder={undoOrder}(u={iUndo},r={iRedo},x={iCancel},s={iSaveAs}) fits={fitsHeight}");
        }
        catch (Exception ex)
        {
            Step("设置数据层", false, ex.ExceptionMessage());
        }

        // 20) 覆盖翻译排版层：智能合并 + 背景色估计（TranslationLayout）
        try
        {
            // 合并：三行连续段落应聚成 1 块；下方一个独立按钮标签应保持 2 块
            var lines = new List<(Rectangle Rect, string Text)>
            {
                (new Rectangle(100, 100, 300, 20), "The quick brown fox jumps"),
                (new Rectangle(100, 124, 320, 20), "over the lazy dog near the"),
                (new Rectangle(100, 148, 280, 20), "river bank at dawn."),
                (new Rectangle(100, 220, 90, 22),  "Settings"),   // 间隔大 → 独立
                (new Rectangle(400, 100, 60, 20),  "File"),       // 右侧独立列
            };
            var merged = TranslationLayout.Merge(lines.Select(l => ((RectangleF)l.Rect, l.Text)));
            var texts = merged.Select(m => m.Text).ToList();
            bool mergedOk = merged.Count == 3
                && merged.Any(m => m.LineTexts.Count == 3 && m.Text.Contains("fox") && m.Text.Contains("dawn"))
                && texts.Contains("Settings") && texts.Contains("File");

            // 取色：纯色底（RGB 245,248,251）上画深色文字，估计出的背景应接近底色而非文字色
            Color est = Color.Empty;
            using (var bmp = new Bitmap(200, 80, PixelFormat.Format32bppRgb))
            {
                using (var gg = Graphics.FromImage(bmp))
                {
                    gg.Clear(Color.FromArgb(245, 248, 251));
                    using var f = new Font("Microsoft YaHei", 14, GraphicsUnit.Pixel);
                    gg.DrawString("Hello World", f, Brushes.Black, 20, 30);
                }
                est = TranslationLayout.EstimateBackground(bmp, new RectangleF(10, 20, 170, 40));
            }
            bool colorOk = Math.Abs(est.R - 245) <= 18 && Math.Abs(est.G - 248) <= 18 && Math.Abs(est.B - 251) <= 18;
            bool fgIsDark = TranslationLayout.ContrastTextColor(est).R < 128;

            Step("覆盖翻译排版层", mergedOk && colorOk && fgIsDark,
                $"合并 {lines.Count} 行 → {merged.Count} 块（段落 {merged[0].LineTexts.Count} 行），" +
                $"背景估计 RGB({est.R},{est.G},{est.B})，字色{(fgIsDark ? "深" : "浅")}");
        }
        catch (Exception ex)
        {
            Step("覆盖翻译排版层", false, ex.ExceptionMessage());
        }

        shot?.Dispose();

        // 21) 增强模型加载/卸载往返：闲置卸载是内存优化，但卸载后必须还能重新加载并识别
        try
        {
            if (!PpocrModels.Installed)
            {
                Step("增强模型加载卸载往返", true, "跳过（本机未下载 PP-OCR 模型）");
            }
            else
            {
                using var probe = MakeTextProbe();

                bool load1 = PaddleOcr.Load(PpocrModels.Dir, out string msg1);
                var r1 = load1 ? PaddleOcr.RecognizeAsync(probe, "zh-CN").GetAwaiter().GetResult() : null;
                bool ready1 = PaddleOcr.IsReady;

                // 卸载：模拟闲置释放，省下 ONNX 常驻内存
                PaddleOcr.Unload();
                bool unloaded = !PaddleOcr.IsReady;

                // 重新加载 + 再识别：功能必须完全恢复
                bool load2 = PaddleOcr.Load(PpocrModels.Dir, out string msg2);
                var r2 = load2 ? PaddleOcr.RecognizeAsync(probe, "zh-CN").GetAwaiter().GetResult() : null;
                bool ready2 = PaddleOcr.IsReady;

                bool firstOk = r1 is not null && r1.Lines.Count > 0;
                bool againOk = r2 is not null && r2.Lines.Count > 0;
                Step("增强模型加载卸载往返", firstOk && unloaded && ready2 && againOk,
                    $"首次{(firstOk ? "识别正常" : "失败")}；卸载后 IsReady={ready2 && !unloaded}；" +
                    $"重载{(againOk ? $"识别正常（{r2!.Lines.Count} 行）" : "失败")}" +
                    $"；单次加载 {PaddleOcr.LastLoadMs} ms");
            }
        }
        catch (Exception ex)
        {
            Step("增强模型加载卸载往返", false, ex.ExceptionMessage());
        }

        // 22) 标注编辑：选中 → 移动 / 拖控制点缩放 / 撤销 / 删除
        try
        {
            var ed = new ShapeEditor();
            var rect = new RectShape { Rect = new RectangleF(100, 100, 200, 120), Width = 3f };
            var arrow = new ArrowShape { Start = new PointF(320, 100), End = new PointF(420, 160) };
            var pen = new PenShape();
            for (int i = 0; i < 12; i++) pen.Points.Add(new PointF(100 + i * 10, 240 + (i % 3) * 6));
            ed.Commit(rect);
            ed.Commit(arrow);
            ed.Commit(pen);

            // ① 命中 + 整体移动
            var hit = ed.HitTestTop(new PointF(150, 100), 6f);   // 上边线上
            bool hitOk = ReferenceEquals(hit, rect);
            ed.Selected = rect;
            var snap = ed.BeginEdit(rect);
            rect.Move(40, 25);
            ed.EndEdit(rect, snap);
            bool moveOk = Math.Abs(rect.Rect.X - 140) < 0.6f && Math.Abs(rect.Rect.Y - 125) < 0.6f;

            // ② 拖控制点缩放（右下角拖到 400,300）
            var snap2 = ed.BeginEdit(rect);
            rect.DragHandle(ShapeHandle.BottomRight, new PointF(400, 300));
            ed.EndEdit(rect, snap2);
            bool resizeOk = Math.Abs(rect.Rect.Right - 400) < 0.6f && Math.Abs(rect.Rect.Bottom - 300) < 0.6f;

            // ③ 撤销两次：先回到缩放前，再回到移动前
            ed.Undo();
            bool undoResize = Math.Abs(rect.Rect.Right - 340) < 0.6f;      // 140+200
            ed.Undo();
            bool undoMove = Math.Abs(rect.Rect.X - 100) < 0.6f;
            ed.Redo();
            bool redoMove = Math.Abs(rect.Rect.X - 140) < 0.6f;

            // ④ 箭头拖端点：方向会变
            var asnap = ed.BeginEdit(arrow);
            arrow.DragHandle(ShapeHandle.ArrowEnd, new PointF(420, 260));
            ed.EndEdit(arrow, asnap);
            bool arrowOk = Math.Abs(arrow.End.Y - 260) < 0.6f && Math.Abs(arrow.Start.X - 320) < 0.6f;

            // ⑤ 画笔按比例缩放：包围盒跟着控制点走
            var psnap = ed.BeginEdit(pen);
            var pb = pen.Bounds;
            pen.DragHandle(ShapeHandle.BottomRight, new PointF(pb.Right + 60, pb.Bottom + 30));
            bool penOk = Math.Abs(pen.Bounds.Right - (pb.Right + 60)) < 1.5f;

            // ⑥ 删除 + 撤销恢复
            ed.Selected = rect;
            bool deleted = ed.DeleteSelected();
            bool goneAfterDelete = ed.Shapes.Count == 2 && !ed.Shapes.Contains(rect);
            ed.Undo();
            bool backAfterUndo = ed.Shapes.Contains(rect) && ed.Shapes.Count == 3;

            Step("标注编辑", hitOk && moveOk && resizeOk && undoResize && undoMove && redoMove
                && arrowOk && penOk && deleted && goneAfterDelete && backAfterUndo,
                $"命中{(hitOk ? "✓" : "✗")} 移动{(moveOk ? "✓" : "✗")} 缩放{(resizeOk ? "✓" : "✗")} " +
                $"撤销{(undoResize && undoMove ? "✓" : "✗")} 重做{(redoMove ? "✓" : "✗")} " +
                $"箭头{(arrowOk ? "✓" : "✗")} 画笔{(penOk ? "✓" : "✗")} 删除撤销{(deleted && backAfterUndo ? "✓" : "✗")}");
        }
        catch (Exception ex)
        {
            Step("标注编辑", false, ex.ExceptionMessage());
        }

        // 23) 贴图窗口：尺寸换算 / 缩放边界 / 位图所有权
        try
        {
            using var src = new Bitmap(400, 300, PixelFormat.Format32bppArgb);
            using (var gg = Graphics.FromImage(src))
            {
                gg.Clear(Color.FromArgb(255, 40, 90, 160));
                gg.FillRectangle(Brushes.Orange, 50, 50, 120, 80);
            }

            var settings = new Settings();
            var pin = new PinWindow((Bitmap)src.Clone(), settings);
            try
            {
                bool sizeOk = pin.Width == 400 && pin.Height == 300;   // 初始 1:1
                bool topOk = pin.TopMost;

                // 缩放后窗口尺寸应按比例变（这里直接调公开的窗口尺寸换算路径）
                pin.ZoomToForTest(2f);
                bool zoom2Ok = Math.Abs(pin.Width - 800) <= 1 && Math.Abs(pin.Height - 600) <= 1;

                pin.ZoomToForTest(0.5f);
                bool zoomHalfOk = Math.Abs(pin.Width - 200) <= 1 && Math.Abs(pin.Height - 150) <= 1;

                // 下限保护：再小也不会缩到看不见
                pin.ZoomToForTest(0.001f);
                bool minOk = pin.Width >= 24 && pin.Height >= 24;

                Step("贴图窗口", sizeOk && topOk && zoom2Ok && zoomHalfOk && minOk,
                    $"初始 {400}x{300}{(sizeOk ? "✓" : "✗")}、置顶{(topOk ? "✓" : "✗")}、" +
                    $"200%{(zoom2Ok ? "✓" : "✗")}、50%{(zoomHalfOk ? "✓" : "✗")}、下限{(minOk ? "✓" : "✗")}");
            }
            finally
            {
                pin.Dispose();
            }
        }
        catch (Exception ex)
        {
            Step("贴图窗口", false, ex.ExceptionMessage());
        }

        // 24) 共享主题字体不能被控件/窗口释放
        //     教训：PinWindow 里写成 `using var f = UiTheme.HintFont` 把全局静态字体 Dispose 了，
        //     之后所有 DrawHud 都抛 "Parameter is not valid."，贴图窗口直接渲染成红叉。
        try
        {
            var pin = new PinWindow(
                new Bitmap(240, 180, PixelFormat.Format32bppArgb), new Settings());
            pin.Show();
            Application.DoEvents();      // 触发一次真实绘制（会走 HUD 的 MeasureString）
            pin.Hide();
            pin.Dispose();

            using var probe = new Bitmap(20, 20);
            using var g = Graphics.FromImage(probe);

            bool hintOk, bodyOk, titleOk;
            try { g.MeasureString("100%", UiTheme.HintFont); hintOk = true; } catch { hintOk = false; }
            try { g.MeasureString("保存", UiTheme.BodyFont); bodyOk = true; } catch { bodyOk = false; }
            try { g.MeasureString("设置", UiTheme.TitleFont); titleOk = true; } catch { titleOk = false; }

            Step("共享字体未被释放", hintOk && bodyOk && titleOk,
                $"Hint{(hintOk ? "✓" : "✗")} Body{(bodyOk ? "✓" : "✗")} Title{(titleOk ? "✓" : "✗")}" +
                "（贴图窗口绘制后仍可测量 = 没被误 Dispose）");
        }
        catch (Exception ex)
        {
            Step("共享字体未被释放", false, ex.ExceptionMessage());
        }

        // 25) 新功能四件套：序号标注 / 空心实心 / 文件名前缀 / 贴图热键解析
        try
        {
            // 序号：递增计数、点击放置、缩放保持圆形、撤销恢复
            var ed = new ShapeEditor();
            int n1 = ed.NextNumber();                       // 1
            ed.Commit(new NumberShape { Center = new PointF(50, 50), Number = n1, Radius = 16f });
            int n2 = ed.NextNumber();                       // 2
            ed.Commit(new NumberShape { Center = new PointF(100, 50), Number = n2, Radius = 16f });
            ed.Selected = ed.Shapes[^1];
            ed.DeleteSelected();                            // 删掉 2 号
            int n3 = ed.NextNumber();                       // 撤销栈里还有 2 号 → 再放还是 2
            ed.Undo();                                      // 恢复 2 号
            bool numOk = n1 == 1 && n2 == 2 && n3 == 2 && ed.Shapes.Count == 2;

            // 序号空心：切换后数字应保留（IsFilled 走基类属性，样式条/撤销统一处理）
            var num0 = (NumberShape)ed.Shapes[0];
            var numSnap0 = ed.BeginEdit(num0);
            num0.IsFilled = false;
            ed.EndEdit(num0, numSnap0);
            bool numHollow = !num0.IsFilled && ed.CanUndo;
            ed.Undo();
            bool numHollowUndo = num0.IsFilled;   // 撤销回实心

            var num = (NumberShape)ed.Shapes[0];
            var numSnap = ed.BeginEdit(num);
            // 半径 16，拖右下控制点到 +40：新包围盒 -16..+40 = 56 宽 → 半径 28
            num.DragHandle(ShapeHandle.BottomRight, new PointF(num.Center.X + 40, num.Center.Y + 40));
            ed.EndEdit(num, numSnap);
            bool numZoom = Math.Abs(num.Radius - 28f) < 1.5f
                && Math.Abs(num.Bounds.Width - num.Bounds.Height) < 0.5f;   // 保持圆形

            // 空心/实心：只切填充（几何不变）也要能撤销，且撤销后回到空心
            var ed2 = new ShapeEditor();
            var r2 = new RectShape { Rect = new RectangleF(10, 10, 100, 60) };
            ed2.Commit(r2);
            var rSnap = ed2.BeginEdit(r2);
            r2.IsFilled = true;
            ed2.EndEdit(r2, rSnap);
            bool fillUndoable = ed2.CanUndo;
            ed2.Undo();
            bool fillRestored = !r2.IsFilled;
            bool fillOk = fillUndoable && fillRestored;

            // 文件名前缀
            string name = FileSaver.PreviewName("Shot_{yyyy-MM-dd_HHmmss}", "WeChat");
            bool prefixOk = name.StartsWith("WeChat_Shot_") && name.EndsWith(".png");
            string noPrefix = FileSaver.PreviewName("Shot_{yyyy}", null);
            bool noPrefixOk = noPrefix.StartsWith("Shot_");

            // 贴图热键解析：F3 → VK_F3=0x72，无修饰键
            bool f3Ok = Settings.TryParseHotkey("F3", out uint m3, out uint vk3) && vk3 == 0x72 && m3 == 0;

            Step("新功能四件套", numOk && numZoom && fillOk && numHollow && numHollowUndo && prefixOk && noPrefixOk && f3Ok,
                $"序号{(numOk ? "✓" : "✗")} 序号缩放{(numZoom ? "✓" : "✗")} 填充撤销{(fillOk ? "✓" : "✗")} " +
                $"序号空心{(numHollow && numHollowUndo ? "✓" : "✗")} " +
                $"前缀{(prefixOk ? "✓" : "✗")} 无前缀{(noPrefixOk ? "✓" : "✗")} F3解析{(f3Ok ? "✓" : "✗")}");
        }
        catch (Exception ex)
        {
            Step("新功能四件套", false, ex.ExceptionMessage());
        }

        // 27) 覆盖识别文本层：译文必须是真实可选中 TextBox（I-beam / 可复制），
        //     字号按 OCR 源行高拟合；收起后控件清理干净。
        try
        {
            var settings = new Settings();
            using var ov = new OverlayForm(settings);
            ov.UseSyntheticBackdrop();
            bool layerOk = ov.TestOverlayTextLayer();
            Step("覆盖识别文本层", layerOk,
                layerOk ? "译文块生成真实 TextBox（可选中复制 / I-beam），收起后清理干净" : "文本层创建或清理失败");
        }
        catch (Exception ex)
        {
            Step("覆盖识别文本层", false, ex.ExceptionMessage());
        }

        // 28) 翻译·文件名整数识别：**整行翻不动要能兜底**
        //     用户实测：框里全是 settings.json / settings-demo-0.png 这种英文文件名，
        //     引擎把整行原样吐回 → 覆盖层逐块比对全相同 → 提示「没有外文，原文保留」。
        //     词级兜底要能把文件名里的英文单词翻出来，扩展名/数字原位保留。
        try
        {
            var dict = new WordDictTranslator();
            var r = MixedTranslator.TranslateAsync(
                    "settings.json\nsettings-demo-0.png\n设置窗口\nSave as",
                    "zh-CN", dict, keepIdentifiers: false)
                .GetAwaiter().GetResult();

            var ls = r.Text.Replace("\r\n", "\n").Split('\n');
            bool ok = ls.Length == 4
                      && ls[0] == "设置.json"                                  // 扩展名保留
                      && ls[1] == "设置-演示-0.png"                             // 分隔符/数字保留
                      && ls[2] == "设置窗口"                                    // 中文行不碰
                      && ls[3] == "另存为"                                      // 普通英文单词要翻
                      && r.TranslatedSegments >= 1
                      && r.NothingToTranslate == false;

            Step("翻译·文件名整数识别", ok,
                ok ? "文件名里的英文词已翻、扩展名保留；中文行原样"
                   : $"行数={ls.Length}(需 4) 结果={r.Text.Replace("\n", " | ")}");
        }
        catch (Exception ex)
        {
            Step("翻译·文件名整数识别", false, ex.ExceptionMessage());
        }

        // 28b) 「译不动」要和「没有外文」区分开：引擎原样回显时必须计入 EchoedSegments
        try
        {
            var r = MixedTranslator.TranslateAsync(
                    "Lorem ipsum dolor sit amet consectetur\nadipiscing elit sed do eiusmod",
                    "zh-CN", new PureEchoTranslator(), keepIdentifiers: false)
                .GetAwaiter().GetResult();
            bool ok = r.EchoedSegments > 0 && !r.NothingToTranslate;
            Step("翻译·回显单独计数", ok,
                ok ? $"原样回显 {r.EchoedSegments} 行已单独计数（不会再谎报没有外文）"
                   : $"Echoed={r.EchoedSegments} NothingToTranslate={r.NothingToTranslate}");
        }
        catch (Exception ex)
        {
            Step("翻译·回显单独计数", false, ex.ExceptionMessage());
        }

        // 29) 覆盖层字号反解：把「某字号真正渲染出来的宽度」当目标，必须能把这个字号算回来。
        //     这是用户投诉「覆盖文字和原文不一样大」的根因修复，必须长期锁住：
        //     以前按 OCR 行框高 ×0.92~0.95 猜字号，13px 的字会被猜成 16px、24px 标题猜成 19px。
        try
        {
            var samples = new[]
            {
                ("Settings", 12), ("Settings", 17), ("Project Settings", 24),
                ("还挖出一个隐藏坑：旧 IsIdentifierLike 的判据", 17),
                ("（Continue、Filename 这些普通英文单词）", 13),
            };
            var bad = new List<string>();
            foreach (var (text, drawnPx) in samples)
            {
                int got = Mq7.UI.OverlayForm.TestResolveFontPx(text, drawnPx);
                // 允许 ±1px：雅黑与原文黑体的字宽有细微差异，±1 在量级内、肉眼不可辨
                if (Math.Abs(got - drawnPx) > 1) bad.Add($"{text[..Math.Min(10, text.Length)]}@{drawnPx}px→{got}px");
            }
            Step("覆盖层字号反解", bad.Count == 0,
                bad.Count == 0 ? "12/17/24px 的中英样例都能按墨迹宽度原样算回（±1px）"
                               : "偏差过大：" + string.Join("、", bad));
        }
        catch (Exception ex)
        {
            Step("覆盖层字号反解", false, ex.ExceptionMessage());
        }

        // 30) 默认保存目录不能写死本机路径：开源后别人机器上没有 G:\AIXM\…
        //     判据三条：绝对路径、父目录是系统「图片」文件夹、末尾是 Mq7Screenshots。
        try
        {
            string def = Settings.DefaultSaveDirectory;
            string pics = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
            bool rooted = Path.IsPathRooted(def);
            bool tailOk = def.EndsWith("Screenshots", StringComparison.OrdinalIgnoreCase);
            // 只认两种合法来源：① 派生自程序目录（便携档）；② 系统「图片」夹。
            // 写死本机路径（形如 G:\某目录\Screenshots）两条都不满足 → 直接红。
            bool portableOk = def.StartsWith(AppContext.BaseDirectory, StringComparison.OrdinalIgnoreCase);
            bool picturesOk = pics.Length > 0 && def.StartsWith(pics, StringComparison.OrdinalIgnoreCase);
            Step("默认保存目录", rooted && tailOk && (portableOk || picturesOk),
                rooted && tailOk && (portableOk || picturesOk)
                    ? $"{(portableOk ? "便携" : "图片夹")}：{def}"
                    : $"rooted={rooted} tail={tailOk} portable={portableOk} pics={picturesOk} → {def}");
        }
        catch (Exception ex)
        {
            Step("默认保存目录", false, ex.ExceptionMessage());
        }

        // 31) 结果面板的文案可编辑：OCR 难免认错字，用户要能直接改；
        //     而且复制 / 保存 / 再翻译必须读「改过的」内容，不能还拿 OCR 的原始结果。
        try
        {
            using var probe = new Bitmap(320, 160, PixelFormat.Format32bppRgb);
            var panel = new ResultPanel(probe, wantTranslate: false, new Settings());
            try
            {
                const BindingFlags Priv = BindingFlags.NonPublic | BindingFlags.Instance;
                var t = typeof(ResultPanel);
                var origin = (TextBox)t.GetField("_originBox", Priv)!.GetValue(panel)!;
                var trans = (TextBox)t.GetField("_transBox", Priv)!.GetValue(panel)!;
                var boxText = t.GetMethod("BoxText", BindingFlags.NonPublic | BindingFlags.Static)!;

                bool editable = !origin.ReadOnly && !trans.ReadOnly;

                // 模拟「用户改了字」：框里是新内容，内部 _recognized 仍是原文
                origin.Text = "改过的文字\r\n第二行";
                t.GetField("_recognized", Priv)!.SetValue(panel, "原文");
                string current = (string)boxText.Invoke(null, new object[] { origin })!;
                bool readsBox = current == "改过的文字\n第二行";

                Step("结果面板可编辑", editable && readsBox,
                    editable && readsBox
                        ? "原文/译文框都可改，复制与保存取编辑后的内容"
                        : $"editable={editable} readsBox={readsBox} text=[{current.Replace("\n", "|")}]");
            }
            finally
            {
                panel.Dispose();
            }
        }
        catch (Exception ex)
        {
            Step("结果面板可编辑", false, ex.ExceptionMessage());
        }

        // 32) 已有标注上方起新笔：手里拿着工具（如箭头）在旧方框里按下，必须开始画新的，
        //     不能被「命中旧标注」顶掉变成选中它（用户实测：框内画不了箭头）。
        try
        {
            var settings = new Settings();
            using var ov = new OverlayForm(settings);
            ov.UseSyntheticBackdrop();
            bool ok = ov.TestDrawOverExisting();
            Step("标注上方起新笔", ok, ok
                ? "拿着箭头在旧方框内按下 = 直接起箭头，不再被旧方框顶掉"
                : "按在旧标注上被选中了");
        }
        catch (Exception ex)
        {
            Step("标注上方起新笔", false, ex.ExceptionMessage());
        }

        log.AppendLine(new string('-', 60));
        log.AppendLine($"通过 {pass} 项，失败 {fail} 项");
        log.AppendLine(fail == 0 ? "结论：全部通过" : "结论：有失败项，看上面 [FAIL] 行");

        string outPath = Path.Combine(AppContext.BaseDirectory, "selftest.log");
        try
        {
            File.WriteAllText(outPath, log.ToString(), new UTF8Encoding(false));
        }
        catch
        {
            try { File.WriteAllText(Path.Combine(Path.GetTempPath(), "mq7-selftest.log"), log.ToString()); } catch { }
        }
    }

    /// <summary>自测用的假翻译器：不打网络，把方向标进结果里方便断言。</summary>
    private sealed class EchoTranslator : ITranslator
    {
        public string Name => "echo";

        public Task<string> TranslateAsync(string text, string from, string to, CancellationToken ct = default)
            => Task.FromResult($"[{from}->{to}]{text}");
    }

    /// <summary>把英文标识符翻成中文的假翻译器（测行内混排预处理）。</summary>
    private sealed class TokenTranslator : ITranslator    {
        public string Name => "token";
        public Task<string> TranslateAsync(string text, string from, string to, CancellationToken ct = default)
        {
            string outText = text.Replace("Clipboard Screenshot", "剪贴板截图");
            return Task.FromResult(outText);
        }
    }

    /// <summary>
    /// 模拟 MyMemory 实测行为：单个词/词组认得，**带扩展名或连字符的文件名整行原样吐回**。
    /// 用来验证「整行翻不动 → 词级兜底」这条路径。
    /// </summary>
    private sealed class WordDictTranslator : ITranslator
    {
        public string Name => "worddict";

        private static readonly Dictionary<string, string> Dict = new(StringComparer.OrdinalIgnoreCase)
        {
            ["settings"] = "设置",
            ["demo"] = "演示",
            ["save as"] = "另存为",
            ["save"] = "保存",
            ["file"] = "文件",
            ["clipboard"] = "剪贴板",
            ["screenshot"] = "截图",
        };

        public Task<string> TranslateAsync(string text, string from, string to, CancellationToken ct = default)
        {
            var outs = text.Replace("\r\n", "\n").Split('\n').Select(line =>
            {
                string key = line.Trim();
                // 文件名/标识符形态：整行原样返回（真实引擎就是这样）
                if (key.Contains('.') || key.Contains('-') || key.Contains('_')) return line;
                return Dict.TryGetValue(key, out var v) ? v : line;
            });
            return Task.FromResult(string.Join("\n", outs));
        }
    }

    /// <summary>只会原样回显的假翻译器（模拟「服务正常但译不动」）。</summary>
    private sealed class PureEchoTranslator : ITranslator
    {
        public string Name => "pure-echo";
        public Task<string> TranslateAsync(string text, string from, string to, CancellationToken ct = default)
            => Task.FromResult(text);
    }

    /// <summary>
    /// OCR 预处理对比：同一张暗底浅字图跑几种方案，把识别结果写进 ocr-bench.log。
    /// 用法：Mq7Screenshot.exe --ocr-bench
    /// </summary>
    public static void RunOcrBench()
    {
        var log = new StringBuilder();
        log.AppendLine($"OCR 预处理对比  {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        log.AppendLine("测试图：深色底 + 浅色字，故意放了几个形近字（窗口/文件/戳）");
        log.AppendLine(new string('-', 70));

        using var probe = MakeBenchProbe();

        var variants = new (string Name, OcrOptions Opts)[]
        {
            ("A 最近邻 2x，不反色（旧做法）", OcrOptions.NearestNeighborNoInvert),
            ("B Bicubic 2x，不反色（现默认）", OcrOptions.Default),
            ("C Bicubic 2x + 暗底反色（可选）", OcrOptions.WithInvert),
        };

        foreach (var (name, opts) in variants)
        {
            try
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var r = SystemOcr.RecognizeAsync(probe, "zh-CN", opts).GetAwaiter().GetResult();
                sw.Stop();

                log.AppendLine();
                log.AppendLine($"== {name}  ({r.Lines.Count} 行, {sw.ElapsedMilliseconds} ms) ==");
                foreach (var line in r.Lines) log.AppendLine("   " + line.Text);

                int bad = CountKnownMistakes(r.Text);
                log.AppendLine($"   形近字错误计数：{bad}");
            }
            catch (Exception ex)
            {
                log.AppendLine($"== {name} == 失败：{ex.Message}");
            }
        }

        log.AppendLine(new string('-', 70));
        log.AppendLine("正确应包含：窗口、文件、戳、一键复制");

        try
        {
            File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "ocr-bench.log"),
                log.ToString(), new UTF8Encoding(false));
        }
        catch { }
    }

    /// <summary>数一数那几个已知的形近字错误出现了几次。</summary>
    private static int CountKnownMistakes(string text)
    {
        // 这些是实测中出现过的错法：窗口→窗囗、文件→文亻牛、戳→戥
        int n = 0;
        foreach (var bad in new[] { "窗囗", "文亻牛", "亻牛", "戥" })
        {
            int i = 0;
            while ((i = text.IndexOf(bad, i, StringComparison.Ordinal)) >= 0) { n++; i += bad.Length; }
        }
        return n;
    }

    /// <summary>深色卡片 + 文件名 + 体积，模拟资源管理器里的文件卡片。</summary>
    private static Bitmap MakeAsciiProbe()
    {
        var bmp = new Bitmap(420, 120, PixelFormat.Format32bppRgb);
        using var g = Graphics.FromImage(bmp);

        g.Clear(Color.FromArgb(255, 32, 36, 43));
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;

        using (var card = new SolidBrush(Color.FromArgb(255, 22, 24, 29)))
            g.FillRectangle(card, 10, 10, 400, 100);

        using var nameFont = new Font("Segoe UI", 22f, FontStyle.Bold, GraphicsUnit.Pixel);
        using var sizeFont = new Font("Segoe UI", 16f, FontStyle.Regular, GraphicsUnit.Pixel);
        using var white = new SolidBrush(Color.FromArgb(255, 236, 236, 236));
        using var grey = new SolidBrush(Color.FromArgb(255, 160, 165, 175));

        g.DrawString("Mq7Screenshot.exe", nameFont, white, 24, 26);
        g.DrawString("68.1 MB", sizeFont, grey, 24, 58);

        return bmp;
    }

    /// <summary>两张内容相同的卡片上下排 —— 用户实际遇到「只认出一张」的场景。</summary>
    private static Bitmap MakeTwoCardsProbe()
    {
        var bmp = new Bitmap(420, 240, PixelFormat.Format32bppRgb);
        using var g = Graphics.FromImage(bmp);

        g.Clear(Color.FromArgb(255, 32, 36, 43));
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;

        using (var card = new SolidBrush(Color.FromArgb(255, 22, 24, 29)))
        {
            g.FillRectangle(card, 10, 10, 400, 100);
            g.FillRectangle(card, 10, 130, 400, 100);
        }

        using var nameFont = new Font("Segoe UI", 22f, FontStyle.Bold, GraphicsUnit.Pixel);
        using var sizeFont = new Font("Segoe UI", 16f, FontStyle.Regular, GraphicsUnit.Pixel);
        using var white = new SolidBrush(Color.FromArgb(255, 236, 236, 236));
        using var grey = new SolidBrush(Color.FromArgb(255, 160, 165, 175));

        foreach (int y in new[] { 10, 130 })
        {
            g.DrawString("Mq7Screenshot.exe", nameFont, white, 24, y + 16);
            g.DrawString("68.1 MB", sizeFont, grey, 24, y + 48);
        }

        return bmp;
    }

    /// <summary>数子串出现次数（Contains 只能判断有没有，这里要数几份）。</summary>
    private static int CountOccurrences(string text, string needle)
    {
        if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(needle)) return 0;
        int n = 0, idx = 0;
        while ((idx = text.IndexOf(needle, idx, StringComparison.OrdinalIgnoreCase)) >= 0)
        {
            n++;
            idx += needle.Length;
        }
        return n;
    }

    /// <summary>深色底浅色字的小图，专门用来做 OCR 对比。</summary>
    private static Bitmap MakeBenchProbe()
    {
        var bmp = new Bitmap(760, 260, PixelFormat.Format32bppRgb);
        using var g = Graphics.FromImage(bmp);

        g.Clear(Color.FromArgb(255, 40, 44, 52));
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;

        using var font = new Font("Microsoft YaHei", 19f, FontStyle.Regular, GraphicsUnit.Pixel);
        using var grey = new SolidBrush(Color.FromArgb(255, 178, 184, 196));

        string[] lines =
        {
            "第一种是复制到剪贴板，可以直接粘进聊天窗口；",
            "第二种是自动保存成 PNG 文件，按时间戳命名，",
            "不用再手动选目录。两种可以同时生效。",
            "一键复制全文，也可以只复制译文。",
        };

        int y = 30;
        foreach (var line in lines)
        {
            g.DrawString(line, font, grey, 28, y);
            y += 46;
        }

        return bmp;
    }

    /// <summary>在 (x,y) 周围一圈里找纯正的标注红。</summary>
    private static bool HasRedNear(Bitmap bmp, int x, int y, int radius = 9)
    {
        for (int dy = -radius; dy <= radius; dy++)
        {
            for (int dx = -radius; dx <= radius; dx++)
            {
                int px = x + dx, py = y + dy;
                if (px < 0 || py < 0 || px >= bmp.Width || py >= bmp.Height) continue;
                var c = bmp.GetPixel(px, py);
                if (c.R > 170 && c.G < 110 && c.B < 110) return true;
            }
        }
        return false;
    }

    /// <summary>抽样看是不是整张同一个颜色（黑屏/白屏的判定）。</summary>
    private static bool IsNearlyUniform(Bitmap bmp)
    {
        int w = bmp.Width, h = bmp.Height;
        if (w < 4 || h < 4) return true;

        var buckets = new Dictionary<int, int>();
        int samples = 0;

        for (int gy = 1; gy <= 10; gy++)
        {
            for (int gx = 1; gx <= 16; gx++)
            {
                int x = Math.Min(w - 1, w * gx / 17);
                int y = Math.Min(h - 1, h * gy / 11);
                var c = bmp.GetPixel(x, y);
                int key = (c.R << 16) | (c.G << 8) | c.B;
                buckets[key] = buckets.TryGetValue(key, out int n) ? n + 1 : 1;
                samples++;
            }
        }

        int top = buckets.Values.Max();
        return top * 100 >= samples * 96;
    }

    private static Bitmap MakeTextProbe()    {
        var bmp = new Bitmap(560, 120, PixelFormat.Format32bppRgb);
        using var g = Graphics.FromImage(bmp);
        g.Clear(Color.White);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        using var font = new Font("Microsoft YaHei", 30f, FontStyle.Regular, GraphicsUnit.Pixel);
        using var brush = new SolidBrush(Color.Black);
        g.DrawString("Mq7 截图 文字识别测试", font, brush, 12, 30);
        return bmp;
    }

    private static string ExceptionMessage(this Exception ex)
    {
        var e = ex;
        while (e.InnerException is not null) e = e.InnerException;
        return e.Message;
    }
}
