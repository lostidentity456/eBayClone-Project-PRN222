using CloneEbay.Services.Accounts;
using CloneEbay.Services.Common;
using CloneEbay.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace CloneEbay.Web.Pages.Account;

[EnableRateLimiting("auth")]
public class LoginTwoFactorModel(SignInHelper signIn, AccountService accounts, ISecureAuditLog audit) : AppPageModel
{
    [BindProperty] public string Code { get; set; } = "";
    [BindProperty(SupportsGet = true)] public string? ReturnUrl { get; set; }

    public IActionResult OnGet() => signIn.ReadPending(HttpContext) == null ? RedirectToPage("/Account/Login") : Page();

    public async Task<IActionResult> OnPostAsync()
    {
        var pending = signIn.ReadPending(HttpContext);
        if (pending == null) { FlashError("The code expired. Please sign in again."); return RedirectToPage("/Account/Login"); }
        if (!signIn.CheckCode(pending.Value.UserId, Code))
        {
            audit.Write("login", $"2FA FAILED userId={pending.Value.UserId} ip={HttpContext.Connection.RemoteIpAddress}");
            ModelState.AddModelError("", "The code is wrong or expired.");
            return Page();
        }
        var user = await accounts.GetAsync(pending.Value.UserId);
        if (user == null || user.IsLocked) return RedirectToPage("/Account/Login");
        signIn.ClearPending(HttpContext);
        await signIn.SignInAsync(HttpContext, user, pending.Value.Remember, twoFactor: true);
        audit.Write("login", $"2FA OK userId={user.Id} ip={HttpContext.Connection.RemoteIpAddress}");
        return LocalRedirect(Url.IsLocalUrl(ReturnUrl) ? ReturnUrl! : "/Admin");
    }
}
