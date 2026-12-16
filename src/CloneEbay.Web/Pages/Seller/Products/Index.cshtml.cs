using CloneEbay.Services.Common;
using CloneEbay.Services.Selling;
using CloneEbay.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace CloneEbay.Web.Pages.Seller.Products;

public class IndexModel(SellerService seller) : AppPageModel
{
    public PagedList<SellerProductRow> Products { get; private set; } = null!;
    [BindProperty(SupportsGet = true)] public string? Q { get; set; }
    [BindProperty(SupportsGet = true)] public string? Status { get; set; }

    public async Task OnGetAsync(int page = 1) => Products = await seller.ProductsAsync(Me, Q, Status, page);

    public async Task<IActionResult> OnPostHideAsync(int id, bool hidden)
    {
        var r = await seller.SetHiddenAsync(Me, id, hidden);
        if (r.Ok) Flash(hidden ? "The product is hidden." : "The product is visible again."); else FlashError(r.Error!);
        return Back("/Seller/Products");
    }

    public async Task<IActionResult> OnPostDeleteAsync(int id)
    {
        var r = await seller.DeleteAsync(id, Me);
        if (!r.Ok) FlashError(r.Error!);
        else Flash(r.Value ? "The product is deleted." : "This product is in orders, so we hid it instead of deleting it.");
        return Back("/Seller/Products");
    }
}
