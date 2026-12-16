using CloneEbay.Services.Orders;
using CloneEbay.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace CloneEbay.Web.Pages.Cart;

public class IndexModel(CartService cart) : AppPageModel
{
    public List<SellerGroupTotal> Groups { get; private set; } = [];
    public decimal Subtotal => Groups.Sum(g => g.Subtotal);

    public async Task OnGetAsync()
    {
        var entries = MeOrNull == null ? LocalCart.Read(Request) : await cart.GetAsync(Me);
        var lines = await cart.PriceAsync(entries, MeOrNull);
        Groups = Pricing.Calculate(lines, null, null, DateTime.Now);
    }

    public async Task<IActionResult> OnPostUpdateAsync(int productId, int quantity)
    {
        if (MeOrNull == null) LocalCart.Set(Request, Response, productId, quantity);
        else await cart.SetQuantityAsync(Me, productId, quantity);
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostRemoveAsync(int productId)
    {
        if (MeOrNull == null) LocalCart.Set(Request, Response, productId, 0);
        else await cart.RemoveAsync(Me, productId);
        Flash("Removed from your cart.");
        return RedirectToPage();
    }
}
