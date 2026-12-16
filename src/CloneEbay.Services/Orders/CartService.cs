using CloneEbay.Data;
using CloneEbay.Data.Entities;
using CloneEbay.Services.Common;
using Microsoft.EntityFrameworkCore;

namespace CloneEbay.Services.Orders;

public record CartEntry(int ProductId, int Quantity);

/// <summary>
/// Server cart (CartItem table) for signed-in users. The web layer keeps a local cart (cookie)
/// for guests and merges it into this cart at sign-in.
/// </summary>
public class CartService(CloneEbayDbContext db)
{
    public async Task<List<CartEntry>> GetAsync(int userId) =>
        await db.CartItems.AsNoTracking().Where(c => c.UserId == userId)
            .OrderBy(c => c.AddedAt).Select(c => new CartEntry(c.ProductId, c.Quantity)).ToListAsync();

    public async Task<int> CountAsync(int userId) =>
        await db.CartItems.Where(c => c.UserId == userId).SumAsync(c => (int?)c.Quantity) ?? 0;

    /// <summary>Checks that the product can go into a cart. Returns the max quantity allowed.</summary>
    public async Task<Result<int>> CheckProductAsync(int productId, int? userId)
    {
        var p = await db.Products.AsNoTracking().Include(x => x.Inventory)
            .FirstOrDefaultAsync(x => x.Id == productId);
        if (p == null || p.Status != ProductStatuses.Active) return Result<int>.Fail("This product is not available.");
        if (userId != null && p.SellerId == userId) return Result<int>.Fail("You cannot buy your own product.");
        var stock = p.Inventory?.Quantity ?? 0;
        if (stock <= 0) return Result<int>.Fail("This product is out of stock.");
        if (p.IsAuction == true)
            return Result<int>.Fail("Auction items cannot go into the cart. Place a bid, or use \"Buy it now\" on the item page.");
        return Result<int>.Success(stock);
    }

    public async Task<Result> AddAsync(int userId, int productId, int quantity)
    {
        var check = await CheckProductAsync(productId, userId);
        if (!check.Ok) return Result.Fail(check.Error!);

        var item = await db.CartItems.FirstOrDefaultAsync(c => c.UserId == userId && c.ProductId == productId);
        if (item == null)
        {
            item = new CartItem { UserId = userId, ProductId = productId, AddedAt = DateTime.Now };
            db.CartItems.Add(item);
        }
        item.Quantity = Math.Clamp(item.Quantity + quantity, 1, check.Value);
        await db.SaveChangesAsync();
        return Result.Success();
    }

    public async Task SetQuantityAsync(int userId, int productId, int quantity)
    {
        var item = await db.CartItems.FirstOrDefaultAsync(c => c.UserId == userId && c.ProductId == productId);
        if (item == null) return;
        if (quantity <= 0) db.CartItems.Remove(item);
        else
        {
            var check = await CheckProductAsync(productId, userId);
            item.Quantity = check.Ok ? Math.Min(quantity, check.Value) : quantity;
        }
        await db.SaveChangesAsync();
    }

    public Task RemoveAsync(int userId, int productId) =>
        db.CartItems.Where(c => c.UserId == userId && c.ProductId == productId).ExecuteDeleteAsync();

    public Task ClearAsync(int userId, IEnumerable<int>? productIds = null)
    {
        var q = db.CartItems.Where(c => c.UserId == userId);
        if (productIds != null)
        {
            var ids = productIds.ToList();
            q = q.Where(c => ids.Contains(c.ProductId));
        }
        return q.ExecuteDeleteAsync();
    }

    public async Task MergeAsync(int userId, IEnumerable<CartEntry> local)
    {
        foreach (var e in local) await AddAsync(userId, e.ProductId, e.Quantity);
    }

    /// <summary>Loads product data and prices for cart entries. Unavailable products are skipped.</summary>
    public async Task<List<PricedLine>> PriceAsync(IEnumerable<CartEntry> entries, int? userId)
    {
        var list = entries.ToList();
        var ids = list.Select(e => e.ProductId).ToList();
        var products = await db.Products.AsNoTracking()
            .Where(p => ids.Contains(p.Id) && p.Status == ProductStatuses.Active)
            .Select(p => new
            {
                p.Id, p.Title, p.Images, p.Price, p.IsAuction, SellerId = p.SellerId ?? 0,
                SellerName = p.Seller!.Store != null ? p.Seller.Store.StoreName : p.Seller.Username,
                Stock = p.Inventory != null ? p.Inventory.Quantity ?? 0 : 0,
            }).ToListAsync();

        var lines = new List<PricedLine>();
        foreach (var e in list)
        {
            var p = products.FirstOrDefault(x => x.Id == e.ProductId);
            if (p == null) continue;
            if (p.IsAuction == true) continue;
            var price = p.Price ?? 0;
            lines.Add(new PricedLine(p.Id, p.Title ?? "", CloneEbay.Services.Catalog.CatalogService.FirstImage(p.Images),
                p.SellerId, p.SellerName ?? "", Math.Min(e.Quantity, Math.Max(p.Stock, 0)), price, p.Stock));
        }
        return lines;
    }
}
