using CloneEbay.Services.Auctions;
using CloneEbay.Web.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CloneEbay.Web.Pages.Bids;

[Authorize]
public class IndexModel(AuctionService auctions) : AppPageModel
{
    public MyBids Data { get; private set; } = null!;

    public async Task OnGetAsync() => Data = await auctions.MyBidsAsync(Me);

    public async Task<IActionResult> OnPostOfferAsync(int offerId, bool accept)
    {
        var r = await auctions.RespondOfferAsync(Me, offerId, accept);
        if (!r.Ok) { FlashError(r.Error!); return RedirectToPage(); }
        if (r.Value != null)
        {
            Flash("You accepted the offer. Choose the address and pay below.");
            return Redirect($"/Orders/Details/{r.Value}");
        }
        Flash("You declined the offer.");
        return RedirectToPage();
    }
}
