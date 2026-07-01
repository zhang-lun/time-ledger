namespace TimeLedger.Core.Models;

/// <summary>关注应用的附件:一个额外的文件路径(便于从应用快速打开相关文件)。</summary>
public sealed record Attachment(long Id, long AppId, string Name, string Path);
