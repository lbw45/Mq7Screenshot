using System.Runtime.InteropServices;

namespace Mq7.Core;

/// <summary>
/// 空闲内存裁剪：把工作集还给系统。
///
/// 截图工具 99% 的时间在托盘里睡觉，大块内存（冻结位图、OCR、临时位图）只在
/// 截图那几秒有用。每个会话结束 → SetProcessWorkingSetSize(-1,-1) 让系统立刻
/// 回收物理页（页进 standby 列表，下次唤起自动载回，代价仅几十毫秒）。
///
/// ⚠️ 历史教训：不要在 UI 线程上做 GC.Collect(compacting) + WaitForPendingFinalizers()！
/// GC 会挂起所有托管线程——包括正在 GDI+ 原生操作（LockBits/DrawImage）里的后台线程，
/// 它们手里握着 GDI+ 进程级全局锁；终结器线程随后释放 Bitmap 时要拿同一把锁，
/// 永远拿不到 → UI 线程在 WaitForPendingFinalizers 上永久卡死（点关闭冻死整个程序的元凶）。
/// 所以：工作集裁剪在调用线程瞬时完成；GC 一律丢给后台线程。
///
/// ⚠️ 2026-12-11 实测教训：**裁剪必须放在压缩式 GC 之后再做一次**。
/// 原来只在 GC 之前裁，GC 一搬迁对象就把页面全拉回工作集（实测 5.8MB → 27.7MB），
/// 之后再没人裁 —— 表现就是「关掉截图后内存停在 27MB，回不到 8MB」。
/// </summary>
internal static class MemoryTrimmer
{
    [DllImport("kernel32.dll")]
    private static extern bool SetProcessWorkingSetSize(IntPtr hProcess, IntPtr min, IntPtr max);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    /// <summary>瞬时裁剪：把当前进程的物理页还给系统。线程安全，无锁。</summary>
    public static void TrimNow()
    {
        try { SetProcessWorkingSetSize(GetCurrentProcess(), new IntPtr(-1), new IntPtr(-1)); }
        catch { }
    }

    public static void Trim()
    {
        try
        {
            // ① 先扔掉 WinForms 双缓冲那块后备位图。
            //    全屏覆盖层的后备缓冲 = 1920×1080×4 ≈ 8.3MB；窗体 Dispose 之后这块内存
            //    并不释放，而是被 BufferedGraphicsManager 缓存在线程上下文里等下次复用
            //    （WinForms 的既有行为）。页面一直热着，任务管理器里就永远多出这 8MB。
            //    必须由**创建它的那个线程**（UI 线程）来 Invalidate，所以才放在这里。
            try { System.Drawing.BufferedGraphicsManager.Current.Invalidate(); } catch { }

            // ② 瞬时把物理页还给系统（任务管理器看到的占用就是它）
            TrimNow();

            // ③ GC 放后台：压缩式 GC 收托管堆（冻结图/标注位图/OCR 缓冲的提交内存）。
            //    就算它短暂挂起 UI 线程也是毫秒级，且不存在「UI 线程等终结器」的死锁路径
            _ = Task.Run(() =>
            {
                try
                {
                    GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
                    GC.WaitForPendingFinalizers();
                    GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
                }
                catch { }

                // ④ GC 之后再裁一次：搬迁把页面拉回工作集，不裁就会一直挂着
                TrimNow();
            });
        }
        catch
        {
            // 裁剪是锦上添花，失败不响应
        }
    }
}
