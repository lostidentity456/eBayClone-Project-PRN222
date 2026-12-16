using System.ComponentModel.DataAnnotations;

namespace CloneEbay.Data.Entities;

// Tables from clone_ebay_sqlserver_schema.sql. Properties marked "ext" are extra
// columns added by database/02_extensions.sql.

public class User
{
    public int Id { get; set; }
    [MaxLength(100)] public string? Username { get; set; }
    [MaxLength(100)] public string? Email { get; set; }
    [MaxLength(255)] public string? Password { get; set; }   // PBKDF2 hash, never plain text
    [MaxLength(20)] public string? Role { get; set; }
    public string? AvatarUrl { get; set; }

    // ext
    public bool IsEmailVerified { get; set; }
    [MaxLength(100)] public string? EmailVerifyToken { get; set; }
    public bool IsLocked { get; set; }
    [MaxLength(20)] public string SellerStatus { get; set; } = SellerStatuses.None;
    [MaxLength(20)] public string? AdminLevel { get; set; }
    public DateTime? CreatedAt { get; set; }

    public List<Address> Addresses { get; set; } = [];
    public Store? Store { get; set; }
}

public class Address
{
    public int Id { get; set; }
    public int? UserId { get; set; }
    [MaxLength(100)] public string? FullName { get; set; }
    [MaxLength(20)] public string? Phone { get; set; }
    [MaxLength(100)] public string? Street { get; set; }
    [MaxLength(50)] public string? City { get; set; }
    [MaxLength(50)] public string? State { get; set; }
    [MaxLength(50)] public string? Country { get; set; }
    public bool? IsDefault { get; set; }

    public User? User { get; set; }

    public override string ToString() =>
        string.Join(", ", new[] { Street, City, State, Country }.Where(s => !string.IsNullOrWhiteSpace(s)));
}

public class Category
{
    public int Id { get; set; }
    [MaxLength(100)] public string? Name { get; set; }
}

public class Product
{
    public int Id { get; set; }
    [MaxLength(255)] public string? Title { get; set; }
    public string? Description { get; set; }
    public decimal? Price { get; set; }
    /// <summary>Image URLs separated by newlines.</summary>
    public string? Images { get; set; }
    public int? CategoryId { get; set; }
    public int? SellerId { get; set; }
    public bool? IsAuction { get; set; }
    public DateTime? AuctionEndTime { get; set; }

    // ext
    [MaxLength(20)] public string Status { get; set; } = ProductStatuses.Active;
    [MaxLength(30)] public string? Condition { get; set; }
    public DateTime? CreatedAt { get; set; }
    /// <summary>Auction: lowest price the seller accepts. Bidders do not see it. Null = no reserve.</summary>
    public decimal? ReservePrice { get; set; }
    /// <summary>Auction: fixed price that ends the auction at once. Only before the first bid.</summary>
    public decimal? BuyItNowPrice { get; set; }
    /// <summary>Auction result, see <see cref="AuctionStatuses"/>. Null = still live.</summary>
    [MaxLength(20)] public string? AuctionStatus { get; set; }
    public int? WinnerId { get; set; }

    public Category? Category { get; set; }
    public User? Seller { get; set; }
    public Inventory? Inventory { get; set; }
    public List<Review> Reviews { get; set; } = [];
    public List<Bid> Bids { get; set; } = [];
    public List<ProxyBid> ProxyBids { get; set; } = [];

    public string[] ImageList =>
        (Images ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    public string MainImage => ImageList.FirstOrDefault() ?? "/img/placeholder.svg";
}

public class OrderTable
{
    public int Id { get; set; }
    public int? BuyerId { get; set; }
    public int? AddressId { get; set; }
    public DateTime? OrderDate { get; set; }
    public decimal? TotalPrice { get; set; }
    [MaxLength(20)] public string? Status { get; set; }

