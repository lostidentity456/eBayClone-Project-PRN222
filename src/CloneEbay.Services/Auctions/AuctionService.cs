using CloneEbay.Data;
using CloneEbay.Data.Entities;
using CloneEbay.Services.Common;
using CloneEbay.Services.Messaging;
using CloneEbay.Services.Orders;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CloneEbay.Services.Auctions;

public class AuctionOptions
{
    /// <summary>The winner must pay in this number of days (eBay: 4 days).</summary>
    public int PaymentDays { get; set; } = 4;
    /// <summary>A user with this number of unpaid items in the last 12 months cannot bid or buy auctions.</summary>
    public int MaxUnpaidStrikes { get; set; } = 2;
    /// <summary>"Buy it now" on an auction must be at least this many times the starting price (eBay: 30 % more).</summary>
    public decimal BuyItNowMinRatio { get; set; } = 1.3m;
    /// <summary>Allowed lengths of a second chance offer, in days.</summary>
    public int[] SecondChanceDays { get; set; } = [1, 3, 5, 7];
    /// <summary>Allowed lengths of a relisted auction, in days.</summary>
    public int[] DurationDays { get; set; } = [1, 3, 5, 7, 10];
}

public record BidHistoryRow(string Bidder, decimal Amount, DateTime Time, bool IsAutomatic, bool IsMe);

/// <summary>What the product page shows about an auction.</summary>
public record AuctionView(
    decimal StartPrice,
    decimal Price,
    int BidCount,
    int BidderCount,
    bool HasReserve,
    bool ReserveMet,
    decimal? BuyItNowPrice,
    DateTime EndTime,
    bool IsLive,
    string? Result,
    int? WinnerId,
    int? LeaderId,
    decimal? MyMax,
    decimal MinNextBid,
    int? MyOrderId,
    List<BidHistoryRow> History)
{
    /// <summary>The end time is past, but the server did not close the auction yet.</summary>
    public bool Closing => !IsLive && Result is null or AuctionStatuses.Closing;
}

public record BidResult(bool Leading, decimal Price, decimal MyMax, bool ReserveMet);

public record SecondChanceCandidate(int BidderId, string Name, decimal MaxAmount);

public record SellerAuctionRow(
    int ProductId, string Title, string Image, decimal StartPrice, decimal? ReservePrice, decimal? BuyItNowPrice,
    decimal Price, int Bids, int Bidders, DateTime EndTime, string State, string? WinnerName, int? OrderId,
    string? OrderStatus, List<SecondChanceCandidate> Candidates, SecondChanceOffer? OpenOffer, string? OpenOfferBuyer,
    bool CanRelist);

public record MyBidRow(int ProductId, string Title, string Image, decimal Price, decimal? MyMax, DateTime EndTime,
    string State, int? OrderId, string? OrderStatus, DateTime? PaymentDueAt);

public record MyOfferRow(SecondChanceOffer Offer, string Title, string Image);

public record MyBids(List<MyBidRow> Active, List<MyBidRow> Won, List<MyBidRow> Lost, List<MyOfferRow> Offers, int UnpaidStrikes);

