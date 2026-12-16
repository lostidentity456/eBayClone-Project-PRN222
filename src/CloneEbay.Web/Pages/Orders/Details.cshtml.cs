using CloneEbay.Data;
using CloneEbay.Data.Entities;
using CloneEbay.Services.Cases;
using CloneEbay.Services.Feedbacks;
using CloneEbay.Services.Interaction;
using CloneEbay.Services.Orders;
using CloneEbay.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CloneEbay.Web.Pages.Orders;

public class DetailsModel(OrderService orders, CaseService cases, ReviewService reviews, FeedbackService feedback, CloneEbayDbContext db) : AppPageModel
{
    public OrderTable Order { get; private set; } = null!;
    public List<ReturnRequest> Returns { get; private set; } = [];
    public List<Dispute> Disputes { get; private set; } = [];
    public HashSet<int> Reviewable { get; private set; } = [];
    public bool IsBuyer { get; private set; }
    /// <summary>The buyer must still choose the address and the payment method (auction orders).</summary>
    public bool NeedsAuctionPayment { get; private set; }
    public List<Address> Addresses { get; private set; } = [];
    public OrderFeedback Feedback { get; private set; } = null!;

    public async Task<IActionResult> OnGetAsync(int id)
    {
        var o = await orders.GetAsync(id);
        // Buyer, the seller of the order and admins can see the order.
        if (o == null || (o.BuyerId != Me && o.SellerId != Me && !User.IsAdmin())) return NotFound();
        Order = o;
        IsBuyer = o.BuyerId == Me;
        (Returns, Disputes) = await cases.ForOrderAsync(id);
        NeedsAuctionPayment = IsBuyer && o.Status == OrderStatuses.Pending && o.Source != OrderSources.Cart;
        if (NeedsAuctionPayment)
            Addresses = await db.Addresses.AsNoTracking().Where(a => a.UserId == Me)
                .OrderByDescending(a => a.IsDefault == true).ThenBy(a => a.Id).ToListAsync();
        Feedback = await feedback.ForOrderAsync(o);
        if (IsBuyer && o.Status == OrderStatuses.Delivered)
            foreach (var i in o.Items.Where(i => i.ProductId != null))
                if (await reviews.CanReviewAsync(Me, i.ProductId!.Value)) Reviewable.Add(i.ProductId.Value);
        return Page();
    }

    public async Task<IActionResult> OnPostCancelAsync(int id)
    {
        var r = await orders.CancelByBuyerAsync(id, Me);
        if (r.Ok) Flash("The order is cancelled."); else FlashError(r.Error!);
        return RedirectToPage(new { id });
    }

    public async Task<IActionResult> OnPostPayAsync(int id)
    {
        var r = await orders.PayAgainUrlAsync(id, Me);
        if (!r.Ok) { FlashError(r.Error!); return RedirectToPage(new { id }); }
        return LocalRedirect(r.Value!);
    }

    public async Task<IActionResult> OnPostPayAuctionAsync(int id, int addressId, string method)
    {
        var r = await orders.PayAuctionOrderAsync(id, Me, addressId, method);
        if (!r.Ok) { FlashError(r.Error!); return RedirectToPage(new { id }); }
        if (r.Value == null) { Flash("Thank you. You will pay when the parcel arrives."); return RedirectToPage(new { id }); }
        return LocalRedirect(r.Value);
    }

    public async Task<IActionResult> OnPostFeedbackAsync(int id, int rating, string? comment, int itemAsDescribed,
        int communication, int shippingTime, int shippingCharges)
    {
        var r = await feedback.LeaveAsBuyerAsync(Me, id,
            new BuyerFeedbackInput(rating, comment, itemAsDescribed, communication, shippingTime, shippingCharges));
        if (r.Ok) Flash("Thank you. Your feedback is saved."); else FlashError(r.Error!);
        return RedirectToPage(new { id });
    }

    public async Task<IActionResult> OnPostReviseAsync(int id, int feedbackId, int rating, string? comment)
    {
        var r = await feedback.ReviseAsync(Me, feedbackId, rating, comment);
        if (r.Ok) Flash("Your feedback is revised."); else FlashError(r.Error!);
        return RedirectToPage(new { id });
    }

    public async Task<IActionResult> OnPostReplyAsync(int id, int feedbackId, string? reply)
    {
        var r = await feedback.ReplyAsync(Me, feedbackId, reply);
        if (r.Ok) Flash("Your reply is saved."); else FlashError(r.Error!);
        return RedirectToPage(new { id });
    }

    public async Task<IActionResult> OnPostReviewAsync(int id, int productId, int rating, string? comment)
    {
        var r = await reviews.AddAsync(Me, productId, rating, comment);
        if (r.Ok) Flash("Thank you for your review!"); else FlashError(r.Error!);
        return RedirectToPage(new { id });
    }
}