    // ext
    public int? SellerId { get; set; }
    public decimal Subtotal { get; set; }
    public decimal ShippingFee { get; set; }
    public decimal DiscountAmount { get; set; }
    [MaxLength(50)] public string? CouponCode { get; set; }
    /// <summary>Where the order comes from, see <see cref="OrderSources"/>.</summary>
    [MaxLength(20)] public string Source { get; set; } = OrderSources.Cart;
    /// <summary>An unpaid Pending order is cancelled after this time.</summary>
    public DateTime? PaymentDueAt { get; set; }
    [MaxLength(200)] public string? CancelReason { get; set; }
    /// <summary>When the carrier delivered the parcel (start of the return time).</summary>
    public DateTime? DeliveredAt { get; set; }
    /// <summary>Money already given back to the buyer (returns and cases).</summary>
    public decimal RefundedAmount { get; set; }

    public User? Buyer { get; set; }
    public User? Seller { get; set; }
    public Address? Address { get; set; }
    public List<OrderItem> Items { get; set; } = [];
    public List<Payment> Payments { get; set; } = [];
    public List<ShippingInfo> Shipments { get; set; } = [];
}

public class OrderItem
{
    public int Id { get; set; }
    public int? OrderId { get; set; }
    public int? ProductId { get; set; }
    public int? Quantity { get; set; }
    public decimal? UnitPrice { get; set; }

    public OrderTable? Order { get; set; }
    public Product? Product { get; set; }
}

public class Payment
{
    public int Id { get; set; }
    public int? OrderId { get; set; }
    public int? UserId { get; set; }
    public decimal? Amount { get; set; }
    [MaxLength(50)] public string? Method { get; set; }
    [MaxLength(20)] public string? Status { get; set; }
    public DateTime? PaidAt { get; set; }

    // ext
    [MaxLength(100)] public string? TransactionId { get; set; }

    public OrderTable? Order { get; set; }
}

public class ShippingInfo
{
    public int Id { get; set; }
    public int? OrderId { get; set; }
    [MaxLength(100)] public string? Carrier { get; set; }
    [MaxLength(100)] public string? TrackingNumber { get; set; }
    [MaxLength(50)] public string? Status { get; set; }
    public DateTime? EstimatedArrival { get; set; }

    public OrderTable? Order { get; set; }
}

public class ReturnRequest
{
    public int Id { get; set; }
    public int? OrderId { get; set; }
    public int? UserId { get; set; }
    /// <summary>The buyer's own words.</summary>
    public string? Reason { get; set; }
    /// <summary>See <see cref="ReturnStatuses"/>.</summary>
    [MaxLength(20)] public string? Status { get; set; }
    public DateTime? CreatedAt { get; set; }

    // ext (eBay-style return, see CaseRules)
    /// <summary>See <see cref="ReturnReasons"/>.</summary>
    [MaxLength(30)] public string ReasonCode { get; set; } = ReturnReasons.ChangedMind;
    /// <summary>True for "not as described" reasons: covered by the money back guarantee, the seller pays the return shipping.</summary>
    public bool IsNotAsDescribed { get; set; }
    /// <summary>"buyer" or "seller".</summary>
    [MaxLength(10)] public string ReturnShippingPaidBy { get; set; } = "buyer";
    /// <summary>The seller must answer before this time (3 business days).</summary>
    public DateTime? SellerDeadline { get; set; }
    public decimal? PartialRefundOffer { get; set; }
    [MaxLength(500)] public string? SellerNote { get; set; }
    /// <summary>The buyer must send the item back before this time (5 business days after the seller accepts).</summary>
    public DateTime? BuyerShipBy { get; set; }
    [MaxLength(100)] public string? ReturnTracking { get; set; }
    public DateTime? ReturnShippedAt { get; set; }
    public DateTime? ReturnDeliveredAt { get; set; }
    /// <summary>The seller must refund before this time (2 business days after the item is back).</summary>
    public DateTime? SellerRefundBy { get; set; }
    public decimal RefundAmount { get; set; }
    public DateTime? EscalatedAt { get; set; }
    /// <summary>How the return ended, see <see cref="CaseOutcomes"/>.</summary>
    [MaxLength(30)] public string? Outcome { get; set; }
    [MaxLength(500)] public string? DecisionNote { get; set; }
    public int? DecidedBy { get; set; }
    public DateTime? ClosedAt { get; set; }

