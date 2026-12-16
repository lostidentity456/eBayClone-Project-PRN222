using CloneEbay.Data.Entities;
using CloneEbay.Services.Accounts;
using CloneEbay.Services.Orders;
using CloneEbay.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace CloneEbay.Web.Pages.Checkout;

public class IndexModel(OrderService orders, AccountService accounts) : AppPageModel
{
    [BindProperty(SupportsGet = true)] public int? AddressId { get; set; }
    [BindProperty(SupportsGet = true)] public string? Coupon { get; set; }
    [BindProperty] public string PaymentMethod { get; set; } = PaymentMethods.PayPal;

    public List<Address> Addresses { get; private set; } = [];
    public CheckoutPreview Preview { get; private set; } = null!;
    public IEnumerable<(string Method, string Name)> Methods => orders.Gateways.Select(g => (g.Method, g.DisplayName));

    private async Task LoadAsync()
    {
        Addresses = await accounts.AddressesAsync(Me);
        AddressId ??= Addresses.FirstOrDefault(a => a.IsDefault == true)?.Id ?? Addresses.FirstOrDefault()?.Id;
        Preview = await orders.PreviewAsync(Me, AddressId, Coupon);
    }

    public async Task<IActionResult> OnGetAsync()
    {
        await LoadAsync();
        if (Preview.Groups.Count == 0) { FlashError("Your cart is empty."); return Redirect("/Cart"); }
        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (AddressId == null)
        {
            FlashError("Please add a shipping address.");
            return RedirectToPage(new { Coupon });
        }
        var r = await orders.PlaceOrderAsync(Me, AddressId.Value, PaymentMethod, Coupon);
        if (!r.Ok)
        {
            FlashError(r.Error!);
            return RedirectToPage(new { AddressId, Coupon });
        }
        if (r.Value!.RedirectUrl != null) return LocalRedirect(r.Value.RedirectUrl);
        Flash($"Thank you! Your order{(r.Value.OrderIds.Count > 1 ? "s" : "")} {string.Join(", ", r.Value.OrderIds.Select(i => "#" + i))} " +
              "is placed. You pay when the parcel arrives.");
        return Redirect("/Orders");
    }
}
