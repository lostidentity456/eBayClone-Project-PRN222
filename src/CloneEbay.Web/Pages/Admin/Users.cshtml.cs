using CloneEbay.Data.Entities;
using CloneEbay.Services.Admin;
using CloneEbay.Services.Common;
using CloneEbay.Web.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CloneEbay.Web.Pages.Admin;

[Authorize(Policy = Policies.AdminMonitor)]
public class UsersModel(AdminService admin) : AppPageModel
{
    public PagedList<User> Users { get; private set; } = null!;
    [BindProperty(SupportsGet = true)] public string? Q { get; set; }
    [BindProperty(SupportsGet = true)] public string? Filter { get; set; }

    public async Task OnGetAsync(int page = 1) => Users = await admin.UsersAsync(Q, Filter, page);

    public async Task<IActionResult> OnPostSellerAsync(int id, bool approve) =>
        Done(await admin.DecideSellerAsync(Me, id, approve), approve ? "Seller approved." : "Seller request rejected.");

    public async Task<IActionResult> OnPostLockAsync(int id, bool locked) =>
        Done(await admin.SetLockedAsync(Me, id, locked), locked ? "User locked." : "User unlocked.");

    public async Task<IActionResult> OnPostLevelAsync(int id, string? level)
    {
        if (User.AdminLevel() != AdminLevels.Super) return Forbid();
        return Done(await admin.SetAdminLevelAsync(Me, id, string.IsNullOrEmpty(level) ? null : level), "Admin level changed.");
    }

    private IActionResult Done(Result r, string ok)
    {
        if (r.Ok) Flash(ok); else FlashError(r.Error!);
        return Back("/Admin/Users");
    }
}
