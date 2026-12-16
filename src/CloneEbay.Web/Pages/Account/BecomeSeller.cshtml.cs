using System.ComponentModel.DataAnnotations;
using CloneEbay.Data.Entities;
using CloneEbay.Services.Accounts;
using CloneEbay.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace CloneEbay.Web.Pages.Account;

public class BecomeSellerModel(AccountService accounts) : AppPageModel
{
    public User Account { get; private set; } = null!;
    [BindProperty, Required, StringLength(100, MinimumLength = 3), Display(Name = "Store name")] public string StoreName { get; set; } = "";
    [BindProperty, StringLength(2000)] public string? Description { get; set; }

    public async Task<IActionResult> OnGetAsync()
    {
        Account = (await accounts.GetAsync(Me))!;
        if (Account.SellerStatus == SellerStatuses.Approved) return Redirect("/Seller");
        StoreName = Account.Store?.StoreName ?? "";
        Description = Account.Store?.Description;
        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (!ModelState.IsValid) return await OnGetAsync();
        var r = await accounts.RequestSellerAsync(Me, StoreName, Description);
        if (r.Ok) Flash("Your request is sent. An admin will check your account soon.");
        else FlashError(r.Error!);
        return RedirectToPage();
    }
}
