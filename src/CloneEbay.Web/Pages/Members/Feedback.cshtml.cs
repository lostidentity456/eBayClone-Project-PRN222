using CloneEbay.Services.Feedbacks;
using CloneEbay.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace CloneEbay.Web.Pages.Members;

/// <summary>Public feedback profile of a member (seller or buyer).</summary>
public class FeedbackModel(FeedbackService feedback) : AppPageModel
{
    public MemberFeedback Data { get; private set; } = null!;

    public async Task<IActionResult> OnGetAsync(int id, string? tab)
    {
        var d = await feedback.ProfileAsync(id, tab);
        if (d == null) return NotFound();
        Data = d;
        return Page();
    }
}
