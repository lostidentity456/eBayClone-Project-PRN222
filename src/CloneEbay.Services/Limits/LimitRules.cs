namespace CloneEbay.Services.Limits;

/// <summary>One step of the selling limits. Null limits = no limit.</summary>
public record LimitTier(string Name, int? Items, decimal? Value, int MinAccountDays, int MinDeliveredOrders);

public class LimitOptions
{
    public List<LimitTier> Tiers { get; set; } =
    [
        new("New seller", 10, 500m, 0, 0),
        new("Growing", 25, 2000m, 30, 3),
        new("Established", 100, 10000m, 60, 10),
        new("No limits", null, null, 90, 20),
    ];
    /// <summary>Lowest positive feedback percent to move above the first tier (null = no feedback yet is OK).</summary>
    public decimal MinPositivePercent { get; set; } = 95m;
    /// <summary>"Buy it now" on an auction needs this feedback score (or the Established tier).</summary>
    public int BuyItNowMinFeedbackScore { get; set; } = 10;
    /// <summary>A seller can send a limit request only after this number of days.</summary>
    public int RequestMinAccountDays { get; set; } = 14;
    /// <summary>After a rejected request, wait this number of days.</summary>
    public int RequestCooldownDays { get; set; } = 30;
}

/// <summary>What the seller uses this month: active listings now, plus items sold this calendar month.</summary>
public record LimitUsage(int Items, decimal Value)
{
    public static readonly LimitUsage Zero = new(0, 0);
    public LimitUsage Add(int items, decimal value) => new(Items + items, Value + value);
}

public record SellerLimits(int TierIndex, LimitTier Tier, int? Items, decimal? Value, bool FromRequest, string? CapReason)
{
    public bool Unlimited => Items == null && Value == null;
}

/// <summary>
/// eBay-style selling limits for new sellers, with no database, so that unit tests can check them.
/// </summary>
public static class LimitRules
{
    /// <summary>
    /// The tier from account age and delivered orders. Problems hold the seller back:
    /// below standard = first tier; any case decided against the seller, or low feedback = at most the second tier.
    /// </summary>
    public static (int Index, string? CapReason) TierIndex(int accountDays, int delivered, int defects, decimal? positivePercent,
        bool belowStandard, LimitOptions o)
    {
        var index = 0;
        for (var i = 0; i < o.Tiers.Count; i++)
            if (accountDays >= o.Tiers[i].MinAccountDays && delivered >= o.Tiers[i].MinDeliveredOrders) index = i;
        string? cap = null;
        if (belowStandard && index > 0) { index = 0; cap = "Your seller level is below standard."; }
        else if (defects > 0 && index > 1) { index = 1; cap = "CloneEbay decided a case against you in the last 12 months."; }
        else if (positivePercent != null && positivePercent < o.MinPositivePercent && index > 1)
        { index = 1; cap = $"Your positive feedback is below {o.MinPositivePercent}%."; }
        return (index, cap);
    }

    /// <summary>The higher of the tier and an approved request, for each of the two limits.</summary>
    public static SellerLimits Limits(int tierIndex, string? capReason, int? approvedItems, decimal? approvedValue, LimitOptions o)
    {
        var tier = o.Tiers[tierIndex];
        if (tier.Items == null && tier.Value == null) return new SellerLimits(tierIndex, tier, null, null, false, capReason);
        var items = Max(tier.Items, approvedItems);
        var value = Max(tier.Value, approvedValue);
        var fromRequest = (approvedItems ?? 0) > (tier.Items ?? 0) || (approvedValue ?? 0) > (tier.Value ?? 0);
        return new SellerLimits(tierIndex, tier, items, value, fromRequest, capReason);
    }

    private static int? Max(int? a, int? b) => a == null || b == null ? a ?? b : Math.Max(a.Value, b.Value);
    private static decimal? Max(decimal? a, decimal? b) => a == null || b == null ? a ?? b : Math.Max(a.Value, b.Value);

    /// <summary>The value of a listing for the limit: price × stock; an auction counts its "Buy it now" price, else its start price.</summary>
    public static decimal ListingValue(bool isAuction, decimal price, int quantity, decimal? buyItNow) =>
        isAuction ? Math.Max(price, buyItNow ?? 0) : price * Math.Max(0, quantity);

    public static int ListingItems(bool isAuction, int quantity) => isAuction ? 1 : Math.Max(0, quantity);

    /// <summary>Error text when the new usage goes over a limit, or null.</summary>
    public static string? Check(LimitUsage after, SellerLimits limits)
    {
        if (limits.Items != null && after.Items > limits.Items)
            return $"Selling limit: you can have {limits.Items} items this month (active listings + items sold). " +
                   $"This change makes {after.Items}. Lower the quantity, end a listing, or ask for a higher limit.";
        if (limits.Value != null && after.Value > limits.Value)
            return $"Selling limit: you can list ${limits.Value:N0} this month (active listings + items sold). " +
                   $"This change makes ${after.Value:N2}. Lower the price or quantity, or ask for a higher limit.";
        return null;
    }

    public static string? CanUseBuyItNow(int feedbackScore, int tierIndex, LimitOptions o) =>
        feedbackScore >= o.BuyItNowMinFeedbackScore || tierIndex >= 2 ? null
            : $"\"Buy it now\" on an auction needs a feedback score of {o.BuyItNowMinFeedbackScore} (you have {feedbackScore}). Use a fixed price listing instead.";

    public static string? CanRequest(int accountDays, bool unlimited, bool hasPending, DateTime? lastRejectedAt, DateTime now, LimitOptions o)
    {
        if (unlimited) return "You have no selling limits.";
        if (hasPending) return "You already sent a request. We answer in 2 business days.";
        if (accountDays < o.RequestMinAccountDays) return $"You can ask for higher limits when your account is {o.RequestMinAccountDays} days old.";
        if (lastRejectedAt != null && lastRejectedAt > now.AddDays(-o.RequestCooldownDays))
            return $"Your last request was rejected. You can ask again after {lastRejectedAt.Value.AddDays(o.RequestCooldownDays):dd/MM/yyyy}.";
        return null;
    }

    public static string? ValidateRequest(int items, decimal value, SellerLimits current, string? reason)
    {
        if (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length < 20) return "Tell us why you need more (at least 20 characters).";
        if (items <= (current.Items ?? 0) && value <= (current.Value ?? 0)) return "Ask for more items or a higher value than your limits now.";
        if (items > 10000 || value > 1_000_000) return "Ask for at most 10,000 items and $1,000,000.";
        return null;
    }
}
