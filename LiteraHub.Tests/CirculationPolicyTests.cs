using LiteraHub.Core.Models;
using LiteraHub.Core.Security;
using Xunit;

namespace LiteraHub.Tests;

public sealed class CirculationPolicyTests
{
    [Theory]
    [InlineData(-1, false, LoanStatus.Overdue)]
    [InlineData(0, false, LoanStatus.DueToday)]
    [InlineData(1, false, LoanStatus.Borrowed)]
    [InlineData(-1, true, LoanStatus.Returned)]
    [InlineData(0, true, LoanStatus.Returned)]
    public void StatusIsDerived(int dueOffset, bool returned, LoanStatus expected)
    {
        var today = new DateTime(2026, 11, 29);
        Assert.Equal(expected, CirculationPolicy.Status(today.AddDays(dueOffset), returned ? today : null, today));
    }
    [Fact]
    public void LocalDayChangesAtPhilippineMidnight()
    {
        Assert.Equal(new DateTime(2026, 11, 29), CirculationPolicy.LocalDate(new DateTimeOffset(2026, 11, 28, 16, 0, 0, TimeSpan.Zero)));
    }
    [Theory]
    [InlineData(null)]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("abc")]
    [InlineData("366")]
    public void InvalidSettingsFailClosed(string? value) => Assert.Throws<InvalidOperationException>(() => CirculationPolicy.ReadPositiveSetting(value, "LoanDays", 365));
    [Fact]
    public void ValidSettingIsRead() => Assert.Equal(7, CirculationPolicy.ReadPositiveSetting("7", "LoanDays", 365));
    [Fact]
    public void RemarksAreTrimmedAndLimited()
    {
        Assert.Null(CirculationPolicy.ValidateRemarks("  "));
        Assert.Equal("Good", CirculationPolicy.ValidateRemarks(" Good "));
        Assert.Throws<ArgumentException>(() => CirculationPolicy.ValidateRemarks(new string('x', 501)));
    }
    [Theory]
    [InlineData(0, 25)]
    [InlineData(1, 0)]
    [InlineData(1, 101)]
    [InlineData(int.MaxValue, 100)]
    public void InvalidPaginationRejected(int page, int size) => Assert.Throws<ArgumentOutOfRangeException>(() => CirculationPolicy.ValidateQuery(new(Page: page, PageSize: size)));
    [Fact]
    public void InvalidSortRejected() => Assert.Throws<ArgumentException>(() => CirculationPolicy.ValidateQuery(new(Sort: (LoanSort)999)));
}
