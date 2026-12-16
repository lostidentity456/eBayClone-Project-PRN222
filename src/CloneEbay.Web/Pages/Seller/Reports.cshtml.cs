using CloneEbay.Services.Selling;
using CloneEbay.Web.Infrastructure;

namespace CloneEbay.Web.Pages.Seller;

public class ReportsModel(SellerService seller) : AppPageModel
{
    public string Period { get; private set; } = "month";
    public List<SalesRow> Rows { get; private set; } = [];

    public async Task OnGetAsync(string? period)
    {
        Period = period == "week" ? "week" : "month";
        Rows = await seller.SalesAsync(Me, Period);
    }
}