    public OrderTable? Order { get; set; }
    public User? User { get; set; }
}

public class Bid
{
    public int Id { get; set; }
    public int? ProductId { get; set; }
    public int? BidderId { get; set; }
    public decimal? Amount { get; set; }
    public DateTime? BidTime { get; set; }

    // ext
    /// <summary>True when the system placed this bid for the bidder (proxy bidding).</summary>
    public bool IsAutomatic { get; set; }

    public Product? Product { get; set; }
    public User? Bidder { get; set; }
}

/// <summary>
/// (ext) The secret maximum bid of one bidder on one auction. The Bid table keeps the visible bids.
/// </summary>
public class ProxyBid
{
    public int Id { get; set; }
    public int ProductId { get; set; }
    public int BidderId { get; set; }
    public decimal MaxAmount { get; set; }
    /// <summary>When this maximum was set. An earlier time wins a tie.</summary>
    public DateTime PlacedAt { get; set; }

    public Product? Product { get; set; }
    public User? Bidder { get; set; }
}

/// <summary>(ext) Offer from the seller to a non-winning bidder after the auction.</summary>
public class SecondChanceOffer
{
    public int Id { get; set; }
    public int ProductId { get; set; }
    public int SellerId { get; set; }
    public int BuyerId { get; set; }
    public decimal Price { get; set; }
    [MaxLength(20)] public string Status { get; set; } = OfferStatuses.Pending;
    public DateTime CreatedAt { get; set; }
    public DateTime ExpiresAt { get; set; }
    public int? OrderId { get; set; }

    public Product? Product { get; set; }
    public User? Buyer { get; set; }
}

public class Review
{
    public int Id { get; set; }
    public int? ProductId { get; set; }
    public int? ReviewerId { get; set; }
    public int? Rating { get; set; }
    public string? Comment { get; set; }
    public DateTime? CreatedAt { get; set; }

    // ext
    public string? SellerReply { get; set; }
    public bool IsHidden { get; set; }

    public Product? Product { get; set; }
    public User? Reviewer { get; set; }
}

public class Message
{
    public int Id { get; set; }
    public int? SenderId { get; set; }
    public int? ReceiverId { get; set; }
    public string? Content { get; set; }
    public DateTime? Timestamp { get; set; }

    // ext
    public bool IsRead { get; set; }

    public User? Sender { get; set; }
    public User? Receiver { get; set; }
}

public class Coupon
{
    public int Id { get; set; }
    [MaxLength(50)] public string? Code { get; set; }
    public decimal? DiscountPercent { get; set; }
    public DateTime? StartDate { get; set; }
    public DateTime? EndDate { get; set; }
    public int? MaxUsage { get; set; }
    /// <summary>Null = coupon for all products of the seller (or site-wide if SellerId is also null).</summary>
    public int? ProductId { get; set; }

    // ext
    public int? SellerId { get; set; }
    public int UsedCount { get; set; }

    public Product? Product { get; set; }
}

public class Inventory
{
    public int Id { get; set; }
    public int? ProductId { get; set; }
    public int? Quantity { get; set; }
    public DateTime? LastUpdated { get; set; }

    public Product? Product { get; set; }
}

/// <summary>Seller reputation summary (one row per seller).</summary>
public class Feedback
{
    public int Id { get; set; }
    public int? SellerId { get; set; }
    public decimal? AverageRating { get; set; }
    public int? TotalReviews { get; set; }
    public decimal? PositiveRate { get; set; }

    // ext
    /// <summary>Feedback score: positives minus negatives (see FeedbackRules).</summary>
    public int Score { get; set; }

