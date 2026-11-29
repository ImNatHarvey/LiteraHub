using LiteraHub.Core.Models;
using Xunit;

namespace LiteraHub.Tests;

public sealed class InventoryReconciliationTests
{
    [Theory]
    [InlineData(3, 2, 0, 0, true, 2, 1)]
    [InlineData(5, 2, 1, 1, true, 2, 1)]
    [InlineData(1, 1, 0, 0, false, 0, 1)]
    [InlineData(0, 0, 0, 0, true, 0, 0)]
    [InlineData(3, 0, 2, 1, false, 0, 0)]
    public void PreservesCountsWithoutInventingDamage(int total, int available, int borrowed,
        int reserved, bool lendable, int expectedStandard, int expectedUnknown)
    {
        var result = InventoryReconciliation.Create(total, available, borrowed, reserved, lendable);
        Assert.Equal(expectedStandard, result.StandardAvailable);
        Assert.Equal(expectedUnknown, result.UnassessedUnavailable);
        Assert.Equal(total, result.StandardAvailable + result.UnassessedUnavailable + result.Borrowed + result.Reserved);
        Assert.Equal(available, result.StoredAvailable);
    }

    [Theory]
    [InlineData(2, 2, 1, 0)]
    [InlineData(2, 1, 1, 1)]
    [InlineData(int.MaxValue, int.MaxValue, 1, 0)]
    public void RejectsOvercommittedInventory(int total, int available, int borrowed, int reserved) =>
        Assert.Throws<InvalidOperationException>(() => InventoryReconciliation.Create(total, available, borrowed, reserved, true));

    [Fact]
    public void RejectsNegativeCounts() => Assert.Throws<ArgumentOutOfRangeException>(
        () => InventoryReconciliation.Create(1, -1, 0, 0, true));
}
