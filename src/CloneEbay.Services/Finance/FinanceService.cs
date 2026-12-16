using CloneEbay.Data;
using CloneEbay.Data.Entities;
using CloneEbay.Services.Common;
using CloneEbay.Services.Messaging;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CloneEbay.Services.Finance;

public record LevelInfo(SellerLevel Level, int Transactions, decimal Sales, int Defects, decimal? PositivePercent);

public record SellerFinance(
    Balance Balance, LevelInfo Level, string Schedule, Payout? LastPayout, DateTime NextPayout,
    decimal SalesThisMonth, decimal FeesThisMonth, decimal RefundsThisMonth, int ListingsThisMonth, int FreeListingsLeft,
    bool IsNewSeller, int OrdersOnHold);

public record SellerBalanceRow(int SellerId, string Name, Balance Balance, SellerLevel Level, decimal FeesThisMonth, DateTime? LastPayout);

public record FeeMonth(DateTime Month, decimal Sales, decimal Fees, decimal Payouts);

/// <summary>
/// Seller finances (eBay "Payments"): the ledger is built from the orders by a sync job that can run many times.
/// Each entry has a unique source key, and the sync of one seller runs under a row lock on the seller.
/// </summary>
public class FinanceService(
    CloneEbayDbContext db,
    IClock clock,
    IOptions<FeeOptions> options,
    NotificationService notifications,
    ISecureAuditLog audit,
    ILogger<FinanceService> logger)
{
    public FeeOptions Opt => options.Value;

    // ------------------------------------------------------------------ core (also used by the seeder)

    private static bool WasPaid(OrderTable o) =>
        o.Status != OrderStatuses.Pending
        && o.Payments.Any(p => p.Amount > 0 && p.Status is PaymentStatuses.Completed or PaymentStatuses.Refunded);

    /// <summary>Money that went back to the buyer, as the seller sees it.</summary>
    private static decimal RefundTarget(OrderTable o) =>
        o.Status is OrderStatuses.Cancelled or OrderStatuses.Failed ? o.TotalPrice ?? 0 : Math.Min(o.RefundedAmount, o.TotalPrice ?? 0);

    public static async Task<LevelInfo> LevelAsync(CloneEbayDbContext db, FeeOptions o, int sellerId, DateTime now)
    {
        var since = now.AddMonths(-12);
        var sales = await db.Ledger.Where(e => e.SellerId == sellerId && e.Type == LedgerTypes.Sale && e.CreatedAt > since)
            .Select(e => e.Amount).ToListAsync();
        var defects = await db.ReturnRequests.CountAsync(r => r.Order!.SellerId == sellerId && r.Outcome == CaseOutcomes.DecidedForBuyer && r.ClosedAt > since)
                      + await db.Disputes.CountAsync(d => d.Order!.SellerId == sellerId && d.Outcome == CaseOutcomes.DecidedForBuyer && d.ClosedAt > since);
        var positive = await db.Feedbacks.Where(f => f.SellerId == sellerId).Select(f => f.PositiveRate).FirstOrDefaultAsync();
        return new LevelInfo(FeeRules.Level(sales.Count, sales.Sum(), defects, positive, o), sales.Count, sales.Sum(), defects, positive);
    }

    /// <summary>
    /// Adds the missing ledger entries of one seller: sales and their fees, refunds and fee credits, insertion fees,
    /// and moves the hold date of new-seller sales when the order is delivered. Returns the number of new entries.
    /// The caller must hold the seller lock (or be the only writer, as the seeder).
    /// </summary>
    public static async Task<int> SyncSellerCoreAsync(CloneEbayDbContext db, FeeOptions opt, int sellerId, DateTime now)
    {
        var seller = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == sellerId);
        if (seller == null) return 0;
        var entries = await db.Ledger.Where(e => e.SellerId == sellerId && (e.OrderId != null || e.Type == LedgerTypes.InsertionFee)).ToListAsync();
        var byOrder = entries.Where(e => e.OrderId != null).ToLookup(e => e.OrderId!.Value);
        var keys = entries.Where(e => e.SourceKey != null).Select(e => e.SourceKey!).ToHashSet();

        var orders = await db.Orders.AsNoTracking().Include(o => o.Payments)
            .Include(o => o.Items).ThenInclude(i => i.Product).ThenInclude(p => p!.Category)
            .Where(o => o.SellerId == sellerId && o.Status != OrderStatuses.Pending).ToListAsync();
        var level = (await LevelAsync(db, opt, sellerId, now)).Level;
        var completed = orders.Count(o => o.Status == OrderStatuses.Delivered);
        var isNew = FeeRules.IsNewSeller(seller.CreatedAt, completed, now, opt);
        var added = 0;

        void Add(SellerLedgerEntry e)
        {
            if (e.SourceKey != null && !keys.Add(e.SourceKey)) return;
            e.SellerId = sellerId;
            db.Ledger.Add(e);
            added++;
        }

        foreach (var o in orders.Where(WasPaid))
        {
            var total = o.TotalPrice ?? 0;
            var paidAt = o.Payments.Where(p => p.Amount > 0 && p.PaidAt != null).Select(p => p.PaidAt).Min() ?? o.OrderDate ?? now;
            var mine = byOrder[o.Id].ToList();
            var sale = mine.FirstOrDefault(e => e.Type == LedgerTypes.Sale);
            var fvf = mine.FirstOrDefault(e => e.Type == LedgerTypes.FinalValueFee)?.Amount;
            if (sale == null)
            {
                var category = o.Items.FirstOrDefault()?.Product?.Category?.Name;
                var q = FeeRules.Quote(total, category, level, opt);
                Add(new SellerLedgerEntry
                {
                    OrderId = o.Id, Type = LedgerTypes.Sale, Amount = total, CreatedAt = paidAt, SourceKey = $"sale:{o.Id}",
                    AvailableAt = FeeRules.AvailableAt(isNew, paidAt, o.DeliveredAt, opt),
                    Description = $"Order #{o.Id}" + (isNew ? " (new seller: on hold until after delivery)" : ""),
                });
                Add(new SellerLedgerEntry
                {
                    OrderId = o.Id, Type = LedgerTypes.FinalValueFee, Amount = -q.FinalValueFee, CreatedAt = paidAt, SourceKey = $"fvf:{o.Id}",
                    Description = $"Final value fee {q.RatePercent:0.##}% ({category ?? "other"}, {FeeRules.LevelName(level)})",
                });
                Add(new SellerLedgerEntry
                {
                    OrderId = o.Id, Type = LedgerTypes.PerOrderFee, Amount = -q.PerOrderFee, CreatedAt = paidAt, SourceKey = $"pof:{o.Id}",
                    Description = "Fixed fee for each order",
                });
                fvf = -q.FinalValueFee;
            }
            else if (sale.AvailableAt > now && o.DeliveredAt != null)
            {
                var release = o.DeliveredAt.Value.AddDays(opt.HoldDaysAfterDelivery);
                if (release < sale.AvailableAt) sale.AvailableAt = release;
            }

            // Refunds: compare with what the ledger already has.
            var target = RefundTarget(o);
            var refunds = mine.Where(e => e.Type == LedgerTypes.Refund).ToList();
            var done = -refunds.Sum(e => e.Amount);
            if (target - done >= 0.01m)
            {
                var n = refunds.Count + 1;
                var when = o.Payments.Where(p => p.Amount < 0).Select(p => p.PaidAt).Max() ?? now;
                Add(new SellerLedgerEntry
                {
                    OrderId = o.Id, Type = LedgerTypes.Refund, Amount = -(target - done), CreatedAt = when, SourceKey = $"refund:{o.Id}:{n}",
                    Description = o.Status is OrderStatuses.Cancelled or OrderStatuses.Failed ? $"Order #{o.Id} {o.Status.ToLowerInvariant()}: refund" : $"Refund to the buyer (order #{o.Id})",
                });
                var credited = mine.Where(e => e.Type == LedgerTypes.FeeCredit).Sum(e => e.Amount);
                var credit = FeeRules.FeeCredit(-(fvf ?? 0), total, target) - credited;
                if (credit >= 0.01m)
                    Add(new SellerLedgerEntry
                    {
                        OrderId = o.Id, Type = LedgerTypes.FeeCredit, Amount = credit, CreatedAt = when, SourceKey = $"fvfcredit:{o.Id}:{n}",
                        Description = "Final value fee credit for the refund",
                    });
            }
        }

        // Insertion fees: after the free listings of each month.
        var listings = await db.Products.AsNoTracking().Where(p => p.SellerId == sellerId && p.CreatedAt != null)
            .Select(p => new { p.Id, p.CreatedAt, p.Title }).ToListAsync();
        var charged = FeeRules.ChargedListings(listings.Select(l => (l.Id, l.CreatedAt!.Value)), opt);
        foreach (var l in listings.Where(l => charged.Contains(l.Id)))
            Add(new SellerLedgerEntry
            {
                ProductId = l.Id, Type = LedgerTypes.InsertionFee, Amount = -opt.InsertionFee, CreatedAt = l.CreatedAt!.Value,
                SourceKey = $"ins:{l.Id}", Description = $"Insertion fee: {Short(l.Title)} (more than {opt.FreeListingsPerMonth} listings this month)",
            });

        await db.SaveChangesAsync();
        return added;
    }

    private static string Short(string? s) => s == null ? "" : s.Length <= 60 ? s : s[..57] + "...";

    private static async Task<HashSet<int>> OpenCaseOrdersAsync(CloneEbayDbContext db, int sellerId) =>
        (await db.ReturnRequests.Where(r => r.Order!.SellerId == sellerId && r.Status != ReturnStatuses.Closed).Select(r => r.OrderId!.Value)
            .Concat(db.Disputes.Where(d => d.Order!.SellerId == sellerId && d.Status != CaseStatuses.Closed).Select(d => d.OrderId!.Value))
            .ToListAsync()).ToHashSet();

    public static async Task<Balance> BalanceAsync(CloneEbayDbContext db, int sellerId, DateTime now, DateTime? asOf = null)
    {
        var q = db.Ledger.AsNoTracking().Where(e => e.SellerId == sellerId);
        if (asOf != null) q = q.Where(e => e.CreatedAt <= asOf);
        var lines = await q.Select(e => new LedgerLine(e.Type, e.Amount, e.AvailableAt, e.OrderId)).ToListAsync();
        return FeeRules.Balance(lines, await OpenCaseOrdersAsync(db, sellerId), now);
    }

    /// <summary>Sends the available money (entries up to <paramref name="asOf"/>) to the bank. Null when there is too little.</summary>
    public static async Task<Payout?> PayoutCoreAsync(CloneEbayDbContext db, FeeOptions opt, int sellerId, DateTime now, string kind, DateTime? asOf = null)
    {
        var balance = await BalanceAsync(db, sellerId, asOf ?? now, asOf);
        var amount = Math.Floor(balance.Available * 100) / 100;
        if (amount < opt.MinPayout) return null;
        var when = asOf ?? now;
        var p = new Payout
        {
            SellerId = sellerId, Amount = amount, Kind = kind, Status = PayoutStatuses.Sent, CreatedAt = when, SentAt = when,
            Reference = "PO-" + Guid.NewGuid().ToString("N")[..10].ToUpperInvariant(),
        };
        db.Payouts.Add(p);
        db.Ledger.Add(new SellerLedgerEntry
        {
            SellerId = sellerId, Payout = p, Type = LedgerTypes.Payout, Amount = -amount, CreatedAt = when,
            Description = $"Payout to {p.Destination} ({kind})",
        });
        await db.SaveChangesAsync();
        return p;
    }

    // ------------------------------------------------------------------ locked operations

    private async Task<T> LockedAsync<T>(int sellerId, Func<Task<T>> work)
    {
        var strategy = db.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync();
            // One writer for each seller: the ledger and the payout must not be built twice at the same time.
            await db.Database.ExecuteSqlAsync($"SELECT id FROM [User] WITH (UPDLOCK, ROWLOCK) WHERE id = {sellerId}");
            var result = await work();
            await tx.CommitAsync();
            return result;
        });
    }

    public Task<int> SyncAsync(int sellerId) => LockedAsync(sellerId, () => SyncSellerCoreAsync(db, Opt, sellerId, clock.Now));

    /// <summary>Background job: sync every seller, then send the payouts that are due.</summary>
    public async Task<(int Entries, int Payouts)> RunAsync(CancellationToken ct = default)
    {
        var sellers = await db.Users.AsNoTracking().Where(u => u.Role == Roles.Seller).Select(u => u.Id).ToListAsync(ct);
        int entries = 0, payouts = 0;
        foreach (var id in sellers)
        {
            ct.ThrowIfCancellationRequested();
            var (e, p) = await LockedAsync<(int Added, Payout? Payout)>(id, async () =>
            {
                var now = clock.Now;
                var added = await SyncSellerCoreAsync(db, Opt, id, now);
                var schedule = await db.Stores.Where(s => s.SellerId == id).Select(s => s.PayoutSchedule).FirstOrDefaultAsync() ?? "daily";
                var last = await db.Payouts.Where(x => x.SellerId == id).MaxAsync(x => (DateTime?)x.CreatedAt);
                var payout = FeeRules.PayoutDue(schedule, last, now) ? await PayoutCoreAsync(db, Opt, id, now, "scheduled") : null;
                return (Added: added, Payout: payout);
            });
            entries += e;
            if (p != null)
            {
                payouts++;
                await AfterPayoutAsync(p);
            }
        }
        return (entries, payouts);
    }

    private async Task AfterPayoutAsync(Payout p)
    {
        audit.Write("payout", $"seller={p.SellerId} amount={p.Amount} ref={p.Reference} kind={p.Kind}");
        logger.LogInformation("Payout {Amount} to seller {SellerId} ({Reference})", p.Amount, p.SellerId, p.Reference);
        await notifications.NotifyAsync(p.SellerId, $"Payout sent: ${p.Amount:0.00}",
            $"We sent ${p.Amount:0.00} to your {p.Destination}. Reference {p.Reference}.", "/Seller/Finances", "order");
    }

    /// <summary>eBay "on-demand payout": the seller sends the available money now.</summary>
    public async Task<Result<Payout>> PayoutNowAsync(int sellerId)
    {
        var p = await LockedAsync(sellerId, async () =>
        {
            await SyncSellerCoreAsync(db, Opt, sellerId, clock.Now);
            return await PayoutCoreAsync(db, Opt, sellerId, clock.Now, "on-demand");
        });
        if (p == null) return Result<Payout>.Fail($"You need at least ${Opt.MinPayout:0.00} available. Money on hold cannot be paid out yet.");
        await AfterPayoutAsync(p);
        return Result<Payout>.Success(p);
    }

    public async Task<Result> SetScheduleAsync(int sellerId, string schedule)
    {
        if (schedule is not ("daily" or "weekly")) return Result.Fail("Choose daily or weekly.");
        var store = await db.Stores.FirstOrDefaultAsync(s => s.SellerId == sellerId);
        if (store == null) return Result.Fail("Create your store profile first.");
        store.PayoutSchedule = schedule;
        await db.SaveChangesAsync();
        return Result.Success();
    }

    /// <summary>Admin correction (for example a goodwill credit). Written to the audit log.</summary>
    public async Task<Result> AdjustAsync(int adminId, int sellerId, decimal amount, string? reason)
    {
        if (amount == 0 || Math.Abs(amount) > 10000) return Result.Fail("Enter an amount between -10,000 and 10,000 (not 0).");
        if (string.IsNullOrWhiteSpace(reason)) return Result.Fail("Write the reason.");
        if (!await db.Users.AnyAsync(u => u.Id == sellerId && u.Role == Roles.Seller)) return Result.Fail("Seller not found.");
        await LockedAsync(sellerId, async () =>
        {
            db.Ledger.Add(new SellerLedgerEntry
            {
                SellerId = sellerId, Type = LedgerTypes.Adjustment, Amount = Math.Round(amount, 2), CreatedAt = clock.Now,
                Description = "CloneEbay adjustment: " + reason.Trim()[..Math.Min(reason.Trim().Length, 150)],
            });
            return await db.SaveChangesAsync();
        });
        audit.Write("admin", $"admin={adminId} ledger adjustment seller={sellerId} amount={amount} reason={reason}");
        await notifications.NotifyAsync(sellerId, $"Balance adjustment: {(amount > 0 ? "+" : "")}{amount:0.00}", reason, "/Seller/Finances", "order");
        return Result.Success();
    }

    // ------------------------------------------------------------------ queries

    public async Task<SellerFinance> SummaryAsync(int sellerId)
    {
        var now = clock.Now;
        var month = new DateTime(now.Year, now.Month, 1);
        var balance = await BalanceAsync(db, sellerId, now);
        var level = await LevelAsync(db, Opt, sellerId, now);
        var schedule = await db.Stores.Where(s => s.SellerId == sellerId).Select(s => s.PayoutSchedule).FirstOrDefaultAsync() ?? "daily";
        var last = await db.Payouts.AsNoTracking().Where(p => p.SellerId == sellerId).OrderByDescending(p => p.CreatedAt).FirstOrDefaultAsync();
        var thisMonth = await db.Ledger.AsNoTracking().Where(e => e.SellerId == sellerId && e.CreatedAt >= month)
            .GroupBy(e => e.Type).Select(g => new { g.Key, Sum = g.Sum(e => e.Amount) }).ToListAsync();
        decimal Sum(params string[] types) => thisMonth.Where(t => types.Contains(t.Key)).Sum(t => t.Sum);
        var listings = await db.Products.CountAsync(p => p.SellerId == sellerId && p.CreatedAt >= month);
        var seller = await db.Users.AsNoTracking().FirstAsync(u => u.Id == sellerId);
        var delivered = await db.Orders.CountAsync(o => o.SellerId == sellerId && o.Status == OrderStatuses.Delivered);
        var openCases = await OpenCaseOrdersAsync(db, sellerId);
        var held = await db.Ledger.Where(e => e.SellerId == sellerId && e.Type == LedgerTypes.Sale && (e.AvailableAt > now || (e.OrderId != null && openCases.Contains(e.OrderId.Value))))
            .CountAsync();
        return new SellerFinance(balance, level, schedule, last, FeeRules.NextPayoutDate(schedule, last?.CreatedAt, now),
            Sum(LedgerTypes.Sale), -Sum(LedgerTypes.FinalValueFee, LedgerTypes.PerOrderFee, LedgerTypes.InsertionFee) - Sum(LedgerTypes.FeeCredit),
            -Sum(LedgerTypes.Refund), listings, Math.Max(0, Opt.FreeListingsPerMonth - listings),
            FeeRules.IsNewSeller(seller.CreatedAt, delivered, now, Opt), held);
    }

    public Task<List<SellerLedgerEntry>> TransactionsAsync(int sellerId, string? type, DateTime? from, int take = 300)
    {
        var q = db.Ledger.AsNoTracking().Where(e => e.SellerId == sellerId);
        if (!string.IsNullOrEmpty(type))
            q = type == "Fees" ? q.Where(e => LedgerTypes.Fees.Contains(e.Type) || e.Type == LedgerTypes.FeeCredit) : q.Where(e => e.Type == type);
        if (from != null) q = q.Where(e => e.CreatedAt >= from);
        return q.OrderByDescending(e => e.CreatedAt).ThenByDescending(e => e.Id).Take(take).ToListAsync();
    }

    public Task<List<Payout>> PayoutsAsync(int sellerId) =>
        db.Payouts.AsNoTracking().Where(p => p.SellerId == sellerId).OrderByDescending(p => p.CreatedAt).Take(100).ToListAsync();

    public Task<List<SellerLedgerEntry>> ForOrderAsync(int orderId) =>
        db.Ledger.AsNoTracking().Where(e => e.OrderId == orderId).OrderBy(e => e.CreatedAt).ThenBy(e => e.Id).ToListAsync();

    /// <summary>What a sale at this price would cost, for the listing form.</summary>
    public async Task<FeeQuote> EstimateAsync(int sellerId, decimal price, int? categoryId)
    {
        var category = categoryId == null ? null : await db.Categories.Where(c => c.Id == categoryId).Select(c => c.Name).FirstOrDefaultAsync();
        var level = (await LevelAsync(db, Opt, sellerId, clock.Now)).Level;
        return FeeRules.Quote(price, category, level, Opt);
    }

    public async Task<List<SellerBalanceRow>> SellerBalancesAsync()
    {
        var now = clock.Now;
        var month = new DateTime(now.Year, now.Month, 1);
        var sellers = await db.Users.AsNoTracking().Where(u => u.Role == Roles.Seller)
            .Select(u => new { u.Id, Name = u.Store != null ? u.Store.StoreName : u.Username }).ToListAsync();
        var rows = new List<SellerBalanceRow>();
        foreach (var s in sellers)
        {
            var fees = await db.Ledger.Where(e => e.SellerId == s.Id && e.CreatedAt >= month
                                                  && (LedgerTypes.Fees.Contains(e.Type) || e.Type == LedgerTypes.FeeCredit)).SumAsync(e => (decimal?)e.Amount) ?? 0;
            var last = await db.Payouts.Where(p => p.SellerId == s.Id).MaxAsync(p => (DateTime?)p.CreatedAt);
            rows.Add(new SellerBalanceRow(s.Id, s.Name ?? "?", await BalanceAsync(db, s.Id, now), (await LevelAsync(db, Opt, s.Id, now)).Level, -fees, last));
        }
        return rows.OrderBy(r => r.Balance.Available).ToList();
    }

    /// <summary>CloneEbay income from fees (fees minus credits), sales and payouts, for the last 12 months.</summary>
    public async Task<List<FeeMonth>> PlatformMonthsAsync()
    {
        var now = clock.Now;
        var from = new DateTime(now.Year, now.Month, 1).AddMonths(-11);
        var data = await db.Ledger.AsNoTracking().Where(e => e.CreatedAt >= from)
            .GroupBy(e => new { e.CreatedAt.Year, e.CreatedAt.Month, e.Type })
            .Select(g => new { g.Key.Year, g.Key.Month, g.Key.Type, Sum = g.Sum(e => e.Amount) }).ToListAsync();
        return Enumerable.Range(0, 12).Select(i => from.AddMonths(i)).Select(m =>
        {
            var x = data.Where(d => d.Year == m.Year && d.Month == m.Month).ToList();
            decimal S(Func<string, bool> f) => x.Where(d => f(d.Type)).Sum(d => d.Sum);
            return new FeeMonth(m, S(t => t == LedgerTypes.Sale),
                -S(t => LedgerTypes.Fees.Contains(t) || t == LedgerTypes.FeeCredit), -S(t => t == LedgerTypes.Payout));
        }).ToList();
    }
}