    public User? Seller { get; set; }
}

/// <summary>
/// (ext) Feedback for one transaction (order), eBay style. The buyer rates the seller
/// (positive, neutral or negative, plus detailed seller ratings); the seller can only give positive feedback to the buyer.
/// </summary>
public class TransactionFeedback
{
    public int Id { get; set; }
    public int OrderId { get; set; }
    public int FromUserId { get; set; }
    public int ToUserId { get; set; }
    /// <summary>Who gave it: <see cref="FeedbackRoles"/>.</summary>
    [MaxLength(10)] public string Role { get; set; } = FeedbackRoles.Buyer;
    /// <summary>1 = positive, 0 = neutral, -1 = negative (<see cref="FeedbackRatings"/>).</summary>
    public int Rating { get; set; }
    [MaxLength(500)] public string Comment { get; set; } = "";
    public DateTime CreatedAt { get; set; }

    // Detailed seller ratings, 1-5 stars. Only in feedback from the buyer. Other users do not see each value.
    public int? ItemAsDescribed { get; set; }
    public int? Communication { get; set; }
    public int? ShippingTime { get; set; }
    public int? ShippingCharges { get; set; }

    /// <summary>One public reply from the user who received the feedback.</summary>
    [MaxLength(500)] public string? Reply { get; set; }
    public DateTime? RepliedAt { get; set; }

    // Feedback revision: the seller can ask the buyer once to change a neutral or negative rating.
    public DateTime? RevisionRequestedAt { get; set; }
    [MaxLength(300)] public string? RevisionReason { get; set; }
    public DateTime? RevisedAt { get; set; }
    public int? OriginalRating { get; set; }

    /// <summary>Removed by an admin (for example rude words). It does not count.</summary>
    public bool IsHidden { get; set; }
    [MaxLength(200)] public string? HiddenReason { get; set; }

    public OrderTable? Order { get; set; }
    public User? FromUser { get; set; }
    public User? ToUser { get; set; }
}

/// <summary>
/// A case for an order. Since the returns and cases rules, this is the eBay "item not received" case:
/// returns (also "not as described") use <see cref="ReturnRequest"/>.
/// </summary>
public class Dispute
{
    public int Id { get; set; }
    public int? OrderId { get; set; }
    public int? RaisedBy { get; set; }
    public string? Description { get; set; }
    /// <summary>See <see cref="CaseStatuses"/>.</summary>
    [MaxLength(20)] public string? Status { get; set; }
    public string? Resolution { get; set; }

    // ext
    [MaxLength(100)] public string? Reason { get; set; }
    public string? SellerResponse { get; set; }
    public DateTime? CreatedAt { get; set; }
    /// <summary>The seller must answer (tracking or refund) before this time (3 business days).</summary>
    public DateTime? SellerDeadline { get; set; }
    public DateTime? EscalatedAt { get; set; }
    [MaxLength(30)] public string? Outcome { get; set; }
    public decimal RefundAmount { get; set; }
    public int? DecidedBy { get; set; }
    public DateTime? ClosedAt { get; set; }

    public OrderTable? Order { get; set; }
    public User? RaisedByUser { get; set; }
}

public class Store
{
    public int Id { get; set; }
    public int? SellerId { get; set; }
    [MaxLength(100)] public string? StoreName { get; set; }
    public string? Description { get; set; }
    public string? BannerImageUrl { get; set; }

    // ext: return policy of the seller (eBay "business policy" for returns)
    /// <summary>False = "no returns" (a "not as described" return is still possible: money back guarantee).</summary>
    public bool AcceptsReturns { get; set; } = true;
    /// <summary>30 or 60 days after delivery.</summary>
    public int ReturnDays { get; set; } = 30;
    /// <summary>Who pays the return shipping when the buyer changed their mind: "buyer" or "seller".</summary>
    [MaxLength(10)] public string ReturnShippingPaidBy { get; set; } = "buyer";

    // ext: payouts (eBay "payout schedule")
    /// <summary>"daily" or "weekly" (weekly payouts go out on Tuesday).</summary>
    [MaxLength(10)] public string PayoutSchedule { get; set; } = "daily";

