using LiteraHub.Core.Models;
using LiteraHub.Core.Security;
using Xunit;

namespace LiteraHub.Tests;

public sealed class FinePolicyTests
{
    [Theory]
    [InlineData(-1, 0, 250, 1000, 0, 0)]
    [InlineData(0, 0, 250, 1000, 0, 0)]
    [InlineData(2, 2, 250, 1000, 0, 0)]
    [InlineData(5, 1, 250, 800, 4, 800)]
    [InlineData(2, 0, 125, 1000, 2, 250)]
    [InlineData(5, 0, 250, 0, 5, 0)]
    public void UsesCivilDaysGraceRateAndCap(int lateDays,int grace,int rateCents,int capCents,int expectedDays,int expectedCents)
    {
        var due=new DateTime(2026,11,29);
        var result=FinePolicy.Calculate(new(rateCents/100m,grace,capCents/100m),due,due.AddDays(lateDays));
        Assert.Equal(expectedDays,result.ChargeableDays);
        Assert.Equal(expectedCents/100m,result.Amount);
    }
    [Theory]
    [InlineData("-1","0","10")]
    [InlineData("1.001","0","10")]
    [InlineData("1","-1","10")]
    [InlineData("1","0","10000001")]
    [InlineData(null,"0","10")]
    public void InvalidPolicyFailsClosed(string? rate,string? grace,string? cap) =>
        Assert.Throws<InvalidOperationException>(()=>FinePolicy.Parse(rate,grace,cap));
    [Fact]
    public void DefaultsDoNotChargeAndRestrictionIsExplicit()
    {
        var policy=FinePolicy.Parse("0","0","0");
        Assert.Equal(0m,FinePolicy.Calculate(policy,new DateTime(2026,1,1),new DateTime(2026,11,29)).Amount);
        Assert.False(FinePolicy.ParseBlock("0")); Assert.True(FinePolicy.ParseBlock("1"));
        Assert.Throws<InvalidOperationException>(()=>FinePolicy.ParseBlock("yes"));
    }
    [Fact]
    public void LedgerRequiresPositiveCentAmountOperationAndReason()
    {
        var input=new FineEntryInput(1,Guid.NewGuid(),FineEntryKind.Payment,2.50m," receipt 001 ");
        Assert.Equal("receipt 001",FinePolicy.ValidateEntry(input));
        Assert.Throws<ArgumentException>(()=>FinePolicy.ValidateEntry(input with { OperationId=Guid.Empty }));
        Assert.Throws<ArgumentException>(()=>FinePolicy.ValidateEntry(input with { Amount=0m }));
        Assert.Throws<ArgumentException>(()=>FinePolicy.ValidateEntry(input with { Amount=1.001m }));
        Assert.Throws<ArgumentException>(()=>FinePolicy.ValidateEntry(input with { Reason=" " }));
        Assert.Throws<ArgumentException>(()=>FinePolicy.ValidateEntry(input with { Kind=(FineEntryKind)999 }));
    }
}
