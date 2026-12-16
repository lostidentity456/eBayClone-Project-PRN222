using System.Diagnostics;
using CloneEbay.Data;
using CloneEbay.Data.Entities;
using CloneEbay.Services.Auctions;
using CloneEbay.Services.Common;
using CloneEbay.Services.Messaging;
using CloneEbay.Services.Payments;
using CloneEbay.Services.Shipping;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CloneEbay.Services.Orders;

public record CheckoutPreview(List<SellerGroupTotal> Groups, Coupon? Coupon, string? CouponMessage)
{
    public decimal Subtotal => Groups.Sum(g => g.Subtotal);
    public decimal Shipping => Groups.Sum(g => g.ShippingFee);
    public decimal Discount => Groups.Sum(g => g.Discount);
    public decimal Total => Groups.Sum(g => g.Total);
}

public record PlaceOrderResult(List<int> OrderIds, string? RedirectUrl);

public class OrderService(
    CloneEbayDbContext db,
    CartService cart,
    IEnumerable<IPaymentGateway> gateways,
    ShippingService shipping,
    NotificationService notifications,
    IEmailSender email,
    ISecureAuditLog audit,
    IOptions<PaymentOptions> paymentOptions,
    AuctionService auctions,
    ILogger<OrderService> logger)
{
    public IEnumerable<IPaymentGateway> Gateways => gateways;

    // ------------------------------------------------------------------ checkout

    public async Task<Coupon?> FindCouponAsync(string? code)
    {
        if (string.IsNullOrWhiteSpace(code)) return null;
        code = code.Trim().ToUpperInvariant();
        return await db.Coupons.AsNoTracking().FirstOrDefaultAsync(c => c.Code == code);
    }

    public async Task<CheckoutPreview> PreviewAsync(int userId, int? addressId, string? couponCode)
    {
        var lines = await cart.PriceAsync(await cart.GetAsync(userId), userId);
        var address = addressId == null ? null
            : await db.Addresses.AsNoTracking().FirstOrDefaultAsync(a => a.Id == addressId && a.UserId == userId);
        var coupon = await FindCouponAsync(couponCode);
        string? message = null;
        var now = DateTime.Now;
        if (!string.IsNullOrWhiteSpace(couponCode))
        {
            if (coupon == null) message = "This coupon code does not exist.";
            else if (!Pricing.CouponIsUsable(coupon, now)) { message = "This coupon is expired or used up."; coupon = null; }
            else if (!Pricing.CouponLines(coupon, lines).Any()) { message = "This coupon is not for the products in your cart."; coupon = null; }
            else message = $"Coupon {coupon.Code} applied: -{coupon.DiscountPercent:0.##}%";
        }
        return new CheckoutPreview(Pricing.Calculate(lines, address, coupon, now), coupon, message);
    }

    /// <summary>
    /// Makes one order per seller, reserves stock, creates the payment rows and empties the cart.
    /// </summary>
    public async Task<Result<PlaceOrderResult>> PlaceOrderAsync(int userId, int addressId, string paymentMethod,
        string? couponCode)
    {
        var gateway = gateways.FirstOrDefault(g => g.Method == paymentMethod);
        if (gateway == null) return Result<PlaceOrderResult>.Fail("Please choose a payment method.");

        var address = await db.Addresses.AsNoTracking().FirstOrDefaultAsync(a => a.Id == addressId && a.UserId == userId);
        if (address == null) return Result<PlaceOrderResult>.Fail("Please choose a shipping address.");

        var preview = await PreviewAsync(userId, addressId, couponCode);
        if (preview.Groups.Count == 0) return Result<PlaceOrderResult>.Fail("Your cart is empty.");
        if (preview.Groups.SelectMany(g => g.Lines).Any(l => l.Quantity <= 0))
            return Result<PlaceOrderResult>.Fail("Some products are out of stock. Please update your cart.");

        var now = DateTime.Now;
        var orders = new List<OrderTable>();
        // The SQL retry strategy needs the whole transaction inside ExecuteAsync.
        var strategy = db.Database.CreateExecutionStrategy();
        var stockError = await strategy.ExecuteAsync(async () =>
        {
            orders.Clear();
            db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync();
            foreach (var g in preview.Groups)
            {
                foreach (var l in g.Lines)
                {
                    // Atomic stock reservation: it fails if another buyer took the last items.
                    var changed = await db.Inventories
                        .Where(i => i.ProductId == l.ProductId && i.Quantity >= l.Quantity)
                        .ExecuteUpdateAsync(s => s
                            .SetProperty(i => i.Quantity, i => i.Quantity - l.Quantity)
                            .SetProperty(i => i.LastUpdated, now));
                    if (changed == 0)
                    {
                        await tx.RollbackAsync();
                        return $"\"{l.Title}\" does not have enough stock now.";
                    }
                }

                var order = new OrderTable
                {
                    BuyerId = userId, SellerId = g.SellerId, AddressId = addressId, OrderDate = now,
                    Subtotal = g.Subtotal, ShippingFee = g.ShippingFee, DiscountAmount = g.Discount,
                    CouponCode = g.CouponCode, TotalPrice = g.Total,
                    Status = paymentMethod == PaymentMethods.Cod ? OrderStatuses.Processing : OrderStatuses.Pending,
                    Source = OrderSources.Cart,
                    PaymentDueAt = paymentMethod == PaymentMethods.Cod ? null : now.AddMinutes(paymentOptions.Value.PendingTimeoutMinutes),
                    Items = g.Lines.Select(l => new OrderItem
                    {
                        ProductId = l.ProductId, Quantity = l.Quantity, UnitPrice = l.UnitPrice
                    }).ToList(),
                };
                order.Payments.Add(new Payment
                {
                    UserId = userId, Amount = g.Total, Method = paymentMethod, Status = PaymentStatuses.Pending,
                });
                db.Orders.Add(order);
                orders.Add(order);
            }

            if (preview.Coupon != null)
            {
                var used = preview.Groups.Count(x => x.Discount > 0);
                await db.Coupons.Where(c => c.Id == preview.Coupon.Id)
                    .ExecuteUpdateAsync(s => s.SetProperty(c => c.UsedCount, c => c.UsedCount + used));
            }

            await db.SaveChangesAsync();
            await cart.ClearAsync(userId, preview.Groups.SelectMany(g => g.Lines).Select(l => l.ProductId));
            await tx.CommitAsync();
            return (string?)null;
        });
        if (stockError != null) return Result<PlaceOrderResult>.Fail(stockError);

        var ids = orders.Select(o => o.Id).ToList();
        var start = gateway.Start(new PaymentStartRequest(userId, ids, orders.Sum(o => o.TotalPrice ?? 0)));
        logger.LogInformation("Orders {OrderIds} placed by user {UserId} with {Method}", ids, userId, paymentMethod);
        audit.Write("order", $"placed orders={string.Join(',', ids)} user={userId} method={paymentMethod} total={orders.Sum(o => o.TotalPrice)}");

        foreach (var o in orders)
        {
            await notifications.NotifyAsync(userId, $"Order #{o.Id} placed",
                paymentMethod == PaymentMethods.Cod ? "You will pay when the parcel arrives." : "Please complete the payment.",
                $"/Orders/Details/{o.Id}", "order");
            if (o.Status == OrderStatuses.Processing)
                await NotifySellerNewOrderAsync(o);
        }
        return Result<PlaceOrderResult>.Success(new PlaceOrderResult(ids, start.RedirectUrl));
    }

    /// <summary>Makes a new payment link for an unpaid cart order.</summary>
    public async Task<Result<string>> PayAgainUrlAsync(int orderId, int userId)
    {
        var o = await db.Orders.AsNoTracking().FirstOrDefaultAsync(x => x.Id == orderId && x.BuyerId == userId);
        if (o == null || o.Status != OrderStatuses.Pending) return Result<string>.Fail("This order is not waiting for payment.");
        if (o.AddressId == null) return Result<string>.Fail("Please choose a shipping address first.");
        var g = gateways.First(x => x.Method == PaymentMethods.PayPal);
        var start = g.Start(new PaymentStartRequest(userId, [o.Id], o.TotalPrice ?? 0));
        return Result<string>.Success(start.RedirectUrl!);
    }

    /// <summary>
    /// Payment of an auction order (won, "Buy it now" or second chance). The buyer chooses the address
    /// (this sets the shipping fee) and the payment method. Returns the PayPal link, or null for COD.
    /// </summary>
    public async Task<Result<string?>> PayAuctionOrderAsync(int orderId, int userId, int addressId, string method)
    {
        var o = await db.Orders.Include(x => x.Payments).FirstOrDefaultAsync(x => x.Id == orderId && x.BuyerId == userId);
        if (o == null || o.Status != OrderStatuses.Pending || o.Source == OrderSources.Cart)
            return Result<string?>.Fail("This order is not waiting for payment.");
        if (o.PaymentDueAt <= DateTime.Now) return Result<string?>.Fail("The payment time for this order has ended.");
        var gateway = gateways.FirstOrDefault(g => g.Method == method);
        if (gateway == null) return Result<string?>.Fail("Please choose a payment method.");
        var address = await db.Addresses.AsNoTracking().FirstOrDefaultAsync(a => a.Id == addressId && a.UserId == userId);
        if (address == null) return Result<string?>.Fail("Please choose a shipping address.");

        o.AddressId = address.Id;
        o.ShippingFee = Pricing.ShippingFee(address, o.Subtotal);
        o.TotalPrice = o.Subtotal - o.DiscountAmount + o.ShippingFee;
        foreach (var old in o.Payments.Where(p => p.Status == PaymentStatuses.Pending)) old.Status = PaymentStatuses.Cancelled;
        o.Payments.Add(new Payment { UserId = userId, Amount = o.TotalPrice, Method = method, Status = PaymentStatuses.Pending });
        if (method == PaymentMethods.Cod) o.Status = OrderStatuses.Processing;
        await db.SaveChangesAsync();
        audit.Write("order", $"auction order={o.Id} pay method={method} total={o.TotalPrice} user={userId}");

        if (method == PaymentMethods.Cod)
        {
            await notifications.NotifyAsync(userId, $"Order #{o.Id} confirmed", "You will pay when the parcel arrives.",
                $"/Orders/Details/{o.Id}", "order");
            await NotifySellerNewOrderAsync(o);
            return Result<string?>.Success(null);
        }
        var start = gateway.Start(new PaymentStartRequest(userId, [o.Id], o.TotalPrice ?? 0));
        return Result<string?>.Success(start.RedirectUrl);
    }

    // ------------------------------------------------------------------ payment

    public async Task<Result<string>> CapturePayPalAsync(PaymentToken token, int userId)
    {
        var sw = Stopwatch.StartNew();
        if (token.UserId != userId) return Result<string>.Fail("This payment does not belong to you.");

        var orders = await db.Orders.Include(o => o.Payments)
            .Where(o => token.OrderIds.Contains(o.Id) && o.BuyerId == userId).ToListAsync();
        if (orders.Count != token.OrderIds.Count || orders.Any(o => o.Status != OrderStatuses.Pending))
            return Result<string>.Fail("These orders are not waiting for payment (maybe paid or cancelled).");
        if (orders.Sum(o => o.TotalPrice ?? 0) != token.Amount)
            return Result<string>.Fail("The amount does not match.");

        var txn = "PAYID-" + Guid.NewGuid().ToString("N")[..16].ToUpperInvariant();
        var now = DateTime.Now;
        foreach (var o in orders)
        {
            var p = o.Payments.OrderByDescending(x => x.Id).FirstOrDefault(x => x.Method == PaymentMethods.PayPal);
            if (p == null) o.Payments.Add(p = new Payment { UserId = userId, Method = PaymentMethods.PayPal, Amount = o.TotalPrice });
            p.Status = PaymentStatuses.Completed;
            p.PaidAt = now;
            p.TransactionId = txn;
            o.Status = OrderStatuses.Processing;
        }
        await db.SaveChangesAsync();
        sw.Stop();
        logger.LogInformation("Payment {TransactionId} captured for orders {OrderIds} in {Elapsed} ms",
            txn, token.OrderIds, sw.ElapsedMilliseconds);
        audit.Write("payment", $"captured txn={txn} orders={string.Join(',', token.OrderIds)} amount={token.Amount} user={userId}");

        var buyerEmail = await db.Users.Where(u => u.Id == userId).Select(u => u.Email).FirstAsync();
        await email.SendAsync(buyerEmail!, "Payment received",
            $"<p>We received your payment of <b>${token.Amount:0.00}</b>.</p><p>Transaction ID: {txn}</p>" +
            $"<p>Orders: {string.Join(", ", orders.Select(o => "#" + o.Id))}</p>");
        foreach (var o in orders)
        {
            await notifications.NotifyAsync(userId, $"Payment for order #{o.Id} received",
                $"Transaction {txn}", $"/Orders/Details/{o.Id}", "order");
            await NotifySellerNewOrderAsync(o);
        }
        return Result<string>.Success(txn);
    }

    private Task NotifySellerNewOrderAsync(OrderTable o) =>
        o.SellerId == null ? Task.CompletedTask
            : notifications.NotifyAsync(o.SellerId.Value, $"New order #{o.Id}",
                $"Total ${o.TotalPrice:0.00}. Please confirm it.", $"/Seller/Orders/Details/{o.Id}", "order");

    // ------------------------------------------------------------------ queries

    public IQueryable<OrderTable> WithDetails() => db.Orders
        .Include(o => o.Items).ThenInclude(i => i.Product)
        .Include(o => o.Address)
        .Include(o => o.Payments)
        .Include(o => o.Shipments)
        .Include(o => o.Buyer)
        .Include(o => o.Seller).ThenInclude(s => s!.Store);

    public Task<OrderTable?> GetAsync(int id) => WithDetails().AsNoTracking().FirstOrDefaultAsync(o => o.Id == id);

    public async Task<PagedList<OrderTable>> ListAsync(int? buyerId, int? sellerId, string? status, int page,
        int pageSize = 20, string? q = null)
    {
        var query = db.Orders.AsNoTracking()
            .Include(o => o.Items).ThenInclude(i => i.Product)
            .Include(o => o.Buyer).Include(o => o.Seller).ThenInclude(s => s!.Store)
            .AsQueryable();
        if (buyerId != null) query = query.Where(o => o.BuyerId == buyerId);
        if (sellerId != null) query = query.Where(o => o.SellerId == sellerId);
        if (!string.IsNullOrEmpty(status)) query = query.Where(o => o.Status == status);
        if (!string.IsNullOrWhiteSpace(q))
        {
            if (int.TryParse(q.Trim().TrimStart('#'), out var id)) query = query.Where(o => o.Id == id);
            else query = query.Where(o => o.Buyer!.Email!.Contains(q) || o.Buyer.Username!.Contains(q));
        }
        page = Math.Max(1, page);
        var total = await query.CountAsync();
        var items = await query.OrderByDescending(o => o.OrderDate).ThenByDescending(o => o.Id)
            .Skip((page - 1) * pageSize).Take(pageSize).AsSplitQuery().ToListAsync();
        return new PagedList<OrderTable> { Items = items, Page = page, PageSize = pageSize, TotalCount = total };
    }

    // ------------------------------------------------------------------ status changes

    public async Task<Result> CancelByBuyerAsync(int orderId, int userId)
    {
        var o = await db.Orders.Include(x => x.Items).Include(x => x.Payments)
            .FirstOrDefaultAsync(x => x.Id == orderId && x.BuyerId == userId);
        if (o == null) return Result.Fail("Order not found.");
        if (o.Source != OrderSources.Cart)
            return Result.Fail("An auction order is a contract to buy, so you cannot cancel it. Contact the seller, or open a case. " +
                               "If you do not pay in time, the order is cancelled and you get an unpaid item strike.");
        if (o.Status is not (OrderStatuses.Pending or OrderStatuses.Processing))
            return Result.Fail("You can cancel an order only before the seller confirms it.");
        await CancelInternalAsync(o, "Cancelled by buyer");
        return Result.Success();
    }

    public async Task<Result> CancelByAdminAsync(int orderId, string reason)
    {
        var o = await db.Orders.Include(x => x.Items).Include(x => x.Payments).FirstOrDefaultAsync(x => x.Id == orderId);
        if (o == null) return Result.Fail("Order not found.");
        if (o.Status is OrderStatuses.Delivered or OrderStatuses.Cancelled or OrderStatuses.Returned)
            return Result.Fail("This order cannot be cancelled now.");
        await CancelInternalAsync(o, reason);
        return Result.Success();
    }

    /// <summary>
    /// Cancels unpaid orders after their payment time. Cart orders wait 30 minutes; auction orders wait
    /// some days and give the buyer an unpaid item strike. Called by a background job.
    /// </summary>
    public async Task<int> CancelExpiredAsync(CancellationToken ct = default)
    {
        var now = DateTime.Now;
        var limit = now.AddMinutes(-paymentOptions.Value.PendingTimeoutMinutes);
        var expired = await db.Orders.Include(o => o.Items).Include(o => o.Payments)
            .Where(o => o.Status == OrderStatuses.Pending
                        && (o.PaymentDueAt != null ? o.PaymentDueAt < now : o.OrderDate < limit))
            .Take(100).ToListAsync(ct);
        foreach (var o in expired)
        {
            if (o.Source == OrderSources.Cart)
                await CancelInternalAsync(o, $"Not paid within {paymentOptions.Value.PendingTimeoutMinutes} minutes");
            else
            {
                await CancelInternalAsync(o, $"{OrderCancelReasons.Unpaid}: not paid before {o.PaymentDueAt:dd/MM/yyyy HH:mm}. " +
                                             "This counts as an unpaid item strike on your account");
                await auctions.MarkUnpaidAsync(o);
            }
        }
        return expired.Count;
    }

    private async Task CancelInternalAsync(OrderTable o, string reason)
    {
        var wasPaid = o.Payments.Any(p => p.Status == PaymentStatuses.Completed);
        o.Status = OrderStatuses.Cancelled;
        o.CancelReason = reason.Length > 200 ? reason[..200] : reason;
        foreach (var p in o.Payments.Where(p => p.Status is PaymentStatuses.Pending or PaymentStatuses.Completed))
            p.Status = p.Status == PaymentStatuses.Completed ? PaymentStatuses.Refunded : PaymentStatuses.Cancelled;
        await db.SaveChangesAsync();
        await RestoreStockAsync(o);
        logger.LogInformation("Order {OrderId} cancelled: {Reason}", o.Id, reason);
        await notifications.NotifyAsync(o.BuyerId!.Value, $"Order #{o.Id} cancelled",
            reason + (wasPaid ? ". Your payment will be refunded." : "."), $"/Orders/Details/{o.Id}", "order", sendEmail: true);
        if (o.SellerId != null)
            await notifications.NotifyAsync(o.SellerId.Value, $"Order #{o.Id} cancelled", reason,
                $"/Seller/Orders/Details/{o.Id}", "order");
    }

    private async Task RestoreStockAsync(OrderTable o)
    {
        var now = DateTime.Now;
        foreach (var i in o.Items)
            await db.Inventories.Where(x => x.ProductId == i.ProductId)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.Quantity, x => x.Quantity + i.Quantity)
                    .SetProperty(x => x.LastUpdated, now));
    }

    private async Task<OrderTable?> SellerOrderAsync(int orderId, int sellerId) =>
        await db.Orders.Include(o => o.Items).Include(o => o.Payments).Include(o => o.Address).Include(o => o.Shipments)
            .FirstOrDefaultAsync(o => o.Id == orderId && o.SellerId == sellerId);

    public async Task<Result> ConfirmAsync(int orderId, int sellerId)
    {
        var o = await SellerOrderAsync(orderId, sellerId);
        if (o == null) return Result.Fail("Order not found.");
        if (o.Status != OrderStatuses.Processing) return Result.Fail("Only orders in Processing can be confirmed.");
        o.Status = OrderStatuses.Confirmed;
        await db.SaveChangesAsync();
        await StatusChangedAsync(o, "The seller confirmed your order and is packing it.");
        return Result.Success();
    }

    public async Task<Result> ShipAsync(int orderId, int sellerId)
    {
        var o = await SellerOrderAsync(orderId, sellerId);
        if (o == null) return Result.Fail("Order not found.");
        if (o.Status != OrderStatuses.Confirmed) return Result.Fail("Confirm the order before you ship it.");
        var s = await shipping.CreateShipmentAsync(o);
        if (!s.Ok) return Result.Fail(s.Error!);
        o.Status = OrderStatuses.Shipped;
        await db.SaveChangesAsync();
        await StatusChangedAsync(o, $"Your parcel is on the way. Carrier: {s.Value!.Carrier}, tracking number: {s.Value.TrackingNumber}.");
        return Result.Success();
    }

    public async Task<Result> MarkDeliveredAsync(int orderId, int sellerId)
    {
        var o = await SellerOrderAsync(orderId, sellerId);
        if (o == null) return Result.Fail("Order not found.");
        return await DeliveredInternalAsync(o, true);
    }

    public async Task<Result> MarkFailedAsync(int orderId, int sellerId, string? note)
    {
        var o = await SellerOrderAsync(orderId, sellerId);
        if (o == null) return Result.Fail("Order not found.");
        return await DeliveredInternalAsync(o, false, note);
    }

    /// <summary>Status update from the carrier webhook.</summary>
    public async Task<Result> CarrierUpdateAsync(string trackingNumber, string status)
    {
        var ship = await db.ShippingInfos.FirstOrDefaultAsync(s => s.TrackingNumber == trackingNumber);
        if (ship == null) return Result.Fail("Unknown tracking number.");
        var o = await db.Orders.Include(x => x.Items).Include(x => x.Payments).Include(x => x.Shipments)
            .FirstAsync(x => x.Id == ship.OrderId);
        return status.ToLowerInvariant() switch
        {
            "delivered" => await DeliveredInternalAsync(o, true),
            "failed" => await DeliveredInternalAsync(o, false, "Reported by carrier"),
            _ => await SetShipStatusAsync(ship, status),
        };
    }

    private async Task<Result> SetShipStatusAsync(ShippingInfo s, string status)
    {
        s.Status = status;
        await db.SaveChangesAsync();
        return Result.Success();
    }

    private async Task<Result> DeliveredInternalAsync(OrderTable o, bool success, string? note = null)
    {
        if (o.Status != OrderStatuses.Shipped) return Result.Fail("Only shipped orders can be updated.");
        var ship = o.Shipments.OrderByDescending(s => s.Id).FirstOrDefault();
        if (success)
        {
            o.Status = OrderStatuses.Delivered;
            o.DeliveredAt = DateTime.Now;
            if (ship != null) ship.Status = "Delivered";
            foreach (var p in o.Payments.Where(p => p.Method == PaymentMethods.Cod && p.Status == PaymentStatuses.Pending))
            {
                p.Status = PaymentStatuses.Completed;
                p.PaidAt = DateTime.Now;
                p.TransactionId = "COD-" + o.Id;
            }
        }
        else
        {
            o.Status = OrderStatuses.Failed;
            if (ship != null) ship.Status = "Failed";
            foreach (var p in o.Payments)
                p.Status = p.Status == PaymentStatuses.Completed ? PaymentStatuses.Refunded : PaymentStatuses.Cancelled;
        }
        await db.SaveChangesAsync();
        if (!success) await RestoreStockAsync(o);
        await StatusChangedAsync(o, success
            ? "Your order was delivered. You can now write a review."
            : "The delivery failed" + (string.IsNullOrWhiteSpace(note) ? "." : ": " + note) + " Any payment will be refunded.");
        return Result.Success();
    }

    private async Task StatusChangedAsync(OrderTable o, string text)
    {
        logger.LogInformation("Order {OrderId} status -> {Status}", o.Id, o.Status);
        await notifications.NotifyAsync(o.BuyerId!.Value, $"Order #{o.Id}: {o.Status}", text,
            $"/Orders/Details/{o.Id}", "order", sendEmail: true);
    }
}
