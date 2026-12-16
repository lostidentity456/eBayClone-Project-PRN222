using System.ComponentModel.DataAnnotations;
using CloneEbay.Data.Entities;
using CloneEbay.Services.Interaction;
using CloneEbay.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace CloneEbay.Web.Pages.Feedback;

public class IndexModel(SupportService support) : AppPageModel
{
    [BindProperty, Required, StringLength(200)] public string Subject { get; set; } = "";
    [BindProperty, Required, StringLength(4000, MinimumLength = 5)] public string Body { get; set; } = "";
    public List<SystemFeedback> Mine { get; private set; } = [];

    public async Task OnGetAsync() => Mine = await support.MineAsync(Me);

    public async Task<IActionResult> OnPostAsync()
    {
        if (!ModelState.IsValid) { Mine = await support.MineAsync(Me); return Page(); }
        await support.SendAsync(Me, Subject, Body);
        Flash("Thank you. Our team got your message.");
        return RedirectToPage();
    }
}
