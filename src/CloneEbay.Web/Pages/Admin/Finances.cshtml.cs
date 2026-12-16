using CloneEbay.Data.Entities;
using CloneEbay.Services.Finance;
using CloneEbay.Web.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CloneEbay.Web.Pages.Admin;

[Authorize(Policy = Policies.Admin)]
public class FinancesModel(FinanceService finance) : AppPageModel
{
    public List<FeeMonth> Months { get; private set; } = [];
    public List<SellerBalanceRow> Sellers { get; private set; } = [];

    public async Task OnGetAsync()
    {
        Months = await finance.PlatformMonthsAsync();
        Sellers = await finance.SellerBalancesAsync();
    }

    public async Task<IActionResult> OnPostAdjustAsync(int sellerId, decimal amount, string? reason)
    {
        if (User.AdminLevel() != AdminLevels.Super) return Forbid();
        var r = await finance.AdjustAsync(Me, sellerId, amount, reason);
        if (r.Ok) Flash("The adjustment is saved."); else FlashError(r.Error!);
        return RedirectToPage();
    }
}
