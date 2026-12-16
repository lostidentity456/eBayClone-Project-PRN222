using CloneEbay.Data.Entities;
using CloneEbay.Services.Finance;
using CloneEbay.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace CloneEbay.Web.Pages.Seller;

public class FinancesModel(FinanceService finance) : AppPageModel
{
    public SellerFinance S { get; private set; } = null!;
    public List<SellerLedgerEntry> Entries { get; private set; } = [];
    public List<Payout> Payouts { get; private set; } = [];
    public FeeOptions Fees => finance.Opt;
    [BindProperty(SupportsGet = true)] public string? Type { get; set; }
    [BindProperty(SupportsGet = true)] public string Tab { get; set; } = "transactions";

    public async Task OnGetAsync()
    {
        // Show fresh numbers: the background job may not have run since the last order.
        await finance.SyncAsync(Me);
        S = await finance.SummaryAsync(Me);
        if (Tab == "payouts") Payouts = await finance.PayoutsAsync(Me);
        else Entries = await finance.TransactionsAsync(Me, Type, null);
    }

    public async Task<IActionResult> OnPostPayoutAsync()
    {
        var r = await finance.PayoutNowAsync(Me);
        if (r.Ok) Flash($"Payout of ${r.Value!.Amount:0.00} sent. Reference {r.Value.Reference}."); else FlashError(r.Error!);
        return RedirectToPage(new { Tab = "payouts" });
    }

    public async Task<IActionResult> OnPostScheduleAsync(string schedule)
    {
        var r = await finance.SetScheduleAsync(Me, schedule);
        if (r.Ok) Flash("Your payout schedule is saved."); else FlashError(r.Error!);
        return RedirectToPage();
    }

    public static string TypeText(string t) => t switch
    {
        LedgerTypes.FinalValueFee => "Final value fee",
        LedgerTypes.PerOrderFee => "Order fee",
        LedgerTypes.FeeCredit => "Fee credit",
        LedgerTypes.InsertionFee => "Insertion fee",
        _ => t,
    };
}
