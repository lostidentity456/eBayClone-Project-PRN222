using CloneEbay.Data.Entities;
using CloneEbay.Services.Catalog;
using CloneEbay.Services.Common;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CloneEbay.Web.Pages.Products;

public class IndexModel(CatalogService catalog) : PageModel
{
    [BindProperty(SupportsGet = true)] public ProductFilter Filter { get; set; } = new();
    public PagedList<ProductCard> Result { get; private set; } = null!;
    public List<Category> Categories { get; private set; } = [];

    public async Task OnGetAsync([FromQuery] int page = 1)
    {
        Filter.Page = page;
        Categories = await catalog.CategoriesAsync();
        Result = await catalog.SearchAsync(Filter);
    }
}
