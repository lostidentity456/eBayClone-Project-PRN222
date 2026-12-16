using CloneEbay.Data;
using CloneEbay.Data.Entities;
using CloneEbay.Services.Admin;
using CloneEbay.Services.Interaction;
using CloneEbay.Web.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CloneEbay.Web.Pages.Admin;

[Authorize(Policy = Policies.AdminMonitor)]
public class ReviewsModel(CloneEbayDbContext db, ReviewService reviews, AdminService admin) : AppPageModel
{
    public List<Review> Reviews { get; private set; } = [];
    public List<CloneEbay.Data.Entities.Feedback> Reputation { get; private set; } = [];
    [BindProperty(SupportsGet = true)] public int? MaxRating { get; set; }

    public async Task OnGetAsync()
    {
        var q = db.Reviews.AsNoTracking().Include(r => r.Product).Include(r => r.Reviewer).AsQueryable();
        if (MaxRating != null) q = q.Where(r => r.Rating <= MaxRating);
        Reviews = await q.OrderByDescending(r => r.CreatedAt).Take(200).ToListAsync();
        Reputation = await admin.SellerReputationAsync();
    }

    public async Task<IActionResult> OnPostHideAsync(int id, bool hidden)
    {
        await reviews.SetHiddenAsync(id, hidden);
        Flash(hidden ? "The review is hidden." : "The review is visible again.");
        return Back("/Admin/Reviews");
    }
}
