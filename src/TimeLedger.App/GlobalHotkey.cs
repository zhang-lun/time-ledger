using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace TimeLedger.App;

/// <summary>
/// 注册一个系统级全局热键(默认 Win+~),按下时回调给上层用于切换主窗口前后台。
/// 基于 Win32 RegisterHotKey + 窗口消息钩子实现:窗口即便隐藏到托盘,只要 HWND 存活即生效。
/// </summary>
public sealed class GlobalHotkey : IDisposable
{
    private const int WM_HOTKEY = 0x0312;
    private const int HotkeyId = 0xB001;   // 本进程内唯一即可

    // 修饰键位标志。
    private const uint MOD_WIN = 0x0008;
    private const uint MOD_NOREPEAT = 0x4000;   // 长按不重复触发

    // VK_OEM_3:美式键盘上 Esc 下方的 `~ 键。
    private const uint VK_OEM_3 = 0xC0;

    [DllImport("user32.dll")]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    private readonly IntPtr _hwnd;
    private readonly HwndSource? _source;
    private readonly Action _onPressed;
    private bool _registered;

    public GlobalHotkey(Window window, Action onPressed)
    {
        _onPressed = onPressed;

        // 强制创建 HWND(即使窗口尚未 Show,如开机静默驻留托盘时),否则无法挂钩子/注册热键。
        var helper = new WindowInteropHelper(window);
        _hwnd = helper.EnsureHandle();

        _source = HwndSource.FromHwnd(_hwnd);
        _source?.AddHook(WndProc);

        _registered = RegisterHotKey(_hwnd, HotkeyId, MOD_WIN | MOD_NOREPEAT, VK_OEM_3);
    }

    /// <summary>热键是否注册成功(可能被其它程序占用而失败)。</summary>
    public bool IsRegistered => _registered;

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_HOTKEY && wParam.ToInt32() == HotkeyId)
        {
            _onPressed();
            handled = true;
        }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        if (_registered)
        {
            UnregisterHotKey(_hwnd, HotkeyId);
            _registered = false;
        }
        _source?.RemoveHook(WndProc);
    }
}
