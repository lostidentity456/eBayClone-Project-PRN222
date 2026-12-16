using CloneEbay.Data.Entities;

namespace CloneEbay.Services.Orders;

public record PricedLine(int ProductId, string Title, string Image, int SellerId, string SellerName,
    int Quantity, decimal UnitPrice, int Stock)
{
    public decimal LineTotal => UnitPrice * Quantity;
}

public record SellerGroupTotal(int SellerId, string SellerName, List<PricedLine> Lines, decimal Subtotal,
    decimal ShippingFee, decimal Discount, string? CouponCode)
{
    public decimal Total => Math.Max(0, Subtotal - Discount + ShippingFee);
}

/// <summary>
/// Pure price logic (no database), so it is easy to unit test.
/// </summary>
public static class Pricing
{
    public const decimal FreeShippingFrom = 100m;

    private static readonly string[] VietnamNames = ["vietnam", "viet nam", "vn"];
    private static readonly string[] MajorCities =
        ["ha noi", "hanoi", "ho chi minh", "hcm", "tp hcm", "ho chi minh city", "da nang", "danang"];
    private static readonly string[] AsiaCountries =
        ["thailand", "laos", "cambodia", "singapore", "malaysia", "japan", "korea", "south korea", "china",
         "taiwan", "philippines", "indonesia"];

    /// <summary>
    /// Simulated shipping-fee zones:
    /// big Vietnamese cities $2, rest of Vietnam $3.5, Asia $8, the rest of the world $15.
    /// Orders from $100 ship free.
    /// </summary>
    public static decimal ShippingFee(Address? address, decimal subtotal)
    {
        if (subtotal <= 0) return 0;
        if (subtotal >= FreeShippingFrom) return 0;
        return Zone(address) switch
        {
            "city" => 2.00m,
            "domestic" => 3.50m,
            "asia" => 8.00m,
            _ => 15.00m,
        };
    }

    public static string Zone(Address? address)
    {
        var country = Normalize(address?.Country);
        var city = Normalize(address?.City);
        if (country.Length == 0 || VietnamNames.Contains(country))
            return MajorCities.Contains(city) ? "city" : "domestic";
        return AsiaCountries.Contains(country) ? "asia" : "world";
    }

    /// <summary>Delivery days for the simulated carrier.</summary>
    public static int DeliveryDays(Address? address) => Zone(address) switch
    {
        "city" => 1, "domestic" => 3, "asia" => 7, _ => 12,
    };

    public static bool CouponIsUsable(Coupon c, DateTime now) =>
        (c.StartDate == null || c.StartDate <= now) &&
        (c.EndDate == null || c.EndDate >= now) &&
        (c.MaxUsage == null || c.UsedCount < c.MaxUsage) &&
        (c.DiscountPercent ?? 0) > 0;

    /// <summary>Lines of one seller group that the coupon gives a discount on.</summary>
    public static IEnumerable<PricedLine> CouponLines(Coupon c, IEnumerable<PricedLine> lines) =>
        lines.Where(l =>
            (c.ProductId == null || c.ProductId == l.ProductId) &&
            (c.SellerId == null || c.SellerId == l.SellerId));

    public static decimal Discount(Coupon? c, IEnumerable<PricedLine> lines, DateTime now)
    {
        if (c == null || !CouponIsUsable(c, now)) return 0;
        var basis = CouponLines(c, lines).Sum(l => l.LineTotal);
        return Math.Round(basis * (c.DiscountPercent ?? 0) / 100m, 2, MidpointRounding.AwayFromZero);
    }

    public static List<SellerGroupTotal> Calculate(IEnumerable<PricedLine> lines, Address? address, Coupon? coupon,
        DateTime now)
    {
        return lines.GroupBy(l => (l.SellerId, l.SellerName)).Select(g =>
        {
            var list = g.ToList();
            var subtotal = list.Sum(l => l.LineTotal);
            var discount = Discount(coupon, list, now);
            return new SellerGroupTotal(g.Key.SellerId, g.Key.SellerName, list, subtotal,
                ShippingFee(address, subtotal), discount, discount > 0 ? coupon!.Code : null);
        }).ToList();
    }

    private static string Normalize(string? s) => (s ?? "").Trim().ToLowerInvariant().Replace(".", "");
}
