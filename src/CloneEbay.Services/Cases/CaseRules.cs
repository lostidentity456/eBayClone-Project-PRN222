using CloneEbay.Data.Entities;
using CloneEbay.Services.Orders;

namespace CloneEbay.Services.Cases;

public class CaseOptions
{
    /// <summary>The seller must answer a return or a case in this number of business days (eBay: 3).</summary>
    public int SellerResponseBusinessDays { get; set; } = 3;
    /// <summary>The buyer must send the item back in this number of business days after the seller accepts (eBay: 5).</summary>
    public int BuyerShipBusinessDays { get; set; } = 5;
    /// <summary>The seller must refund in this number of business days after the item is back (eBay: 2).</summary>
    public int SellerRefundBusinessDays { get; set; } = 2;
    /// <summary>Money back guarantee: "not as described" returns are possible this number of days after delivery (eBay: 30).</summary>
    public int MoneyBackDays { get; set; } = 30;
    /// <summary>An "item not received" case can be opened this number of days after the expected delivery date (eBay: 30).</summary>
    public int NotReceivedWindowDays { get; set; } = 30;
    /// <summary>The buyer can ask for help this number of days after the seller's deadline. After that the case closes.</summary>
    public int EscalateWindowDays { get; set; } = 30;
    /// <summary>Days that the seller needs to send the parcel (handling time).</summary>
    public int HandlingDays { get; set; } = 3;
    /// <summary>Simulated time for a returned parcel to reach the seller.</summary>
    public int ReturnTransitDays { get; set; } = 3;
}

/// <summary>Return policy of a seller.</summary>
public record ReturnPolicy(bool AcceptsReturns, int ReturnDays, string ReturnShippingPaidBy)
{
    public static readonly ReturnPolicy Default = new(true, 30, "buyer");

    public static ReturnPolicy From(Store? s) =>
        s == null ? Default : new ReturnPolicy(s.AcceptsReturns, s.ReturnDays, s.ReturnShippingPaidBy);

    public string Describe() => AcceptsReturns
        ? $"{ReturnDays}-day returns. {(ReturnShippingPaidBy == "seller" ? "Free return shipping." : "The buyer pays the return shipping.")}"
        : "No returns for a change of mind. Items that are not as described are always covered by the money back guarantee.";
}

