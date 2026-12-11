using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Automation;

namespace Mq7.Core;

/// <summary>
/// 智能选区：鼠标悬停时给出「该点所在的窗口/控件矩形」。
///
/// 参考主流截图工具的智能选区实现（核心思路
/// windows/window.rs + uia.rs + uia/cache.rs + rstar 空间查找）。
/// 关键设计：**绝不对屏幕做命中测试**（AutomationElement.FromPoint）——
/// 我们自己的全屏覆盖窗永远挡在最前面，命中测试只会打到自己；
/// 隐藏自己再查又会导致整屏闪烁（v1 的教训；WS_EX_TRANSPARENT 实验证明也骗不过 UIA）。
/// 正确做法：
///
/// 1. EnumWindows 按 Z 序找「包含该点、可见、不是本进程」的顶层窗口（种子窗口）；
/// 2. AutomationElement.FromHandle(种子) 拿到 UIA 树；
/// 3. 沿树向下找「包含该点的面积最小元素」（带节点预算，防止超大树拖死）；
/// 4. UIA 不可用 / 没找到 → 退回种子窗口矩形。
///
/// 全程不隐藏自己、不动焦点、不重绘 → 零闪烁。
/// 查询跑在 MTA 后台线程（Task.Run），300ms 超时保护。
/// </summary>
internal static class SmartSelector
{
    /// <summary>
    /// 单次探测最多访问的 UIA 节点数。超大树（浏览器/Electron）到预算就停。
    /// 2000 太大：实测鼠标划过浏览器时一次探测能跑几十秒，调用方 300ms 超时返回后
    /// 后台任务还在遍历，鼠标继续动就不断堆积 → CPU 持续 15%、私有内存每分钟涨几十 MB。
    /// 屏幕元素 400 个节点足够定位，超大型树宁可给粗一点的窗口矩形。
    /// </summary>
    private const int NodeBudget = 400;

    /// <summary>探测自身的时间预算：后台任务到点自己停，不依赖调用方取消（Task 打不断）。</summary>
    private const int ProbeTimeoutMs = 250;

    /// <summary>0=空闲，1=有一次探测仍在跑（含超时后未结束的）。</summary>
    private static int _probeRunning;

    private static AutomationElement? _lastElement;

    /// <summary>新一轮截图开始时清掉上次的元素缓存（跨会话的 COM 元素引用可能已失效）。</summary>
    public static void Reset() => _lastElement = null;

    /// <summary>悬停探测。返回物理屏幕坐标矩形；失败返回 null。</summary>
    public static Rectangle? ElementRectAt(Point screenPt, IntPtr selfHwnd)
    {
        var seed = FindTopWindowAt(screenPt, selfHwnd);
        if (seed.Hwnd == IntPtr.Zero) return null;

        // 上一次探测还没结束（UIA 大树很慢）→ 直接退回窗口矩形，绝不再起第二个 Task。
        // 这是防「探测任务堆积烧 CPU」的关键闸：任务本身打不断，只能不新增。
        if (Interlocked.CompareExchange(ref _probeRunning, 1, 0) != 0) return seed.Rect;

        var state = new ProbeState { Pt = screenPt, Clock = Stopwatch.StartNew() };
        try
        {
            var task = Task.Run(() =>
            {
                var root = AutomationElement.FromHandle(seed.Hwnd);
                if (root is null) return false;
                int budget = NodeBudget;
                Walk(root, state, ref budget, depth: 0);
                return state.HasBest;
            });
            // 任务真正结束（不是 Wait 超时）时才放行下一次探测，Windows 树慢也不会叠任务
            _ = task.ContinueWith(_ => Interlocked.Exchange(ref _probeRunning, 0));

            if (!task.Wait(ProbeTimeoutMs + 50) || !task.Result) return seed.Rect;

            _lastElement = state.BestElement;
            return state.Best;
        }
        catch
        {
            // UIA 没就绪 / 元素已消失 / COM 异常 —— 至少退回窗口矩形
            return seed.Rect;
        }
    }

