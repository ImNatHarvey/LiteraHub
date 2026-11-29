using LiteraHub.Core.Models;
using Xunit;

namespace LiteraHub.Tests;

public sealed class BookAvailabilityTests
{
    [Theory]
    [InlineData(true, true, 3, 3)]
    [InlineData(true, false, 3, 0)]
    [InlineData(false, true, 3, 0)]
    [InlineData(false, false, 3, 0)]
    [InlineData(true, true, 0, 0)]
    public void LendableStockDoesNotRewritePhysicalAvailability(
        bool active, bool conditionAllowsBorrowing, int available, int expected)
    {
        var book = new Book { IsActive = active, ConditionAllowsBorrowing = conditionAllowsBorrowing,
            TotalCopies = 5, AvailableCopies = available };
        Assert.Equal(expected, book.LendableCopies);
        Assert.Equal(available, book.AvailableCopies);
        Assert.Equal(5, book.TotalCopies);
    }
}
