using CloneEbay.Data.Entities;
using CloneEbay.Services.Limits;
using CloneEbay.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace CloneEbay.Web.Pages.Seller;

public class LimitsModel(LimitService limits) : AppPageModel
{
    public LimitStatus S { get; private set; } = null!;
    public List<SellingLimitRequest> Requests { get; private set; } = [];
    public LimitOptions Opt => limits.Opt;

    public async Task OnGetAsync()
    {
        S = await limits.StatusAsync(Me);
        Requests = await limits.MyRequestsAsync(Me);
    }

    public async Task<IActionResult> OnPostRequestAsync(int items, decimal value, string? reason)
    {
        var r = await limits.RequestAsync(Me, items, value, reason);
        if (r.Ok) Flash("Your request is sent. We answer in 2 business days."); else FlashError(r.Error!);
        return RedirectToPage();
    }
}
