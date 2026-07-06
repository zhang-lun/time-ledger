using TimeLedger.Core.Data;

namespace TimeLedger.App;

/// <summary>
/// 显示/隐藏全局热键的控制器(DI 单例):负责读写设置、绑定窗口、运行时更换热键。
/// App 在拿到主窗口 HWND 后调用 <see cref="Attach"/>;配置页改动时调用 <see cref="Set"/>。
/// mods 采用 RegisterHotKey 的位:ALT=1, CTRL=2, SHIFT=4, WIN=8。vk 为虚拟键码;vk=0 表示禁用。
/// </summary>
public sealed class HotKeyController : IDisposable
{
    // 默认:Win + `(VK_OEM_3 = 0xC0)。
    public const uint ModWin = 0x8, ModCtrl = 0x2, ModAlt = 0x1, ModShift = 0x4;
    private const uint DefaultMods = ModWin;
    private const uint DefaultVk = 0xC0;
    private const string SettingKey = "toggle_hotkey";

    private readonly TrackingRepository _repo;
    private HotKeyManager? _manager;

    public HotKeyController(TrackingRepository repo)
    {
        _repo = repo;
        (Mods, Vk) = Load();
    }

    public uint Mods { get; private set; }
    public uint Vk { get; private set; }

    /// <summary>绑定到窗口 HWND,并按当前设置注册热键。启动时调用一次。</summary>
    public void Attach(IntPtr hwnd, Action onToggle)
    {
        _manager = new HotKeyManager(hwnd, onToggle);
        _manager.Apply(Mods, Vk);
    }

    /// <summary>更换热键:持久化并立即重新注册。vk=0 表示禁用。</summary>
    public void Set(uint mods, uint vk)
    {
        Mods = mods;
        Vk = vk;
        _repo.SetSetting(SettingKey, $"{mods}:{vk}");
        _manager?.Apply(mods, vk);
    }

    private (uint Mods, uint Vk) Load()
    {
        var raw = _repo.GetSetting(SettingKey);
        if (!string.IsNullOrWhiteSpace(raw))
        {
            var parts = raw.Split(':');
            if (parts.Length == 2 && uint.TryParse(parts[0], out var m) && uint.TryParse(parts[1], out var v))
                return (m, v);
        }
        return (DefaultMods, DefaultVk);
    }

    public void Dispose() => _manager?.Dispose();
}
