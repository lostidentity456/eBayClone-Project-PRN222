namespace CloneEbay.Data.Entities;

public static class Roles
{
    public const string Buyer = "buyer";
    public const string Seller = "seller";
    public const string Admin = "admin";
}

/// <summary>Admin sub-roles (stored in User.AdminLevel).</summary>
public static class AdminLevels
{
    public const string Super = "super";
    public const string Monitor = "monitor";   // users, products, reviews
    public const string Support = "support";   // disputes, returns, feedback, broadcast
}

public static class SellerStatuses
{
    public const string None = "none";
    public const string Pending = "pending";
    public const string Approved = "approved";
    public const string Rejected = "rejected";
}

public static class ProductStatuses
{
    public const string Active = "active";
    public const string Hidden = "hidden";   // hidden by seller
    public const string Banned = "banned";   // hidden by admin (violation)
}

public static class OrderStatuses
{
    public const string Pending = "Pending";         // waiting for online payment
    public const string Processing = "Processing";   // paid or COD, waiting for seller
    public const string Confirmed = "Confirmed";     // seller accepted
    public const string Shipped = "Shipped";         // handed to carrier
    public const string Delivered = "Delivered";
    public const string Failed = "Failed";           // delivery failed
    public const string Cancelled = "Cancelled";
    public const string Returned = "Returned";

    public static readonly string[] All =
        [Pending, Processing, Confirmed, Shipped, Delivered, Failed, Cancelled, Returned];
}

public static class PaymentMethods
{
    public const string PayPal = "PayPal";
    public const string Cod = "COD";
}

public static class PaymentStatuses
{
    public const string Pending = "Pending";
    public const string Completed = "Completed";
    public const string Failed = "Failed";
    public const string Refunded = "Refunded";
    public const string Cancelled = "Cancelled";
}

public static class RequestStatuses
{
    public const string Pending = "Pending";
    public const string Approved = "Approved";
    public const string Rejected = "Rejected";
}

/// <summary>Status of an "item not received" case (Dispute table).</summary>
public static class CaseStatuses
{
    public const string Open = "Open";             // waiting for the seller
    public const string Escalated = "Escalated";   // the buyer or seller asked CloneEbay (admin) to step in
    public const string Closed = "Closed";
}

/// <summary>Status of a return (ReturnRequest table).</summary>
public static class ReturnStatuses
{
    public const string Requested = "Requested";               // waiting for the seller (3 business days)
    public const string PartialOffered = "PartialOffered";     // the seller offers a partial refund, the buyer keeps the item
    public const string WaitingShipment = "WaitingShipment";   // accepted: the buyer must send the item back
    public const string Shipped = "Shipped";                   // on the way back to the seller
    public const string ItemReceived = "ItemReceived";         // back at the seller: refund in 2 business days
    public const string Escalated = "Escalated";
    public const string Closed = "Closed";

    public static readonly string[] Open = [Requested, PartialOffered, WaitingShipment, Shipped, ItemReceived, Escalated];
}

public static class ReturnReasons
{
    // The buyer changed their mind: only with the seller's return policy, the policy says who pays the return shipping.
    public const string ChangedMind = "ChangedMind";
    public const string NoLongerNeeded = "NoLongerNeeded";
    // "Not as described": always possible (money back guarantee), the seller pays the return shipping.
    public const string NotAsDescribed = "NotAsDescribed";
    public const string Damaged = "Damaged";
    public const string WrongItem = "WrongItem";
    public const string Defective = "Defective";

    public static readonly (string Code, string Text, bool NotAsDescribed)[] All =
    [
        (ChangedMind, "I changed my mind", false),
        (NoLongerNeeded, "I do not need it any more", false),
        (NotAsDescribed, "It is not as described", true),
        (Damaged, "It arrived damaged", true),
        (WrongItem, "I received the wrong item", true),
        (Defective, "It does not work", true),
    ];

    public static string Text(string code) => All.FirstOrDefault(r => r.Code == code).Text ?? code;
    public static bool IsNotAsDescribed(string code) => All.Any(r => r.Code == code && r.NotAsDescribed);
}

/// <summary>How a return or case ended.</summary>
public static class CaseOutcomes
{
    public const string Refunded = "Refunded";                       // full refund
    public const string PartialRefund = "PartialRefund";             // buyer kept the item
    public const string RefundKeepItem = "RefundKeepItem";           // full refund, no return needed
    public const string TrackingDelivered = "TrackingDelivered";     // INR: tracking shows delivery
    public const string BuyerCancelled = "BuyerCancelled";
    public const string BuyerDidNotShip = "BuyerDidNotShip";
    public const string NotEscalated = "NotEscalated";               // the buyer did not ask for help in time
    public const string DecidedForBuyer = "DecidedForBuyer";         // admin: refund from the seller
    public const string DecidedForSeller = "DecidedForSeller";       // admin: no refund

    /// <summary>Outcomes that count against the seller (eBay: "cases closed without seller resolution").</summary>
    public static bool AgainstSeller(string? outcome) => outcome == DecidedForBuyer;
}

public static class AuctionStatuses
{
    // Null in Product.AuctionStatus means "live".
    public const string Closing = "Closing";             // one server is closing it now
    public const string Sold = "Sold";                   // winner found, order made
    public const string NoBids = "NoBids";
    public const string ReserveNotMet = "ReserveNotMet";
    public const string Unpaid = "Unpaid";               // the winner did not pay in time
}

public static class OrderSources
{
    public const string Cart = "Cart";
    public const string Auction = "Auction";             // auction winner
    public const string BuyItNow = "BuyItNow";           // "Buy it now" on an auction
    public const string SecondChance = "SecondChance";   // second chance offer
}

public static class OfferStatuses
{
    public const string Pending = "Pending";
    public const string Accepted = "Accepted";
    public const string Declined = "Declined";
    public const string Expired = "Expired";
}

public static class OrderCancelReasons
{
    /// <summary>Start of the cancel reason of an auction order that the buyer did not pay. It counts as a strike.</summary>
    public const string Unpaid = "Unpaid item";
}

public static class FeedbackRoles
{
    public const string Buyer = "buyer";    // given by the buyer to the seller
    public const string Seller = "seller";  // given by the seller to the buyer
}

public static class FeedbackRatings
{
    public const int Positive = 1;
    public const int Neutral = 0;
    public const int Negative = -1;

    public static string Name(int rating) => rating switch { Positive => "Positive", Negative => "Negative", _ => "Neutral" };
}

public static class LedgerTypes
{
    public const string Sale = "Sale";                       // + order total (items + shipping - coupon)
    public const string FinalValueFee = "FinalValueFee";     // - percentage of the sale
    public const string PerOrderFee = "PerOrderFee";         // - fixed fee for each order
    public const string Refund = "Refund";                   // - money given back to the buyer
    public const string FeeCredit = "FeeCredit";             // + final value fee given back after a refund
    public const string InsertionFee = "InsertionFee";       // - listing after the free listings of the month
    public const string Payout = "Payout";                   // - money sent to the bank
    public const string Adjustment = "Adjustment";           // +/- admin correction

    public static readonly string[] Fees = [FinalValueFee, PerOrderFee, InsertionFee];
}

public static class PayoutStatuses
{
    public const string Sent = "Sent";
    public const string Failed = "Failed";
}

