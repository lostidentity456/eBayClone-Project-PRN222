using CloneEbay.Services.Limits;

namespace CloneEbay.Tests;

public class LimitRulesTests
{
    private static readonly LimitOptions O = new();
    private static readonly DateTime Now = new(2026, 12, 15, 10, 0, 0);

    [Theory]
    [InlineData(5, 0, 0)]      // brand new
    [InlineData(40, 2, 0)]     // old enough, too few sales
    [InlineData(40, 5, 1)]     // Growing
    [InlineData(70, 15, 2)]    // Established
    [InlineData(200, 25, 3)]   // No limits
    public void Tier_from_age_and_delivered_orders(int days, int delivered, int expected) =>
        Assert.Equal(expected, LimitRules.TierIndex(days, delivered, 0, null, false, O).Index);

    [Fact]
    public void Problems_hold_the_seller_back()
    {
        var below = LimitRules.TierIndex(200, 80, 3, 90m, belowStandard: true, O);
        Assert.Equal(0, below.Index);
        Assert.NotNull(below.CapReason);
        Assert.Equal(1, LimitRules.TierIndex(200, 80, 1, 99m, false, O).Index);   // a case against the seller
        Assert.Equal(1, LimitRules.TierIndex(200, 80, 0, 90m, false, O).Index);   // low feedback
        Assert.Null(LimitRules.TierIndex(40, 12, 0, null, false, O).CapReason);   // no cap needed at tier 1
    }

    [Fact]
    public void Approved_request_raises_each_limit_separately()
    {
        var l = LimitRules.Limits(0, null, 50, 300m, O);   // more items, but less value than the tier
        Assert.Equal(50, l.Items);
        Assert.Equal(500m, l.Value);
        Assert.True(l.FromRequest);
        Assert.True(LimitRules.Limits(3, null, 50, 300m, O).Unlimited);
        Assert.False(LimitRules.Limits(0, null, null, null, O).FromRequest);
    }

    [Fact]
    public void Listing_value_and_items()
    {
        Assert.Equal(75m, LimitRules.ListingValue(false, 25m, 3, null));
        Assert.Equal(120m, LimitRules.ListingValue(true, 50m, 1, 120m));
        Assert.Equal(50m, LimitRules.ListingValue(true, 50m, 1, null));
        Assert.Equal(1, LimitRules.ListingItems(true, 5));
        Assert.Equal(0, LimitRules.ListingItems(false, -2));
    }

    [Fact]
    public void Check_reports_the_limit_that_is_passed()
    {
        var l = LimitRules.Limits(0, null, null, null, O);  // 10 items, $500
        Assert.Null(LimitRules.Check(new LimitUsage(10, 500m), l));
        Assert.Contains("10 items", LimitRules.Check(new LimitUsage(11, 100m), l));
        Assert.Contains("$500", LimitRules.Check(new LimitUsage(5, 500.01m), l));
        Assert.Null(LimitRules.Check(new LimitUsage(999, 99999m), LimitRules.Limits(3, null, null, null, O)));
    }

    [Fact]
    public void BuyItNow_needs_feedback_or_established_level()
    {
        Assert.NotNull(LimitRules.CanUseBuyItNow(9, 1, O));
        Assert.Null(LimitRules.CanUseBuyItNow(10, 0, O));
        Assert.Null(LimitRules.CanUseBuyItNow(0, 2, O));
    }

    [Fact]
    public void Requests_have_rules()
    {
        Assert.NotNull(LimitRules.CanRequest(10, false, false, null, Now, O));             // account too young
        Assert.NotNull(LimitRules.CanRequest(30, false, true, null, Now, O));              // already pending
        Assert.NotNull(LimitRules.CanRequest(30, false, false, Now.AddDays(-5), Now, O));  // rejected recently
        Assert.Null(LimitRules.CanRequest(30, false, false, Now.AddDays(-40), Now, O));
        Assert.NotNull(LimitRules.CanRequest(30, true, false, null, Now, O));              // no limits

        var l = LimitRules.Limits(0, null, null, null, O);
        Assert.NotNull(LimitRules.ValidateRequest(20, 1000m, l, "too short"));
        Assert.NotNull(LimitRules.ValidateRequest(10, 500m, l, "I sell handmade goods from my own workshop."));
        Assert.Null(LimitRules.ValidateRequest(20, 500m, l, "I sell handmade goods from my own workshop."));
    }
}
