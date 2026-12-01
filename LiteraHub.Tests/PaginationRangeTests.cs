using LiteraHub.Core.Models;
using Xunit;

namespace LiteraHub.Tests;

public sealed class PaginationRangeTests
{
    [Theory]
    [InlineData(0, 1, 10, 0, 0)]
    [InlineData(25, 1, 10, 1, 10)]
    [InlineData(25, 3, 10, 21, 25)]
    [InlineData(25, 99, 10, 21, 25)]
    [InlineData(25, 0, 10, 1, 10)]
    [InlineData(100, 2, 50, 51, 100)]
    public void RangeIsBoundedByActualRecords(int total, int page, int size, int first, int last)
    {
        var range = PaginationRange.Calculate(total, page, size);
        Assert.Equal((long)first, range.First);
        Assert.Equal((long)last, range.Last);
        Assert.Equal((long)total, range.Total);
        Assert.Equal($"Showing {first}–{last} of {total}", range.DisplayText);
    }

    [Fact]
    public void LargeTotalsDoNotOverflow()
    {
        var range = PaginationRange.Calculate(long.MaxValue, int.MaxValue, int.MaxValue);
        Assert.Equal((long)(int.MaxValue - 1) * int.MaxValue + 1, range.First);
        Assert.Equal((long)int.MaxValue * int.MaxValue, range.Last);
    }
}
