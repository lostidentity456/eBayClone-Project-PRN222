using CloneEbay.Services.Limits;
using CloneEbay.Services.Selling;
using CloneEbay.Web.Infrastructure;

namespace CloneEbay.Web.Pages.Seller;

public class IndexModel(SellerService seller, LimitService limits) : AppPageModel
{
    public SellerDashboard D { get; private set; } = null!;
    public LimitStatus Limits { get; private set; } = null!;

    public async Task OnGetAsync()
    {
        D = await seller.DashboardAsync(Me);
        Limits = await limits.StatusAsync(Me);
    }
}
