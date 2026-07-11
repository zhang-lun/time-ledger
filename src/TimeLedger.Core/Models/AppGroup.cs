namespace TimeLedger.Core.Models;

/// <summary>一个自定义分组(应用可分属多个分组)。ParentId 为空表示顶层分组,否则为子分组。
/// <see cref="MemberCount"/> 为该分组直接成员中的关注应用数(不含子分组)。
/// <see cref="IconPng"/> 为自定义图标 PNG(可空,空则回退文件夹图标)。</summary>
public sealed record AppGroup(long Id, string Name, string? Color, int SortOrder, long? ParentId, int MemberCount, byte[]? IconPng);
