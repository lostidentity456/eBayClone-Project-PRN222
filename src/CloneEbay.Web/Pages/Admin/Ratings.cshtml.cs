using CloneEbay.Data.Entities;
using CloneEbay.Services.Feedbacks;
using CloneEbay.Web.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CloneEbay.Web.Pages.Admin;

/// <summary>Transaction feedback moderation: an admin can remove feedback that breaks the rules.</summary>
[Authorize(Policy = Policies.AdminMonitor)]
public class RatingsModel(FeedbackService feedback) : AppPageModel
{
    public List<TransactionFeedback> Items { get; private set; } = [];
    [BindProperty(SupportsGet = true)] public int? Rating { get; set; }
    [BindProperty(SupportsGet = true)] public bool Removed { get; set; }

    public async Task OnGetAsync() => Items = await feedback.AdminListAsync(Rating, Removed);

    public async Task<IActionResult> OnPostHideAsync(int id, bool hidden, string? reason)
    {
        var r = await feedback.SetHiddenAsync(Me, id, hidden, reason);
        if (r.Ok) Flash(hidden ? "The feedback is removed. It does not count any more." : "The feedback is back.");
        else FlashError(r.Error!);
        return Back("/Admin/Ratings");
    }
}
