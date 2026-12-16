using System.ComponentModel.DataAnnotations;
using CloneEbay.Services.Selling;
using CloneEbay.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace CloneEbay.Web.Pages.Seller;

public class StoreModel(SellerService seller, ImageStorage images, CloneEbay.Services.Cases.CaseService cases) : AppPageModel
{
    [BindProperty, Required, StringLength(100, MinimumLength = 3), Display(Name = "Store name")] public string StoreName { get; set; } = "";
    [BindProperty, StringLength(4000)] public string? Description { get; set; }
    [BindProperty] public IFormFile? Banner { get; set; }
    public string? BannerUrl { get; private set; }
    public CloneEbay.Services.Cases.ReturnPolicy Policy { get; private set; } = CloneEbay.Services.Cases.ReturnPolicy.Default;
    public bool HasStore { get; private set; }

    public async Task OnGetAsync()
    {
        var s = await seller.StoreAsync(Me);
        StoreName = s?.StoreName ?? "";
        Description = s?.Description;
        BannerUrl = s?.BannerImageUrl;
        HasStore = s != null;
        Policy = CloneEbay.Services.Cases.ReturnPolicy.From(s);
    }

    public async Task<IActionResult> OnPostPolicyAsync(bool acceptsReturns, int returnDays, string paidBy)
    {
        var r = await cases.SavePolicyAsync(Me, acceptsReturns, returnDays, paidBy);
        if (r.Ok) Flash("Your return policy is saved. It counts for new orders and new returns."); else FlashError(r.Error!);
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (!ModelState.IsValid) return Page();
        string? url = null;
        if (Banner != null)
        {
            var r = await images.SaveAsync(Banner, "banners");
            if (!r.Ok) { FlashError(r.Error!); return RedirectToPage(); }
            url = r.Value;
        }
        await seller.SaveStoreAsync(Me, StoreName, Description, url);
        Flash("Your store profile is saved.");
        return RedirectToPage();
    }
}
