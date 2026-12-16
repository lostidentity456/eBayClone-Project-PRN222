using System.ComponentModel.DataAnnotations;
using CloneEbay.Services.Accounts;
using CloneEbay.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace CloneEbay.Web.Pages.Account;

[EnableRateLimiting("auth")]
public class RegisterModel(AccountService accounts, SignInHelper signIn, CloneEbay.Services.Common.CaptchaVerifier captcha) : AppPageModel
{
    [BindProperty] public InputModel Input { get; set; } = new();

    public class InputModel
    {
        [Required, StringLength(50, MinimumLength = 3), Display(Name = "User name")] public string Username { get; set; } = "";
        [Required, EmailAddress, StringLength(100)] public string Email { get; set; } = "";
        [Required, StringLength(100, MinimumLength = 8), DataType(DataType.Password)]
        [RegularExpression(@"^(?=.*[A-Za-z])(?=.*\d).+$", ErrorMessage = "The password must have letters and numbers.")]
        public string Password { get; set; } = "";
        [Required, Compare(nameof(Password), ErrorMessage = "The passwords are not the same."), DataType(DataType.Password), Display(Name = "Confirm password")]
        public string ConfirmPassword { get; set; } = "";
    }

    public void OnGet() { }

    public async Task<IActionResult> OnPostAsync()
    {
        if (!ModelState.IsValid) return Page();
        var bot = await captcha.VerifyAsync(Request.Form[CloneEbay.Services.Common.CaptchaVerifier.FormField], HttpContext.Connection.RemoteIpAddress?.ToString());
        if (bot != null) { ModelState.AddModelError(CloneEbay.Services.Common.CaptchaVerifier.FormField, bot); return Page(); }
        var r = await accounts.RegisterAsync(Input.Username, Input.Email, Input.Password,
            token => Url.Page("/Account/VerifyEmail", null, new { token }, Request.Scheme)!);
        if (!r.Ok) { ModelState.AddModelError("Input.Email", r.Error!); return Page(); }
        await signIn.SignInAsync(HttpContext, r.Value!, remember: false);
        Flash("Your account is ready. We sent a confirmation link to your e-mail." +
              (signIn.ShowDevCodes ? " (Development: the e-mail is saved in App_Data/emails.)" : ""));
        return LocalRedirect("/");
    }
}
