namespace CloneEbay.Services.Auctions;

/// <summary>The secret maximum of one bidder.</summary>
public record BidderMax(int BidderId, decimal MaxAmount, DateTime PlacedAt);

/// <summary>A bid that the bid history shows.</summary>
public record VisibleBid(int BidderId, decimal Amount, bool IsAutomatic);

/// <summary>The state of an auction before a new bid.</summary>
/// <param name="StartPrice">Starting price set by the seller.</param>
/// <param name="ReservePrice">Hidden lowest price the seller accepts. Null = no reserve.</param>
/// <param name="Maxes">The current maximum of each bidder.</param>
/// <param name="CurrentPrice">Visible price now. Null = no bids yet.</param>
public record AuctionState(decimal StartPrice, decimal? ReservePrice, IReadOnlyList<BidderMax> Maxes, decimal? CurrentPrice);

public record BidOutcome(
    int LeaderId,
    decimal Price,
    IReadOnlyList<BidderMax> Maxes,
    IReadOnlyList<VisibleBid> NewBids,
    int? PreviousLeaderId,
    bool ReserveMet)
{
    /// <summary>True when the leader changed to somebody else, so the old leader must get an "outbid" message.</summary>
    public bool LeaderChanged => PreviousLeaderId != null && PreviousLeaderId != LeaderId;
}

/// <summary>
/// Proxy bidding, the eBay way. The pure rules, with no database, so that unit tests can check them.
/// <list type="bullet">
/// <item>A bidder gives a secret maximum. The system bids for the bidder, one increment at a time, up to that maximum.</item>
/// <item>The visible price is the second-highest maximum plus one increment, but never more than the highest maximum.</item>
/// <item>If two maximums are equal, the earlier one wins.</item>
/// <item>When the highest maximum reaches the reserve price, the price goes up to the reserve price at once.</item>
/// <item>The leader can raise the own maximum. This does not raise the price (except to meet the reserve).</item>
/// </list>
/// </summary>
public static class ProxyBidding
{
    /// <summary>The bid increment for a price level (eBay table, in US dollars).</summary>
    public static decimal Increment(decimal price) => price switch
    {
        < 1m => 0.05m,
        < 5m => 0.25m,
        < 25m => 0.50m,
        < 100m => 1m,
        < 250m => 2.50m,
        < 500m => 5m,
        < 1000m => 10m,
        < 2500m => 25m,
        < 5000m => 50m,
        _ => 100m,
    };

    /// <summary>Bidders sorted so that the leader is first.</summary>
    public static IEnumerable<BidderMax> Ranked(IEnumerable<BidderMax> maxes) =>
        maxes.OrderByDescending(m => m.MaxAmount).ThenBy(m => m.PlacedAt).ThenBy(m => m.BidderId);

    public static BidderMax? Leader(IEnumerable<BidderMax> maxes) => Ranked(maxes).FirstOrDefault();

    /// <summary>The lowest maximum that a bidder can enter now.</summary>
    public static decimal MinimumBid(AuctionState s, int bidderId)
    {
        if (s.CurrentPrice == null || s.Maxes.Count == 0) return s.StartPrice;
        var leader = Leader(s.Maxes)!;
        // The leader can only raise the own maximum.
        if (leader.BidderId == bidderId) return leader.MaxAmount + 0.01m;
        return s.CurrentPrice.Value + Increment(s.CurrentPrice.Value);
    }

    /// <summary>Visible price for a set of maximums.</summary>
    public static decimal PriceFor(decimal startPrice, decimal? reserve, IReadOnlyList<BidderMax> maxes, decimal? currentPrice)
    {
        var ranked = Ranked(maxes).ToList();
        if (ranked.Count == 0) return startPrice;
        var top = ranked[0];
        decimal price;
        if (ranked.Count == 1) price = startPrice;
        else
        {
            var second = ranked[1].MaxAmount;
            price = Math.Min(top.MaxAmount, second + Increment(second));
        }
        if (reserve != null && top.MaxAmount >= reserve && price < reserve) price = reserve.Value;
        // The price never goes down, and never goes above the leader's maximum.
        if (currentPrice != null && price < currentPrice) price = Math.Min(currentPrice.Value, top.MaxAmount);
        return Math.Max(price, startPrice);
    }

    /// <summary>
    /// Applies a new maximum bid. Returns an error text when the bid is not valid.
    /// </summary>
    public static (BidOutcome? Outcome, string? Error) Apply(AuctionState s, int bidderId, decimal maxAmount, DateTime now)
    {
        maxAmount = Math.Round(maxAmount, 2, MidpointRounding.ToZero);
        if (maxAmount <= 0) return (null, "Enter an amount greater than zero.");
        var min = MinimumBid(s, bidderId);
        var oldLeader = Leader(s.Maxes);
        if (maxAmount < min)
        {
            return (null, oldLeader?.BidderId == bidderId
                ? $"You are already the highest bidder with a maximum of ${oldLeader.MaxAmount:0.00}. To raise it, enter more than that."
                : $"Your maximum bid must be at least ${min:0.00}.");
        }

        var maxes = s.Maxes.Where(m => m.BidderId != bidderId).ToList();
        maxes.Add(new BidderMax(bidderId, maxAmount, now));

        var price = PriceFor(s.StartPrice, s.ReservePrice, maxes, s.CurrentPrice);
        var leader = Leader(maxes)!;
        var reserveMet = s.ReservePrice == null || leader.MaxAmount >= s.ReservePrice;

        var newBids = new List<VisibleBid>();
        if (oldLeader == null)
        {
            newBids.Add(new VisibleBid(bidderId, price, false));
        }
        else if (oldLeader.BidderId == bidderId)
        {
            // The leader raised the own maximum. Show a bid only when the price changed (reserve met).
            if (price != s.CurrentPrice) newBids.Add(new VisibleBid(bidderId, price, false));
        }
        else if (leader.BidderId == bidderId)
        {
            // The new bidder beat the old leader. The old leader's proxy bid went up to the old maximum.
            if (oldLeader.MaxAmount > (s.CurrentPrice ?? 0) && oldLeader.MaxAmount < price)
                newBids.Add(new VisibleBid(oldLeader.BidderId, oldLeader.MaxAmount, true));
            newBids.Add(new VisibleBid(bidderId, price, false));
        }
        else
        {
            // The old leader's maximum is higher: the system bids for the old leader at once.
            newBids.Add(new VisibleBid(bidderId, maxAmount, false));
            newBids.Add(new VisibleBid(leader.BidderId, price, true));
        }

        return (new BidOutcome(leader.BidderId, price, maxes, newBids, oldLeader?.BidderId, reserveMet), null);
    }

    /// <summary>Hides a user name in the public bid history, for example "b***1".</summary>
    public static string MaskName(string? name) =>
        string.IsNullOrEmpty(name) ? "?" : name.Length <= 2 ? name[0] + "***" : name[0] + "***" + name[^1];
}