/// <summary>
/// eBay money back guarantee rules for returns and "item not received" cases, with no database,
/// so that unit tests can check them.
/// </summary>
public static class CaseRules
{
    /// <summary>Adds working days (Monday to Friday). Deadlines on eBay are in business days.</summary>
    public static DateTime AddBusinessDays(DateTime start, int days)
    {
        var d = start;
        var added = 0;
        while (added < days)
        {
            d = d.AddDays(1);
            if (d.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday)) added++;
        }
        return d;
    }

    /// <summary>When the buyer got the item: delivery time, else the expected arrival, else 7 days after the order.</summary>
    public static DateTime ReceivedDate(OrderTable o, ShippingInfo? ship) =>
        o.DeliveredAt ?? ship?.EstimatedArrival ?? (o.OrderDate ?? DateTime.MinValue).AddDays(7);

    /// <summary>The latest expected delivery date. Before it, the buyer cannot say "not received".</summary>
    public static DateTime ExpectedDelivery(OrderTable o, ShippingInfo? ship, Address? address, int handlingDays) =>
        ship?.EstimatedArrival ?? (o.OrderDate ?? DateTime.MinValue).AddDays(handlingDays + Pricing.DeliveryDays(address));

    /// <summary>Money that can still go back to the buyer.</summary>
    public static decimal Refundable(OrderTable o) => Math.Max(0, (o.TotalPrice ?? 0) - o.RefundedAmount);

    /// <summary>Who pays the return shipping: the seller for "not as described", else the seller's policy.</summary>
    public static string ReturnShippingPayer(string reasonCode, ReturnPolicy policy) =>
        ReturnReasons.IsNotAsDescribed(reasonCode) ? "seller" : policy.ReturnShippingPaidBy;

    /// <summary>Checks if the buyer can start a return now. Returns an error text, or null.</summary>
    public static string? CanOpenReturn(OrderTable o, ReturnPolicy policy, string reasonCode, DateTime received, DateTime now,
        int moneyBackDays)
    {
        if (!ReturnReasons.All.Any(r => r.Code == reasonCode)) return "Choose a reason.";
        if (o.Status != OrderStatuses.Delivered) return "You can return an item only after it is delivered.";
        if (Refundable(o) <= 0) return "This order was already refunded.";
        if (ReturnReasons.IsNotAsDescribed(reasonCode))
        {
            // The money back guarantee is always there. A longer seller policy also counts.
            var days = Math.Max(moneyBackDays, policy.AcceptsReturns ? policy.ReturnDays : 0);
            return now <= received.AddDays(days) ? null
                : $"The money back guarantee ends {days} days after delivery ({received.AddDays(days):dd/MM/yyyy}).";
        }
        if (!policy.AcceptsReturns)
            return "The seller does not accept returns for a change of mind. If the item is not as described, choose that reason.";
        return now <= received.AddDays(policy.ReturnDays) ? null
            : $"The seller's {policy.ReturnDays}-day return time ended on {received.AddDays(policy.ReturnDays):dd/MM/yyyy}.";
    }

    /// <summary>Checks if the buyer can open an "item not received" case now.</summary>
    public static string? CanOpenNotReceived(OrderTable o, DateTime expected, DateTime now, int windowDays)
    {
        if (o.Status is not (OrderStatuses.Processing or OrderStatuses.Confirmed or OrderStatuses.Shipped or OrderStatuses.Delivered))
            return "You cannot open this case for this order.";
        if (Refundable(o) <= 0) return "This order was already refunded.";
        if (now <= expected)
            return $"Wait until the expected delivery date ({expected:dd/MM/yyyy}). Then you can open the case if the item did not arrive.";
        if (now > expected.AddDays(windowDays))
            return $"You can open this case only in the first {windowDays} days after the expected delivery date.";
        return null;
    }

    public static string? CheckPartialOffer(decimal amount, decimal refundable) =>
        amount <= 0 || amount >= refundable
            ? $"A partial refund must be more than $0 and less than the full amount (${refundable:0.00})." : null;

    /// <summary>
    /// The buyer can ask CloneEbay (an admin) to step in when the seller did not solve the return in time:
    /// no answer before the seller deadline, or no refund after the item came back.
    /// </summary>
    public static bool BuyerCanEscalate(ReturnRequest r, DateTime now) => r.Status switch
    {
        ReturnStatuses.Requested or ReturnStatuses.PartialOffered => r.SellerDeadline != null && now > r.SellerDeadline,
        ReturnStatuses.ItemReceived => r.SellerRefundBy != null && now > r.SellerRefundBy,
        _ => false,
    };

    /// <summary>The seller can ask for help when the returned item came back in a worse state.</summary>
    public static bool SellerCanEscalate(ReturnRequest r) => r.Status == ReturnStatuses.ItemReceived;

    public static bool BuyerCanEscalate(Dispute d, DateTime now) =>
        d.Status == CaseStatuses.Open && d.SellerDeadline != null && now > d.SellerDeadline;

    /// <summary>
    /// Suggested decision for an "item not received" case: tracking that shows delivery protects the seller,
    /// no tracking or no delivery means a refund for the buyer.
    /// </summary>
    public static (string Outcome, string Why) SuggestNotReceived(ShippingInfo? ship) =>
        ship != null && !string.IsNullOrEmpty(ship.TrackingNumber) && ship.Status == "Delivered"
            ? (CaseOutcomes.DecidedForSeller, $"Tracking {ship.TrackingNumber} shows that the parcel was delivered.")
            : (CaseOutcomes.DecidedForBuyer, ship == null || string.IsNullOrEmpty(ship.TrackingNumber)
                ? "The seller has no tracking for this parcel."
                : $"Tracking {ship.TrackingNumber} does not show a delivery (status: {ship.Status}).");
}
