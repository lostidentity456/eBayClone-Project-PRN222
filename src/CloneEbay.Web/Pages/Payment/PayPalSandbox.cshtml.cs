using CloneEbay.Services.Orders;
using CloneEbay.Services.Payments;
using CloneEbay.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace CloneEbay.Web.Pages.Payment;

/// <summary>
/// Simulated PayPal sandbox. In a real system this page is on the provider's site. The token is signed
/// with the payment secret key (HMAC-SHA256), so the amount and order ids cannot be changed.
/// </summary>
public class PayPalSandboxModel(PayPalSimulatorGateway gateway, OrderService orders) : AppPageModel
{
    [BindProperty(SupportsGet = true)] public string? Token { get; set; }
    public PaymentToken? Data { get; private set; }

    public IActionResult OnGet()
    {
        Data = gateway.ReadToken(Token);
        if (Data == null || Data.UserId != Me)
        {
            FlashError("The payment link is not valid or it expired. Open the order and choose Pay now.");
            return Redirect("/Orders");
        }
        return Page();
    }

    public async Task<IActionResult> OnPostApproveAsync()
    {
        var data = gateway.ReadToken(Token);
        if (data == null) { FlashError("The payment link is not valid or it expired."); return Redirect("/Orders"); }
        var r = await orders.CapturePayPalAsync(data, Me);
        if (!r.Ok) { FlashError(r.Error!); return Redirect("/Orders"); }
        Flash($"Payment successful. Transaction ID: {r.Value}");
        return data.OrderIds.Count == 1 ? Redirect($"/Orders/Details/{data.OrderIds[0]}") : Redirect("/Orders");
    }

    public IActionResult OnPostCancel()
    {
        FlashError("You cancelled the payment. You can pay later from the order page (within 30 minutes).");
        return Redirect("/Orders");
    }
}