    /// <summary>Tab 键：切换到上次命中元素的父元素矩形（控件 → 容器）。</summary>
    public static Rectangle? ParentRectAt(Point screenPt)
    {
        try
        {
            var el = _lastElement;
            if (el is null) return null;

            var task = Task.Run(() =>
            {
                var parent = TreeWalker.RawViewWalker.GetParent(el);
                return Normalize(parent, screenPt);
            });
            if (!task.Wait(300)) return null;

            if (task.Result.Rect.HasValue) _lastElement = task.Result.Element;
            return task.Result.Rect;
        }
        catch
        {
            return null;
        }
    }

    private static (AutomationElement? Element, Rectangle? Rect) Normalize(
        AutomationElement? el, Point screenPt)
    {
        if (el is null) return (null, null);
        try
        {
            // 注意：System.Windows.Automation 的实例属性都在 Current/Cached 嵌套结构体里，
            // 类本身只有 *Property 静态标识符（与 COM 版 IUIAutomation 不同）
            var r = el.Current.BoundingRectangle;
            if (r.IsEmpty) return (null, null);

            var rect = new Rectangle(
                (int)Math.Round(r.X), (int)Math.Round(r.Y),
                (int)Math.Round(r.Width), (int)Math.Round(r.Height));

            // 退化矩形（空 / 全屏遮罩层）不要
            if (rect.Width < 8 || rect.Height < 8) return (null, null);
            if (rect.Width >= SystemInformation.VirtualScreen.Width &&
                rect.Height >= SystemInformation.VirtualScreen.Height) return (null, null);

            return (el, rect);
        }
        catch
        {
            return (null, null);
        }
    }

    // ============================ 树查找 ============================

    private sealed class ProbeState
    {
        public Point Pt;
        public Rectangle Best;
        public AutomationElement? BestElement;
        public bool HasBest;
        public Stopwatch Clock = Stopwatch.StartNew();
    }

    /// <summary>
    /// 向下找包含该点的最小元素。只递归「矩形含该点」或「矩形未知（空）」的子节点，
    /// 其余整枝剪掉——实际查找路径近似线性。预算耗尽就停，宁可给粗一点的矩形。
    /// </summary>
    /// <summary>最大递归深度。浏览器树曾递归 26 层还没到底，既慢又有栈溢出风险。</summary>
    private const int MaxDepth = 12;

    private static void Walk(AutomationElement el, ProbeState st, ref int budget, int depth)
    {
        if (budget <= 0 || depth >= MaxDepth) return;
        // 时间预算：调用方 Wait 超时后任务不会被取消，必须自己停。
        // 每个节点都查一次时钟（GetNextSibling 本身就慢，这点开销可忽略）。
        if (st.Clock.ElapsedMilliseconds > ProbeTimeoutMs) return;

        var walker = TreeWalker.ControlViewWalker;
        var child = walker.GetFirstChild(el);
        while (child is not null && budget > 0)
        {
            if (st.Clock.ElapsedMilliseconds > ProbeTimeoutMs) return;
            budget--;
            Rectangle? rect = null;
            try
            {
                var r = child.Current.BoundingRectangle;
                if (!r.IsEmpty)
                {
                    rect = new Rectangle(
                        (int)Math.Round(r.X), (int)Math.Round(r.Y),
                        (int)Math.Round(r.Width), (int)Math.Round(r.Height));
                }
            }
            catch { /* 元素已消失等，跳过 */ }

            bool recurse = false;
            if (rect.HasValue)
            {
                var rc = rect.Value;
                if (rc.Contains(st.Pt))
                {
                    recurse = true;
                    // 面积更小者优先
                    if (rc.Width >= 8 && rc.Height >= 8 &&
                        (!st.HasBest || (long)rc.Width * rc.Height <= (long)st.Best.Width * st.Best.Height))
                    {
                        st.Best = rc;
                        st.BestElement = child;
                        st.HasBest = true;
                    }
                }
            }
            else
            {
                // 矩形未知（空/取失败）的容器：很多 UI 框架容器节点不报矩形，
                // 但它的子元素可能命中 —— 盲递归，靠预算兜底
                recurse = true;
            }

            if (recurse) Walk(child, st, ref budget, depth + 1);
            // 递归回来再查一次：深树里一次递归就可能耗掉整个时间预算，别再多调一次 COM
            if (st.Clock.ElapsedMilliseconds > ProbeTimeoutMs) return;
            child = walker.GetNextSibling(child);
        }
    }

