using System.ComponentModel.DataAnnotations;
using CloneEbay.Services.Accounts;
using CloneEbay.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace CloneEbay.Web.Pages.Account;

[EnableRateLimiting("auth")]
public class LoginModel(AccountService accounts, SignInHelper signIn) : AppPageModel
{
    [BindProperty, Required, EmailAddress] public string Email { get; set; } = "";
    [BindProperty, Required, DataType(DataType.Password)] public string Password { get; set; } = "";
    [BindProperty] public bool Remember { get; set; }
    [BindProperty(SupportsGet = true)] public string? ReturnUrl { get; set; }

    public void OnGet() { }

    public async Task<IActionResult> OnPostAsync()
    {
        if (!ModelState.IsValid) return Page();
        var r = await accounts.ValidateLoginAsync(Email, Password, HttpContext.Connection.RemoteIpAddress?.ToString());
        if (!r.Ok) { ModelState.AddModelError("", r.Error!); return Page(); }
        var user = r.Value!;

        if (signIn.NeedsTwoFactor(user))
        {
            var code = await signIn.StartTwoFactorAsync(HttpContext, user, Remember);
            if (signIn.ShowDevCodes) TempData["DevCode"] = code;
            return RedirectToPage("/Account/LoginTwoFactor", new { ReturnUrl });
        }
        await signIn.SignInAsync(HttpContext, user, Remember);
        return LocalRedirect(Url.IsLocalUrl(ReturnUrl) ? ReturnUrl! : "/");
    }
}
