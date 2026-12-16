using CloneEbay.Data.Entities;
using CloneEbay.Services.Interaction;
using CloneEbay.Services.Selling;
using CloneEbay.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace CloneEbay.Web.Pages.Seller;

public class ReviewsModel(SellerService seller, ReviewService reviews) : AppPageModel
{
    public List<Review> Reviews { get; private set; } = [];
    public async Task OnGetAsync() => Reviews = await seller.ReviewsAsync(Me);

    public async Task<IActionResult> OnPostReplyAsync(int id, string reply)
    {
        if (string.IsNullOrWhiteSpace(reply)) return RedirectToPage();
        var r = await reviews.ReplyAsync(Me, id, reply);
        if (r.Ok) Flash("Your reply is posted."); else FlashError(r.Error!);
        return RedirectToPage();
    }
}
