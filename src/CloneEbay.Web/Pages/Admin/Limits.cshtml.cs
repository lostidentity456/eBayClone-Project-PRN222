using CloneEbay.Data.Entities;
using CloneEbay.Services.Limits;
using CloneEbay.Web.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CloneEbay.Web.Pages.Admin;

[Authorize(Policy = Policies.AdminSupport)]
public class LimitsModel(LimitService limits) : AppPageModel
{
    public List<(SellingLimitRequest R, LimitStatus S)> Rows { get; private set; } = [];

    public async Task OnGetAsync()
    {
        foreach (var r in await limits.RequestsAsync(pendingOnly: false))
            Rows.Add((r, await limits.StatusAsync(r.SellerId)));
    }

    public async Task<IActionResult> OnPostDecideAsync(int id, bool approve, int? items, decimal? value, string? note)
    {
        var r = await limits.DecideAsync(Me, id, approve, items, value, note);
        if (r.Ok) Flash("The decision is saved."); else FlashError(r.Error!);
        return RedirectToPage();
    }
}
