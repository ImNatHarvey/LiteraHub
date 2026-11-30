using LiteraHub.Core.Security;
using Xunit;

namespace LiteraHub.Tests;

public sealed class LibraryPolicyTests
{
    internal static Dictionary<string, string> Valid() => new()
    {
        ["LoanDays"] = "7",
        ["MaxActiveLoans"] = "3",
        ["ConditionalLendingEnabled"] = "0",
        ["RequestPendingDays"] = "7",
        ["ReservationPickupHours"] = "48",
        ["MaxRenewals"] = "1",
        ["RenewalDays"] = "7",
        ["AutoAllocateReservations"] = "0",
        ["FineDailyRate"] = "2.50",
        ["FineGraceDays"] = "1",
        ["FineCap"] = "50",
        ["FineBlockOutstanding"] = "1",
        ["BlockOverdueBorrowing"] = "1"
    };
    [Fact]
    public void ValidPolicyNormalizesMoneyAndPreservesKeys()
    {
        var result = LibraryPolicy.Validate(Valid());
        Assert.Equal(13, result.Count); Assert.Equal("50.00", result["FineCap"]);
        Assert.Equal("2.50", result["FineDailyRate"]);
    }
    [Theory]
    [InlineData("LoanDays", "0")]
    [InlineData("MaxActiveLoans", "1001")]
    [InlineData("RequestPendingDays", "366")]
    [InlineData("ReservationPickupHours", "721")]
    [InlineData("MaxRenewals", "0")]
    [InlineData("RenewalDays", "366")]
    [InlineData("FineDailyRate", "1.001")]
    [InlineData("FineGraceDays", "-1")]
    [InlineData("FineCap", "10000001")]
    public void InvalidRangesAreRejected(string key, string value)
    {
        var input = Valid(); input[key] = value;
        Assert.Throws<InvalidOperationException>(() => LibraryPolicy.Validate(input));
    }
    [Theory]
    [InlineData("AutoAllocateReservations")]
    [InlineData("ConditionalLendingEnabled")]
    [InlineData("FineBlockOutstanding")]
    [InlineData("BlockOverdueBorrowing")]
    public void InvalidTogglesAreRejected(string key)
    {
        var input = Valid(); input[key] = "2";
        Assert.Throws<ArgumentException>(() => LibraryPolicy.Validate(input));
    }
    [Theory]
    [InlineData("0", false)]
    [InlineData("1", true)]
    public void OverdueRestrictionParsesValidValues(string value, bool expected) =>
        Assert.Equal(expected, LibraryPolicy.ParseOverdueBlock(value));

    [Theory]
    [InlineData(null)]
    [InlineData("2")]
    public void OverdueRestrictionFailsClosedForInvalidValues(string? value) =>
        Assert.Throws<InvalidOperationException>(() => LibraryPolicy.ParseOverdueBlock(value));

    [Fact]
    public void UnexpectedKeysAreRejected()
    {
        var input = Valid(); input.Remove("LoanDays"); input["Unknown"] = "7";
        Assert.Throws<ArgumentException>(() => LibraryPolicy.Validate(input));
    }
}
