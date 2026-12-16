using CloneEbay.Services.Auctions;

namespace CloneEbay.Tests;

/// <summary>Rules of proxy bidding (see ProxyBidding).</summary>
public class ProxyBiddingTests
{
    private static readonly DateTime T0 = new(2026, 6, 1, 12, 0, 0);
    private const int A = 1, B = 2, C = 3;

    /// <summary>Runs bids one after the other and returns the last outcome.</summary>
    private static BidOutcome Run(decimal start, decimal? reserve, params (int Bidder, decimal Max)[] bids)
    {
        var state = new AuctionState(start, reserve, [], null);
        BidOutcome? last = null;
        for (var i = 0; i < bids.Length; i++)
        {
            var (o, err) = ProxyBidding.Apply(state, bids[i].Bidder, bids[i].Max, T0.AddMinutes(i));
            Assert.True(o != null, err);
            last = o!;
            state = state with { Maxes = o!.Maxes, CurrentPrice = o.Price };
        }
        return last!;
    }

    [Theory]
    [InlineData(0.50, 0.05)]
    [InlineData(3, 0.25)]
    [InlineData(10, 0.50)]
    [InlineData(50, 1)]
    [InlineData(150, 2.50)]
    [InlineData(300, 5)]
    [InlineData(700, 10)]
    [InlineData(1200, 25)]
    [InlineData(3000, 50)]
    [InlineData(9000, 100)]
    public void Increment_follows_the_price_table(double price, double expected) =>
        Assert.Equal(decimal.Parse(expected.ToString(System.Globalization.CultureInfo.InvariantCulture), System.Globalization.CultureInfo.InvariantCulture), ProxyBidding.Increment((decimal)price));

    [Fact]
    public void First_bid_opens_at_the_start_price_not_at_the_maximum()
    {
        var o = Run(10, null, (A, 50));
        Assert.Equal(A, o.LeaderId);
        Assert.Equal(10m, o.Price);
        Assert.Single(o.NewBids);
    }

    [Fact]
    public void Price_is_second_maximum_plus_one_increment()
    {
        var o = Run(10, null, (A, 50), (B, 30));
        Assert.Equal(A, o.LeaderId);          // A keeps the lead
        Assert.Equal(31m, o.Price);           // 30 + 1.00
        Assert.False(o.LeaderChanged);
        // The history shows B's bid and the automatic bid for A.
        Assert.Equal([(B, 30m, false), (A, 31m, true)], o.NewBids.Select(b => (b.BidderId, b.Amount, b.IsAutomatic)));
    }

    [Fact]
    public void Higher_maximum_takes_the_lead_and_pays_one_step_more()
    {
        var o = Run(10, null, (A, 50), (B, 80));
        Assert.Equal(B, o.LeaderId);
        Assert.Equal(51m, o.Price);           // A's 50 + 1.00, not B's 80
        Assert.True(o.LeaderChanged);
        Assert.Equal(A, o.PreviousLeaderId);
    }

    [Fact]
    public void Price_never_goes_above_the_leader_maximum()
    {
        var o = Run(10, null, (A, 50), (B, 50.40m));
        Assert.Equal(B, o.LeaderId);
        Assert.Equal(50.40m, o.Price);        // 50 + 1 would be more than B's maximum
    }

    [Fact]
    public void Equal_maximums_go_to_the_earlier_bidder()
    {
        var o = Run(10, null, (A, 40), (B, 40));
        Assert.Equal(A, o.LeaderId);
        Assert.Equal(40m, o.Price);
    }

    [Fact]
    public void Bid_must_be_at_least_price_plus_increment()
    {
        var state = new AuctionState(10, null, [new BidderMax(A, 50, T0)], 20);
        // Price $20, increment $0.50: the next bid must be $20.50 or more.
        var (o, err) = ProxyBidding.Apply(state, B, 20.49m, T0.AddMinutes(1));
        Assert.Null(o);
        Assert.Contains("20.50", err);
        Assert.Equal(20.50m, ProxyBidding.MinimumBid(state, B));
    }

    [Fact]
    public void First_bid_below_start_price_is_refused()
    {
        var (o, err) = ProxyBidding.Apply(new AuctionState(10, null, [], null), A, 9.99m, T0);
        Assert.Null(o);
        Assert.NotNull(err);
    }

    [Fact]
    public void Leader_can_raise_maximum_without_raising_the_price()
    {
        var o = Run(10, null, (A, 50), (B, 30), (A, 100));
        Assert.Equal(A, o.LeaderId);
        Assert.Equal(31m, o.Price);
        Assert.Empty(o.NewBids);
        Assert.Equal(100m, o.Maxes.First(m => m.BidderId == A).MaxAmount);
    }

    [Fact]
    public void Leader_cannot_lower_maximum()
    {
        var state = new AuctionState(10, null, [new BidderMax(A, 50, T0)], 10);
        var (o, err) = ProxyBidding.Apply(state, A, 40, T0.AddMinutes(1));
        Assert.Null(o);
        Assert.Contains("already the highest bidder", err);
    }

    [Fact]
    public void Reserve_not_met_while_maximum_is_below_it()
    {
        var o = Run(10, 100, (A, 60));
        Assert.False(o.ReserveMet);
        Assert.Equal(10m, o.Price);
    }

    [Fact]
    public void Price_jumps_to_reserve_when_a_maximum_reaches_it()
    {
        var o = Run(10, 100, (A, 60), (B, 150));
        Assert.True(o.ReserveMet);
        Assert.Equal(B, o.LeaderId);
        Assert.Equal(100m, o.Price);          // 60 + 1 = 61, but the reserve is 100
    }

    [Fact]
    public void Leader_raising_maximum_over_reserve_moves_price_to_reserve()
    {
        var o = Run(10, 100, (A, 60), (A, 120));
        Assert.True(o.ReserveMet);
        Assert.Equal(100m, o.Price);
        Assert.Single(o.NewBids);
    }

    [Fact]
    public void Three_bidders_bidding_war()
    {
        var o = Run(1, null, (A, 20), (B, 25), (C, 24));
        Assert.Equal(B, o.LeaderId);
        Assert.Equal(24.50m, o.Price);        // C's 24 + 0.50
        // The price never goes down during the war.
        var prices = new List<decimal>();
        var state = new AuctionState(1, null, [], null);
        foreach (var (who, max, i) in new[] { (A, 20m, 0), (B, 25m, 1), (C, 24m, 2) })
        {
            var (x, _) = ProxyBidding.Apply(state, who, max, T0.AddMinutes(i));
            prices.Add(x!.Price);
            state = state with { Maxes = x.Maxes, CurrentPrice = x.Price };
        }
        Assert.Equal(prices.OrderBy(p => p), prices);
    }

    [Theory]
    [InlineData("buyer1", "b***1")]
    [InlineData("ab", "a***")]
    [InlineData(null, "?")]
    public void Names_are_masked_in_history(string? name, string expected) =>
        Assert.Equal(expected, ProxyBidding.MaskName(name));
}
