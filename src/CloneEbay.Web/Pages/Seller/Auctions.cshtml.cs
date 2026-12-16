using CloneEbay.Services.Auctions;
using CloneEbay.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace CloneEbay.Web.Pages.Seller;

public class AuctionsModel(AuctionService auctions, IOptions<AuctionOptions> options) : AppPageModel
{
    public List<SellerAuctionRow> Rows { get; private set; } = [];
    public AuctionOptions Options => options.Value;

    public async Task OnGetAsync() => Rows = await auctions.SellerAuctionsAsync(Me);

    public async Task<IActionResult> OnPostSecondChanceAsync(int productId, int buyerId, int days)
    {
        var r = await auctions.SendSecondChanceAsync(Me, productId, buyerId, days);
        if (r.Ok) Flash("The second chance offer is sent."); else FlashError(r.Error!);
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostRelistAsync(int productId, int days)
    {
        var r = await auctions.RelistAsync(Me, productId, days);
        if (r.Ok) Flash($"The item is listed again as auction #{r.Value}."); else FlashError(r.Error!);
        return RedirectToPage();
    }
}
