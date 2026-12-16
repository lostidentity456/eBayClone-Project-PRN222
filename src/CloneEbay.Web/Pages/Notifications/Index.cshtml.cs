using CloneEbay.Data.Entities;
using CloneEbay.Services.Messaging;
using CloneEbay.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace CloneEbay.Web.Pages.Notifications;

public class IndexModel(NotificationService notifications) : AppPageModel
{
    public List<Notification> Items { get; private set; } = [];
    public string? Type { get; private set; }

    public async Task OnGetAsync(string? type)
    {
        Type = type;
        Items = await notifications.ListAsync(Me, 200);
        if (!string.IsNullOrEmpty(type)) Items = Items.Where(n => n.Type == type).ToList();
    }

    public async Task<IActionResult> OnPostReadAllAsync()
    {
        await notifications.MarkAllReadAsync(Me);
        return RedirectToPage();
    }
}
