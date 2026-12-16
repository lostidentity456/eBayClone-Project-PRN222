using CloneEbay.Services.Common;
using CloneEbay.Services.Selling;
using CloneEbay.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace CloneEbay.Web.Pages.Seller;

public class InventoryModel(SellerService seller) : AppPageModel
{
    public PagedList<SellerProductRow> Products { get; private set; } = null!;
    [BindProperty(SupportsGet = true)] public bool LowStock { get; set; }
    [BindProperty] public Dictionary<int, int> Stock { get; set; } = [];

    public async Task OnGetAsync(int page = 1) =>
        Products = await seller.ProductsAsync(Me, null, LowStock ? "lowstock" : null, page, 50);

    public async Task<IActionResult> OnPostAsync()
    {
        var r = await seller.UpdateStockAsync(Me, Stock);
        if (r.Ok) Flash($"Stock updated for {Stock.Count} products."); else FlashError(r.Error!);
        return Back("/Seller/Inventory");
    }
}
