using CloneEbay.Data;
using CloneEbay.Data.Entities;
using CloneEbay.Services.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace CloneEbay.Services.Catalog;

public class ProductFilter
{
    public string? Q { get; set; }
    public int? CategoryId { get; set; }
    public decimal? MinPrice { get; set; }
    public decimal? MaxPrice { get; set; }
    public string? Condition { get; set; }
    /// <summary>all | buy | auction</summary>
    public string? Format { get; set; }
    /// <summary>newest | price_asc | price_desc | rating | ending</summary>
    public string? Sort { get; set; }
    public int? SellerId { get; set; }
    public int Page { get; set; } = 1;
    public int PageSize { get; set; } = 24;
}

public record ProductCard(int Id, string Title, decimal Price, string Image, bool IsAuction, DateTime? AuctionEndTime,
    decimal? TopBid, double AvgRating, int ReviewCount, string? Condition, string SellerName, int Stock);

public record ProductDetail(Product Product, string SellerName, Store? Store, Feedback? SellerFeedback,
    double AvgRating, int ReviewCount, int Stock, decimal? TopBid, int BidCount, List<Review> Reviews,
    List<Bid> RecentBids, List<Coupon> Coupons);

public class CatalogService(CloneEbayDbContext db, IMemoryCache cache)
{
    public Task<List<Category>> CategoriesAsync() =>
        cache.GetOrCreateAsync("categories", e =>
        {
            e.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(10);
            return db.Categories.AsNoTracking().OrderBy(c => c.Name).ToListAsync();
        })!;

    public void ClearCategoryCache() => cache.Remove("categories");

    public async Task<PagedList<ProductCard>> SearchAsync(ProductFilter f)
    {
        f.Page = Math.Max(1, f.Page);
        f.PageSize = Math.Clamp(f.PageSize, 1, 100);

        var now = DateTime.Now;
        var q = db.Products.AsNoTracking()
            .Where(p => p.Status == ProductStatuses.Active && p.Seller!.IsLocked == false)
            // Ended auctions are not for sale any more.
            .Where(p => p.IsAuction != true || (p.AuctionStatus == null && p.AuctionEndTime > now));

        if (!string.IsNullOrWhiteSpace(f.Q))
        {
            var term = f.Q.Trim();
            q = q.Where(p => p.Title!.Contains(term) || p.Description!.Contains(term));
        }
        if (f.CategoryId.HasValue) q = q.Where(p => p.CategoryId == f.CategoryId);
        if (f.SellerId.HasValue) q = q.Where(p => p.SellerId == f.SellerId);
        if (f.MinPrice.HasValue) q = q.Where(p => p.Price >= f.MinPrice);
        if (f.MaxPrice.HasValue) q = q.Where(p => p.Price <= f.MaxPrice);
        if (!string.IsNullOrWhiteSpace(f.Condition)) q = q.Where(p => p.Condition == f.Condition);
        if (f.Format == "auction") q = q.Where(p => p.IsAuction == true && p.AuctionEndTime > DateTime.Now);
        else if (f.Format == "buy") q = q.Where(p => p.IsAuction != true);

        var projected = q.Select(p => new
        {
            p.Id, p.Title, p.Price, p.Images, p.IsAuction, p.AuctionEndTime, p.Condition, p.CreatedAt,
            SellerName = p.Seller!.Store != null ? p.Seller.Store.StoreName : p.Seller.Username,
            TopBid = p.Bids.Max(b => (decimal?)b.Amount),
            Avg = p.Reviews.Where(r => !r.IsHidden).Average(r => (double?)r.Rating),
            Count = p.Reviews.Count(r => !r.IsHidden),
            Stock = p.Inventory != null ? p.Inventory.Quantity ?? 0 : 0,
        });

        projected = f.Sort switch
        {
            "price_asc" => projected.OrderBy(p => p.Price),
            "price_desc" => projected.OrderByDescending(p => p.Price),
            "rating" => projected.OrderByDescending(p => p.Avg).ThenByDescending(p => p.Count),
            "ending" => projected.OrderBy(p => p.IsAuction == true ? 0 : 1).ThenBy(p => p.AuctionEndTime),
            _ => projected.OrderByDescending(p => p.CreatedAt).ThenByDescending(p => p.Id),
        };

        var total = await projected.CountAsync();
        var rows = await projected.Skip((f.Page - 1) * f.PageSize).Take(f.PageSize).ToListAsync();

        var items = rows.Select(r => new ProductCard(r.Id, r.Title ?? "", r.Price ?? 0,
            FirstImage(r.Images), r.IsAuction == true, r.AuctionEndTime, r.TopBid, r.Avg ?? 0, r.Count,
            r.Condition, r.SellerName ?? "", r.Stock)).ToList();

        return new PagedList<ProductCard> { Items = items, Page = f.Page, PageSize = f.PageSize, TotalCount = total };
    }

    public async Task<ProductDetail?> DetailAsync(int id, bool includeInactive = false)
    {
        var p = await db.Products.AsNoTracking()
            .Include(x => x.Category)
            .Include(x => x.Seller).ThenInclude(s => s!.Store)
            .Include(x => x.Inventory)
            .FirstOrDefaultAsync(x => x.Id == id);
        if (p == null || (!includeInactive && p.Status != ProductStatuses.Active)) return null;

        var reviews = await db.Reviews.AsNoTracking().Include(r => r.Reviewer)
            .Where(r => r.ProductId == id && !r.IsHidden)
            .OrderByDescending(r => r.CreatedAt).Take(50).ToListAsync();
        var stats = await db.Reviews.Where(r => r.ProductId == id && !r.IsHidden)
            .GroupBy(_ => 1).Select(g => new { Avg = g.Average(r => (double)r.Rating!), Count = g.Count() })
            .FirstOrDefaultAsync();

        var bids = await db.Bids.AsNoTracking().Include(b => b.Bidder)
            .Where(b => b.ProductId == id).OrderByDescending(b => b.Amount).Take(10).ToListAsync();
        var bidCount = await db.Bids.CountAsync(b => b.ProductId == id);

        var feedback = await db.Feedbacks.AsNoTracking().FirstOrDefaultAsync(f => f.SellerId == p.SellerId);
        var now = DateTime.Now;
        var coupons = await db.Coupons.AsNoTracking()
            .Where(c => (c.ProductId == id || (c.ProductId == null && c.SellerId == p.SellerId))
                        && c.StartDate <= now && c.EndDate >= now && (c.MaxUsage == null || c.UsedCount < c.MaxUsage))
            .ToListAsync();

        return new ProductDetail(p, p.Seller?.Store?.StoreName ?? p.Seller?.Username ?? "", p.Seller?.Store, feedback,
            stats?.Avg ?? 0, stats?.Count ?? 0, p.Inventory?.Quantity ?? 0, bids.FirstOrDefault()?.Amount,
            bidCount, reviews, bids, coupons);
    }

    public static string FirstImage(string? images) =>
        (images ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .FirstOrDefault() ?? "/img/placeholder.svg";
}
