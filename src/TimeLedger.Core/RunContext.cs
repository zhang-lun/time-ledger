namespace TimeLedger.Core;

/// <summary>
/// 本次运行上下文:记录采集启动的时间戳,作为"本次使用"的分组标记。
/// 同进程内由采集端(写)与展示端(读)共享同一实例。
/// </summary>
public sealed class RunContext
{
    /// <summary>本次运行开始时间(Unix 秒),用作 usage_session.run_start。</summary>
    public long RunStartTs { get; } = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
}
