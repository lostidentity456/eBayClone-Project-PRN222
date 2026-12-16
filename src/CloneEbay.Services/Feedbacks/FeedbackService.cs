using CloneEbay.Data;
using CloneEbay.Data.Entities;
using CloneEbay.Services.Common;
using CloneEbay.Services.Messaging;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CloneEbay.Services.Feedbacks;

public class FeedbackOptions
{
    /// <summary>Feedback is possible this number of days after the order (eBay: 60 days).</summary>
    public int WindowDays { get; set; } = 60;
    /// <summary>The seller can ask for a revision this number of days after the feedback (eBay: 30 days).</summary>
    public int RevisionRequestDays { get; set; } = 30;
    /// <summary>The buyer can answer a revision request this number of days (eBay: 10 days).</summary>
    public int RevisionAnswerDays { get; set; } = 10;
    /// <summary>Revision requests that one seller can send in 12 months.</summary>
    public int MaxRevisionRequestsPerYear { get; set; } = 5;
}

/// <summary>Feedback state of one order, for the order pages.</summary>
public record OrderFeedback(
    TransactionFeedback? FromBuyer,
    TransactionFeedback? FromSeller,
    string? BuyerCannotLeave,
    string? SellerCannotLeave,
    bool FreeShipping,
    bool BuyerCanRevise,
    bool SellerCanRequestRevision,
    DateTime? ReviseUntil);

public record FeedbackRow(int Id, string Role, int Rating, string Comment, string OtherName, int? OtherId, string ItemTitle,
    int? ProductId, int OrderId, decimal Price, DateTime CreatedAt, string? Reply, bool Revised, bool IsHidden);

public record MemberFeedback(User User, string DisplayName, Store? Store, FeedbackSummary All, FeedbackSummary AsSeller,
    FeedbackSummary AsBuyer, DetailedRatings SellerRatings, List<FeedbackRow> Rows, string Tab);

public record PendingFeedback(int OrderId, string Title, string Image, string OtherName, DateTime OrderDate, DateTime Until);

