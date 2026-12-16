using CloneEbay.Data;
using CloneEbay.Data.Entities;
using CloneEbay.Services.Common;
using CloneEbay.Services.Messaging;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace CloneEbay.Services.Interaction;

public class ReviewService(CloneEbayDbContext db, NotificationService notifications)
{
    /// <summary>A buyer can review a product once, after an order with it is delivered.</summary>
    public async Task<bool> CanReviewAsync(int userId, int productId) =>
        await db.OrderItems.AnyAsync(i => i.ProductId == productId && i.Order!.BuyerId == userId
                                          && i.Order.Status == OrderStatuses.Delivered)
        && !await db.Reviews.AnyAsync(r => r.ProductId == productId && r.ReviewerId == userId);

    public async Task<Result> AddAsync(int userId, int productId, int rating, string? comment)
    {
        if (rating is < 1 or > 5) return Result.Fail("Rating must be from 1 to 5 stars.");
        if (!await CanReviewAsync(userId, productId))
            return Result.Fail("You can review a product only once, after you receive it.");
        db.Reviews.Add(new Review
        {
            ProductId = productId, ReviewerId = userId, Rating = rating, Comment = comment?.Trim(), CreatedAt = DateTime.Now
        });
        await db.SaveChangesAsync();
        var p = await db.Products.AsNoTracking().FirstAsync(x => x.Id == productId);
        if (p.SellerId != null)
        {
            await notifications.NotifyAsync(p.SellerId.Value, $"New {rating}-star review",
                $"On \"{p.Title}\": {comment}", "/Seller/Reviews", "feedback");
        }
        return Result.Success();
    }

    public async Task<Result> ReplyAsync(int sellerId, int reviewId, string reply)
    {
        var r = await db.Reviews.Include(x => x.Product).FirstOrDefaultAsync(x => x.Id == reviewId);
        if (r == null || r.Product?.SellerId != sellerId) return Result.Fail("Review not found.");
        r.SellerReply = reply.Trim();
        await db.SaveChangesAsync();
        if (r.ReviewerId != null)
            await notifications.NotifyAsync(r.ReviewerId.Value, "The seller replied to your review",
                reply, $"/Products/Details/{r.ProductId}", "feedback");
        return Result.Success();
    }

    public async Task SetHiddenAsync(int reviewId, bool hidden)
    {
        var r = await db.Reviews.Include(x => x.Product).FirstOrDefaultAsync(x => x.Id == reviewId);
        if (r == null) return;
        r.IsHidden = hidden;
        await db.SaveChangesAsync();
    }

    // Product reviews describe the product. The seller reputation (Feedback table) comes from
    // transaction feedback: see Feedbacks/FeedbackService.

    /// <summary>0-100 score shown next to the seller name: 70% positive feedback rate, 30% detailed seller ratings.</summary>
    public static int ReputationScore(Feedback? f) =>
        f == null || f.TotalReviews is null or 0 ? 0
            : (int)Math.Round((double)(f.PositiveRate ?? 0) * 0.7 + (double)(f.AverageRating ?? 0) / 5 * 30);
}

public record ChatContact(int UserId, string Name, string? Avatar, string? LastMessage, DateTime? LastTime, int Unread);

/// <summary>Chat between users. The text is encrypted in the database (see <see cref="MessageCrypto"/>).</summary>
public class ChatService(CloneEbayDbContext db, ILogger<ChatService> logger, MessageCrypto crypto)
{
    public const int MaxLength = 2000;

    public async Task<Result<Message>> SendAsync(int senderId, int receiverId, string content)
    {
        content = (content ?? "").Trim();
        if (content.Length == 0) return Result<Message>.Fail("The message is empty.");
        if (content.Length > MaxLength) return Result<Message>.Fail($"Max {MaxLength} characters.");
        if (senderId == receiverId) return Result<Message>.Fail("You cannot send a message to yourself.");
        if (!await db.Users.AnyAsync(u => u.Id == receiverId && !u.IsLocked))
            return Result<Message>.Fail("This user is not available.");
        var m = new Message { SenderId = senderId, ReceiverId = receiverId, Content = crypto.Protect(content), Timestamp = DateTime.Now };
        db.Messages.Add(m);
        await db.SaveChangesAsync();
        db.Entry(m).State = EntityState.Detached;   // the caller gets the plain text; it must never be saved back
        m.Content = content;
        logger.LogInformation("Chat message {MessageId} {From} -> {To} ({Length} chars)", m.Id, senderId, receiverId, content.Length);
        return Result<Message>.Success(m);
    }

