using CloneEbay.Data;
using CloneEbay.Data.Entities;
using CloneEbay.Services.Common;
using CloneEbay.Services.Messaging;
using CloneEbay.Services.Selling;
using Microsoft.EntityFrameworkCore;

namespace CloneEbay.Services.Admin;

public record AdminDashboard(int Users, int NewUsersToday, int Sellers, int PendingSellers, int Products, int ActiveProducts,
    int Orders, int OrdersToday, decimal RevenueThisMonth, int OpenDisputes, int PendingReturns, int OpenFeedback,
    Dictionary<string, int> OrdersByStatus);

public record StatRow(string Label, DateTime Start, decimal Revenue, int Orders, int NewUsers);

/// <summary>Raised when an admin changes a user, so the web layer can refresh the user's sign-in.</summary>
public interface IUserChangeSignal
{
    void UserChanged(int userId);
}

public class AdminService(CloneEbayDbContext db, NotificationService notifications, ISecureAuditLog audit,
    IUserChangeSignal userChanged)
{
    public async Task<AdminDashboard> DashboardAsync()
    {
        var today = DateTime.Today;
        var monthStart = new DateTime(today.Year, today.Month, 1);
        var byStatus = await db.Orders.GroupBy(o => o.Status).Select(g => new { g.Key, Count = g.Count() }).ToListAsync();
        return new AdminDashboard(
            await db.Users.CountAsync(),
            await db.Users.CountAsync(u => u.CreatedAt >= today),
            await db.Users.CountAsync(u => u.Role == Roles.Seller),
            await db.Users.CountAsync(u => u.SellerStatus == SellerStatuses.Pending),
            await db.Products.CountAsync(),
            await db.Products.CountAsync(p => p.Status == ProductStatuses.Active),
            await db.Orders.CountAsync(),
            await db.Orders.CountAsync(o => o.OrderDate >= today),
            await db.Orders.Where(o => o.OrderDate >= monthStart && SellerService.SoldStatuses.Contains(o.Status!))
                .SumAsync(o => (decimal?)(o.TotalPrice - o.RefundedAmount)) ?? 0,
            await db.Disputes.CountAsync(d => d.Status == CaseStatuses.Escalated)
                + await db.ReturnRequests.CountAsync(r => r.Status == ReturnStatuses.Escalated),
            await db.ReturnRequests.CountAsync(r => r.Status != ReturnStatuses.Closed),
            await db.SystemFeedbacks.CountAsync(f => f.Status == "Open"),
            byStatus.ToDictionary(x => x.Key ?? "?", x => x.Count));
    }

    /// <summary>period: day (last 30 days), month (last 12 months), quarter (last 8 quarters).</summary>
    public async Task<List<StatRow>> StatsAsync(string period)
    {
        var today = DateTime.Today;
        int count;
        DateTime from;
        Func<DateTime, DateTime> next;
        Func<DateTime, string> label;
        switch (period)
        {
            case "day":
                count = 30; from = today.AddDays(-29); next = d => d.AddDays(1); label = d => d.ToString("dd/MM");
                break;
            case "quarter":
                var qStart = new DateTime(today.Year, (today.Month - 1) / 3 * 3 + 1, 1);
                count = 8; from = qStart.AddMonths(-21); next = d => d.AddMonths(3);
                label = d => $"Q{(d.Month - 1) / 3 + 1}/{d.Year}";
                break;
            default:
                count = 12; from = new DateTime(today.Year, today.Month, 1).AddMonths(-11); next = d => d.AddMonths(1);
                label = d => d.ToString("MM/yyyy");
                break;
        }

        var orders = await db.Orders.Where(o => o.OrderDate >= from && SellerService.SoldStatuses.Contains(o.Status!))
            .Select(o => new { o.OrderDate, TotalPrice = o.TotalPrice - o.RefundedAmount }).ToListAsync();
        var users = await db.Users.Where(u => u.CreatedAt >= from).Select(u => u.CreatedAt).ToListAsync();

        var rows = new List<StatRow>();
        var start = from;
        for (var i = 0; i < count; i++)
        {
            var end = next(start);
            var o = orders.Where(x => x.OrderDate >= start && x.OrderDate < end).ToList();
            rows.Add(new StatRow(label(start), start, o.Sum(x => x.TotalPrice ?? 0), o.Count,
                users.Count(u => u >= start && u < end)));
            start = end;
        }
        return rows;
    }

    public async Task<PagedList<User>> UsersAsync(string? q, string? filter, int page, int pageSize = 25)
    {
        var query = db.Users.AsNoTracking().Include(u => u.Store).AsQueryable();
        if (!string.IsNullOrWhiteSpace(q)) query = query.Where(u => u.Email!.Contains(q) || u.Username!.Contains(q));
        query = filter switch
        {
            "pending" => query.Where(u => u.SellerStatus == SellerStatuses.Pending),
            "sellers" => query.Where(u => u.Role == Roles.Seller),
            "admins" => query.Where(u => u.Role == Roles.Admin),
            "locked" => query.Where(u => u.IsLocked),
            "unverified" => query.Where(u => !u.IsEmailVerified),
            _ => query,
        };
        page = Math.Max(1, page);
        var total = await query.CountAsync();
        var items = await query.OrderByDescending(u => u.Id).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync();
        return new PagedList<User> { Items = items, Page = page, PageSize = pageSize, TotalCount = total };
    }

    public async Task<Result> DecideSellerAsync(int adminId, int userId, bool approve)
    {
        var u = await db.Users.FindAsync(userId);
        if (u == null || u.SellerStatus != SellerStatuses.Pending) return Result.Fail("No pending request.");
        u.SellerStatus = approve ? SellerStatuses.Approved : SellerStatuses.Rejected;
        if (approve && u.Role == Roles.Buyer) u.Role = Roles.Seller;
        await db.SaveChangesAsync();
        userChanged.UserChanged(userId);
        audit.Write("admin", $"admin={adminId} {(approve ? "approved" : "rejected")} seller user={userId}");
        await notifications.NotifyAsync(userId, approve ? "Your seller account is approved" : "Your seller request was rejected",
            approve ? "You can now list products. Go to Selling > Products." : "Please contact support for more information.",
            approve ? "/Seller" : "/Feedback", "system", sendEmail: true);
        return Result.Success();
    }

    public async Task<Result> SetLockedAsync(int adminId, int userId, bool locked)
    {
        if (adminId == userId) return Result.Fail("You cannot lock yourself.");
        var u = await db.Users.FindAsync(userId);
        if (u == null) return Result.Fail("User not found.");
        u.IsLocked = locked;
        await db.SaveChangesAsync();
        // Feedback from a locked user does not count: update the sellers that this user rated.
        await Feedbacks.FeedbackService.RecalculateRatedByAsync(db, userId, DateTime.Now);
        userChanged.UserChanged(userId);
        audit.Write("admin", $"admin={adminId} {(locked ? "locked" : "unlocked")} user={userId}");
        return Result.Success();
    }

    public async Task<Result> SetAdminLevelAsync(int adminId, int userId, string? level)
    {
        if (adminId == userId) return Result.Fail("You cannot change your own admin level.");
        var u = await db.Users.FindAsync(userId);
        if (u == null) return Result.Fail("User not found.");
        if (string.IsNullOrEmpty(level))
        {
            u.AdminLevel = null;
            if (u.Role == Roles.Admin) u.Role = u.SellerStatus == SellerStatuses.Approved ? Roles.Seller : Roles.Buyer;
        }
        else
        {
            u.Role = Roles.Admin;
            u.AdminLevel = level;
        }
        await db.SaveChangesAsync();
        userChanged.UserChanged(userId);
        audit.Write("admin", $"admin={adminId} set adminLevel={level ?? "none"} user={userId}");
        return Result.Success();
    }

    public async Task<PagedList<Product>> ProductsAsync(string? q, string? status, int page, int pageSize = 25)
    {
        var query = db.Products.AsNoTracking().Include(p => p.Seller).Include(p => p.Category).Include(p => p.Inventory).AsQueryable();
        if (!string.IsNullOrWhiteSpace(q)) query = query.Where(p => p.Title!.Contains(q) || p.Seller!.Email!.Contains(q));
        if (!string.IsNullOrEmpty(status)) query = query.Where(p => p.Status == status);
        page = Math.Max(1, page);
        var total = await query.CountAsync();
        var items = await query.OrderByDescending(p => p.Id).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync();
        return new PagedList<Product> { Items = items, Page = page, PageSize = pageSize, TotalCount = total };
    }

    public async Task<Result> SetBannedAsync(int adminId, int productId, bool banned, string? reason)
    {
        var p = await db.Products.FindAsync(productId);
        if (p == null) return Result.Fail("Product not found.");
        p.Status = banned ? ProductStatuses.Banned : ProductStatuses.Active;
        await db.SaveChangesAsync();
        audit.Write("admin", $"admin={adminId} {(banned ? "banned" : "restored")} product={productId} reason={reason}");
        if (p.SellerId != null)
            await notifications.NotifyAsync(p.SellerId.Value,
                banned ? $"Your product \"{p.Title}\" was hidden by an admin" : $"Your product \"{p.Title}\" is visible again",
                reason, "/Seller/Products", "system", sendEmail: banned);
        return Result.Success();
    }

    public Task<List<Feedback>> SellerReputationAsync() =>
        db.Feedbacks.AsNoTracking().Include(f => f.Seller).ThenInclude(s => s!.Store)
            .OrderBy(f => f.PositiveRate).ThenByDescending(f => f.TotalReviews).ToListAsync();
}
