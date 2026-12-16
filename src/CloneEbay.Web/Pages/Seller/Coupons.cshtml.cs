using CloneEbay.Data.Entities;
using CloneEbay.Services.Common;
using CloneEbay.Services.Selling;
using CloneEbay.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace CloneEbay.Web.Pages.Seller;

public class CouponsModel(SellerService seller) : AppPageModel
{
    public List<Coupon> Coupons { get; private set; } = [];
    public List<SellerProductRow> MyProducts { get; private set; } = [];
    [BindProperty] public Coupon Input { get; set; } = new();

    public async Task OnGetAsync()
    {
        Coupons = await seller.CouponsAsync(Me);
        MyProducts = (await seller.ProductsAsync(Me, null, ProductStatuses.Active, 1, 200)).Items.ToList();
        Input.StartDate = DateTime.Today;
        Input.EndDate = DateTime.Today.AddDays(30);
        Input.DiscountPercent = 10;
        Input.MaxUsage = 100;
    }

    public async Task<IActionResult> OnPostAsync()
    {
        var r = await seller.CreateCouponAsync(Me, Input);
        if (r.Ok) Flash($"Coupon {Input.Code} is created."); else FlashError(r.Error!);
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostDeleteAsync(int id)
    {
        await seller.DeleteCouponAsync(Me, id);
        Flash("The coupon is deleted.");
        return RedirectToPage();
    }
}
