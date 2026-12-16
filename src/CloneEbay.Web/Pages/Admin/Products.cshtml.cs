using CloneEbay.Data.Entities;
using CloneEbay.Services.Admin;
using CloneEbay.Services.Common;
using CloneEbay.Services.Selling;
using CloneEbay.Web.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CloneEbay.Web.Pages.Admin;

[Authorize(Policy = Policies.AdminMonitor)]
public class ProductsModel(AdminService admin, SellerService seller, ISecureAuditLog audit) : AppPageModel
{
    public PagedList<Product> Products { get; private set; } = null!;
    [BindProperty(SupportsGet = true)] public string? Q { get; set; }
    [BindProperty(SupportsGet = true)] public string? Status { get; set; }

    public async Task OnGetAsync(int page = 1) => Products = await admin.ProductsAsync(Q, Status, page);

    public async Task<IActionResult> OnPostBanAsync(int id, bool banned, string? reason)
    {
        var r = await admin.SetBannedAsync(Me, id, banned, reason);
        if (r.Ok) Flash(banned ? "The product is hidden (violation)." : "The product is visible again."); else FlashError(r.Error!);
        return Back("/Admin/Products");
    }

    public async Task<IActionResult> OnPostDeleteAsync(int id)
    {
        var r = await seller.DeleteAsync(id, null);
        audit.Write("admin", $"admin={Me} delete product={id} result={(r.Ok ? (r.Value ? "deleted" : "hidden") : r.Error)}");
        if (!r.Ok) FlashError(r.Error!);
        else Flash(r.Value ? "The product is deleted." : "The product is in orders, so it is hidden, not deleted.");
        return Back("/Admin/Products");
    }
}
