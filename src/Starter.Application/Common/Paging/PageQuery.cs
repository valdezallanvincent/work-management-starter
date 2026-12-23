using System.ComponentModel.DataAnnotations;

namespace Starter.Application.Common.Paging;

public enum SortDirection
{
    Ascending,
    Descending,
}

/// <summary>
/// Base for list queries. Page size is capped so a client cannot request the whole table.
/// </summary>
public abstract record PageQuery
{
    public const int MaxPageSize = 100;

    /// <summary>More than any list needs, and small enough that <see cref="Skip"/> cannot overflow.</summary>
    public const int MaxPage = 1_000_000;

    [Range(1, MaxPage)]
    public int Page { get; init; } = 1;

    [Range(1, MaxPageSize)]
    public int PageSize { get; init; } = 20;

    [StringLength(50)]
    public string? SortBy { get; init; }

    public SortDirection SortDirection { get; init; } = SortDirection.Ascending;

    [StringLength(100)]
    public string? Search { get; init; }

    public int Skip => (Page - 1) * PageSize;
}
