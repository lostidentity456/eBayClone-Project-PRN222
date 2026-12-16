using CloneEbay.Data.Entities;
using CloneEbay.Services.Finance;

namespace CloneEbay.Tests;

public class FeeRulesTests
{
    private static readonly FeeOptions O = new();
    private static readonly DateTime Now = new(2026, 12, 15, 10, 0, 0); // Tuesday

    [Theory]
    [InlineData("Electronics", 100, 9.00, 0.40)]
    [InlineData("Books", 100, 15.30, 0.40)]
    [InlineData("Home & Garden", 100, 13.60, 0.40)]
    [InlineData(null, 8, 1.09, 0.30)]   // 13.6% of $8 = 1.088 → 1.09; small order fee
    public void Quote_uses_the_category_rate_and_order_fee(string? category, double total, double fvf, double perOrder)
    {
        var q = FeeRules.Quote((decimal)total, category, SellerLevel.AboveStandard, O);
        Assert.Equal(Math.Round((decimal)fvf, 2), q.FinalValueFee);
        Assert.Equal(Math.Round((decimal)perOrder, 2), q.PerOrderFee);
        Assert.Equal(q.SaleTotal - q.FinalValueFee - q.PerOrderFee, q.Net);
    }

    [Fact]
    public void High_value_part_pays_the_low_rate()
    {
        // 7,500 × 13.6% = 1,020 ; 2,500 × 2.35% = 58.75
        var q = FeeRules.Quote(10_000m, null, SellerLevel.AboveStandard, O);
        Assert.Equal(1078.75m, q.FinalValueFee);
    }

    [Fact]
    public void Seller_level_changes_the_rate()
    {
        Assert.Equal(19.6m, FeeRules.EffectiveRate("Home & Garden", SellerLevel.BelowStandard, O));
        Assert.Equal(12.24m, FeeRules.EffectiveRate("Home & Garden", SellerLevel.TopRated, O));
        Assert.Equal(13.6m, FeeRules.EffectiveRate("Home & Garden", SellerLevel.AboveStandard, O));
    }

    [Theory]
    [InlineData(50, 1000, 2, null, SellerLevel.BelowStandard)]   // 2 defects, 4%
    [InlineData(200, 5000, 2, 99.0, SellerLevel.AboveStandard)]  // 2 defects but only 1%
    [InlineData(150, 5000, 0, 99.0, SellerLevel.TopRated)]
    [InlineData(150, 5000, 0, 95.0, SellerLevel.AboveStandard)]  // feedback too low
    [InlineData(30, 5000, 0, 100.0, SellerLevel.AboveStandard)]  // too few sales
    public void Level_from_sales_defects_and_feedback(int tx, double sales, int defects, double? positive, SellerLevel expected) =>
        Assert.Equal(expected, FeeRules.Level(tx, (decimal)sales, defects, (decimal?)positive, O));

    [Fact]
    public void Fee_credit_is_proportional_and_capped()
    {
        Assert.Equal(6.80m, FeeRules.FeeCredit(13.60m, 100m, 50m));
        Assert.Equal(13.60m, FeeRules.FeeCredit(13.60m, 100m, 150m));
        Assert.Equal(0m, FeeRules.FeeCredit(13.60m, 100m, 0m));
    }

    [Fact]
    public void New_seller_money_waits_until_after_delivery()
    {
        Assert.True(FeeRules.IsNewSeller(Now.AddDays(-30), 100, Now, O));   // young account
        Assert.True(FeeRules.IsNewSeller(Now.AddDays(-400), 5, Now, O));    // few sales
        Assert.False(FeeRules.IsNewSeller(Now.AddDays(-400), 40, Now, O));

        var paid = Now.AddDays(-5);
        Assert.Equal(paid, FeeRules.AvailableAt(false, paid, null, O));
        Assert.Equal(paid.AddDays(30), FeeRules.AvailableAt(true, paid, null, O));
        Assert.Equal(Now.AddDays(3), FeeRules.AvailableAt(true, paid, Now, O));
        Assert.Equal(paid.AddDays(30), FeeRules.AvailableAt(true, paid, paid.AddDays(29), O)); // never more than 30 days
    }

    [Fact]
    public void Balance_holds_sales_with_open_cases_but_not_fees()
    {
        var lines = new[]
        {
            new LedgerLine(LedgerTypes.Sale, 100m, Now.AddDays(-1), 1),
            new LedgerLine(LedgerTypes.FinalValueFee, -13.6m, null, 1),
            new LedgerLine(LedgerTypes.Sale, 50m, Now.AddDays(-1), 2),       // open case
            new LedgerLine(LedgerTypes.FinalValueFee, -6.8m, null, 2),
            new LedgerLine(LedgerTypes.Sale, 40m, Now.AddDays(2), 3),        // new seller hold
            new LedgerLine(LedgerTypes.Payout, -80m, null, null),
        };
        var b = FeeRules.Balance(lines, new HashSet<int> { 2 }, Now);
        Assert.Equal(100m - 13.6m - 6.8m - 80m, b.Available);
        Assert.Equal(90m, b.OnHold);
        Assert.True(b.Negative);
    }

    [Fact]
    public void Payout_schedule()
    {
        Assert.True(FeeRules.PayoutDue("daily", Now.AddDays(-1), Now));
        Assert.False(FeeRules.PayoutDue("daily", Now.AddHours(-1), Now));          // already today
        Assert.True(FeeRules.PayoutDue("weekly", Now.AddDays(-7), Now));           // Tuesday
        Assert.False(FeeRules.PayoutDue("weekly", Now.AddDays(-7), Now.AddDays(1)));
        Assert.Equal(new DateTime(2026, 12, 22), FeeRules.NextPayoutDate("weekly", Now, Now));
        Assert.Equal(new DateTime(2026, 12, 16), FeeRules.NextPayoutDate("daily", Now, Now));
    }

    [Fact]
    public void Insertion_fee_after_the_free_listings_of_each_month()
    {
        var o = new FeeOptions { FreeListingsPerMonth = 2 };
        var listings = new[]
        {
            (1, new DateTime(2026, 11, 1)), (2, new DateTime(2026, 11, 2)), (3, new DateTime(2026, 11, 3)),
            (4, new DateTime(2026, 12, 1)), (5, new DateTime(2026, 12, 2)),
        };
        Assert.Equal(new HashSet<int> { 3 }, FeeRules.ChargedListings(listings, o));
    }
}
