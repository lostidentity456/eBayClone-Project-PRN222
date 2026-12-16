using CloneEbay.Data;
using CloneEbay.Data.Entities;
using CloneEbay.Services.Interaction;
using CloneEbay.Web.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CloneEbay.Web.Pages.Admin;

[Authorize(Policy = Policies.AdminSupport)]
public class FeedbackModel(CloneEbayDbContext db, SupportService support) : AppPageModel
{
    public List<SystemFeedback> Items { get; private set; } = [];
    [BindProperty(SupportsGet = true)] public string? Status { get; set; } = "Open";

    public async Task OnGetAsync()
    {
        var q = db.SystemFeedbacks.AsNoTracking().Include(f => f.User).AsQueryable();
        if (!string.IsNullOrEmpty(Status)) q = q.Where(f => f.Status == Status);
        Items = await q.OrderByDescending(f => f.CreatedAt).Take(200).ToListAsync();
    }

    public async Task<IActionResult> OnPostReplyAsync(int id, string reply, bool close)
    {
        if (!string.IsNullOrWhiteSpace(reply)) await support.ReplyAsync(id, reply, close);
        Flash("Reply sent.");
        return Back("/Admin/Feedback");
    }
}
