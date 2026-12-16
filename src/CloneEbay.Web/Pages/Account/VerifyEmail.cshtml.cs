using CloneEbay.Services.Accounts;
using CloneEbay.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace CloneEbay.Web.Pages.Account;

public class VerifyEmailModel(AccountService accounts) : AppPageModel
{
    public async Task<IActionResult> OnGetAsync(string? token)
    {
        if (!string.IsNullOrEmpty(token) && await accounts.VerifyEmailAsync(token)) Flash("Your e-mail is confirmed. Thank you!");
        else FlashError("This confirmation link is not valid or was already used.");
        return Redirect("/");
    }
}
