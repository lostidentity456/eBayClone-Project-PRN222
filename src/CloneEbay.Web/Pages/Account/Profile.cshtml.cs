using System.ComponentModel.DataAnnotations;
using CloneEbay.Data.Entities;
using CloneEbay.Services.Accounts;
using CloneEbay.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace CloneEbay.Web.Pages.Account;

public class ProfileModel(AccountService accounts, ImageStorage images, UserSessionValidator session) : AppPageModel
{
    public User Account { get; private set; } = null!;
    [BindProperty, Required, StringLength(50, MinimumLength = 3)] public string Username { get; set; } = "";
    [BindProperty] public IFormFile? Avatar { get; set; }

    public async Task<IActionResult> OnGetAsync()
    {
        Account = (await accounts.GetAsync(Me))!;
        Username = Account.Username ?? "";
        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (!ModelState.IsValid) return await OnGetAsync();
        string? avatar = null;
        if (Avatar != null)
        {
            var r = await images.SaveAsync(Avatar, "avatars");
            if (!r.Ok) { FlashError(r.Error!); return RedirectToPage(); }
            avatar = r.Value;
        }
        await accounts.UpdateProfileAsync(Me, Username, avatar);
        session.UserChanged(Me);
        Flash("Your profile is saved.");
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostPasswordAsync(string current, string next, string confirm)
    {
        if (string.IsNullOrEmpty(next) || next.Length < 8 || !next.Any(char.IsDigit) || !next.Any(char.IsLetter))
        { FlashError("The new password must have 8 or more characters, with letters and numbers."); return RedirectToPage(); }
        if (next != confirm) { FlashError("The new passwords are not the same."); return RedirectToPage(); }
        var r = await accounts.ChangePasswordAsync(Me, current, next);
        if (r.Ok) Flash("Your password is changed."); else FlashError(r.Error!);
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostResendAsync()
    {
        await accounts.ResendVerificationAsync(Me, token => Url.Page("/Account/VerifyEmail", null, new { token }, Request.Scheme)!);
        Flash("We sent the confirmation e-mail again.");
        return RedirectToPage();
    }
}
