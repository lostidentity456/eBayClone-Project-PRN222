using System.ComponentModel.DataAnnotations;
using CloneEbay.Data.Entities;
using CloneEbay.Services.Accounts;
using CloneEbay.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace CloneEbay.Web.Pages.Account;

public class AddressesModel(AccountService accounts) : AppPageModel
{
    public List<Address> Addresses { get; private set; } = [];
    [BindProperty] public AddressInput Input { get; set; } = new();
    [BindProperty(SupportsGet = true)] public string? ReturnUrl { get; set; }
    [BindProperty(SupportsGet = true)] public int? Edit { get; set; }

    public class AddressInput
    {
        public int Id { get; set; }
        [Required, StringLength(100), Display(Name = "Full name")] public string FullName { get; set; } = "";
        [Required, Phone, StringLength(20)] public string Phone { get; set; } = "";
        [Required, StringLength(100)] public string Street { get; set; } = "";
        [Required, StringLength(50)] public string City { get; set; } = "";
        [StringLength(50), Display(Name = "District / State")] public string? State { get; set; }
        [Required, StringLength(50)] public string Country { get; set; } = "Vietnam";
        [Display(Name = "Use as default address")] public bool IsDefault { get; set; }
    }

    public async Task OnGetAsync()
    {
        Addresses = await accounts.AddressesAsync(Me);
        var e = Addresses.FirstOrDefault(a => a.Id == Edit);
        if (e != null)
            Input = new AddressInput
            {
                Id = e.Id, FullName = e.FullName ?? "", Phone = e.Phone ?? "", Street = e.Street ?? "", City = e.City ?? "",
                State = e.State, Country = e.Country ?? "", IsDefault = e.IsDefault == true,
            };
        else if (Addresses.Count == 0) Input.FullName = User.Identity?.Name ?? "";
    }

    public async Task<IActionResult> OnPostSaveAsync()
    {
        if (!ModelState.IsValid) { Addresses = await accounts.AddressesAsync(Me); return Page(); }
        await accounts.SaveAddressAsync(Me, new Address
        {
            Id = Input.Id, FullName = Input.FullName, Phone = Input.Phone, Street = Input.Street, City = Input.City,
            State = Input.State, Country = Input.Country, IsDefault = Input.IsDefault,
        });
        Flash("The address is saved.");
        if (Url.IsLocalUrl(ReturnUrl)) return LocalRedirect(ReturnUrl!);
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostDefaultAsync(int id)
    {
        await accounts.SetDefaultAddressAsync(Me, id);
        return RedirectToPage(new { ReturnUrl });
    }

    public async Task<IActionResult> OnPostDeleteAsync(int id)
    {
        var r = await accounts.DeleteAddressAsync(Me, id);
        if (r.Ok) Flash("The address is deleted."); else FlashError(r.Error!);
        return RedirectToPage(new { ReturnUrl });
    }
}
