using CloneEbay.Data.Entities;
using CloneEbay.Services.Cases;
using CloneEbay.Services.Common;
using CloneEbay.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace CloneEbay.Web.Pages.Cases;

public class NotReceivedModel(CaseService cases) : AppPageModel
{
    public Dispute D { get; private set; } = null!;
    public ShippingInfo? Ship => D.Order?.Shipments.OrderByDescending(s => s.Id).FirstOrDefault();
    public bool IsBuyer => D.RaisedBy == Me;
    public bool IsSeller => D.Order?.SellerId == Me;
    public bool CanDecide => User.CanSupport();
    public decimal Refundable => CaseRules.Refundable(D.Order!);

    public async Task<IActionResult> OnGetAsync(int id)
    {
        var d = await cases.NotReceivedAsync(id);
        if (d == null || (d.RaisedBy != Me && d.Order?.SellerId != Me && !User.IsAdmin())) return NotFound();
        D = d;
        return Page();
    }

    private IActionResult Done(Result r, string ok, int id)
    {
        if (r.Ok) Flash(ok); else FlashError(r.Error!);
        return RedirectToPage(new { id });
    }

    public async Task<IActionResult> OnPostAnswerAsync(int id, string? message) =>
        Done(await cases.SellerAnswerNotReceivedAsync(Me, id, message), "Your answer is sent to the buyer.", id);
    public async Task<IActionResult> OnPostRefundAsync(int id) =>
        Done(await cases.SellerRefundNotReceivedAsync(Me, id), "The buyer got a full refund. The case is closed.", id);
    public async Task<IActionResult> OnPostCloseAsync(int id) =>
        Done(await cases.BuyerCloseNotReceivedAsync(Me, id), "The case is closed. Thank you.", id);
    public async Task<IActionResult> OnPostEscalateAsync(int id, string? why) =>
        Done(await cases.EscalateNotReceivedAsync(Me, id, why), "CloneEbay will check the case and decide in 48 hours.", id);

    public async Task<IActionResult> OnPostDecideAsync(int id, bool forBuyer, string? note)
    {
        if (!User.CanSupport()) return Forbid();
        return Done(await cases.DecideNotReceivedAsync(Me, id, forBuyer, note), "The decision is saved.", id);
    }
}
