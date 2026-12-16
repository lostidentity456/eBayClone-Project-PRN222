using CloneEbay.Data.Entities;
using CloneEbay.Services.Cases;
using CloneEbay.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace CloneEbay.Web.Pages.Cases;

public class OpenModel(CaseService cases) : AppPageModel
{
    public OpenOptions Options { get; private set; } = null!;

    public async Task<IActionResult> OnGetAsync(int orderId)
    {
        var o = await cases.OpenOptionsAsync(Me, orderId);
        if (o == null) return NotFound();
        Options = o;
        return Page();
    }

    public async Task<IActionResult> OnPostReturnAsync(int orderId, string reasonCode, string? details)
    {
        var r = await cases.OpenReturnAsync(Me, orderId, reasonCode, details);
        if (!r.Ok) { FlashError(r.Error!); return RedirectToPage(new { orderId }); }
        Flash("Your return request is sent. The seller has 3 business days to answer.");
        return RedirectToPage("/Cases/Return", new { id = r.Value });
    }

    public async Task<IActionResult> OnPostNotReceivedAsync(int orderId, string? details)
    {
        var r = await cases.OpenNotReceivedAsync(Me, orderId, details);
        if (!r.Ok) { FlashError(r.Error!); return RedirectToPage(new { orderId }); }
        Flash("Your case is open. The seller has 3 business days to give tracking or a refund.");
        return RedirectToPage("/Cases/NotReceived", new { id = r.Value });
    }

    public static IEnumerable<(string Code, string Text, bool NotAsDescribed)> Reasons => ReturnReasons.All;
}
