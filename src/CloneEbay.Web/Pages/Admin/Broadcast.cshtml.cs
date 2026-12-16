using System.ComponentModel.DataAnnotations;
using CloneEbay.Services.Common;
using CloneEbay.Services.Messaging;
using CloneEbay.Web.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CloneEbay.Web.Pages.Admin;

[Authorize(Policy = Policies.AdminSupport)]
public class BroadcastModel(NotificationService notifications, ISecureAuditLog audit) : AppPageModel
{
    [BindProperty, Required, StringLength(200)] public string Title { get; set; } = "";
    [BindProperty, Required, StringLength(4000)] public string Body { get; set; } = "";
    [BindProperty] public string Type { get; set; } = "system";
    [BindProperty] public bool SendEmail { get; set; }

    public void OnGet() { }

    public async Task<IActionResult> OnPostAsync()
    {
        if (!ModelState.IsValid) return Page();
        var n = await notifications.BroadcastAsync(Title, Body, Type is "promo" or "system" ? Type : "system", SendEmail);
        audit.Write("admin", $"admin={Me} broadcast \"{Title}\" to {n} users email={SendEmail}");
        Flash($"Sent to {n} users{(SendEmail ? " (with e-mail)" : "")}.");
        return RedirectToPage();
    }
}
