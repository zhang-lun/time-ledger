using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace TimeLedger.App;

/// <summary>
/// 全局显示/隐藏热键:绑定到主窗口的 HWND,收到 WM_HOTKEY 时触发回调。可在运行时更换热键。
/// 关闭主窗口是「隐藏」而非销毁,HWND 仍在,因此隐藏后热键依然有效。
/// </summary>
public sealed class HotKeyManager : IDisposable
{
    private const int WM_HOTKEY = 0x0312;
    private const int HotKeyId = 0x4C42;      // 任意固定 id(本进程内唯一即可)
    private const uint MOD_NOREPEAT = 0x4000; // 按住不重复触发

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    private readonly IntPtr _hwnd;
    private readonly HwndSource _source;
    private readonly Action _onPressed;
    private bool _registered;

    public HotKeyManager(IntPtr hwnd, Action onPressed)
    {
        _hwnd = hwnd;
        _onPressed = onPressed;
        _source = HwndSource.FromHwnd(hwnd) ?? throw new InvalidOperationException("无法获取窗口 HwndSource");
        _source.AddHook(WndProc);
    }

    /// <summary>用给定修饰键 + 虚拟键注册(先注销旧的)。mods 与 vk 任一为 0 视为「禁用」。返回是否成功注册。</summary>
    public bool Apply(uint mods, uint vk)
    {
        if (_registered)
        {
            UnregisterHotKey(_hwnd, HotKeyId);
            _registered = false;
        }
        if (vk == 0) return true;   // 禁用:不注册(允许无修饰键的纯键,但 vk=0 表示无)
        _registered = RegisterHotKey(_hwnd, HotKeyId, mods | MOD_NOREPEAT, vk);
        return _registered;
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_HOTKEY && wParam.ToInt32() == HotKeyId)
        {
            _onPressed();
            handled = true;
        }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        if (_registered) UnregisterHotKey(_hwnd, HotKeyId);
        _source.RemoveHook(WndProc);
    }
}
