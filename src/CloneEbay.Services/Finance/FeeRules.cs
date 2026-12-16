using CloneEbay.Data.Entities;

namespace CloneEbay.Services.Finance;

public class FeeOptions
{
    /// <summary>Final value fee in percent, by category name (eBay style). Other categories use <see cref="DefaultRate"/>.</summary>
    public Dictionary<string, decimal> CategoryRates { get; set; } = new()
    {
        ["Electronics"] = 9.0m,
        ["Fashion"] = 15.0m,
        ["Books"] = 15.3m,
        ["Motors Parts"] = 12.35m,
    };
    public decimal DefaultRate { get; set; } = 13.6m;
    /// <summary>The part of a sale above this amount pays only <see cref="HighValueRate"/>.</summary>
    public decimal HighValueThreshold { get; set; } = 7500m;
    public decimal HighValueRate { get; set; } = 2.35m;
    /// <summary>Fixed fee for each order: small orders pay less.</summary>
    public decimal PerOrderFeeSmall { get; set; } = 0.30m;
    public decimal PerOrderFeeLarge { get; set; } = 0.40m;
    public decimal PerOrderFeeLimit { get; set; } = 10m;

    /// <summary>Below standard sellers pay this number of percentage points more.</summary>
    public decimal BelowStandardExtraPoints { get; set; } = 6m;
    /// <summary>Top rated sellers get this percent off the final value fee.</summary>
    public decimal TopRatedDiscountPercent { get; set; } = 10m;
    public int BelowStandardMinDefects { get; set; } = 2;
    public decimal BelowStandardDefectRatePercent { get; set; } = 2m;
    public int TopRatedMinTransactions { get; set; } = 100;
    public decimal TopRatedMinSales { get; set; } = 1000m;
    public decimal TopRatedMinPositivePercent { get; set; } = 98m;

    public int FreeListingsPerMonth { get; set; } = 250;
    public decimal InsertionFee { get; set; } = 0.35m;

    /// <summary>A seller is "new" when the account is younger than this, or has fewer completed sales.</summary>
    public int NewSellerDays { get; set; } = 90;
    public int NewSellerMinSales { get; set; } = 25;
    /// <summary>Money of a new seller is on hold until this number of days after delivery ...</summary>
    public int HoldDaysAfterDelivery { get; set; } = 3;
    /// <summary>... but never longer than this number of days after the payment.</summary>
    public int MaxHoldDays { get; set; } = 30;

    public decimal MinPayout { get; set; } = 1m;
}

public enum SellerLevel { TopRated, AboveStandard, BelowStandard }

/// <summary>Fees for one order.</summary>
public record FeeQuote(decimal SaleTotal, decimal RatePercent, decimal FinalValueFee, decimal PerOrderFee)
{
    public decimal TotalFees => FinalValueFee + PerOrderFee;
    public decimal Net => SaleTotal - TotalFees;
}

/// <summary>One line of the ledger, for the balance calculation.</summary>
public record LedgerLine(string Type, decimal Amount, DateTime? AvailableAt, int? OrderId);

public record Balance(decimal Available, decimal OnHold)
{
    public decimal Total => Available + OnHold;
    /// <summary>The seller owes money (refunds after a payout).</summary>
    public bool Negative => Available < 0;
}

/// <summary>
/// eBay-style seller fees, holds and payouts, with no database, so that unit tests can check them.
/// </summary>
public static class FeeRules
{
    public static string LevelName(SellerLevel l) => l switch
    {
        SellerLevel.TopRated => "Top rated",
        SellerLevel.BelowStandard => "Below standard",
        _ => "Above standard",
    };

    /// <summary>
    /// Seller level from the last 12 months. Defects = cases that CloneEbay decided for the buyer.
    /// </summary>
    public static SellerLevel Level(int transactions, decimal sales, int defects, decimal? positivePercent, FeeOptions o)
    {
        var defectRate = transactions == 0 ? 0 : defects * 100m / transactions;
        if (defects >= o.BelowStandardMinDefects && defectRate > o.BelowStandardDefectRatePercent) return SellerLevel.BelowStandard;
        if (transactions >= o.TopRatedMinTransactions && sales >= o.TopRatedMinSales && defects == 0
            && (positivePercent ?? 0) >= o.TopRatedMinPositivePercent) return SellerLevel.TopRated;
        return SellerLevel.AboveStandard;
    }

    public static decimal BaseRate(string? category, FeeOptions o) =>
        category != null && o.CategoryRates.TryGetValue(category, out var r) ? r : o.DefaultRate;