    public User? Seller { get; set; }
}

// ---------- new tables (ext) ----------

public class Notification
{
    public int Id { get; set; }
    public int UserId { get; set; }
    [MaxLength(200)] public string Title { get; set; } = "";
    public string? Content { get; set; }
    [MaxLength(300)] public string? Link { get; set; }
    [MaxLength(30)] public string Type { get; set; } = "system"; // order, promo, feedback, system
    public bool IsRead { get; set; }
    public DateTime CreatedAt { get; set; }
}

public class CartItem
{
    public int Id { get; set; }
    public int UserId { get; set; }
    public int ProductId { get; set; }
    public int Quantity { get; set; }
    public DateTime AddedAt { get; set; }

    public Product? Product { get; set; }
}

/// <summary>Feedback sent by a user to the system/admin (support ticket).</summary>
public class SystemFeedback
{
    public int Id { get; set; }
    public int UserId { get; set; }
    [MaxLength(200)] public string Subject { get; set; } = "";
    public string Content { get; set; } = "";
    [MaxLength(20)] public string Status { get; set; } = "Open";
    public string? AdminReply { get; set; }
    public DateTime CreatedAt { get; set; }

    public User? User { get; set; }
}

/// <summary>
/// One money movement in a seller's account (eBay "Payments > Transactions"): a sale, a fee, a refund, a payout.
/// Positive = money for the seller, negative = money from the seller. The balance is the sum.
/// </summary>
public class SellerLedgerEntry
{
    public int Id { get; set; }
    public int SellerId { get; set; }
    public int? OrderId { get; set; }
    public int? ProductId { get; set; }
    public int? PayoutId { get; set; }
    /// <summary>See <see cref="LedgerTypes"/>.</summary>
    [MaxLength(30)] public string Type { get; set; } = LedgerTypes.Sale;
    public decimal Amount { get; set; }
    [MaxLength(200)] public string? Description { get; set; }
    public DateTime CreatedAt { get; set; }
    /// <summary>For sales: when the money can be paid out. Null = on hold (new seller, not delivered yet).</summary>
    public DateTime? AvailableAt { get; set; }
    /// <summary>Makes each entry unique, so the sync job can run many times (for example "sale:12", "fvf:12", "ins:40").</summary>
    [MaxLength(60)] public string? SourceKey { get; set; }

    public OrderTable? Order { get; set; }
    public Payout? Payout { get; set; }
}

/// <summary>Money sent from the seller balance to the seller's bank account (simulated).</summary>
public class Payout
{
    public int Id { get; set; }
    public int SellerId { get; set; }
    public decimal Amount { get; set; }
    /// <summary>See <see cref="PayoutStatuses"/>.</summary>
    [MaxLength(20)] public string Status { get; set; } = PayoutStatuses.Sent;
    /// <summary>"scheduled" or "on-demand".</summary>
    [MaxLength(20)] public string Kind { get; set; } = "scheduled";
    [MaxLength(100)] public string Destination { get; set; } = "Bank account (simulated)";
    [MaxLength(40)] public string? Reference { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? SentAt { get; set; }
}

/// <summary>A seller asks CloneEbay for higher selling limits (eBay "request a higher selling limit").</summary>
public class SellingLimitRequest
{
    public int Id { get; set; }
    public int SellerId { get; set; }
    public int CurrentItems { get; set; }
    public decimal CurrentValue { get; set; }
    public int RequestedItems { get; set; }
    public decimal RequestedValue { get; set; }
    [MaxLength(500)] public string Reason { get; set; } = "";
    /// <summary>See <see cref="RequestStatuses"/>.</summary>
    [MaxLength(20)] public string Status { get; set; } = RequestStatuses.Pending;
    public DateTime CreatedAt { get; set; }
    /// <summary>What the admin gave (can be less than the request).</summary>
    public int? ApprovedItems { get; set; }
    public decimal? ApprovedValue { get; set; }
    public int? DecidedBy { get; set; }
    public DateTime? DecidedAt { get; set; }
    [MaxLength(300)] public string? DecisionNote { get; set; }

    public User? Seller { get; set; }
}

