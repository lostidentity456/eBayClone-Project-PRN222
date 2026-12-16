using CloneEbay.Data;
using CloneEbay.Data.Entities;
using CloneEbay.Services.Catalog;
using CloneEbay.Services.Common;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace CloneEbay.Web.Pages.Stores;

public class DetailsModel(CloneEbayDbContext db, CatalogService catalog) : PageModel
{
    public User Seller { get; private set; } = null!;
    public CloneEbay.Data.Entities.Feedback? Feedback { get; private set; }
    public PagedList<ProductCard> Products { get; private set; } = null!;

    public async Task<IActionResult> OnGetAsync(int id, int page = 1)
    {
        var s = await db.Users.AsNoTracking().Include(u => u.Store).FirstOrDefaultAsync(u => u.Id == id);
        if (s == null || s.IsLocked) return NotFound();
        Seller = s;
        Feedback = await db.Feedbacks.AsNoTracking().FirstOrDefaultAsync(f => f.SellerId == id);
        Products = await catalog.SearchAsync(new ProductFilter { SellerId = id, Page = page });
        return Page();
    }
}
