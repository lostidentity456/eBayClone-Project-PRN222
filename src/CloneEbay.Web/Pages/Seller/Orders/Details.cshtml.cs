using CloneEbay.Data;
using CloneEbay.Data.Entities;
using CloneEbay.Services.Cases;
using CloneEbay.Services.Feedbacks;
using CloneEbay.Services.Orders;
using CloneEbay.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CloneEbay.Web.Pages.Seller.Orders;

public class DetailsModel(OrderService orders, CaseService cases, FeedbackService feedback,
    CloneEbay.Services.Finance.FinanceService finance) : AppPageModel
{
    public OrderTable Order { get; private set; } = null!;
    public List<ReturnRequest> Returns { get; private set; } = [];
    public List<Dispute> Disputes { get; private set; } = [];
    public OrderFeedback Feedback { get; private set; } = null!;
    public List<SellerLedgerEntry> Money { get; private set; } = [];

    public async Task<IActionResult> OnGetAsync(int id)
    {
        var o = await orders.GetAsync(id);
        if (o == null || o.SellerId != Me) return NotFound();
        Order = o;
        (Returns, Disputes) = await cases.ForOrderAsync(id);
        await finance.SyncAsync(Me);
        Money = await finance.ForOrderAsync(id);
        Feedback = await feedback.ForOrderAsync(o);
        return Page();
    }

    public async Task<IActionResult> OnPostConfirmAsync(int id) =>
        Done(await orders.ConfirmAsync(id, Me), "Order confirmed. Pack it and create the shipment.", id);

    public async Task<IActionResult> OnPostShipAsync(int id) =>
        Done(await orders.ShipAsync(id, Me), "Shipment created. You can print the shipping label now.", id);

    public async Task<IActionResult> OnPostDeliveredAsync(int id) =>
        Done(await orders.MarkDeliveredAsync(id, Me), "The order is marked as delivered.", id);

    public async Task<IActionResult> OnPostFailedAsync(int id, string? note) =>
        Done(await orders.MarkFailedAsync(id, Me, note), "The order is marked as delivery failed.", id);

    public async Task<IActionResult> OnPostLeaveFeedbackAsync(int id, string? comment) =>
        Done(await feedback.LeaveAsSellerAsync(Me, id, comment), "Positive feedback for the buyer is saved.", id);

    public async Task<IActionResult> OnPostReplyAsync(int id, int feedbackId, string? reply) =>
        Done(await feedback.ReplyAsync(Me, feedbackId, reply), "Your reply is saved.", id);

    public async Task<IActionResult> OnPostRequestRevisionAsync(int id, int feedbackId, string? reason) =>
        Done(await feedback.RequestRevisionAsync(Me, feedbackId, reason), "The buyer got your revision request.", id);

    private IActionResult Done(CloneEbay.Services.Common.Result r, string ok, int id)
    {
        if (r.Ok) Flash(ok); else FlashError(r.Error!);
        return RedirectToPage(new { id });
    }
}
