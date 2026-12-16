using CloneEbay.Data.Entities;
using CloneEbay.Services.Common;
using CloneEbay.Services.Orders;
using CloneEbay.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace CloneEbay.Web.Pages.Admin;

public class OrdersModel(OrderService orders, ISecureAuditLog audit) : AppPageModel
{
    public PagedList<OrderTable> Orders { get; private set; } = null!;
    [BindProperty(SupportsGet = true)] public string? Status { get; set; }
    [BindProperty(SupportsGet = true)] public string? Q { get; set; }

    public async Task OnGetAsync(int page = 1) => Orders = await orders.ListAsync(null, null, Status, page, 25, Q);

    public async Task<IActionResult> OnPostCancelAsync(int id, string? reason)
    {
        if (!User.CanSupport()) return Forbid();
        var r = await orders.CancelByAdminAsync(id, "Cancelled by CloneEbay support" + (string.IsNullOrWhiteSpace(reason) ? "" : ": " + reason));
        audit.Write("admin", $"admin={Me} cancel order={id} ok={r.Ok}");
        if (r.Ok) Flash($"Order #{id} cancelled."); else FlashError(r.Error!);
        return Back("/Admin/Orders");
    }
}