/// <summary>
/// Auctions: proxy bids, "Buy it now" on auctions, closing ended auctions, the winner's order,
/// unpaid items and second chance offers.
/// </summary>
public class AuctionService(
    CloneEbayDbContext db,
    NotificationService notifications,
    IClock clock,
    IOptions<AuctionOptions> options,
    ISecureAuditLog audit,
    ILogger<AuctionService> logger,
    Limits.LimitService limits)
{
    private AuctionOptions Opt => options.Value;

    // ------------------------------------------------------------------ helpers

    /// <summary>
    /// Locks the product row until the transaction ends. Two bids on the same auction then run one
    /// after the other, also when the app runs on more than one server.
    /// </summary>
    private async Task LockProductAsync(int productId)
    {
        if (db.Database.IsRelational())
            await db.Database.ExecuteSqlAsync(
                $"SELECT id FROM [Product] WITH (UPDLOCK, ROWLOCK) WHERE id = {productId}");
    }

    private async Task<T> InTransactionAsync<T>(Func<Task<T>> work)
    {
        var strategy = db.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync();
            var result = await work();
            if (db.Database.CurrentTransaction != null) await tx.CommitAsync();
            return result;
        });
    }

    private static string? NotLive(Product? p, int userId, DateTime now)
    {
        if (p == null || p.IsAuction != true || p.Status != ProductStatuses.Active) return "This is not an active auction.";
        if (p.AuctionStatus != null || p.AuctionEndTime <= now) return "The auction has ended.";
        if (p.SellerId == userId) return "You cannot bid on your own item.";
        return null;
    }

    public Task<int> UnpaidStrikesAsync(int userId)
    {
        var since = clock.Now.AddMonths(-12);
        return db.Orders.CountAsync(o => o.BuyerId == userId && o.CancelReason != null
                                         && o.CancelReason.StartsWith(OrderCancelReasons.Unpaid) && o.OrderDate > since);
    }

    private async Task<string?> BuyerBlockedAsync(int userId)
    {
        var strikes = await UnpaidStrikesAsync(userId);
        return strikes >= Opt.MaxUnpaidStrikes
            ? $"You have {strikes} unpaid items in the last 12 months. You cannot bid or buy auctions now. Contact support."
            : null;
    }

    private async Task<AuctionState> StateAsync(Product p)
    {
        var maxes = await db.ProxyBids.AsNoTracking().Where(x => x.ProductId == p.Id)
            .Select(x => new BidderMax(x.BidderId, x.MaxAmount, x.PlacedAt)).ToListAsync();
        var current = await db.Bids.Where(b => b.ProductId == p.Id).MaxAsync(b => b.Amount);
        return new AuctionState(p.Price ?? 0, p.ReservePrice, maxes, current);
    }

    /// <summary>Makes the order of an auction buyer. Call it inside a transaction. It reserves the stock.</summary>
    private async Task<OrderTable> NewOrderAsync(Product p, int buyerId, decimal price, string source, DateTime now)
    {
        var address = await db.Addresses.AsNoTracking().Where(a => a.UserId == buyerId)
            .OrderByDescending(a => a.IsDefault == true).ThenBy(a => a.Id).FirstOrDefaultAsync();
        var fee = address == null ? 0 : Pricing.ShippingFee(address, price);
        var changed = await db.Inventories.Where(i => i.ProductId == p.Id && i.Quantity >= 1)
            .ExecuteUpdateAsync(s => s.SetProperty(i => i.Quantity, i => i.Quantity - 1).SetProperty(i => i.LastUpdated, now));
        if (changed == 0) logger.LogWarning("Auction {ProductId} had no stock when the order was made", p.Id);

        var order = new OrderTable
        {
            BuyerId = buyerId, SellerId = p.SellerId, AddressId = address?.Id, OrderDate = now,
            Subtotal = price, ShippingFee = fee, DiscountAmount = 0, TotalPrice = price + fee,
            Status = OrderStatuses.Pending, Source = source, PaymentDueAt = now.AddDays(Opt.PaymentDays),
            Items = [new OrderItem { ProductId = p.Id, Quantity = 1, UnitPrice = price }],
        };
        db.Orders.Add(order);
        return order;
    }

    private Task NotifyWinnerAsync(int buyerId, Product p, OrderTable o, string how) =>
        notifications.NotifyAsync(buyerId, $"{how} \"{p.Title}\" for ${o.Subtotal:0.00}",
            $"Please pay before {o.PaymentDueAt:dd/MM/yyyy HH:mm}. If you do not pay, the order is cancelled and you get an unpaid item strike.",
            $"/Orders/Details/{o.Id}", "order", sendEmail: true);

    // ------------------------------------------------------------------ product page

    public async Task<AuctionView?> ViewAsync(int productId, int? userId)
    {
        var p = await db.Products.AsNoTracking().FirstOrDefaultAsync(x => x.Id == productId && x.IsAuction == true);
        if (p == null) return null;
        var now = clock.Now;
        var state = await StateAsync(p);
        var leader = ProxyBidding.Leader(state.Maxes);
        var price = state.CurrentPrice ?? p.Price ?? 0;
        var bids = await db.Bids.AsNoTracking().Include(b => b.Bidder).Where(b => b.ProductId == productId)
            .OrderByDescending(b => b.Id).Take(30).ToListAsync();
        var bidCount = await db.Bids.CountAsync(b => b.ProductId == productId);
        var isLive = p.AuctionStatus == null && p.AuctionEndTime > now && p.Status == ProductStatuses.Active;

        int? myOrder = null;
        if (userId != null && p.WinnerId == userId)
            myOrder = await db.Orders.Where(o => o.BuyerId == userId && o.Source != OrderSources.Cart
                                                 && o.Items.Any(i => i.ProductId == productId))
                .OrderByDescending(o => o.Id).Select(o => (int?)o.Id).FirstOrDefaultAsync();

        return new AuctionView(
            p.Price ?? 0, price, bidCount, state.Maxes.Count,
            p.ReservePrice != null, p.ReservePrice == null || (leader != null && leader.MaxAmount >= p.ReservePrice),
            isLive && bidCount == 0 ? p.BuyItNowPrice : null,
            p.AuctionEndTime ?? now, isLive, p.AuctionStatus, p.WinnerId, leader?.BidderId,
            userId == null ? null : state.Maxes.FirstOrDefault(m => m.BidderId == userId)?.MaxAmount,
            ProxyBidding.MinimumBid(state, userId ?? 0), myOrder,
            bids.Select(b => new BidHistoryRow(b.BidderId == userId ? "You" : ProxyBidding.MaskName(b.Bidder?.Username),
                b.Amount ?? 0, b.BidTime ?? now, b.IsAutomatic, b.BidderId == userId)).ToList());
    }

    // ------------------------------------------------------------------ bidding

    public async Task<Result<BidResult>> PlaceBidAsync(int userId, int productId, decimal maxAmount)
    {
        var blocked = await BuyerBlockedAsync(userId);
        if (blocked != null) return Result<BidResult>.Fail(blocked);

        string? title = null;
        var (outcome, error) = await InTransactionAsync(async () =>
        {
            await LockProductAsync(productId);
            var now = clock.Now;
            var p = await db.Products.FirstOrDefaultAsync(x => x.Id == productId);
            var notLive = NotLive(p, userId, now);
            if (notLive != null) return ((BidOutcome?)null, notLive);
            title = p!.Title;

            var (o, err) = ProxyBidding.Apply(await StateAsync(p), userId, maxAmount, now);
            if (o == null) return (null, err);

            var myMax = o.Maxes.First(m => m.BidderId == userId);
            var row = await db.ProxyBids.FirstOrDefaultAsync(x => x.ProductId == productId && x.BidderId == userId);
            if (row == null) db.ProxyBids.Add(new ProxyBid { ProductId = productId, BidderId = userId, MaxAmount = myMax.MaxAmount, PlacedAt = now });
            else { row.MaxAmount = myMax.MaxAmount; row.PlacedAt = now; }
            foreach (var b in o.NewBids)
                db.Bids.Add(new Bid { ProductId = productId, BidderId = b.BidderId, Amount = b.Amount, BidTime = now, IsAutomatic = b.IsAutomatic });
            await db.SaveChangesAsync();
            return (o, (string?)null);
        });
        if (outcome == null) return Result<BidResult>.Fail(error!);

        logger.LogInformation("Bid on auction {ProductId} by user {UserId}: price {Price}, leader {LeaderId}",
            productId, userId, outcome.Price, outcome.LeaderId);
        if (outcome.LeaderChanged)
            await notifications.NotifyAsync(outcome.PreviousLeaderId!.Value, "You were outbid",
                $"Somebody bid more on \"{title}\". The price is now ${outcome.Price:0.00}. Bid again before the auction ends.",
                $"/Products/Details/{productId}", "promo", sendEmail: true);

        var mine = outcome.Maxes.First(m => m.BidderId == userId).MaxAmount;
        return Result<BidResult>.Success(new BidResult(outcome.LeaderId == userId, outcome.Price, mine, outcome.ReserveMet));
    }

    /// <summary>"Buy it now" on an auction. Possible only before the first bid. It ends the auction.</summary>
    public async Task<Result<int>> BuyItNowAsync(int userId, int productId)
    {
        var blocked = await BuyerBlockedAsync(userId);
        if (blocked != null) return Result<int>.Fail(blocked);

        Product? product = null;
        var (order, error) = await InTransactionAsync(async () =>
        {
            await LockProductAsync(productId);
            var now = clock.Now;
            var p = await db.Products.FirstOrDefaultAsync(x => x.Id == productId);
            var notLive = NotLive(p, userId, now);
            if (notLive != null) return ((OrderTable?)null, notLive);
            if (p!.BuyItNowPrice == null) return (null, "This auction has no \"Buy it now\" price.");
            if (await db.Bids.AnyAsync(b => b.ProductId == productId))
                return (null, "\"Buy it now\" is not available after the first bid.");

            var o = await NewOrderAsync(p, userId, p.BuyItNowPrice.Value, OrderSources.BuyItNow, now);
            p.AuctionStatus = AuctionStatuses.Sold;
            p.WinnerId = userId;
            p.AuctionEndTime = now;
            await db.SaveChangesAsync();
            product = p;
            return (o, (string?)null);
        });
        if (order == null) return Result<int>.Fail(error!);

        audit.Write("auction", $"buy-it-now product={productId} buyer={userId} price={order.Subtotal} order={order.Id}");
        await NotifyWinnerAsync(userId, product!, order, "You bought");
        if (product!.SellerId != null)
            await notifications.NotifyAsync(product.SellerId.Value, $"\"{product.Title}\" sold with Buy it now",
                $"Price ${order.Subtotal:0.00}. The buyer must pay before {order.PaymentDueAt:dd/MM HH:mm}.",
                $"/Seller/Orders/Details/{order.Id}", "order");
        return Result<int>.Success(order.Id);
    }

    // ------------------------------------------------------------------ end of auction

    /// <summary>Closes all auctions whose end time is past. Called by a background job.</summary>
    public async Task<int> CloseEndedAsync(CancellationToken ct = default)
    {
        var now = clock.Now;
        var ids = await db.Products.AsNoTracking()
            .Where(p => p.IsAuction == true && p.AuctionStatus == null && p.AuctionEndTime <= now)
            .OrderBy(p => p.AuctionEndTime).Select(p => p.Id).Take(50).ToListAsync(ct);
        var closed = 0;
        foreach (var id in ids)
        {
            ct.ThrowIfCancellationRequested();
            if (await CloseAsync(id)) closed++;
        }
        return closed;
    }

    /// <summary>
    /// Closes one auction if it has ended. Safe with more than one server: the first server that
    /// changes the status does the work, and the others see that the status is already set.
    /// </summary>
    public async Task<bool> CloseAsync(int productId)
    {
        var notes = new List<Func<Task>>();
        var done = await InTransactionAsync(async () =>
        {
            notes.Clear();
            var now = clock.Now;
            // The claim also locks the row until the commit. A crash rolls it back, so the next run tries again.
            var claimed = await db.Products
                .Where(p => p.Id == productId && p.IsAuction == true && p.AuctionStatus == null && p.AuctionEndTime <= now)
                .ExecuteUpdateAsync(s => s.SetProperty(p => p.AuctionStatus, AuctionStatuses.Closing));
            if (claimed == 0)
            {
                await db.Database.RollbackTransactionAsync();
                return false;
            }

            var p = await db.Products.FirstAsync(x => x.Id == productId);
            var state = await StateAsync(p);
            var ranked = ProxyBidding.Ranked(state.Maxes).ToList();
            var sellerId = p.SellerId ?? 0;

            if (ranked.Count == 0)
            {
                p.AuctionStatus = AuctionStatuses.NoBids;
                notes.Add(() => notifications.NotifyAsync(sellerId, $"Auction ended with no bids: \"{p.Title}\"",
                    "You can relist the item.", "/Seller/Auctions", "order"));
            }
            else if (p.ReservePrice != null && ranked[0].MaxAmount < p.ReservePrice)
            {
                p.AuctionStatus = AuctionStatuses.ReserveNotMet;
                var top = ranked[0];
                notes.Add(() => notifications.NotifyAsync(sellerId, $"Reserve price not met: \"{p.Title}\"",
                    $"The highest bid was ${top.MaxAmount:0.00}. You can send a second chance offer to a bidder, or relist the item.",
                    "/Seller/Auctions", "order", sendEmail: true));
                foreach (var b in ranked)
                    notes.Add(() => notifications.NotifyAsync(b.BidderId, $"Auction ended: \"{p.Title}\"",
                        "The seller's reserve price was not met, so the item was not sold.", $"/Products/Details/{p.Id}", "promo"));
            }
            else
            {
                var winner = ranked[0];
                var price = state.CurrentPrice ?? p.Price ?? 0;
                var order = await NewOrderAsync(p, winner.BidderId, price, OrderSources.Auction, now);
                p.AuctionStatus = AuctionStatuses.Sold;
                p.WinnerId = winner.BidderId;
                await db.SaveChangesAsync();
                notes.Add(() => NotifyWinnerAsync(winner.BidderId, p, order, "You won"));
                notes.Add(() => notifications.NotifyAsync(sellerId, $"Your auction sold: \"{p.Title}\"",
                    $"Winning bid ${price:0.00}. The buyer must pay before {order.PaymentDueAt:dd/MM HH:mm}.",
                    $"/Seller/Orders/Details/{order.Id}", "order", sendEmail: true));
                foreach (var b in ranked.Skip(1))
                    notes.Add(() => notifications.NotifyAsync(b.BidderId, $"Auction ended: \"{p.Title}\"",
                        $"You did not win. The winning bid was ${price:0.00}.", $"/Products/Details/{p.Id}", "promo"));
                notes.Add(() => { audit.Write("auction", $"closed product={p.Id} winner={winner.BidderId} price={price} order={order.Id}"); return Task.CompletedTask; });
            }
            await db.SaveChangesAsync();
            logger.LogInformation("Auction {ProductId} closed: {Result}", p.Id, p.AuctionStatus);
            return true;
        });
        foreach (var n in notes) await n();
        return done;
    }

    // ------------------------------------------------------------------ second chance offers

    /// <summary>Bidders that can get a second chance offer, highest maximum first.</summary>
    public async Task<List<SecondChanceCandidate>> CandidatesAsync(int sellerId, int productId)
    {
        var p = await db.Products.AsNoTracking().FirstOrDefaultAsync(x => x.Id == productId && x.SellerId == sellerId);
        if (p == null || p.AuctionStatus is not (AuctionStatuses.Unpaid or AuctionStatuses.ReserveNotMet)) return [];
        if (await db.SecondChanceOffers.AnyAsync(o => o.ProductId == productId && o.Status == OfferStatuses.Pending)) return [];

        // Bidders that already had an order or an offer for this item cannot get another offer.
        var excluded = await db.Orders.Where(o => o.Items.Any(i => i.ProductId == productId)).Select(o => o.BuyerId ?? 0)
            .Union(db.SecondChanceOffers.Where(o => o.ProductId == productId).Select(o => o.BuyerId))
            .ToListAsync();
        var rows = await db.ProxyBids.AsNoTracking().Include(x => x.Bidder)
            .Where(x => x.ProductId == productId && !excluded.Contains(x.BidderId)).ToListAsync();
        return rows.OrderByDescending(r => r.MaxAmount).ThenBy(r => r.PlacedAt)
            .Select(r => new SecondChanceCandidate(r.BidderId, r.Bidder?.Username ?? "?", r.MaxAmount)).ToList();
    }

    public async Task<Result> SendSecondChanceAsync(int sellerId, int productId, int buyerId, int days)
    {
        if (!Opt.SecondChanceDays.Contains(days)) return Result.Fail("Choose a valid offer length.");
        var candidate = (await CandidatesAsync(sellerId, productId)).FirstOrDefault(c => c.BidderId == buyerId);
        if (candidate == null) return Result.Fail("You cannot send a second chance offer to this bidder now.");
        var stock = await db.Inventories.Where(i => i.ProductId == productId).Select(i => i.Quantity).FirstOrDefaultAsync();
        if ((stock ?? 0) < 1) return Result.Fail("The item has no stock. Add stock before you send an offer.");

        var now = clock.Now;
        var offer = new SecondChanceOffer
        {
            ProductId = productId, SellerId = sellerId, BuyerId = buyerId, Price = candidate.MaxAmount,
            Status = OfferStatuses.Pending, CreatedAt = now, ExpiresAt = now.AddDays(days),
        };
        db.SecondChanceOffers.Add(offer);
        await db.SaveChangesAsync();
        var title = await db.Products.Where(p => p.Id == productId).Select(p => p.Title).FirstAsync();
        await notifications.NotifyAsync(buyerId, $"Second chance offer: \"{title}\"",
            $"The seller offers you the item for your highest bid, ${offer.Price:0.00}. The offer ends on {offer.ExpiresAt:dd/MM/yyyy HH:mm}.",
            "/Bids", "promo", sendEmail: true);
        logger.LogInformation("Second chance offer {OfferId} for product {ProductId} to user {BuyerId}", offer.Id, productId, buyerId);
        return Result.Success();
    }

    public async Task<Result<int?>> RespondOfferAsync(int userId, int offerId, bool accept)
    {
        if (accept)
        {
            var blocked = await BuyerBlockedAsync(userId);
            if (blocked != null) return Result<int?>.Fail(blocked);
        }

        var notes = new List<Func<Task>>();
        var (orderId, error) = await InTransactionAsync(async () =>
        {
            notes.Clear();
            var now = clock.Now;
            var offer = await db.SecondChanceOffers.FirstOrDefaultAsync(o => o.Id == offerId && o.BuyerId == userId);
            if (offer == null || offer.Status != OfferStatuses.Pending) return ((int?)null, "This offer is not open.");
            await LockProductAsync(offer.ProductId);
            var p = await db.Products.FirstAsync(x => x.Id == offer.ProductId);
            if (offer.ExpiresAt <= now)
            {
                offer.Status = OfferStatuses.Expired;
                await db.SaveChangesAsync();
                return (null, "This offer has expired.");
            }
            if (!accept)
            {
                offer.Status = OfferStatuses.Declined;
                await db.SaveChangesAsync();
                notes.Add(() => notifications.NotifyAsync(offer.SellerId, $"Second chance offer declined: \"{p.Title}\"",
                    "You can send an offer to another bidder or relist the item.", "/Seller/Auctions", "order"));
                return (null, (string?)null);
            }
            if (p.AuctionStatus is not (AuctionStatuses.Unpaid or AuctionStatuses.ReserveNotMet))
                return (null, "The item is not available any more.");

            var order = await NewOrderAsync(p, userId, offer.Price, OrderSources.SecondChance, now);
            p.AuctionStatus = AuctionStatuses.Sold;
            p.WinnerId = userId;
            await db.SaveChangesAsync();
            offer.Status = OfferStatuses.Accepted;
            offer.OrderId = order.Id;
            await db.SaveChangesAsync();
            notes.Add(() => NotifyWinnerAsync(userId, p, order, "You bought"));
            notes.Add(() => notifications.NotifyAsync(offer.SellerId, $"Second chance offer accepted: \"{p.Title}\"",
                $"Price ${offer.Price:0.00}. The buyer must pay before {order.PaymentDueAt:dd/MM HH:mm}.",
                $"/Seller/Orders/Details/{order.Id}", "order"));
            return ((int?)order.Id, (string?)null);
        });
        foreach (var n in notes) await n();
        return error != null ? Result<int?>.Fail(error) : Result<int?>.Success(orderId);
    }

    /// <summary>Marks old offers as expired. Called by a background job.</summary>
    public async Task<int> ExpireOffersAsync(CancellationToken ct = default)
    {
        var now = clock.Now;
        var expired = await db.SecondChanceOffers.Include(o => o.Product)
            .Where(o => o.Status == OfferStatuses.Pending && o.ExpiresAt <= now).Take(100).ToListAsync(ct);
        foreach (var o in expired) o.Status = OfferStatuses.Expired;
        await db.SaveChangesAsync(ct);
        foreach (var o in expired)
            await notifications.NotifyAsync(o.SellerId, $"Second chance offer expired: \"{o.Product?.Title}\"",
                "The bidder did not answer. You can send an offer to another bidder or relist the item.", "/Seller/Auctions", "order");
        return expired.Count;
    }

    /// <summary>
    /// Called when an auction order is cancelled because the buyer did not pay. The seller can then
    /// send a second chance offer or relist.
    /// </summary>
    public async Task MarkUnpaidAsync(OrderTable o)
    {
        var ids = o.Items.Where(i => i.ProductId != null).Select(i => i.ProductId!.Value).ToList();
        await db.Products.Where(p => ids.Contains(p.Id) && p.WinnerId == o.BuyerId && p.AuctionStatus == AuctionStatuses.Sold)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.AuctionStatus, AuctionStatuses.Unpaid));
        if (o.SellerId != null)
            await notifications.NotifyAsync(o.SellerId.Value, $"Order #{o.Id}: the buyer did not pay",
                "The order is cancelled and the buyer got an unpaid item strike. You can send a second chance offer to another bidder, or relist the item.",
                "/Seller/Auctions", "order", sendEmail: true);
    }

    // ------------------------------------------------------------------ relist

    /// <summary>Lists an unsold auction again, as a new listing with a new end time.</summary>
    public Task<Result<int>> RelistAsync(int sellerId, int productId, int days) =>
        limits.LockedAsync(sellerId, () => RelistCoreAsync(sellerId, productId, days));

    private async Task<Result<int>> RelistCoreAsync(int sellerId, int productId, int days)
    {
        if (!Opt.DurationDays.Contains(days)) return Result<int>.Fail("Choose a valid auction length.");
        var p = await db.Products.AsNoTracking().FirstOrDefaultAsync(x => x.Id == productId && x.SellerId == sellerId && x.IsAuction == true);
        if (p == null) return Result<int>.Fail("Auction not found.");
        if (p.AuctionStatus is not (AuctionStatuses.NoBids or AuctionStatuses.ReserveNotMet or AuctionStatuses.Unpaid))
            return Result<int>.Fail("You can relist only an auction that ended without a sale.");
        if (await db.SecondChanceOffers.AnyAsync(o => o.ProductId == productId && o.Status == OfferStatuses.Pending))
            return Result<int>.Fail("A second chance offer is still open for this item.");
        if (await db.Products.AnyAsync(x => x.SellerId == sellerId && x.Title == p.Title && x.IsAuction == true
                                            && x.AuctionStatus == null && x.Id != p.Id))
            return Result<int>.Fail("You already have a live auction for this item.");

        var limitError = await limits.CheckAsync(sellerId, new Limits.ListingChange([], 1,
            Limits.LimitRules.ListingValue(true, p.Price ?? 0, 1, p.BuyItNowPrice)));
        if (limitError != null) return Result<int>.Fail(limitError);

        var now = clock.Now;
        var copy = new Product
        {
            Title = p.Title, Description = p.Description, Price = p.Price, Images = p.Images, CategoryId = p.CategoryId,
            SellerId = sellerId, IsAuction = true, AuctionEndTime = now.AddDays(days), Status = ProductStatuses.Active,
            Condition = p.Condition, CreatedAt = now, ReservePrice = p.ReservePrice, BuyItNowPrice = p.BuyItNowPrice,
            Inventory = new Inventory { Quantity = 1, LastUpdated = now },
        };
        db.Products.Add(copy);
        // Take the stock away from the old listing: the item now belongs to the new one.
        await db.Inventories.Where(i => i.ProductId == productId).ExecuteUpdateAsync(s => s.SetProperty(i => i.Quantity, 0));
        await db.SaveChangesAsync();
        logger.LogInformation("Auction {ProductId} relisted as {NewId}", productId, copy.Id);
        return Result<int>.Success(copy.Id);
    }

    // ------------------------------------------------------------------ lists

    public async Task<MyBids> MyBidsAsync(int userId)
    {
        var now = clock.Now;
        var mine = await db.ProxyBids.AsNoTracking().Include(x => x.Product).Where(x => x.BidderId == userId).ToListAsync();
        var productIds = mine.Select(m => m.ProductId).ToList();
        var allMaxes = await db.ProxyBids.AsNoTracking().Where(x => productIds.Contains(x.ProductId)).ToListAsync();
        var prices = await db.Bids.Where(b => productIds.Contains(b.ProductId!.Value))
            .GroupBy(b => b.ProductId).Select(g => new { Id = g.Key!.Value, Price = g.Max(b => b.Amount) ?? 0 })
            .ToDictionaryAsync(x => x.Id, x => x.Price);

        var auctionOrders = await db.Orders.AsNoTracking().Include(o => o.Items).ThenInclude(i => i.Product)
            .Where(o => o.BuyerId == userId && o.Source != OrderSources.Cart)
            .OrderByDescending(o => o.Id).ToListAsync();

        var active = new List<MyBidRow>();
        var lost = new List<MyBidRow>();
        foreach (var m in mine.OrderBy(m => m.Product!.AuctionEndTime))
        {
            var p = m.Product!;
            var leader = ProxyBidding.Leader(allMaxes.Where(x => x.ProductId == p.Id)
                .Select(x => new BidderMax(x.BidderId, x.MaxAmount, x.PlacedAt)));
            var price = prices.GetValueOrDefault(p.Id, p.Price ?? 0);
            var row = (string state) => new MyBidRow(p.Id, p.Title ?? "", p.MainImage, price, m.MaxAmount,
                p.AuctionEndTime ?? now, state, null, null, null);
            if (p.AuctionStatus == null)
                active.Add(row(p.AuctionEndTime <= now ? "Ending" : leader?.BidderId == userId
                    ? (p.ReservePrice != null && m.MaxAmount < p.ReservePrice ? "Reserve not met" : "Highest bidder")
                    : "Outbid"));
            else if (!auctionOrders.Any(o => o.Items.Any(i => i.ProductId == p.Id)))
                lost.Add(row(p.AuctionStatus == AuctionStatuses.ReserveNotMet ? "Reserve not met" : "Not won"));
        }

        var won = auctionOrders.Select(o =>
        {
            var i = o.Items.First();
            return new MyBidRow(i.ProductId ?? 0, i.Product?.Title ?? "", i.Product?.MainImage ?? "/img/placeholder.svg",
                o.Subtotal, null, o.OrderDate ?? now,
                o.Source switch { OrderSources.BuyItNow => "Bought (Buy it now)", OrderSources.SecondChance => "Second chance", _ => "Won" },
                o.Id, o.Status, o.PaymentDueAt);
        }).ToList();

        var offers = await db.SecondChanceOffers.AsNoTracking().Include(o => o.Product)
            .Where(o => o.BuyerId == userId && o.Status == OfferStatuses.Pending && o.ExpiresAt > now)
            .OrderBy(o => o.ExpiresAt).ToListAsync();

        return new MyBids(active, won, lost.OrderByDescending(l => l.EndTime).ToList(),
            offers.Select(o => new MyOfferRow(o, o.Product?.Title ?? "", o.Product?.MainImage ?? "/img/placeholder.svg")).ToList(),
            await UnpaidStrikesAsync(userId));
    }

    public async Task<List<SellerAuctionRow>> SellerAuctionsAsync(int sellerId)
    {
        var now = clock.Now;
        var products = await db.Products.AsNoTracking()
            .Where(p => p.SellerId == sellerId && p.IsAuction == true)
            .OrderBy(p => p.AuctionStatus != null).ThenByDescending(p => p.AuctionEndTime).Take(100).ToListAsync();
        var ids = products.Select(p => p.Id).ToList();
        var bidStats = await db.Bids.Where(b => ids.Contains(b.ProductId!.Value)).GroupBy(b => b.ProductId)
            .Select(g => new { Id = g.Key!.Value, Count = g.Count(), Price = g.Max(b => b.Amount) ?? 0 })
            .ToDictionaryAsync(x => x.Id);
        var bidders = await db.ProxyBids.Where(x => ids.Contains(x.ProductId)).GroupBy(x => x.ProductId)
            .Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count);
        var orders = await db.Orders.AsNoTracking().Include(o => o.Buyer).Include(o => o.Items)
            .Where(o => o.SellerId == sellerId && o.Source != OrderSources.Cart && o.Items.Any(i => ids.Contains(i.ProductId!.Value)))
            .OrderByDescending(o => o.Id).ToListAsync();
        var openOffers = await db.SecondChanceOffers.AsNoTracking().Include(o => o.Buyer)
            .Where(o => ids.Contains(o.ProductId) && o.Status == OfferStatuses.Pending).ToListAsync();

        var rows = new List<SellerAuctionRow>();
        foreach (var p in products)
        {
            var stats = bidStats.GetValueOrDefault(p.Id);
            var order = orders.FirstOrDefault(o => o.Items.Any(i => i.ProductId == p.Id));
            var offer = openOffers.FirstOrDefault(o => o.ProductId == p.Id);
            var state = p.AuctionStatus switch
            {
                null when p.AuctionEndTime <= now => "Ending",
                null => "Live",
                AuctionStatuses.Sold => order?.Status == OrderStatuses.Pending ? "Sold, waiting for payment" : "Sold",
                AuctionStatuses.NoBids => "Ended, no bids",
                AuctionStatuses.ReserveNotMet => "Ended, reserve not met",
                AuctionStatuses.Unpaid => "Buyer did not pay",
                _ => p.AuctionStatus,
            };
            var canAct = p.AuctionStatus is AuctionStatuses.Unpaid or AuctionStatuses.ReserveNotMet && offer == null;
            rows.Add(new SellerAuctionRow(p.Id, p.Title ?? "", p.MainImage, p.Price ?? 0, p.ReservePrice, p.BuyItNowPrice,
                stats?.Price ?? p.Price ?? 0, stats?.Count ?? 0, bidders.GetValueOrDefault(p.Id), p.AuctionEndTime ?? now, state,
                order?.Buyer?.Username, order?.Id, order?.Status,
                canAct ? await CandidatesAsync(sellerId, p.Id) : [], offer, offer?.Buyer?.Username,
                p.AuctionStatus is AuctionStatuses.NoBids or AuctionStatuses.ReserveNotMet or AuctionStatuses.Unpaid && offer == null));
        }
        return rows;
    }
}
