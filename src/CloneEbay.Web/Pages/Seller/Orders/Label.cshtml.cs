using CloneEbay.Data.Entities;
using CloneEbay.Services.Orders;
using CloneEbay.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace CloneEbay.Web.Pages.Seller.Orders;

public class LabelModel(OrderService orders) : AppPageModel
{
    public OrderTable Order { get; private set; } = null!;
    public ShippingInfo Ship { get; private set; } = null!;

    public async Task<IActionResult> OnGetAsync(int id)
    {
        var o = await orders.GetAsync(id);
        if (o == null || o.SellerId != Me) return NotFound();
        var s = o.Shipments.OrderByDescending(x => x.Id).FirstOrDefault();
        if (s == null) return NotFound();
        Order = o;
        Ship = s;
        return Page();
    }
}
