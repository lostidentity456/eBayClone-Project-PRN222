using CloneEbay.Web.Infrastructure;
using Microsoft.AspNetCore.Authorization;

namespace CloneEbay.Web.Pages.Admin;

[Authorize(Policy = Policies.SuperAdmin)]
public class AuditLogModel(SecureAuditLog log) : AppPageModel
{
    public DateTime Day { get; private set; }
    public List<DateTime> Days { get; private set; } = [];
    public List<(DateTime Time, string Category, string Message)> Lines { get; private set; } = [];

    public void OnGet(DateTime? day, string? category)
    {
        Days = log.Days().Take(60).ToList();
        Day = day ?? Days.FirstOrDefault(DateTime.Today);
        Lines = log.ReadDay(Day).Where(l => string.IsNullOrEmpty(category) || l.Category == category).ToList();
        log.Write("admin", $"admin={Me} read audit log {Day:yyyy-MM-dd}");
    }
}