    public async Task<List<Message>> ConversationAsync(int userId, int otherId, int? beforeId = null, int take = 50)
    {
        var q = db.Messages.AsNoTracking().Where(m =>
            (m.SenderId == userId && m.ReceiverId == otherId) || (m.SenderId == otherId && m.ReceiverId == userId));
        if (beforeId != null) q = q.Where(m => m.Id < beforeId);
        var list = await q.OrderByDescending(m => m.Id).Take(take).ToListAsync();
        list.Reverse();
        foreach (var m in list) m.Content = crypto.Unprotect(m.Content);
        return list;
    }

    public Task MarkReadAsync(int userId, int otherId) =>
        db.Messages.Where(m => m.SenderId == otherId && m.ReceiverId == userId && !m.IsRead)
            .ExecuteUpdateAsync(s => s.SetProperty(m => m.IsRead, true));

    public Task<int> UnreadCountAsync(int userId) => db.Messages.CountAsync(m => m.ReceiverId == userId && !m.IsRead);

    public async Task<List<ChatContact>> ContactsAsync(int userId)
    {
        var lastIds = await db.Messages.Where(m => m.SenderId == userId || m.ReceiverId == userId)
            .GroupBy(m => m.SenderId == userId ? m.ReceiverId : m.SenderId)
            .Select(g => g.Max(m => m.Id)).ToListAsync();
        var last = await db.Messages.AsNoTracking().Include(m => m.Sender).ThenInclude(u => u!.Store)
            .Include(m => m.Receiver).ThenInclude(u => u!.Store)
            .Where(m => lastIds.Contains(m.Id)).OrderByDescending(m => m.Id).ToListAsync();
        var unread = await db.Messages.Where(m => m.ReceiverId == userId && !m.IsRead)
            .GroupBy(m => m.SenderId).Select(g => new { g.Key, Count = g.Count() }).ToListAsync();
        return last.Select(m =>
        {
            var other = m.SenderId == userId ? m.Receiver! : m.Sender!;
            return new ChatContact(other.Id, DisplayName(other), other.AvatarUrl, crypto.Unprotect(m.Content), m.Timestamp,
                unread.FirstOrDefault(u => u.Key == other.Id)?.Count ?? 0);
        }).ToList();
    }

    public static string DisplayName(User u) =>
        u.Store?.StoreName is { Length: > 0 } s ? $"{u.Username} ({s})" : u.Username ?? u.Email ?? "User";
}

// DisputeService and ReturnService were replaced by Cases/CaseService (eBay money back guarantee).

public class SupportService(CloneEbayDbContext db, NotificationService notifications)
{
    public async Task SendAsync(int userId, string subject, string content)
    {
        var f = new SystemFeedback { UserId = userId, Subject = subject.Trim(), Content = content.Trim(), CreatedAt = DateTime.Now };
        db.SystemFeedbacks.Add(f);
        await db.SaveChangesAsync();
        await notifications.NotifyAdminsAsync("New feedback: " + f.Subject, f.Content, "/Admin/Feedback");
    }

    public Task<List<SystemFeedback>> MineAsync(int userId) =>
        db.SystemFeedbacks.AsNoTracking().Where(f => f.UserId == userId).OrderByDescending(f => f.CreatedAt).ToListAsync();

    public async Task ReplyAsync(int id, string reply, bool close)
    {
        var f = await db.SystemFeedbacks.FindAsync(id);
        if (f == null) return;
        f.AdminReply = reply.Trim();
        f.Status = close ? "Closed" : "Answered";
        await db.SaveChangesAsync();
        await notifications.NotifyAsync(f.UserId, "Reply to your feedback: " + f.Subject, reply, "/Feedback", "feedback");
    }
}
