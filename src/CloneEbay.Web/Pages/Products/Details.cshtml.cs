using CloneEbay.Services.Auctions;
using CloneEbay.Services.Catalog;
using CloneEbay.Services.Interaction;
using CloneEbay.Services.Orders;
using CloneEbay.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace CloneEbay.Web.Pages.Products;

public class DetailsModel(CatalogService catalog, CartService cart, AuctionService auctions, ReviewService reviews, CloneEbay.Services.Cases.CaseService cases) : AppPageModel
{
    public ProductDetail Detail { get; private set; } = null!;
    public bool CanReview { get; private set; }
    public bool IsOwner { get; private set; }
    public AuctionView? Auction { get; private set; }
    public CloneEbay.Services.Cases.ReturnPolicy Policy { get; private set; } = CloneEbay.Services.Cases.ReturnPolicy.Default;

    public async Task<IActionResult> OnGetAsync(int id)
    {
        // Show the result at once when the end time is past (the background job may not have run yet).
        await auctions.CloseAsync(id);
        var d = await catalog.DetailAsync(id, includeInactive: User.IsAdmin());
        if (d == null)
        {
            // The seller can see a hidden product of their own.
            d = await catalog.DetailAsync(id, includeInactive: true);
            if (d == null || d.Product.SellerId != MeOrNull) return NotFound();
        }
        Detail = d;
        Policy = await cases.PolicyAsync(d.Product.SellerId ?? 0);
        IsOwner = MeOrNull != null && d.Product.SellerId == MeOrNull;
        if (MeOrNull != null) CanReview = await reviews.CanReviewAsync(Me, id);
        if (d.Product.IsAuction == true)
        {
            Auction = await auctions.ViewAsync(id, MeOrNull);
        }
        return Page();
    }

    public async Task<IActionResult> OnPostAddToCartAsync(int id, int quantity = 1, bool buyNow = false)
    {
        quantity = Math.Max(1, quantity);
        if (MeOrNull == null)
        {
            var check = await cart.CheckProductAsync(id, null);
            if (!check.Ok) { FlashError(check.Error!); return RedirectToPage(new { id }); }
            LocalCart.Add(Request, Response, id, quantity, check.Value);
        }
        else
        {
            var r = await cart.AddAsync(Me, id, quantity);
            if (!r.Ok) { FlashError(r.Error!); return RedirectToPage(new { id }); }
        }
        if (buyNow) return MeOrNull == null ? Redirect("/Account/Login?ReturnUrl=%2FCheckout") : Redirect("/Checkout");
        Flash("Added to your cart.");
        return RedirectToPage(new { id });
    }

    public async Task<IActionResult> OnPostBidAsync(int id, decimal maxAmount)
    {
        if (MeOrNull == null) return Challenge();
        var r = await auctions.PlaceBidAsync(Me, id, maxAmount);
        if (!r.Ok) FlashError(r.Error!);
        else if (r.Value!.Leading)
            Flash($"You are the highest bidder. Current price: ${r.Value.Price:0.00}. We bid for you up to your maximum of ${r.Value.MyMax:0.00}." +
                  (r.Value.ReserveMet ? "" : " The reserve price is not met yet."));
        else
            FlashError($"Another bidder has a higher maximum. You were outbid at once. Current price: ${r.Value.Price:0.00}.");
        return RedirectToPage(new { id });
    }

    public async Task<IActionResult> OnPostBuyItNowAsync(int id)
    {
        if (MeOrNull == null) return Challenge();
        var r = await auctions.BuyItNowAsync(Me, id);
        if (!r.Ok) { FlashError(r.Error!); return RedirectToPage(new { id }); }
        Flash("You bought the item. Choose the address and pay below.");
        return Redirect($"/Orders/Details/{r.Value}");
    }

    public async Task<IActionResult> OnPostReviewAsync(int id, int rating, string? comment)
    {
        if (MeOrNull == null) return Challenge();
        var r = await reviews.AddAsync(Me, id, rating, comment);
        if (r.Ok) Flash("Thank you for your review!"); else FlashError(r.Error!);
        return RedirectToPage(new { id });
    }
}