/// <summary>
/// Feedback for each transaction (eBay style): the buyer rates the seller, the seller rates the buyer
/// (positive only), replies, revision requests, admin removal and the seller summary (Feedback table).
/// </summary>
public class FeedbackService(
    CloneEbayDbContext db,
    NotificationService notifications,
    IClock clock,
    IOptions<FeedbackOptions> options,
    ISecureAuditLog audit,
    ILogger<FeedbackService> logger)
{
    private FeedbackOptions Opt => options.Value;

    // ------------------------------------------------------------------ order pages

    public async Task<OrderFeedback> ForOrderAsync(OrderTable o)
    {
        var now = clock.Now;
        var list = await db.TransactionFeedbacks.AsNoTracking().Where(f => f.OrderId == o.Id).ToListAsync();
        var fromBuyer = list.FirstOrDefault(f => f.Role == FeedbackRoles.Buyer);
        var fromSeller = list.FirstOrDefault(f => f.Role == FeedbackRoles.Seller);
        var reviseUntil = fromBuyer?.RevisionRequestedAt?.AddDays(Opt.RevisionAnswerDays);
        return new OrderFeedback(
            fromBuyer,
            fromSeller,
            fromBuyer != null ? "You already left feedback." : FeedbackRules.CheckWindow(o, FeedbackRoles.Buyer, now, Opt.WindowDays),
            fromSeller != null ? "You already left feedback." : FeedbackRules.CheckWindow(o, FeedbackRoles.Seller, now, Opt.WindowDays),
            o.ShippingFee == 0,
            fromBuyer is { RevisedAt: null, IsHidden: false } && reviseUntil != null && reviseUntil >= now,
            fromBuyer is { Rating: < FeedbackRatings.Positive, RevisionRequestedAt: null, IsHidden: false }
                && fromBuyer.CreatedAt.AddDays(Opt.RevisionRequestDays) >= now,
            reviseUntil);
    }

    // ------------------------------------------------------------------ leave feedback

    public async Task<Result> LeaveAsBuyerAsync(int buyerId, int orderId, BuyerFeedbackInput input)
    {
        var o = await db.Orders.AsNoTracking().FirstOrDefaultAsync(x => x.Id == orderId && x.BuyerId == buyerId);
        if (o == null || o.SellerId == null) return Result.Fail("Order not found.");
        if (await db.TransactionFeedbacks.AnyAsync(f => f.OrderId == orderId && f.FromUserId == buyerId))
            return Result.Fail("You already left feedback for this order.");
        var window = FeedbackRules.CheckWindow(o, FeedbackRoles.Buyer, clock.Now, Opt.WindowDays);
        if (window != null) return Result.Fail(window);
        var (ok, error) = FeedbackRules.Validate(input, o.ShippingFee == 0);
        if (ok == null) return Result.Fail(error!);

        var f = new TransactionFeedback
        {
            OrderId = orderId, FromUserId = buyerId, ToUserId = o.SellerId.Value, Role = FeedbackRoles.Buyer,
            Rating = ok.Rating, Comment = ok.Comment!, CreatedAt = clock.Now,
            ItemAsDescribed = ok.ItemAsDescribed, Communication = ok.Communication,
            ShippingTime = ok.ShippingTime, ShippingCharges = ok.ShippingCharges,
        };
        db.TransactionFeedbacks.Add(f);
        await db.SaveChangesAsync();
        await RecalculateSellerAsync(db, f.ToUserId, clock.Now);
        logger.LogInformation("Buyer {BuyerId} left {Rating} feedback on order {OrderId}", buyerId, FeedbackRatings.Name(f.Rating), orderId);
        await notifications.NotifyAsync(f.ToUserId, $"New {FeedbackRatings.Name(f.Rating).ToLowerInvariant()} feedback for order #{orderId}",
            f.Comment, "/Seller/Feedback", "feedback", sendEmail: f.Rating < FeedbackRatings.Positive);
        return Result.Success();
    }

    /// <summary>The seller can only leave positive feedback for a buyer (eBay rule).</summary>
    public async Task<Result> LeaveAsSellerAsync(int sellerId, int orderId, string? comment)
    {
        var o = await db.Orders.AsNoTracking().FirstOrDefaultAsync(x => x.Id == orderId && x.SellerId == sellerId);
        if (o == null || o.BuyerId == null) return Result.Fail("Order not found.");
        if (await db.TransactionFeedbacks.AnyAsync(f => f.OrderId == orderId && f.FromUserId == sellerId))
            return Result.Fail("You already left feedback for this order.");
        var window = FeedbackRules.CheckWindow(o, FeedbackRoles.Seller, clock.Now, Opt.WindowDays);
        if (window != null) return Result.Fail(window);
        comment = (comment ?? "").Trim();
        if (comment.Length == 0) comment = "Great buyer, thank you!";
        if (comment.Length > FeedbackRules.MaxCommentLength) return Result.Fail("The comment is too long.");

        db.TransactionFeedbacks.Add(new TransactionFeedback
        {
            OrderId = orderId, FromUserId = sellerId, ToUserId = o.BuyerId.Value, Role = FeedbackRoles.Seller,
            Rating = FeedbackRatings.Positive, Comment = comment, CreatedAt = clock.Now,
        });
        await db.SaveChangesAsync();
        await notifications.NotifyAsync(o.BuyerId.Value, $"The seller left positive feedback for order #{orderId}", comment,
            $"/Members/Feedback/{o.BuyerId}", "feedback");
        return Result.Success();
    }

    // ------------------------------------------------------------------ reply and revision

    /// <summary>The user who received the feedback can reply once, in public.</summary>
    public async Task<Result> ReplyAsync(int userId, int feedbackId, string? text)
    {
        var f = await db.TransactionFeedbacks.FirstOrDefaultAsync(x => x.Id == feedbackId && x.ToUserId == userId);
        if (f == null || f.IsHidden) return Result.Fail("Feedback not found.");
        if (f.Reply != null) return Result.Fail("You already replied to this feedback.");
        text = (text ?? "").Trim();
        if (text.Length is 0 or > FeedbackRules.MaxCommentLength) return Result.Fail("Write a reply of 1 to 500 characters.");
        f.Reply = text;
        f.RepliedAt = clock.Now;
        await db.SaveChangesAsync();
        await notifications.NotifyAsync(f.FromUserId, $"Reply to your feedback for order #{f.OrderId}", text,
            $"/Members/Feedback/{f.ToUserId}", "feedback");
        return Result.Success();
    }

    /// <summary>
    /// The seller asks the buyer once to change a neutral or negative rating, for example after the problem is fixed.
    /// Limited per year, so that sellers cannot push buyers.
    /// </summary>
    public async Task<Result> RequestRevisionAsync(int sellerId, int feedbackId, string? reason)
    {
        var now = clock.Now;
        var f = await db.TransactionFeedbacks.FirstOrDefaultAsync(x => x.Id == feedbackId && x.ToUserId == sellerId && x.Role == FeedbackRoles.Buyer);
        if (f == null || f.IsHidden) return Result.Fail("Feedback not found.");
        if (f.Rating == FeedbackRatings.Positive) return Result.Fail("This feedback is already positive.");
        if (f.RevisionRequestedAt != null) return Result.Fail("You can ask for a revision only once for each feedback.");
        if (f.CreatedAt.AddDays(Opt.RevisionRequestDays) < now)
            return Result.Fail($"You can ask for a revision only in the first {Opt.RevisionRequestDays} days.");
        var since = now.AddMonths(-12);
        var used = await db.TransactionFeedbacks.CountAsync(x => x.ToUserId == sellerId && x.RevisionRequestedAt > since);
        if (used >= Opt.MaxRevisionRequestsPerYear)
            return Result.Fail($"You can send {Opt.MaxRevisionRequestsPerYear} revision requests in 12 months. You used all of them.");
        reason = (reason ?? "").Trim();
        if (reason.Length is 0 or > 300) return Result.Fail("Tell the buyer what you did to fix the problem (1 to 300 characters).");

        f.RevisionRequestedAt = now;
        f.RevisionReason = reason;
        await db.SaveChangesAsync();
        await notifications.NotifyAsync(f.FromUserId, $"The seller asks you to revise your feedback for order #{f.OrderId}",
            $"{reason} You can change your rating until {now.AddDays(Opt.RevisionAnswerDays):dd/MM/yyyy}. You do not have to.",
            $"/Orders/Details/{f.OrderId}", "feedback", sendEmail: true);
        return Result.Success();
    }

    public async Task<Result> ReviseAsync(int buyerId, int feedbackId, int newRating, string? comment)
    {
        var now = clock.Now;
        var f = await db.TransactionFeedbacks.FirstOrDefaultAsync(x => x.Id == feedbackId && x.FromUserId == buyerId && x.Role == FeedbackRoles.Buyer);
        if (f == null || f.IsHidden) return Result.Fail("Feedback not found.");
        if (f.RevisionRequestedAt == null) return Result.Fail("You can change your feedback only when the seller asks for it.");
        if (f.RevisedAt != null) return Result.Fail("You already revised this feedback.");
        if (f.RevisionRequestedAt.Value.AddDays(Opt.RevisionAnswerDays) < now) return Result.Fail("The time to revise this feedback has ended.");
        var bad = FeedbackRules.CheckRevision(f.Rating, newRating);
        if (bad != null || newRating > FeedbackRatings.Positive) return Result.Fail(bad ?? "Choose a valid rating.");
        comment = (comment ?? "").Trim();
        if (comment.Length is 0 or > FeedbackRules.MaxCommentLength) return Result.Fail("Write a comment of 1 to 500 characters.");

        f.OriginalRating = f.Rating;
        f.Rating = newRating;
        f.Comment = comment;
        f.RevisedAt = now;
        await db.SaveChangesAsync();
        await RecalculateSellerAsync(db, f.ToUserId, now);
        await notifications.NotifyAsync(f.ToUserId, $"The buyer revised the feedback for order #{f.OrderId}",
            $"New rating: {FeedbackRatings.Name(newRating)}. {comment}", "/Seller/Feedback", "feedback");
        return Result.Success();
    }

    // ------------------------------------------------------------------ admin

    public async Task<Result> SetHiddenAsync(int adminId, int feedbackId, bool hidden, string? reason)
    {
        var f = await db.TransactionFeedbacks.FirstOrDefaultAsync(x => x.Id == feedbackId);
        if (f == null) return Result.Fail("Feedback not found.");
        if (hidden && string.IsNullOrWhiteSpace(reason)) return Result.Fail("Write the reason for the removal.");
        f.IsHidden = hidden;
        f.HiddenReason = hidden ? reason!.Trim()[..Math.Min(reason.Trim().Length, 200)] : null;
        await db.SaveChangesAsync();
        if (f.Role == FeedbackRoles.Buyer) await RecalculateSellerAsync(db, f.ToUserId, clock.Now);
        audit.Write("admin", $"admin={adminId} {(hidden ? "removed" : "restored")} feedback={f.Id} order={f.OrderId} reason={reason}");
        if (hidden)
            await notifications.NotifyAsync(f.FromUserId, $"Your feedback for order #{f.OrderId} was removed",
                $"An admin removed it: {f.HiddenReason}", null, "feedback");
        return Result.Success();
    }

    /// <summary>When a user is locked (or unlocked), the sellers that the user rated get a new summary.</summary>
    public static async Task RecalculateRatedByAsync(CloneEbayDbContext db, int userId, DateTime now)
    {
        var sellers = await db.TransactionFeedbacks.Where(f => f.FromUserId == userId && f.Role == FeedbackRoles.Buyer)
            .Select(f => f.ToUserId).Distinct().ToListAsync();
        foreach (var s in sellers) await RecalculateSellerAsync(db, s, now);
    }

    public Task<List<TransactionFeedback>> AdminListAsync(int? rating, bool hiddenOnly) =>
        db.TransactionFeedbacks.AsNoTracking().Include(f => f.FromUser).Include(f => f.ToUser)
            .Where(f => (rating == null || f.Rating == rating) && (!hiddenOnly || f.IsHidden))
            .OrderByDescending(f => f.CreatedAt).Take(200).ToListAsync();

    // ------------------------------------------------------------------ summaries

    /// <summary>Ratings that count: not removed by an admin, and the rater is not locked.</summary>
    private static IQueryable<TransactionFeedback> Counted(CloneEbayDbContext db) =>
        db.TransactionFeedbacks.Where(f => !f.IsHidden && !f.FromUser!.IsLocked);

    private static async Task<List<RatingEntry>> EntriesAsync(CloneEbayDbContext db, int userId, string? role) =>
        await Counted(db).Where(f => f.ToUserId == userId && (role == null || f.Role == role))
            .Select(f => new RatingEntry(f.FromUserId, f.Rating, f.CreatedAt)).ToListAsync();

    private static async Task<DetailedRatings> SellerRatingsAsync(CloneEbayDbContext db, int sellerId, DateTime since)
    {
        var rows = await Counted(db)
            .Where(f => f.ToUserId == sellerId && f.Role == FeedbackRoles.Buyer && f.CreatedAt >= since && f.ItemAsDescribed != null)
            .Select(f => new { f.ItemAsDescribed, f.Communication, f.ShippingTime, f.ShippingCharges }).ToListAsync();
        if (rows.Count == 0) return new DetailedRatings(0, 0, 0, 0, 0);
        return new DetailedRatings(rows.Average(r => r.ItemAsDescribed ?? 0), rows.Average(r => r.Communication ?? 0),
            rows.Average(r => r.ShippingTime ?? 0), rows.Average(r => r.ShippingCharges ?? 0), rows.Count);
    }

    /// <summary>
    /// Writes the seller summary into the Feedback table: score, number of ratings (12 months),
    /// positive % (12 months) and the average detailed seller rating (12 months).
    /// </summary>
    public static async Task RecalculateSellerAsync(CloneEbayDbContext db, int sellerId, DateTime now)
    {
        var summary = FeedbackRules.Summarize(await EntriesAsync(db, sellerId, FeedbackRoles.Buyer), now);
        var dsr = await SellerRatingsAsync(db, sellerId, now.AddMonths(-12));
        var f = await db.Feedbacks.FirstOrDefaultAsync(x => x.SellerId == sellerId);
        if (f == null) db.Feedbacks.Add(f = new Feedback { SellerId = sellerId });
        f.Score = summary.Score;
        f.TotalReviews = summary.Month12.Total;
        f.PositiveRate = summary.PositivePercent ?? (summary.Month12.Total > 0 ? 100 : 0);
        f.AverageRating = Math.Round((decimal)dsr.Average, 2);
        await db.SaveChangesAsync();
    }

    public async Task<MemberFeedback?> ProfileAsync(int userId, string? tab)
    {
        var user = await db.Users.AsNoTracking().Include(u => u.Store).FirstOrDefaultAsync(u => u.Id == userId);
        if (user == null) return null;
        var now = clock.Now;
        var asSeller = await EntriesAsync(db, userId, FeedbackRoles.Buyer);
        var asBuyer = await EntriesAsync(db, userId, FeedbackRoles.Seller);
        tab = tab is "buyer" or "left" ? tab : "seller";

        var q = db.TransactionFeedbacks.AsNoTracking().Include(f => f.FromUser).ThenInclude(u => u!.Store)
            .Include(f => f.ToUser).ThenInclude(u => u!.Store)
            .Include(f => f.Order).ThenInclude(o => o!.Items).ThenInclude(i => i.Product)
            .Where(f => !f.IsHidden);
        q = tab switch
        {
            "buyer" => q.Where(f => f.ToUserId == userId && f.Role == FeedbackRoles.Seller),
            "left" => q.Where(f => f.FromUserId == userId),
            _ => q.Where(f => f.ToUserId == userId && f.Role == FeedbackRoles.Buyer),
        };
        var list = await q.OrderByDescending(f => f.CreatedAt).Take(100).ToListAsync();
        var rows = list.Select(f =>
        {
            var other = tab == "left" ? f.ToUser : f.FromUser;
            // Buyers are private: show a masked name. Sellers are public: show the store name.
            var otherIsSeller = (tab == "left") == (f.Role == FeedbackRoles.Buyer);
            var name = otherIsSeller ? other?.Store?.StoreName ?? other?.Username ?? "?" : FeedbackRules.Mask(other?.Username);
            var item = f.Order?.Items.FirstOrDefault();
            return new FeedbackRow(f.Id, f.Role, f.Rating, f.Comment, name, otherIsSeller ? other?.Id : null,
                item?.Product?.Title ?? "", item?.ProductId, f.OrderId, f.Order?.Subtotal ?? 0, f.CreatedAt, f.Reply,
                f.RevisedAt != null, f.IsHidden);
        }).ToList();

        return new MemberFeedback(user, user.Store?.StoreName ?? user.Username ?? "?", user.Store,
            FeedbackRules.Summarize(asSeller.Concat(asBuyer).ToList(), now),
            FeedbackRules.Summarize(asSeller, now), FeedbackRules.Summarize(asBuyer, now),
            await SellerRatingsAsync(db, userId, now.AddMonths(-12)), rows, tab);
    }

    /// <summary>Orders where the user can still leave feedback.</summary>
    public async Task<List<PendingFeedback>> PendingAsync(int userId, string role)
    {
        var now = clock.Now;
        var since = now.AddDays(-Opt.WindowDays);
        var statuses = role == FeedbackRoles.Buyer
            ? FeedbackRules.BuyerCanRate
            : [OrderStatuses.Processing, OrderStatuses.Confirmed, OrderStatuses.Shipped, OrderStatuses.Delivered, OrderStatuses.Failed, OrderStatuses.Returned];
        var orders = await db.Orders.AsNoTracking()
            .Include(o => o.Items).ThenInclude(i => i.Product)
            .Include(o => o.Buyer).Include(o => o.Seller).ThenInclude(s => s!.Store)
            .Where(o => (role == FeedbackRoles.Buyer ? o.BuyerId == userId : o.SellerId == userId)
                        && statuses.Contains(o.Status!) && o.OrderDate >= since
                        && !db.TransactionFeedbacks.Any(f => f.OrderId == o.Id && f.FromUserId == userId))
            .OrderByDescending(o => o.OrderDate).Take(50).ToListAsync();
        return orders.Select(o =>
        {
            var i = o.Items.FirstOrDefault();
            var other = role == FeedbackRoles.Buyer ? o.Seller?.Store?.StoreName ?? o.Seller?.Username : o.Buyer?.Username;
            return new PendingFeedback(o.Id, i?.Product?.Title ?? "", i?.Product?.MainImage ?? "/img/placeholder.svg",
                other ?? "?", o.OrderDate ?? now, (o.OrderDate ?? now).AddDays(Opt.WindowDays));
        }).ToList();
    }

    /// <summary>Feedback that a seller received, newest first, for the seller hub.</summary>
    public Task<List<TransactionFeedback>> ReceivedAsSellerAsync(int sellerId) =>
        db.TransactionFeedbacks.AsNoTracking().Include(f => f.FromUser)
            .Include(f => f.Order).ThenInclude(o => o!.Items).ThenInclude(i => i.Product)
            .Where(f => f.ToUserId == sellerId && f.Role == FeedbackRoles.Buyer)
            .OrderByDescending(f => f.CreatedAt).Take(100).ToListAsync();

    public int RevisionRequestDays => Opt.RevisionRequestDays;

    public Task<int> RevisionRequestsUsedAsync(int sellerId)
    {
        var since = clock.Now.AddMonths(-12);
        return db.TransactionFeedbacks.CountAsync(x => x.ToUserId == sellerId && x.RevisionRequestedAt > since);
    }

    public int MaxRevisionRequests => Opt.MaxRevisionRequestsPerYear;
}
