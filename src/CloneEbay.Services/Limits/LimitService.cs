using CloneEbay.Data;
using CloneEbay.Data.Entities;
using CloneEbay.Services.Common;
using CloneEbay.Services.Finance;
using CloneEbay.Services.Messaging;
using CloneEbay.Services.Selling;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace CloneEbay.Services.Limits;

public record LimitStatus(SellerLimits Limits, LimitUsage Used, int AccountDays, int Delivered, int Defects, decimal? PositivePercent,
    int FeedbackScore, LimitTier? NextTier, SellingLimitRequest? LastRequest, string? CanRequestError)
{
    public int? ItemsLeft => Limits.Items == null ? null : Math.Max(0, Limits.Items.Value - Used.Items);
    public decimal? ValueLeft => Limits.Value == null ? null : Math.Max(0, Limits.Value.Value - Used.Value);
}

/// <summary>A planned change to the active listings, for the limit check.</summary>
public record ListingChange(IReadOnlyCollection<int> ReplacedProductIds, int AddItems, decimal AddValue);

/// <summary>
/// Selling limits (eBay "selling limits"): new sellers can list a limited number of items and a limited value
/// each month. Callers check a change inside <see cref="LockedAsync{T}"/>, so two changes at the same time
/// cannot pass the limit together.
/// </summary>
public class LimitService(
    CloneEbayDbContext db,
    IClock clock,
    IOptions<LimitOptions> options,
    IOptions<FeeOptions> feeOptions,
    NotificationService notifications,
    ISecureAuditLog audit)
{
    public LimitOptions Opt => options.Value;

    /// <summary>Runs the work in a transaction that holds a row lock on the seller.</summary>
    public async Task<T> LockedAsync<T>(int sellerId, Func<Task<T>> work)
    {
        if (db.Database.CurrentTransaction != null) return await work();
        var strategy = db.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync();
            await db.Database.ExecuteSqlAsync($"SELECT id FROM [User] WITH (UPDLOCK, ROWLOCK) WHERE id = {sellerId}");
            var result = await work();
            if (db.Database.CurrentTransaction != null) await tx.CommitAsync();
            return result;
        });
    }

    /// <summary>Usage now, without the listings in <paramref name="exclude"/>.</summary>
    public async Task<LimitUsage> UsageAsync(int sellerId, IReadOnlyCollection<int>? exclude = null)
    {
        exclude ??= [];
        var now = clock.Now;
        var month = new DateTime(now.Year, now.Month, 1);
        var active = await db.Products.AsNoTracking()
            .Where(p => p.SellerId == sellerId && p.Status == ProductStatuses.Active && !exclude.Contains(p.Id)
                        && (p.IsAuction != true || p.AuctionStatus == null))
            .Select(p => new { Auction = p.IsAuction == true, Price = p.Price ?? 0, Qty = p.Inventory != null ? p.Inventory.Quantity ?? 0 : 0, p.BuyItNowPrice })
            .ToListAsync();
        var sold = await db.OrderItems.AsNoTracking()
            .Where(i => i.Order!.SellerId == sellerId && i.Order.OrderDate >= month && SellerService.SoldStatuses.Contains(i.Order.Status!))
            .Select(i => new { Qty = i.Quantity ?? 0, Price = i.UnitPrice ?? 0 }).ToListAsync();
        return new LimitUsage(
            active.Sum(a => LimitRules.ListingItems(a.Auction, a.Qty)) + sold.Sum(s => s.Qty),
            active.Sum(a => LimitRules.ListingValue(a.Auction, a.Price, a.Qty, a.BuyItNowPrice)) + sold.Sum(s => s.Price * s.Qty));
    }

    public async Task<LimitStatus> StatusAsync(int sellerId)
    {
        var now = clock.Now;
        var seller = await db.Users.AsNoTracking().FirstAsync(u => u.Id == sellerId);
        var days = (int)(now - (seller.CreatedAt ?? now)).TotalDays;
        var delivered = await db.Orders.CountAsync(o => o.SellerId == sellerId && o.Status == OrderStatuses.Delivered);
        var level = await FinanceService.LevelAsync(db, feeOptions.Value, sellerId, now);
        var score = await db.Feedbacks.Where(f => f.SellerId == sellerId).Select(f => (int?)f.Score).FirstOrDefaultAsync() ?? 0;
        var (index, cap) = LimitRules.TierIndex(days, delivered, level.Defects, level.PositivePercent, level.Level == SellerLevel.BelowStandard, Opt);
        var approved = await db.LimitRequests.AsNoTracking().Where(r => r.SellerId == sellerId && r.Status == RequestStatuses.Approved)
            .GroupBy(r => r.SellerId).Select(g => new { Items = g.Max(r => r.ApprovedItems), Value = g.Max(r => r.ApprovedValue) }).FirstOrDefaultAsync();
        var limits = LimitRules.Limits(index, cap, approved?.Items, approved?.Value, Opt);
        var last = await db.LimitRequests.AsNoTracking().Where(r => r.SellerId == sellerId).OrderByDescending(r => r.Id).FirstOrDefaultAsync();
        var lastRejected = await db.LimitRequests.Where(r => r.SellerId == sellerId && r.Status == RequestStatuses.Rejected).MaxAsync(r => (DateTime?)r.DecidedAt);
        var canRequest = LimitRules.CanRequest(days, limits.Unlimited, last?.Status == RequestStatuses.Pending, lastRejected, now, Opt);
        return new LimitStatus(limits, await UsageAsync(sellerId), days, delivered, level.Defects, level.PositivePercent, score,
            index + 1 < Opt.Tiers.Count ? Opt.Tiers[index + 1] : null, last, canRequest);
    }

    /// <summary>Checks a planned change. Call it inside <see cref="LockedAsync{T}"/>, before saving.</summary>
    public async Task<string?> CheckAsync(int sellerId, ListingChange change)
    {
        var status = await StatusAsync(sellerId);
        if (status.Limits.Unlimited) return null;
        var after = (await UsageAsync(sellerId, change.ReplacedProductIds)).Add(change.AddItems, change.AddValue);
        // A change that does not make the usage bigger is always allowed (for example a lower price).
        var before = status.Used;
        if (after.Items <= before.Items && after.Value <= before.Value) return null;
        return LimitRules.Check(after, status.Limits);
    }

    public async Task<string?> CheckBuyItNowAsync(int sellerId)
    {
        var s = await StatusAsync(sellerId);
        return LimitRules.CanUseBuyItNow(s.FeedbackScore, s.Limits.TierIndex, Opt);
    }

    // ------------------------------------------------------------------ requests

    public async Task<Result> RequestAsync(int sellerId, int items, decimal value, string? reason)
    {
        var s = await StatusAsync(sellerId);
        if (s.CanRequestError != null) return Result.Fail(s.CanRequestError);
        var bad = LimitRules.ValidateRequest(items, value, s.Limits, reason);
        if (bad != null) return Result.Fail(bad);
        db.LimitRequests.Add(new SellingLimitRequest
        {
            SellerId = sellerId, CurrentItems = s.Limits.Items ?? 0, CurrentValue = s.Limits.Value ?? 0,
            RequestedItems = items, RequestedValue = Math.Round(value, 2), Reason = reason!.Trim()[..Math.Min(reason.Trim().Length, 500)],
            Status = RequestStatuses.Pending, CreatedAt = clock.Now,
        });
        await db.SaveChangesAsync();
        await notifications.NotifyAdminsAsync("Selling limit request", $"Seller #{sellerId} asks for {items} items / ${value:N0}.", "/Admin/Limits");
        return Result.Success();
    }

    public Task<List<SellingLimitRequest>> RequestsAsync(bool pendingOnly) =>
        db.LimitRequests.AsNoTracking().Include(r => r.Seller).ThenInclude(u => u!.Store)
            .Where(r => !pendingOnly || r.Status == RequestStatuses.Pending)
            .OrderBy(r => r.Status == RequestStatuses.Pending ? 0 : 1).ThenByDescending(r => r.CreatedAt).Take(200).ToListAsync();

    public Task<List<SellingLimitRequest>> MyRequestsAsync(int sellerId) =>
        db.LimitRequests.AsNoTracking().Where(r => r.SellerId == sellerId).OrderByDescending(r => r.Id).ToListAsync();

    public async Task<Result> DecideAsync(int adminId, int requestId, bool approve, int? items, decimal? value, string? note)
    {
        var r = await db.LimitRequests.FirstOrDefaultAsync(x => x.Id == requestId);
        if (r == null || r.Status != RequestStatuses.Pending) return Result.Fail("Request not found or already decided.");
        if (approve)
        {
            items ??= r.RequestedItems;
            value ??= r.RequestedValue;
            if (items <= 0 || value <= 0 || items > 10000 || value > 1_000_000) return Result.Fail("Enter limits between 1 and 10,000 items and $1,000,000.");
            r.ApprovedItems = items;
            r.ApprovedValue = Math.Round(value.Value, 2);
        }
        else if (string.IsNullOrWhiteSpace(note)) return Result.Fail("Write the reason for the rejection.");
        r.Status = approve ? RequestStatuses.Approved : RequestStatuses.Rejected;
        r.DecidedBy = adminId;
        r.DecidedAt = clock.Now;
        r.DecisionNote = string.IsNullOrWhiteSpace(note) ? null : note.Trim()[..Math.Min(note.Trim().Length, 300)];
        await db.SaveChangesAsync();
        audit.Write("admin", $"admin={adminId} limit request={r.Id} seller={r.SellerId} {(approve ? $"approved items={items} value={value}" : "rejected")}");
        await notifications.NotifyAsync(r.SellerId,
            approve ? "Your selling limits are higher" : "Your limit request was rejected",
            approve ? $"You can now list {r.ApprovedItems} items and ${r.ApprovedValue:N0} each month. {r.DecisionNote}" : r.DecisionNote,
            "/Seller/Limits", "system", sendEmail: true);
        return Result.Success();
    }
}
