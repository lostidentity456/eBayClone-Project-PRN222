using CloneEbay.Data.Entities;
using CloneEbay.Services.Feedbacks;
using CloneEbay.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace CloneEbay.Web.Pages.Seller;

public class FeedbackModel(FeedbackService feedback) : AppPageModel
{
    public MemberFeedback Profile { get; private set; } = null!;
    public List<TransactionFeedback> Received { get; private set; } = [];
    public List<PendingFeedback> Pending { get; private set; } = [];
    public int RevisionsUsed { get; private set; }
    public int RevisionsMax => feedback.MaxRevisionRequests;

    public async Task OnGetAsync()
    {
        Profile = (await feedback.ProfileAsync(Me, "seller"))!;
        Received = await feedback.ReceivedAsSellerAsync(Me);
        Pending = await feedback.PendingAsync(Me, FeedbackRoles.Seller);
        RevisionsUsed = await feedback.RevisionRequestsUsedAsync(Me);
    }

    public bool CanRequest(TransactionFeedback f) =>
        f is { Rating: < FeedbackRatings.Positive, RevisionRequestedAt: null, IsHidden: false }
        && f.CreatedAt.AddDays(feedback.RevisionRequestDays) >= DateTime.Now && RevisionsUsed < RevisionsMax;

    public async Task<IActionResult> OnPostLeaveFeedbackAsync(int orderId, string? comment) =>
        Done(await feedback.LeaveAsSellerAsync(Me, orderId, comment), "Positive feedback for the buyer is saved.");

    public async Task<IActionResult> OnPostReplyAsync(int feedbackId, string? reply) =>
        Done(await feedback.ReplyAsync(Me, feedbackId, reply), "Your reply is saved.");

    public async Task<IActionResult> OnPostRequestRevisionAsync(int feedbackId, string? reason) =>
        Done(await feedback.RequestRevisionAsync(Me, feedbackId, reason), "The buyer got your revision request.");

    private IActionResult Done(CloneEbay.Services.Common.Result r, string ok)
    {
        if (r.Ok) Flash(ok); else FlashError(r.Error!);
        return RedirectToPage();
    }
}
