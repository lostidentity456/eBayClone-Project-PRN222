using CloneEbay.Data.Entities;
using CloneEbay.Services.Common;
using CloneEbay.Services.Orders;
using CloneEbay.Web.Infrastructure;

namespace CloneEbay.Web.Pages.Seller.Orders;

public class IndexModel(OrderService orders) : AppPageModel
{
    public PagedList<OrderTable> Orders { get; private set; } = null!;
    public string? Status { get; private set; }
    public string? Q { get; private set; }

    public async Task OnGetAsync(string? status, string? q, int page = 1)
    {
        Status = status;
        Q = q;
        Orders = await orders.ListAsync(null, Me, status, page, 20, q);
    }
}
