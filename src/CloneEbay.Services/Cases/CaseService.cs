using CloneEbay.Data;
using CloneEbay.Data.Entities;
using CloneEbay.Services.Common;
using CloneEbay.Services.Messaging;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CloneEbay.Services.Cases;

/// <summary>What the buyer can open for an order, and why not.</summary>
public record OpenOptions(OrderTable Order, ReturnPolicy Policy, DateTime Received, DateTime ExpectedDelivery,
    string? ChangedMindError, string? NotAsDescribedError, string? NotReceivedError, string? OpenCaseError);

/// <summary>One line in a list of returns and cases.</summary>
public record CaseRow(string Kind, int Id, int OrderId, string Title, string Reason, string Status, string? Outcome,
    DateTime CreatedAt, DateTime? NextDeadline, string NextStep, string BuyerName, string SellerName, decimal RefundAmount);

/// <summary>
/// eBay money back guarantee: returns (change of mind or "not as described") and "item not received" cases,
/// with seller deadlines, escalation to CloneEbay (admin) and refunds.
/// </summary>
public class CaseService(
    CloneEbayDbContext db,
    NotificationService notifications,
    IClock clock,
    IOptions<CaseOptions> options,
    ISecureAuditLog audit,
    ILogger<CaseService> logger)
{
    public CaseOptions Opt => options.Value;

    // ------------------------------------------------------------------ queries

    public async Task<ReturnPolicy> PolicyAsync(int sellerId) =>
        ReturnPolicy.From(await db.Stores.AsNoTracking().FirstOrDefaultAsync(s => s.SellerId == sellerId));

    /// <summary>Saves the seller's return policy. It counts for new returns only.</summary>
    public async Task<Result> SavePolicyAsync(int sellerId, bool acceptsReturns, int returnDays, string paidBy)
    {
        if (returnDays is not (30 or 60)) return Result.Fail("Choose 30 or 60 days.");
        if (paidBy is not ("buyer" or "seller")) return Result.Fail("Choose who pays the return shipping.");
        var store = await db.Stores.FirstOrDefaultAsync(s => s.SellerId == sellerId);
        if (store == null) return Result.Fail("Create your store profile first.");
        store.AcceptsReturns = acceptsReturns;
        store.ReturnDays = returnDays;
        store.ReturnShippingPaidBy = paidBy;
        await db.SaveChangesAsync();
        return Result.Success();
    }

    private Task<OrderTable?> OrderAsync(int orderId) =>
        db.Orders.Include(o => o.Items).ThenInclude(i => i.Product).Include(o => o.Payments).Include(o => o.Shipments)
            .Include(o => o.Address).Include(o => o.Buyer).Include(o => o.Seller).ThenInclude(s => s!.Store)
            .FirstOrDefaultAsync(o => o.Id == orderId);

    private async Task<string?> OpenCaseErrorAsync(int orderId)
    {
        if (await db.ReturnRequests.AnyAsync(r => r.OrderId == orderId && ReturnStatuses.Open.Contains(r.Status!)))
            return "This order already has an open return.";
        if (await db.Disputes.AnyAsync(d => d.OrderId == orderId && d.Status != CaseStatuses.Closed))
            return "This order already has an open case.";
        return null;
    }

    public async Task<OpenOptions?> OpenOptionsAsync(int buyerId, int orderId)
    {
        var o = await OrderAsync(orderId);
        if (o == null || o.BuyerId != buyerId) return null;
        var now = clock.Now;
        var ship = o.Shipments.OrderByDescending(s => s.Id).FirstOrDefault();
        var policy = await PolicyAsync(o.SellerId ?? 0);
        var received = CaseRules.ReceivedDate(o, ship);
        var expected = CaseRules.ExpectedDelivery(o, ship, o.Address, Opt.HandlingDays);
        return new OpenOptions(o, policy, received, expected,
            CaseRules.CanOpenReturn(o, policy, ReturnReasons.ChangedMind, received, now, Opt.MoneyBackDays),
            CaseRules.CanOpenReturn(o, policy, ReturnReasons.NotAsDescribed, received, now, Opt.MoneyBackDays),
            CaseRules.CanOpenNotReceived(o, expected, now, Opt.NotReceivedWindowDays),
            await OpenCaseErrorAsync(orderId));
    }

    public Task<ReturnRequest?> ReturnAsync(int id) =>
        db.ReturnRequests.AsNoTracking().Include(r => r.User)
            .Include(r => r.Order).ThenInclude(o => o!.Items).ThenInclude(i => i.Product)
            .Include(r => r.Order).ThenInclude(o => o!.Seller).ThenInclude(s => s!.Store)
            .Include(r => r.Order).ThenInclude(o => o!.Payments)
            .FirstOrDefaultAsync(r => r.Id == id);

    public Task<Dispute?> NotReceivedAsync(int id) =>
        db.Disputes.AsNoTracking().Include(d => d.RaisedByUser)
            .Include(d => d.Order).ThenInclude(o => o!.Items).ThenInclude(i => i.Product)
            .Include(d => d.Order).ThenInclude(o => o!.Seller).ThenInclude(s => s!.Store)
            .Include(d => d.Order).ThenInclude(o => o!.Shipments)
            .Include(d => d.Order).ThenInclude(o => o!.Payments)
            .FirstOrDefaultAsync(d => d.Id == id);

    public static string NextStep(ReturnRequest r) => r.Status switch
    {
        ReturnStatuses.Requested => "Seller: accept the return, offer a partial refund, or refund",
        ReturnStatuses.PartialOffered => "Buyer: accept or decline the partial refund",
        ReturnStatuses.WaitingShipment => "Buyer: send the item back",
        ReturnStatuses.Shipped => "On the way back to the seller",
        ReturnStatuses.ItemReceived => "Seller: refund the buyer",
        ReturnStatuses.Escalated => "CloneEbay is checking the case",
        _ => "Closed",
    };

    public static DateTime? NextDeadline(ReturnRequest r) => r.Status switch
    {
        ReturnStatuses.Requested => r.SellerDeadline,
        ReturnStatuses.WaitingShipment => r.BuyerShipBy,
        ReturnStatuses.ItemReceived => r.SellerRefundBy,
        _ => null,
    };

    private static string Store(OrderTable? o) => o?.Seller?.Store?.StoreName ?? o?.Seller?.Username ?? "?";

    /// <summary>Returns and "not received" cases. Filter by buyer, seller, or only escalated ones (admin).</summary>
    public async Task<List<CaseRow>> ListAsync(int? buyerId, int? sellerId, bool escalatedOnly = false, bool openOnly = false)
    {
        var rq = db.ReturnRequests.AsNoTracking().Include(r => r.User)
            .Include(r => r.Order).ThenInclude(o => o!.Items).ThenInclude(i => i.Product)
            .Include(r => r.Order).ThenInclude(o => o!.Seller).ThenInclude(s => s!.Store).AsQueryable();
        var dq = db.Disputes.AsNoTracking().Include(d => d.RaisedByUser)
            .Include(d => d.Order).ThenInclude(o => o!.Items).ThenInclude(i => i.Product)
            .Include(d => d.Order).ThenInclude(o => o!.Seller).ThenInclude(s => s!.Store).AsQueryable();
        if (buyerId != null) { rq = rq.Where(r => r.UserId == buyerId); dq = dq.Where(d => d.RaisedBy == buyerId); }
        if (sellerId != null) { rq = rq.Where(r => r.Order!.SellerId == sellerId); dq = dq.Where(d => d.Order!.SellerId == sellerId); }
        if (escalatedOnly) { rq = rq.Where(r => r.Status == ReturnStatuses.Escalated); dq = dq.Where(d => d.Status == CaseStatuses.Escalated); }
        if (openOnly) { rq = rq.Where(r => r.Status != ReturnStatuses.Closed); dq = dq.Where(d => d.Status != CaseStatuses.Closed); }

        var returns = await rq.OrderByDescending(r => r.Id).Take(200).ToListAsync();
        var cases = await dq.OrderByDescending(d => d.Id).Take(200).ToListAsync();
        var rows = returns.Select(r => new CaseRow("Return", r.Id, r.OrderId ?? 0, r.Order?.Items.FirstOrDefault()?.Product?.Title ?? "",
                ReturnReasons.Text(r.ReasonCode), r.Status ?? "", r.Outcome, r.CreatedAt ?? DateTime.MinValue, NextDeadline(r), NextStep(r),
                r.User?.Username ?? "?", Store(r.Order), r.RefundAmount))
            .Concat(cases.Select(d => new CaseRow("Not received", d.Id, d.OrderId ?? 0, d.Order?.Items.FirstOrDefault()?.Product?.Title ?? "",
                "Item not received", d.Status ?? "", d.Outcome, d.CreatedAt ?? DateTime.MinValue,
                d.Status == CaseStatuses.Open ? d.SellerDeadline : null,
                d.Status switch
                {
                    CaseStatuses.Open => "Seller: give tracking or refund the buyer",
                    CaseStatuses.Escalated => "CloneEbay is checking the case",
                    _ => "Closed",
                },
                d.RaisedByUser?.Username ?? "?", Store(d.Order), d.RefundAmount)));
        return rows.OrderByDescending(r => r.CreatedAt).ToList();
    }

    public async Task<(List<ReturnRequest> Returns, List<Dispute> Cases)> ForOrderAsync(int orderId) =>
        (await db.ReturnRequests.AsNoTracking().Where(r => r.OrderId == orderId).OrderByDescending(r => r.Id).ToListAsync(),
         await db.Disputes.AsNoTracking().Where(d => d.OrderId == orderId).OrderByDescending(d => d.Id).ToListAsync());

    /// <summary>eBay "cases closed without seller resolution": decided by CloneEbay for the buyer, last 12 months.</summary>
    public async Task<int> SellerDefectsAsync(int sellerId)
    {
        var since = clock.Now.AddMonths(-12);
        return await db.ReturnRequests.CountAsync(r => r.Order!.SellerId == sellerId && r.Outcome == CaseOutcomes.DecidedForBuyer && r.ClosedAt > since)
             + await db.Disputes.CountAsync(d => d.Order!.SellerId == sellerId && d.Outcome == CaseOutcomes.DecidedForBuyer && d.ClosedAt > since);
    }

    public async Task<(int Open, int Escalated)> CountsAsync(int? sellerId)
    {
        var r = db.ReturnRequests.AsQueryable();
        var d = db.Disputes.AsQueryable();
        if (sellerId != null) { r = r.Where(x => x.Order!.SellerId == sellerId); d = d.Where(x => x.Order!.SellerId == sellerId); }
        return (await r.CountAsync(x => x.Status != ReturnStatuses.Closed) + await d.CountAsync(x => x.Status != CaseStatuses.Closed),
                await r.CountAsync(x => x.Status == ReturnStatuses.Escalated) + await d.CountAsync(x => x.Status == CaseStatuses.Escalated));
    }

    // ------------------------------------------------------------------ refunds

    /// <summary>
    /// Gives money back: a refund payment row, the refunded amount on the order, and for a full refund the
    /// payments become "Refunded". Cash on delivery that was never paid has nothing to refund.
    /// </summary>
    private decimal Refund(OrderTable o, decimal amount, string reason, DateTime now)
    {
        amount = Math.Min(amount, CaseRules.Refundable(o));
        var paid = o.Payments.Where(p => p.Status == PaymentStatuses.Completed && p.Amount > 0).Sum(p => p.Amount ?? 0);
        if (paid <= 0)
        {
            foreach (var p in o.Payments.Where(p => p.Status == PaymentStatuses.Pending)) p.Status = PaymentStatuses.Cancelled;
            return 0;
        }
        amount = Math.Min(amount, paid - o.RefundedAmount);
        if (amount <= 0) return 0;
        o.RefundedAmount += amount;
        var method = o.Payments.First(p => p.Status == PaymentStatuses.Completed).Method;
        o.Payments.Add(new Payment
        {
            UserId = o.BuyerId, Amount = -amount, Method = method, Status = PaymentStatuses.Refunded, PaidAt = now,
            TransactionId = "RFND-" + Guid.NewGuid().ToString("N")[..12].ToUpperInvariant(),
        });
        if (o.RefundedAmount >= (o.TotalPrice ?? 0))
            foreach (var p in o.Payments.Where(p => p.Status == PaymentStatuses.Completed && p.Amount > 0)) p.Status = PaymentStatuses.Refunded;
        audit.Write("refund", $"order={o.Id} amount={amount} reason={reason}");
        logger.LogInformation("Refund {Amount} for order {OrderId}: {Reason}", amount, o.Id, reason);
        return amount;
    }

    private async Task RestockAsync(OrderTable o, DateTime now)
    {
        foreach (var i in o.Items)
            await db.Inventories.Where(x => x.ProductId == i.ProductId)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.Quantity, x => x.Quantity + i.Quantity).SetProperty(x => x.LastUpdated, now));
    }

    private Task ToBuyer(int buyerId, string title, string text, string link, bool email = true) =>
        notifications.NotifyAsync(buyerId, title, text, link, "order", sendEmail: email);

    private Task ToSeller(OrderTable? o, string title, string text, string link, bool email = true) =>
        o?.SellerId == null ? Task.CompletedTask : notifications.NotifyAsync(o.SellerId.Value, title, text, link, "order", sendEmail: email);

    private static string Link(ReturnRequest r) => $"/Cases/Return/{r.Id}";
    private static string Link(Dispute d) => $"/Cases/NotReceived/{d.Id}";

    // ------------------------------------------------------------------ returns: buyer

    public async Task<Result<int>> OpenReturnAsync(int buyerId, int orderId, string reasonCode, string? details)
    {
        var options = await OpenOptionsAsync(buyerId, orderId);
        if (options == null) return Result<int>.Fail("Order not found.");
        if (options.OpenCaseError != null) return Result<int>.Fail(options.OpenCaseError);
        var now = clock.Now;
        var error = CaseRules.CanOpenReturn(options.Order, options.Policy, reasonCode, options.Received, now, Opt.MoneyBackDays);
        if (error != null) return Result<int>.Fail(error);
        details = (details ?? "").Trim();
        if (details.Length is 0 or > 1000) return Result<int>.Fail("Describe the problem (1 to 1000 characters).");

        var r = new ReturnRequest
        {
            OrderId = orderId, UserId = buyerId, Reason = details, ReasonCode = reasonCode, CreatedAt = now,
            Status = ReturnStatuses.Requested, IsNotAsDescribed = ReturnReasons.IsNotAsDescribed(reasonCode),
            ReturnShippingPaidBy = CaseRules.ReturnShippingPayer(reasonCode, options.Policy),
            SellerDeadline = CaseRules.AddBusinessDays(now, Opt.SellerResponseBusinessDays),
        };
        db.ReturnRequests.Add(r);
        await db.SaveChangesAsync();
        await ToSeller(options.Order, $"Return request for order #{orderId}",
            $"Reason: {ReturnReasons.Text(reasonCode)}. {details} Please answer before {r.SellerDeadline:dd/MM/yyyy HH:mm}, " +
            "or the buyer can ask CloneEbay to step in.", Link(r));
        return Result<int>.Success(r.Id);
    }

    private async Task<(ReturnRequest? R, string? Error)> LoadReturnAsync(int id, int? buyerId = null, int? sellerId = null)
    {
        var r = await db.ReturnRequests.Include(x => x.Order).ThenInclude(o => o!.Payments)
            .Include(x => x.Order).ThenInclude(o => o!.Items).FirstOrDefaultAsync(x => x.Id == id);
        if (r == null || r.Order == null) return (null, "Return not found.");
        if (buyerId != null && r.UserId != buyerId) return (null, "Return not found.");
        if (sellerId != null && r.Order.SellerId != sellerId) return (null, "Return not found.");
        if (r.Status == ReturnStatuses.Closed) return (null, "This return is closed.");
        return (r, null);
    }

    public async Task<Result> RespondPartialAsync(int buyerId, int id, bool accept)
    {
        var (r, error) = await LoadReturnAsync(id, buyerId: buyerId);
        if (r == null) return Result.Fail(error!);
        if (r.Status != ReturnStatuses.PartialOffered) return Result.Fail("There is no partial refund offer.");
        var now = clock.Now;
        if (accept)
        {
            r.RefundAmount = Refund(r.Order!, r.PartialRefundOffer ?? 0, $"partial refund return={r.Id}", now);
            Close(r, CaseOutcomes.PartialRefund, now);
        }
        else r.Status = ReturnStatuses.Requested;   // the seller must answer again; after the deadline the buyer can escalate
        await db.SaveChangesAsync();
        await ToSeller(r.Order, accept ? $"Partial refund accepted for order #{r.OrderId}" : $"Partial refund declined for order #{r.OrderId}",
            accept ? $"The buyer keeps the item. Refund: ${r.RefundAmount:0.00}." : "Accept the return or refund the buyer.", Link(r));
        return Result.Success();
    }

    public async Task<Result> ShipBackAsync(int buyerId, int id)
    {
        var (r, error) = await LoadReturnAsync(id, buyerId: buyerId);
        if (r == null) return Result.Fail(error!);
        if (r.Status != ReturnStatuses.WaitingShipment) return Result.Fail("The seller did not accept the return yet.");
        var now = clock.Now;
        r.Status = ReturnStatuses.Shipped;
        r.ReturnShippedAt = now;
        r.ReturnTracking = $"RT{now:yyMMdd}{r.Id:000000}VN";
        await db.SaveChangesAsync();
        await ToSeller(r.Order, $"The buyer sent back order #{r.OrderId}",
            $"Tracking {r.ReturnTracking}. When the item arrives, refund the buyer in {Opt.SellerRefundBusinessDays} business days.", Link(r));
        return Result.Success();
    }

    public async Task<Result> CancelReturnAsync(int buyerId, int id)
    {
        var (r, error) = await LoadReturnAsync(id, buyerId: buyerId);
        if (r == null) return Result.Fail(error!);
        if (r.Status is not (ReturnStatuses.Requested or ReturnStatuses.PartialOffered or ReturnStatuses.WaitingShipment))
            return Result.Fail("You cannot cancel the return now.");
        Close(r, CaseOutcomes.BuyerCancelled, clock.Now);
        await db.SaveChangesAsync();
        await ToSeller(r.Order, $"Return for order #{r.OrderId} cancelled", "The buyer cancelled the return.", Link(r), false);
        return Result.Success();
    }

    // ------------------------------------------------------------------ returns: seller

    public async Task<Result> AcceptReturnAsync(int sellerId, int id, string? note)
    {
        var (r, error) = await LoadReturnAsync(id, sellerId: sellerId);
        if (r == null) return Result.Fail(error!);
        if (r.Status is not (ReturnStatuses.Requested or ReturnStatuses.PartialOffered)) return Result.Fail("You already answered this return.");
        var now = clock.Now;
        r.Status = ReturnStatuses.WaitingShipment;
        r.SellerNote = Trim(note);
        r.BuyerShipBy = CaseRules.AddBusinessDays(now, Opt.BuyerShipBusinessDays);
        await db.SaveChangesAsync();
        await ToBuyer(r.UserId!.Value, $"Return accepted for order #{r.OrderId}",
            $"Send the item back before {r.BuyerShipBy:dd/MM/yyyy}. " +
            (r.ReturnShippingPaidBy == "seller" ? "The seller pays the return shipping (prepaid label)." : "You pay the return shipping.") +
            " You get your refund after the seller receives the item.", Link(r));
        return Result.Success();
    }

    public async Task<Result> OfferPartialAsync(int sellerId, int id, decimal amount, string? note)
    {
        var (r, error) = await LoadReturnAsync(id, sellerId: sellerId);
        if (r == null) return Result.Fail(error!);
        if (r.Status != ReturnStatuses.Requested) return Result.Fail("You can offer a partial refund only once, as the first answer.");
        var bad = CaseRules.CheckPartialOffer(amount, CaseRules.Refundable(r.Order!));
        if (bad != null) return Result.Fail(bad);
        r.Status = ReturnStatuses.PartialOffered;
        r.PartialRefundOffer = Math.Round(amount, 2);
        r.SellerNote = Trim(note);
        await db.SaveChangesAsync();
        await ToBuyer(r.UserId!.Value, $"Partial refund offer for order #{r.OrderId}",
            $"The seller offers ${r.PartialRefundOffer:0.00} and you keep the item. You can accept or decline.", Link(r));
        return Result.Success();
    }

    /// <summary>Full refund. Before the item is back the buyer keeps it; after, the order becomes "Returned".</summary>
    public async Task<Result> SellerRefundAsync(int sellerId, int id)
    {
        var (r, error) = await LoadReturnAsync(id, sellerId: sellerId);
        if (r == null) return Result.Fail(error!);
        if (r.Status == ReturnStatuses.Escalated) return Result.Fail("CloneEbay is checking this return.");
        var now = clock.Now;
        var itemBack = r.Status is ReturnStatuses.Shipped or ReturnStatuses.ItemReceived;
        r.RefundAmount = Refund(r.Order!, CaseRules.Refundable(r.Order!), $"return={r.Id}", now);
        if (itemBack) { r.Order!.Status = OrderStatuses.Returned; await RestockAsync(r.Order, now); }
        Close(r, itemBack ? CaseOutcomes.Refunded : CaseOutcomes.RefundKeepItem, now);
        await db.SaveChangesAsync();
        await ToBuyer(r.UserId!.Value, $"Refund for order #{r.OrderId}",
            $"The seller refunded ${r.RefundAmount:0.00}." + (itemBack ? "" : " You can keep the item."), Link(r));
        return Result.Success();
    }

    public async Task<Result> MarkReceivedAsync(int sellerId, int id)
    {
        var (r, error) = await LoadReturnAsync(id, sellerId: sellerId);
        if (r == null) return Result.Fail(error!);
        if (r.Status != ReturnStatuses.Shipped) return Result.Fail("The item is not on the way back.");
        Received(r, clock.Now);
        await db.SaveChangesAsync();
        return Result.Success();
    }

    private void Received(ReturnRequest r, DateTime now)
    {
        r.Status = ReturnStatuses.ItemReceived;
        r.ReturnDeliveredAt = now;
        r.SellerRefundBy = CaseRules.AddBusinessDays(now, Opt.SellerRefundBusinessDays);
    }

    // ------------------------------------------------------------------ escalation and admin

    public async Task<Result> EscalateReturnAsync(int userId, int id, string? why)
    {
        var (r, error) = await LoadReturnAsync(id);
        if (r == null) return Result.Fail(error!);
        var now = clock.Now;
        var isBuyer = r.UserId == userId;
        var isSeller = r.Order!.SellerId == userId;
        if (!(isBuyer && CaseRules.BuyerCanEscalate(r, now)) && !(isSeller && CaseRules.SellerCanEscalate(r)))
            return Result.Fail(isBuyer ? "You can ask CloneEbay to step in after the seller's deadline." : "You cannot ask for help now.");
        r.Status = ReturnStatuses.Escalated;
        r.EscalatedAt = now;
        r.DecisionNote = Trim($"{(isBuyer ? "The buyer" : "The seller")} asked CloneEbay to step in." + (string.IsNullOrWhiteSpace(why) ? "" : $" Reason: {why.Trim()}"));
        await db.SaveChangesAsync();
        await notifications.NotifyAdminsAsync($"Return #{r.Id} needs a decision", $"Order #{r.OrderId}: {ReturnReasons.Text(r.ReasonCode)}", "/Admin/Cases");
        if (isBuyer) await ToSeller(r.Order, $"The buyer asked CloneEbay to step in (order #{r.OrderId})", "CloneEbay will decide in 48 hours.", Link(r));
        else await ToBuyer(r.UserId!.Value, $"The seller asked CloneEbay to step in (order #{r.OrderId})", "CloneEbay will decide in 48 hours.", Link(r));
        return Result.Success();
    }

    public async Task<Result> DecideReturnAsync(int adminId, int id, bool forBuyer, string? note)
    {
        var (r, error) = await LoadReturnAsync(id);
        if (r == null) return Result.Fail(error!);
        if (r.Status != ReturnStatuses.Escalated) return Result.Fail("Only escalated returns need a decision.");
        if (string.IsNullOrWhiteSpace(note)) return Result.Fail("Write the reason for the decision.");
        var now = clock.Now;
        if (forBuyer)
        {
            r.RefundAmount = Refund(r.Order!, CaseRules.Refundable(r.Order!), $"admin decision return={r.Id}", now);
            if (r.ReturnShippedAt != null) { r.Order!.Status = OrderStatuses.Returned; await RestockAsync(r.Order, now); }
        }
        r.DecidedBy = adminId;
        r.DecisionNote = Trim(note);
        Close(r, forBuyer ? CaseOutcomes.DecidedForBuyer : CaseOutcomes.DecidedForSeller, now);
        await db.SaveChangesAsync();
        audit.Write("admin", $"admin={adminId} decided return={r.Id} order={r.OrderId} for={(forBuyer ? "buyer" : "seller")} note={note}");
        var text = (forBuyer ? $"Decision: refund of ${r.RefundAmount:0.00} to the buyer. " : "Decision: no refund. ") + note;
        await ToBuyer(r.UserId!.Value, $"CloneEbay decided return #{r.Id}", text, Link(r));
        await ToSeller(r.Order, $"CloneEbay decided return #{r.Id}", text, Link(r));
        return Result.Success();
    }

    private static void Close(ReturnRequest r, string outcome, DateTime now)
    {
        r.Status = ReturnStatuses.Closed;
        r.Outcome = outcome;
        r.ClosedAt = now;
    }

    private static string? Trim(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim()[..Math.Min(s.Trim().Length, 500)];

    // ------------------------------------------------------------------ item not received

    public async Task<Result<int>> OpenNotReceivedAsync(int buyerId, int orderId, string? details)
    {
        var options = await OpenOptionsAsync(buyerId, orderId);
        if (options == null) return Result<int>.Fail("Order not found.");
        if (options.OpenCaseError != null) return Result<int>.Fail(options.OpenCaseError);
        if (options.NotReceivedError != null) return Result<int>.Fail(options.NotReceivedError);
        var now = clock.Now;
        var d = new Dispute
        {
            OrderId = orderId, RaisedBy = buyerId, Reason = "Item not received", Description = (details ?? "").Trim(),
            Status = CaseStatuses.Open, CreatedAt = now,
            SellerDeadline = CaseRules.AddBusinessDays(now, Opt.SellerResponseBusinessDays),
        };
        db.Disputes.Add(d);
        await db.SaveChangesAsync();
        await ToSeller(options.Order, $"Item not received: order #{orderId}",
            $"Give tracking that shows delivery, or refund the buyer, before {d.SellerDeadline:dd/MM/yyyy HH:mm}.", Link(d));
        return Result<int>.Success(d.Id);
    }

    private async Task<(Dispute? D, string? Error)> LoadCaseAsync(int id)
    {
        var d = await db.Disputes.Include(x => x.Order).ThenInclude(o => o!.Payments)
            .Include(x => x.Order).ThenInclude(o => o!.Shipments).FirstOrDefaultAsync(x => x.Id == id);
        if (d == null || d.Order == null) return (null, "Case not found.");
        if (d.Status == CaseStatuses.Closed) return (null, "This case is closed.");
        return (d, null);
    }

    public async Task<Result> SellerAnswerNotReceivedAsync(int sellerId, int id, string? message)
    {
        var (d, error) = await LoadCaseAsync(id);
        if (d == null || d.Order!.SellerId != sellerId) return Result.Fail(error ?? "Case not found.");
        if (string.IsNullOrWhiteSpace(message)) return Result.Fail("Write a message.");
        var ship = d.Order.Shipments.OrderByDescending(s => s.Id).FirstOrDefault();
        d.SellerResponse = message.Trim() + (ship?.TrackingNumber != null ? $" (Tracking {ship.TrackingNumber}: {ship.Status})" : "");
        await db.SaveChangesAsync();
        await ToBuyer(d.RaisedBy!.Value, $"The seller answered case #{d.Id}", d.SellerResponse, Link(d));
        return Result.Success();
    }

    public async Task<Result> SellerRefundNotReceivedAsync(int sellerId, int id)
    {
        var (d, error) = await LoadCaseAsync(id);
        if (d == null || d.Order!.SellerId != sellerId) return Result.Fail(error ?? "Case not found.");
        if (d.Status == CaseStatuses.Escalated) return Result.Fail("CloneEbay is checking this case.");
        CloseNotReceivedWithRefund(d, CaseOutcomes.Refunded, clock.Now);
        await db.SaveChangesAsync();
        await ToBuyer(d.RaisedBy!.Value, $"Refund for order #{d.OrderId}", $"The seller refunded ${d.RefundAmount:0.00}.", Link(d));
        return Result.Success();
    }

    private void CloseNotReceivedWithRefund(Dispute d, string outcome, DateTime now)
    {
        d.RefundAmount = Refund(d.Order!, CaseRules.Refundable(d.Order!), $"not received case={d.Id}", now);
        // The item is lost: no stock comes back.
        d.Order!.Status = OrderStatuses.Cancelled;
        d.Order.CancelReason = "Item not received: refunded";
        d.Status = CaseStatuses.Closed;
        d.Outcome = outcome;
        d.ClosedAt = now;
    }

    /// <summary>The buyer got the item after all.</summary>
    public async Task<Result> BuyerCloseNotReceivedAsync(int buyerId, int id)
    {
        var (d, error) = await LoadCaseAsync(id);
        if (d == null || d.RaisedBy != buyerId) return Result.Fail(error ?? "Case not found.");
        d.Status = CaseStatuses.Closed;
        d.Outcome = CaseOutcomes.BuyerCancelled;
        d.ClosedAt = clock.Now;
        await db.SaveChangesAsync();
        await ToSeller(d.Order, $"Case #{d.Id} closed", "The buyer received the item and closed the case.", Link(d), false);
        return Result.Success();
    }

    public async Task<Result> EscalateNotReceivedAsync(int buyerId, int id, string? why)
    {
        var (d, error) = await LoadCaseAsync(id);
        if (d == null || d.RaisedBy != buyerId) return Result.Fail(error ?? "Case not found.");
        if (!CaseRules.BuyerCanEscalate(d, clock.Now)) return Result.Fail("You can ask CloneEbay to step in after the seller's deadline.");
        d.Status = CaseStatuses.Escalated;
        d.EscalatedAt = clock.Now;
        d.Resolution = Trim("The buyer asked CloneEbay to step in." + (string.IsNullOrWhiteSpace(why) ? "" : $" Reason: {why.Trim()}"));
        await db.SaveChangesAsync();
        await notifications.NotifyAdminsAsync($"Case #{d.Id} needs a decision", $"Order #{d.OrderId}: item not received", "/Admin/Cases");
        await ToSeller(d.Order, $"The buyer asked CloneEbay to step in (order #{d.OrderId})", "CloneEbay will decide in 48 hours.", Link(d));
        return Result.Success();
    }

    public async Task<Result> DecideNotReceivedAsync(int adminId, int id, bool forBuyer, string? note)
    {
        var (d, error) = await LoadCaseAsync(id);
        if (d == null) return Result.Fail(error!);
        if (d.Status != CaseStatuses.Escalated) return Result.Fail("Only escalated cases need a decision.");
        if (string.IsNullOrWhiteSpace(note)) return Result.Fail("Write the reason for the decision.");
        var now = clock.Now;
        if (forBuyer) CloseNotReceivedWithRefund(d, CaseOutcomes.DecidedForBuyer, now);
        else { d.Status = CaseStatuses.Closed; d.Outcome = CaseOutcomes.DecidedForSeller; d.ClosedAt = now; }
        d.DecidedBy = adminId;
        d.Resolution = note.Trim();
        await db.SaveChangesAsync();
        audit.Write("admin", $"admin={adminId} decided case={d.Id} order={d.OrderId} for={(forBuyer ? "buyer" : "seller")} note={note}");
        var text = (forBuyer ? $"Decision: refund of ${d.RefundAmount:0.00} to the buyer. " : "Decision: no refund. ") + note;
        await ToBuyer(d.RaisedBy!.Value, $"CloneEbay decided case #{d.Id}", text, Link(d));
        await ToSeller(d.Order, $"CloneEbay decided case #{d.Id}", text, Link(d));
        return Result.Success();
    }

    // ------------------------------------------------------------------ background job

    /// <summary>
    /// Time rules: the buyer did not send the item back in time, the returned parcel arrived (simulated tracking),
    /// and cases where nobody asked for help within the time limit. Called by a background job.
    /// </summary>
    public async Task<int> ProcessDeadlinesAsync(CancellationToken ct = default)
    {
        var now = clock.Now;
        var changed = 0;
        var late = now.AddDays(-Opt.EscalateWindowDays);
        var transit = now.AddDays(-Opt.ReturnTransitDays);

        var returns = await db.ReturnRequests.Include(r => r.Order)
            .Where(r => (r.Status == ReturnStatuses.WaitingShipment && r.BuyerShipBy < now)
                        || (r.Status == ReturnStatuses.Shipped && r.ReturnShippedAt < transit)
                        || ((r.Status == ReturnStatuses.Requested || r.Status == ReturnStatuses.PartialOffered) && r.SellerDeadline < late)
                        || (r.Status == ReturnStatuses.ItemReceived && r.SellerRefundBy < late))
            .Take(100).ToListAsync(ct);
        foreach (var r in returns)
        {
            switch (r.Status)
            {
                case ReturnStatuses.WaitingShipment:
                    Close(r, CaseOutcomes.BuyerDidNotShip, now);
                    await ToBuyer(r.UserId!.Value, $"Return #{r.Id} closed", "You did not send the item back in time.", Link(r));
                    break;
                case ReturnStatuses.Shipped:
                    Received(r, now);
                    await ToSeller(r.Order, $"Returned item delivered (order #{r.OrderId})",
                        $"Tracking {r.ReturnTracking} shows delivery. Refund the buyer before {r.SellerRefundBy:dd/MM/yyyy}.", Link(r));
                    break;
                default:
                    Close(r, CaseOutcomes.NotEscalated, now);
                    break;
            }
            changed++;
        }

        var cases = await db.Disputes.Where(d => d.Status == CaseStatuses.Open && d.SellerDeadline < late).Take(100).ToListAsync(ct);
        foreach (var d in cases)
        {
            d.Status = CaseStatuses.Closed;
            d.Outcome = CaseOutcomes.NotEscalated;
            d.ClosedAt = now;
            changed++;
        }
        await db.SaveChangesAsync(ct);
        return changed;
    }
}
