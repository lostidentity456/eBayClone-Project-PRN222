using CloneEbay.Data.Entities;
using CloneEbay.Services.Catalog;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CloneEbay.Web.Pages;

public class IndexModel(CatalogService catalog) : PageModel
{
    public List<Category> Categories { get; private set; } = [];
    public IReadOnlyList<ProductCard> Latest { get; private set; } = [];
    public IReadOnlyList<ProductCard> Auctions { get; private set; } = [];
    public IReadOnlyList<ProductCard> TopRated { get; private set; } = [];

    public async Task OnGetAsync()
    {
        Categories = await catalog.CategoriesAsync();
        Latest = (await catalog.SearchAsync(new ProductFilter { PageSize = 12, Format = "buy" })).Items;
        Auctions = (await catalog.SearchAsync(new ProductFilter { PageSize = 6, Format = "auction", Sort = "ending" })).Items;
        TopRated = (await catalog.SearchAsync(new ProductFilter { PageSize = 6, Sort = "rating" })).Items;
    }
}