    /// <summary>The rate after the seller level: below standard pays more points, top rated gets a discount.</summary>
    public static decimal EffectiveRate(string? category, SellerLevel level, FeeOptions o)
    {
        var rate = BaseRate(category, o);
        return level switch
        {
            SellerLevel.BelowStandard => rate + o.BelowStandardExtraPoints,
            SellerLevel.TopRated => Math.Round(rate * (100 - o.TopRatedDiscountPercent) / 100, 4),
            _ => rate,
        };
    }

    /// <summary>
    /// Final value fee on the total amount of the sale (items + shipping - coupon), plus a fixed fee for each order.
    /// </summary>
    public static FeeQuote Quote(decimal saleTotal, string? category, SellerLevel level, FeeOptions o)
    {
        if (saleTotal <= 0) return new FeeQuote(0, 0, 0, 0);
        var rate = EffectiveRate(category, level, o);
        var normal = Math.Min(saleTotal, o.HighValueThreshold);
        var high = Math.Max(0, saleTotal - o.HighValueThreshold);
        var fvf = Math.Round(normal * rate / 100 + high * o.HighValueRate / 100, 2, MidpointRounding.AwayFromZero);
        var perOrder = saleTotal <= o.PerOrderFeeLimit ? o.PerOrderFeeSmall : o.PerOrderFeeLarge;
        return new FeeQuote(saleTotal, rate, fvf, perOrder);
    }

    /// <summary>After a refund, the same part of the final value fee comes back. The fixed fee for each order does not.</summary>
    public static decimal FeeCredit(decimal finalValueFee, decimal saleTotal, decimal refund)
    {
        if (saleTotal <= 0 || refund <= 0) return 0;
        var part = Math.Min(1m, refund / saleTotal);
        return Math.Round(finalValueFee * part, 2, MidpointRounding.AwayFromZero);
    }

    public static bool IsNewSeller(DateTime? accountCreated, int completedSales, DateTime now, FeeOptions o) =>
        (accountCreated ?? now) > now.AddDays(-o.NewSellerDays) || completedSales < o.NewSellerMinSales;

    /// <summary>
    /// When the money of a sale can be paid out. Established sellers: at once. New sellers: some days after delivery,
    /// but at most <see cref="FeeOptions.MaxHoldDays"/> after the payment.
    /// </summary>
    public static DateTime AvailableAt(bool newSeller, DateTime paidAt, DateTime? deliveredAt, FeeOptions o)
    {
        if (!newSeller) return paidAt;
        var latest = paidAt.AddDays(o.MaxHoldDays);
        return deliveredAt == null ? latest : Min(deliveredAt.Value.AddDays(o.HoldDaysAfterDelivery), latest);
    }

    private static DateTime Min(DateTime a, DateTime b) => a < b ? a : b;

    /// <summary>
    /// Available = everything except sales that are still on hold. A sale is also on hold while its order has an
    /// open return or case. Fees, refunds and payouts always count at once.
    /// </summary>
    public static Balance Balance(IEnumerable<LedgerLine> lines, ISet<int> ordersWithOpenCase, DateTime now)
    {
        decimal available = 0, hold = 0;
        foreach (var l in lines)
        {
            var held = l.Type == LedgerTypes.Sale
                       && (l.AvailableAt == null || l.AvailableAt > now || (l.OrderId != null && ordersWithOpenCase.Contains(l.OrderId.Value)));
            if (held) hold += l.Amount; else available += l.Amount;
        }
        return new Balance(available, hold);
    }

    /// <summary>Daily payouts: once a day. Weekly payouts: on Tuesday.</summary>
    public static bool PayoutDue(string schedule, DateTime? lastPayout, DateTime now)
    {
        if (lastPayout != null && lastPayout.Value.Date >= now.Date) return false;
        return schedule != "weekly" || now.DayOfWeek == DayOfWeek.Tuesday;
    }

    public static DateTime NextPayoutDate(string schedule, DateTime? lastPayout, DateTime now)
    {
        var d = now.Date;
        for (var i = 0; i < 8; i++, d = d.AddDays(1))
            if (PayoutDue(schedule, lastPayout, d.AddHours(12))) return d;
        return d;
    }

    /// <summary>
    /// Listings that pay an insertion fee: in each calendar month, the first free listings cost nothing.
    /// </summary>
    public static HashSet<int> ChargedListings(IEnumerable<(int ProductId, DateTime CreatedAt)> listings, FeeOptions o) =>
        listings.GroupBy(l => (l.CreatedAt.Year, l.CreatedAt.Month))
            .SelectMany(g => g.OrderBy(l => l.CreatedAt).ThenBy(l => l.ProductId).Skip(o.FreeListingsPerMonth))
            .Select(l => l.ProductId).ToHashSet();
}