    // ============================ 种子窗口 ============================

    /// <summary>
    /// 按 Z 序（EnumWindows 顶层序）找包含该点的第一个可见窗口。
    /// 不做鼠标命中测试，所以不会命中我们自己的覆盖窗；但仍显式跳过本进程全部窗口。
    /// </summary>
    private static (IntPtr Hwnd, Rectangle Rect) FindTopWindowAt(Point screenPt, IntPtr selfHwnd)
    {
        uint myPid = GetCurrentProcessIdSafe();
        IntPtr resultHwnd = IntPtr.Zero;
        Rectangle resultRect = Rectangle.Empty;

        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd)) return true;
            if (hwnd == selfHwnd) return true;
            if (IsIconic(hwnd)) return true;
            if (myPid != 0)
            {
                GetWindowThreadProcessId(hwnd, out uint pid);
                if (pid == myPid) return true;
            }

            GetWindowRect(hwnd, out var r);
            var rect = r.ToRectangle();

            // WS_EX_TOOLWINDOW / 不可见辅助窗不要
            var ex = GetWindowLong(hwnd, GWL_EXSTYLE);
            if ((ex & WS_EX_TOOLWINDOW) != 0) return true;

            if (rect.Width < 40 || rect.Height < 40) return true;
            if (DwmGetCloaked(hwnd)) return true;
            if (!rect.Contains(screenPt)) return true;

            resultHwnd = hwnd;
            resultRect = rect;
            return false; // EnumWindows 按顶层 Z 序遍历，第一个命中的就是最上层
        }, IntPtr.Zero);

        return (resultHwnd, resultRect);
    }

    private static uint GetCurrentProcessIdSafe()
    {
        try { return (uint)Environment.ProcessId; }
        catch { return 0; }
    }

    /// <summary>
    /// 取屏幕坐标下顶层窗口的进程名（如 "WeChat"），用作截图文件名前缀。
    /// 找不到窗口 / 是本进程 / 进程名拿不到时返回 null。
    /// </summary>
    public static string? GetAppShortNameAt(Point screenPt, IntPtr selfHwnd)
    {
        try
        {
            var (hwnd, _) = FindTopWindowAt(screenPt, selfHwnd);
            if (hwnd == IntPtr.Zero) return null;

            GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == 0 || pid == GetCurrentProcessIdSafe()) return null;

            using var p = Process.GetProcessById((int)pid);
            string name = p.ProcessName ?? "";
            if (string.IsNullOrWhiteSpace(name)) return null;

            foreach (char c in Path.GetInvalidFileNameChars())
                name = name.Replace(c, '_');
            return name;
        }
        catch
        {
            // 进程可能刚好退出了（GetProcessById 抛 ArgumentException），无所谓，不加前缀
            return null;
        }
    }

    private static bool DwmGetCloaked(IntPtr hwnd)
    {
        try
        {
            int cloaked = 0;
            if (DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, out cloaked, sizeof(int)) == 0)
                return cloaked != 0;
        }
        catch { }
        return false;
    }

    // ---- Win32 ----

    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TOOLWINDOW = 0x80;
    private const int DWMWA_CLOAKED = 14;

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll")]
    private static extern void GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out int value, int size);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left, Top, Right, Bottom;
        public int Width => Right - Left;
        public int Height => Bottom - Top;
        public Rectangle ToRectangle() => new(Left, Top, Width, Height);
    }
}
