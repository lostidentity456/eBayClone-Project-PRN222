using CloneEbay.Data;
using CloneEbay.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace CloneEbay.Services.Messaging;

public record NotificationDto(int Id, string Title, string? Content, string? Link, string Type, DateTime CreatedAt);

/// <summary>Pushes real-time events to browsers. The web project implements it with SignalR.</summary>
public interface IRealtimeNotifier
{
    Task NotifyUserAsync(int userId, NotificationDto notification);
    Task NotifyAllAsync(NotificationDto notification);
}

public class NullRealtimeNotifier : IRealtimeNotifier
{
    public Task NotifyUserAsync(int userId, NotificationDto notification) => Task.CompletedTask;
    public Task NotifyAllAsync(NotificationDto notification) => Task.CompletedTask;
}

public class NotificationService(CloneEbayDbContext db, IRealtimeNotifier realtime, IEmailSender email)
{
    public async Task NotifyAsync(int userId, string title, string? content, string? link = null,
        string type = "system", bool sendEmail = false)
    {
        var n = new Notification
        {
            UserId = userId, Title = title, Content = content, Link = link, Type = type, CreatedAt = DateTime.Now
        };
        db.Notifications.Add(n);
        await db.SaveChangesAsync();
        await realtime.NotifyUserAsync(userId, ToDto(n));

        if (sendEmail)
        {
            var to = await db.Users.Where(u => u.Id == userId).Select(u => u.Email).FirstOrDefaultAsync();
            if (!string.IsNullOrEmpty(to))
                await email.SendAsync(to, title, $"<p>{System.Net.WebUtility.HtmlEncode(content)}</p>");
        }
    }

    public async Task NotifyAdminsAsync(string title, string? content, string? link = null)
    {
        var adminIds = await db.Users.Where(u => u.Role == Roles.Admin).Select(u => u.Id).ToListAsync();
        foreach (var id in adminIds) await NotifyAsync(id, title, content, link, "admin");
    }

    /// <summary>Sends one notification to every user that is not locked.</summary>
    public async Task<int> BroadcastAsync(string title, string content, string type, bool sendEmail)
    {
        var users = await db.Users.Where(u => !u.IsLocked).Select(u => new { u.Id, u.Email }).ToListAsync();
        var now = DateTime.Now;
        db.Notifications.AddRange(users.Select(u => new Notification
        {
            UserId = u.Id, Title = title, Content = content, Type = type, CreatedAt = now
        }));
        await db.SaveChangesAsync();
        await realtime.NotifyAllAsync(new NotificationDto(0, title, content, null, type, now));

        if (sendEmail)
            foreach (var u in users.Where(u => !string.IsNullOrEmpty(u.Email)))
                await email.SendAsync(u.Email!, title, $"<p>{System.Net.WebUtility.HtmlEncode(content)}</p>");
        return users.Count;
    }

    public Task<int> UnreadCountAsync(int userId) =>
        db.Notifications.CountAsync(n => n.UserId == userId && !n.IsRead);

    public async Task<List<Notification>> ListAsync(int userId, int take = 100) =>
        await db.Notifications.AsNoTracking().Where(n => n.UserId == userId)
            .OrderByDescending(n => n.CreatedAt).Take(take).ToListAsync();

    public Task MarkAllReadAsync(int userId) =>
        db.Notifications.Where(n => n.UserId == userId && !n.IsRead)
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.IsRead, true));

    public static NotificationDto ToDto(Notification n) => new(n.Id, n.Title, n.Content, n.Link, n.Type, n.CreatedAt);
}
