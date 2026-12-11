using System.Runtime.InteropServices;

namespace Mq7.Core;

/// <summary>
/// 全局热键。RegisterHotKey 需要一个窗口句柄接 WM_HOTKEY，
/// 所以这里造一个不可见的顶层窗口（工具窗口样式，不占任务栏）。
/// 注册失败一定要往上抛 —— 静默失败等于用户以为软件坏了。
/// </summary>
public sealed class HotkeyManager : NativeWindow, IDisposable
{
    private const int HotkeyId = 0xA17;
    private bool _registered;
    private bool _disposed;

    public event Action? Pressed;

    public HotkeyManager()
    {
        var cp = new CreateParams
        {
            Caption = "Mq7Screenshot.HotkeySink",
            X = 0,
            Y = 0,
            Width = 0,
            Height = 0,
            Style = 0,
            ExStyle = 0x00000080, // WS_EX_TOOLWINDOW：不出现在 Alt+Tab
        };
        CreateHandle(cp);
    }

    /// <summary>注册热键。已注册的会先注销。</summary>
    public bool Register(uint modifiers, uint vk, out int win32Error)
    {
        win32Error = 0;
        Unregister();

        bool ok = NativeMethods.RegisterHotKey(
            Handle, HotkeyId, modifiers | NativeMethods.MOD_NOREPEAT, vk);
        if (!ok)
        {
            win32Error = Marshal.GetLastWin32Error();
            return false;
        }
        _registered = true;
        return true;
    }

    public void Unregister()
    {
        if (!_registered) return;
        try { NativeMethods.UnregisterHotKey(Handle, HotkeyId); } catch { }
        _registered = false;
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == NativeMethods.WM_HOTKEY && m.WParam.ToInt32() == HotkeyId)
        {
            try { Pressed?.Invoke(); } catch { }
            return;
        }
        base.WndProc(ref m);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Unregister();
        try { DestroyHandle(); } catch { }
    }
}
