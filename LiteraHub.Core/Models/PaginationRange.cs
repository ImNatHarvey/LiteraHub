namespace LiteraHub.Core.Models;

/// <summary>Display range for client-side or server-side paged results.</summary>
public readonly record struct PaginationRange(long First, long Last, long Total)
{
    public string DisplayText => $"Showing {First}–{Last} of {Total}";

    public static PaginationRange Calculate(long total, int page, int pageSize)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(total);
        ArgumentOutOfRangeException.ThrowIfLessThan(pageSize, 1);
        if (total == 0) return new(0, 0, 0);
        long lastPage = 1 + (total - 1) / pageSize;
        long current = Math.Clamp((long)page, 1, lastPage);
        long offset = (current - 1) * pageSize;
        return new(offset + 1, offset + Math.Min((long)pageSize, total - offset), total);
    }
}
