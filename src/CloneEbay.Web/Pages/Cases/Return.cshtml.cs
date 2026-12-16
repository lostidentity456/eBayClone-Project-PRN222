using CloneEbay.Data.Entities;
using CloneEbay.Services.Cases;
using CloneEbay.Services.Common;
using CloneEbay.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace CloneEbay.Web.Pages.Cases;

public class ReturnModel(CaseService cases) : AppPageModel
{
    public ReturnRequest R { get; private set; } = null!;
    public bool IsBuyer => R.UserId == Me;
    public bool IsSeller => R.Order?.SellerId == Me;
    public bool CanDecide => User.CanSupport();
    public decimal Refundable => CaseRules.Refundable(R.Order!);

    public async Task<IActionResult> OnGetAsync(int id)
    {
        var r = await cases.ReturnAsync(id);
        if (r == null || (r.UserId != Me && r.Order?.SellerId != Me && !User.IsAdmin())) return NotFound();
        R = r;
        return Page();
    }

    private IActionResult Done(Result r, string ok, int id)
    {
        if (r.Ok) Flash(ok); else FlashError(r.Error!);
        return RedirectToPage(new { id });
    }

    // Buyer
    public async Task<IActionResult> OnPostPartialAsync(int id, bool accept) =>
        Done(await cases.RespondPartialAsync(Me, id, accept), accept ? "You accepted the partial refund." : "You declined the offer.", id);
    public async Task<IActionResult> OnPostShipBackAsync(int id) =>
        Done(await cases.ShipBackAsync(Me, id), "The return is on the way. You get the refund when the seller receives it.", id);
    public async Task<IActionResult> OnPostCancelAsync(int id) =>
        Done(await cases.CancelReturnAsync(Me, id), "The return is cancelled.", id);

    // Buyer or seller
    public async Task<IActionResult> OnPostEscalateAsync(int id, string? why) =>
        Done(await cases.EscalateReturnAsync(Me, id, why), "CloneEbay will check the return and decide in 48 hours.", id);

    // Seller
    public async Task<IActionResult> OnPostAcceptAsync(int id, string? note) =>
        Done(await cases.AcceptReturnAsync(Me, id, note), "You accepted the return. The buyer has 5 business days to send it.", id);
    public async Task<IActionResult> OnPostOfferAsync(int id, decimal amount, string? note) =>
        Done(await cases.OfferPartialAsync(Me, id, amount, note), "Your partial refund offer is sent.", id);
    public async Task<IActionResult> OnPostRefundAsync(int id) =>
        Done(await cases.SellerRefundAsync(Me, id), "The buyer got a full refund.", id);
    public async Task<IActionResult> OnPostReceivedAsync(int id) =>
        Done(await cases.MarkReceivedAsync(Me, id), "Marked as received. Refund the buyer in 2 business days.", id);

    // Admin
    public async Task<IActionResult> OnPostDecideAsync(int id, bool forBuyer, string? note)
    {
        if (!User.CanSupport()) return Forbid();
        return Done(await cases.DecideReturnAsync(Me, id, forBuyer, note), "The decision is saved.", id);
    }
}
