using System.Globalization;
using CloneEbay.Data;
using CloneEbay.Data.Entities;
using CloneEbay.Services.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace CloneEbay.Services.Selling;

public class ProductInput
{
    public int Id { get; set; }
    public string Title { get; set; } = "";
    public string? Description { get; set; }
    public decimal Price { get; set; }
    public int CategoryId { get; set; }
    public string? Condition { get; set; }
    public int Quantity { get; set; }
    public bool IsAuction { get; set; }
    public DateTime? AuctionEndTime { get; set; }
    public decimal? ReservePrice { get; set; }
    public decimal? BuyItNowPrice { get; set; }
    public List<string> Images { get; set; } = [];
}

public record SellerDashboard(int ActiveProducts, int HiddenProducts, int LowStock, int OrdersToConfirm, int OrdersToShip,
    int OpenDisputes, decimal RevenueThisMonth, int OrdersThisMonth, double AvgRating, int ReviewCount,
    List<OrderTable> RecentOrders);

public record SalesRow(string Label, DateTime Start, int Orders, decimal Revenue);

public record SellerProductRow(int Id, string Title, string Image, decimal Price, string Status, int Stock,
    bool IsAuction, DateTime? CreatedAt, int Sold);

public class SellerService(CloneEbayDbContext db, ILogger<SellerService> logger, Microsoft.Extensions.Options.IOptions<Auctions.AuctionOptions> auctionOptions,
    Limits.LimitService limits)
{
    /// <summary>Statuses that count as a sale.</summary>
    public static readonly string[] SoldStatuses =
        [OrderStatuses.Processing, OrderStatuses.Confirmed, OrderStatuses.Shipped, OrderStatuses.Delivered];

    public Task<Store?> StoreAsync(int sellerId) => db.Stores.FirstOrDefaultAsync(s => s.SellerId == sellerId);

    public async Task SaveStoreAsync(int sellerId, string name, string? description, string? bannerUrl)
    {
        var s = await StoreAsync(sellerId);
        if (s == null) db.Stores.Add(s = new Store { SellerId = sellerId });
        s.StoreName = name.Trim();
        s.Description = description;
        if (bannerUrl != null) s.BannerImageUrl = bannerUrl;
        await db.SaveChangesAsync();
    }

    // ---------------------------------------------------------------- products

    public async Task<PagedList<SellerProductRow>> ProductsAsync(int sellerId, string? q, string? status, int page, int pageSize = 20)
    {
        var query = db.Products.AsNoTracking().Where(p => p.SellerId == sellerId);
        if (!string.IsNullOrWhiteSpace(q)) query = query.Where(p => p.Title!.Contains(q));
        if (!string.IsNullOrEmpty(status)) query = query.Where(p => p.Status == status);
        if (status == "lowstock") query = db.Products.AsNoTracking().Where(p => p.SellerId == sellerId && p.Inventory!.Quantity <= 3);
        page = Math.Max(1, page);
        var total = await query.CountAsync();
        var rows = await query.OrderByDescending(p => p.Id).Skip((page - 1) * pageSize).Take(pageSize)
            .Select(p => new
            {
                p.Id, p.Title, p.Images, p.Price, p.Status, p.IsAuction, p.CreatedAt,
                Stock = p.Inventory != null ? p.Inventory.Quantity ?? 0 : 0,
                Sold = db.OrderItems.Where(i => i.ProductId == p.Id && SoldStatuses.Contains(i.Order!.Status!))
                    .Sum(i => (int?)i.Quantity) ?? 0,
            }).ToListAsync();
        return new PagedList<SellerProductRow>
        {
            Items = rows.Select(r => new SellerProductRow(r.Id, r.Title ?? "", Catalog.CatalogService.FirstImage(r.Images),
                r.Price ?? 0, r.Status, r.Stock, r.IsAuction == true, r.CreatedAt, r.Sold)).ToList(),
            Page = page, PageSize = pageSize, TotalCount = total,
        };
    }

    private static bool SameMinute(DateTime? a, DateTime? b) => a?.ToString("yyyyMMddHHmm") == b?.ToString("yyyyMMddHHmm");

    public Task<Product?> ProductAsync(int sellerId, int productId) =>
        db.Products.Include(p => p.Inventory).FirstOrDefaultAsync(p => p.Id == productId && p.SellerId == sellerId);

    /// <summary>Saves a listing. The selling limit check and the save run under a lock on the seller.</summary>
    public Task<Result<int>> SaveProductAsync(int sellerId, ProductInput input) =>
        limits.LockedAsync(sellerId, () => SaveProductCoreAsync(sellerId, input));

    private async Task<Result<int>> SaveProductCoreAsync(int sellerId, ProductInput input)
    {
        var seller = await db.Users.AsNoTracking().FirstAsync(u => u.Id == sellerId);
        if (seller.Role != Roles.Seller || seller.SellerStatus != SellerStatuses.Approved)
            return Result<int>.Fail("Only verified sellers can list products.");
        if (input.IsAuction)
        {
            if (input.AuctionEndTime == null || input.AuctionEndTime <= DateTime.Now.AddMinutes(5))
                return Result<int>.Fail("The auction end time must be at least 5 minutes from now.");
            if (input.AuctionEndTime > DateTime.Now.AddDays(30))
                return Result<int>.Fail("An auction can run for 30 days at most.");
            if (input.ReservePrice != null && input.ReservePrice <= input.Price)
                return Result<int>.Fail("The reserve price must be higher than the start price.");
            var minBin = Math.Round(input.Price * auctionOptions.Value.BuyItNowMinRatio, 2);
            if (input.BuyItNowPrice != null && input.BuyItNowPrice < minBin)
                return Result<int>.Fail($"The \"Buy it now\" price must be at least ${minBin:0.00} (30% more than the start price).");
            if (input.BuyItNowPrice != null && input.ReservePrice != null && input.BuyItNowPrice <= input.ReservePrice)
                return Result<int>.Fail("The \"Buy it now\" price must be higher than the reserve price.");
        }
        else
        {
            input.ReservePrice = null;
            input.BuyItNowPrice = null;
        }
        if (!await db.Categories.AnyAsync(c => c.Id == input.CategoryId)) return Result<int>.Fail("Choose a category.");
        decimal? oldBin = null;
        if (input.Id > 0) oldBin = await db.Products.Where(x => x.Id == input.Id && x.SellerId == sellerId).Select(x => x.BuyItNowPrice).FirstOrDefaultAsync();
        if (input.IsAuction && input.BuyItNowPrice != null && oldBin == null)
        {
            var binError = await limits.CheckBuyItNowAsync(sellerId);
            if (binError != null) return Result<int>.Fail(binError);
        }

        Product p;
        if (input.Id > 0)
        {
            var found = await ProductAsync(sellerId, input.Id);
            if (found == null) return Result<int>.Fail("Product not found.");
            p = found;
            if (p.IsAuction == true && p.AuctionStatus != null &&
                (!input.IsAuction || p.Price != input.Price || !SameMinute(p.AuctionEndTime, input.AuctionEndTime)
                 || p.ReservePrice != input.ReservePrice || p.BuyItNowPrice != input.BuyItNowPrice))
                return Result<int>.Fail("This auction has ended. You cannot change the auction details. Use \"Relist\" in Seller hub > Auctions.");
            if (p.IsAuction == true && await db.Bids.AnyAsync(b => b.ProductId == p.Id) &&
                (!input.IsAuction || p.Price != input.Price || !SameMinute(p.AuctionEndTime, input.AuctionEndTime)
                 || p.ReservePrice != input.ReservePrice || p.BuyItNowPrice != input.BuyItNowPrice))
                return Result<int>.Fail("This auction already has bids: you cannot change the format, prices or end time.");
        }
        else
        {
            p = new Product { SellerId = sellerId, CreatedAt = DateTime.Now, Status = ProductStatuses.Active };
            db.Products.Add(p);
        }

        p.Title = input.Title.Trim();
        p.Description = input.Description;
        p.Price = input.Price;
        p.CategoryId = input.CategoryId;
        p.Condition = input.Condition;
        p.IsAuction = input.IsAuction;
        p.AuctionEndTime = input.IsAuction ? input.AuctionEndTime : null;
        p.ReservePrice = input.ReservePrice;
        p.BuyItNowPrice = input.BuyItNowPrice;
        p.Images = string.Join('\n', input.Images.Where(i => !string.IsNullOrWhiteSpace(i)).Select(i => i.Trim()).Take(8));
        p.Inventory ??= new Inventory();
        // An auction sells exactly one item.
        p.Inventory.Quantity = input.IsAuction ? (p.AuctionStatus == null ? 1 : p.Inventory.Quantity ?? 0) : Math.Max(0, input.Quantity);
        p.Inventory.LastUpdated = DateTime.Now;
        if (p.Status == ProductStatuses.Active && (p.IsAuction != true || p.AuctionStatus == null))
        {
            var qty = p.Inventory.Quantity ?? 0;
            var change = new Limits.ListingChange(input.Id > 0 ? [p.Id] : [], Limits.LimitRules.ListingItems(input.IsAuction, qty),
                Limits.LimitRules.ListingValue(input.IsAuction, input.Price, qty, input.BuyItNowPrice));
            var limitError = await limits.CheckAsync(sellerId, change);
            if (limitError != null) return Result<int>.Fail(limitError);
        }
        await db.SaveChangesAsync();
        logger.LogInformation("Seller {SellerId} saved product {ProductId}", sellerId, p.Id);
        return Result<int>.Success(p.Id);
    }

    public Task<Result> SetHiddenAsync(int sellerId, int productId, bool hidden) =>
        limits.LockedAsync(sellerId, () => SetHiddenCoreAsync(sellerId, productId, hidden));

    private async Task<Result> SetHiddenCoreAsync(int sellerId, int productId, bool hidden)
    {
        var p = await ProductAsync(sellerId, productId);
        if (p == null) return Result.Fail("Product not found.");
        if (p.Status == ProductStatuses.Banned) return Result.Fail("An admin hid this product. Contact support.");
        if (!hidden && p.Status != ProductStatuses.Active && (p.IsAuction != true || p.AuctionStatus == null))
        {
            var qty = p.Inventory?.Quantity ?? 0;
            var limitError = await limits.CheckAsync(sellerId, new Limits.ListingChange([],
                Limits.LimitRules.ListingItems(p.IsAuction == true, qty), Limits.LimitRules.ListingValue(p.IsAuction == true, p.Price ?? 0, qty, p.BuyItNowPrice)));
            if (limitError != null) return Result.Fail(limitError);
        }
        p.Status = hidden ? ProductStatuses.Hidden : ProductStatuses.Active;
        await db.SaveChangesAsync();
        return Result.Success();
    }

    /// <summary>Deletes a product. A product that is in orders is only hidden, to keep order history.</summary>
    public async Task<Result<bool>> DeleteAsync(int productId, int? sellerId)
    {
        var p = await db.Products.Include(x => x.Inventory)
            .FirstOrDefaultAsync(x => x.Id == productId && (sellerId == null || x.SellerId == sellerId));
        if (p == null) return Result<bool>.Fail("Product not found.");
        if (await db.OrderItems.AnyAsync(i => i.ProductId == productId) || await db.Reviews.AnyAsync(r => r.ProductId == productId))
        {
            if (p.Status == ProductStatuses.Active) p.Status = ProductStatuses.Hidden;
            await db.SaveChangesAsync();
            return Result<bool>.Success(false);
        }
        await db.CartItems.Where(c => c.ProductId == productId).ExecuteDeleteAsync();
        await db.Bids.Where(c => c.ProductId == productId).ExecuteDeleteAsync();
        await db.Coupons.Where(c => c.ProductId == productId).ExecuteDeleteAsync();
        if (p.Inventory != null) db.Inventories.Remove(p.Inventory);
        db.Products.Remove(p);
        await db.SaveChangesAsync();
        return Result<bool>.Success(true);
    }

    public Task<Result> UpdateStockAsync(int sellerId, Dictionary<int, int> quantities) =>
        limits.LockedAsync(sellerId, async () =>
        {
            var ids = quantities.Keys.ToList();
            var inv = await db.Products.Include(p => p.Inventory)
                .Where(p => p.SellerId == sellerId && ids.Contains(p.Id) && p.IsAuction != true).ToListAsync();
            var active = inv.Where(p => p.Status == ProductStatuses.Active).ToList();
            var change = new Limits.ListingChange(active.Select(p => p.Id).ToList(),
                active.Sum(p => Math.Max(0, quantities[p.Id])), active.Sum(p => (p.Price ?? 0) * Math.Max(0, quantities[p.Id])));
            var limitError = await limits.CheckAsync(sellerId, change);
            if (limitError != null) return Result.Fail(limitError);
            foreach (var p in inv)
            {
                p.Inventory ??= new Inventory();
                p.Inventory.Quantity = Math.Max(0, quantities[p.Id]);
                p.Inventory.LastUpdated = DateTime.Now;
            }
            await db.SaveChangesAsync();
            return Result.Success();
        });

    // ---------------------------------------------------------------- coupons

    public Task<List<Coupon>> CouponsAsync(int sellerId) =>
        db.Coupons.AsNoTracking().Include(c => c.Product).Where(c => c.SellerId == sellerId)
            .OrderByDescending(c => c.Id).ToListAsync();

    public async Task<Result> CreateCouponAsync(int? sellerId, Coupon c)
    {
        c.Code = (c.Code ?? "").Trim().ToUpperInvariant();
        if (c.Code.Length < 3) return Result.Fail("The code must have at least 3 characters.");
        if (c.DiscountPercent is null or <= 0 or > 90) return Result.Fail("Discount must be from 1% to 90%.");
        if (c.EndDate <= c.StartDate) return Result.Fail("The end date must be after the start date.");
        if (await db.Coupons.AnyAsync(x => x.Code == c.Code)) return Result.Fail("This code already exists.");
        if (c.ProductId != null && sellerId != null && !await db.Products.AnyAsync(p => p.Id == c.ProductId && p.SellerId == sellerId))
            return Result.Fail("Choose one of your products.");
        c.Id = 0;
        c.SellerId = sellerId;
        c.UsedCount = 0;
        db.Coupons.Add(c);
        await db.SaveChangesAsync();
        return Result.Success();
    }

    public Task DeleteCouponAsync(int? sellerId, int couponId) =>
        db.Coupons.Where(c => c.Id == couponId && c.SellerId == sellerId).ExecuteDeleteAsync();

    // ---------------------------------------------------------------- dashboard & reports

    public async Task<SellerDashboard> DashboardAsync(int sellerId)
    {
        var monthStart = new DateTime(DateTime.Now.Year, DateTime.Now.Month, 1);
        var products = db.Products.Where(p => p.SellerId == sellerId);
        var orders = db.Orders.Where(o => o.SellerId == sellerId);
        var month = orders.Where(o => o.OrderDate >= monthStart && SoldStatuses.Contains(o.Status!));
        var reviews = db.Reviews.Where(r => r.Product!.SellerId == sellerId && !r.IsHidden);

        return new SellerDashboard(
            await products.CountAsync(p => p.Status == ProductStatuses.Active),
            await products.CountAsync(p => p.Status != ProductStatuses.Active),
            await products.CountAsync(p => p.Status == ProductStatuses.Active && p.Inventory!.Quantity <= 3),
            await orders.CountAsync(o => o.Status == OrderStatuses.Processing),
            await orders.CountAsync(o => o.Status == OrderStatuses.Confirmed),
            await db.Disputes.CountAsync(d => d.Order!.SellerId == sellerId && d.Status != CaseStatuses.Closed)
                + await db.ReturnRequests.CountAsync(r => r.Order!.SellerId == sellerId && r.Status != ReturnStatuses.Closed),
            await month.SumAsync(o => (decimal?)(o.Subtotal - o.DiscountAmount - o.RefundedAmount)) ?? 0,
            await month.CountAsync(),
            await reviews.AverageAsync(r => (double?)r.Rating) ?? 0,
            await reviews.CountAsync(),
            await orders.AsNoTracking().Include(o => o.Buyer).OrderByDescending(o => o.Id).Take(8).ToListAsync());
    }

    /// <summary>Sales per week (last 12 weeks) or per month (last 12 months). Revenue = subtotal - discount - refunds.</summary>
    public async Task<List<SalesRow>> SalesAsync(int? sellerId, string period)
    {
        var today = DateTime.Today;
        DateTime from = period == "week"
            ? StartOfWeek(today).AddDays(-7 * 11)
            : new DateTime(today.Year, today.Month, 1).AddMonths(-11);

        var q = db.Orders.Where(o => o.OrderDate >= from && SoldStatuses.Contains(o.Status!));
        if (sellerId != null) q = q.Where(o => o.SellerId == sellerId);
        var data = await q.Select(o => new { o.OrderDate, Revenue = o.Subtotal - o.DiscountAmount - o.RefundedAmount }).ToListAsync();

        var rows = new List<SalesRow>();
        for (var i = 0; i < 12; i++)
        {
            var start = period == "week" ? from.AddDays(7 * i) : from.AddMonths(i);
            var end = period == "week" ? start.AddDays(7) : start.AddMonths(1);
            var inRange = data.Where(d => d.OrderDate >= start && d.OrderDate < end).ToList();
            var label = period == "week"
                ? $"W{ISOWeek.GetWeekOfYear(start)} ({start:dd/MM})"
                : start.ToString("MM/yyyy");
            rows.Add(new SalesRow(label, start, inRange.Count, inRange.Sum(d => d.Revenue)));
        }
        return rows;
    }

    public static DateTime StartOfWeek(DateTime d) => d.Date.AddDays(-(((int)d.DayOfWeek + 6) % 7));

    public Task<List<Review>> ReviewsAsync(int sellerId) =>
        db.Reviews.AsNoTracking().Include(r => r.Product).Include(r => r.Reviewer)
            .Where(r => r.Product!.SellerId == sellerId).OrderByDescending(r => r.CreatedAt).Take(200).ToListAsync();
}
