using System.Security.Claims;
using CloneEbay.Data;
using CloneEbay.Data.Entities;
using CloneEbay.Services.Admin;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace CloneEbay.Web.Infrastructure;

public static class ClaimNames
{
    public const string SellerStatus = "seller_status";
    public const string AdminLevel = "admin_level";
    public const string TwoFactor = "2fa";
    public const string Avatar = "avatar";
}

public static class Policies
{
    public const string Seller = "Seller";
    public const string Admin = "Admin";
    public const string AdminMonitor = "AdminMonitor";
    public const string AdminSupport = "AdminSupport";
    public const string SuperAdmin = "SuperAdmin";
}

public static class UserExtensions
{
    public static int? UserId(this ClaimsPrincipal u) =>
        int.TryParse(u.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;

    public static bool IsSeller(this ClaimsPrincipal u) =>
        u.IsInRole(Roles.Seller) && u.FindFirstValue(ClaimNames.SellerStatus) == SellerStatuses.Approved;

    public static bool IsAdmin(this ClaimsPrincipal u) => u.IsInRole(Roles.Admin);

    public static string? AdminLevel(this ClaimsPrincipal u) => u.FindFirstValue(ClaimNames.AdminLevel);

    public static bool CanMonitor(this ClaimsPrincipal u) =>
        u.IsAdmin() && u.AdminLevel() is AdminLevels.Super or AdminLevels.Monitor;

    public static bool CanSupport(this ClaimsPrincipal u) =>
        u.IsAdmin() && u.AdminLevel() is AdminLevels.Super or AdminLevels.Support;
}

public static class PrincipalFactory
{
    public static ClaimsPrincipal Create(User u, bool twoFactor = false)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, u.Id.ToString()),
            new(ClaimTypes.Name, u.Username ?? u.Email ?? ""),
            new(ClaimTypes.Email, u.Email ?? ""),
            new(ClaimTypes.Role, u.Role ?? Roles.Buyer),
            new(ClaimNames.SellerStatus, u.SellerStatus),
        };
        if (!string.IsNullOrEmpty(u.AdminLevel)) claims.Add(new(ClaimNames.AdminLevel, u.AdminLevel));
        if (!string.IsNullOrEmpty(u.AvatarUrl)) claims.Add(new(ClaimNames.Avatar, u.AvatarUrl));
        if (twoFactor) claims.Add(new(ClaimNames.TwoFactor, "true"));
        return new ClaimsPrincipal(new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme));
    }
}

/// <summary>
/// Checks the signed-in user against the database (cached for 30 s). A locked user is signed out at once,
/// and a role change (seller approved, admin level...) updates the cookie without a new sign-in.
/// </summary>
public class UserSessionValidator(IMemoryCache cache) : IUserChangeSignal
{
    private record State(string? Role, bool Locked, string SellerStatus, string? AdminLevel, string? Name, string? Avatar);

    public void UserChanged(int userId) => cache.Remove(Key(userId));

    private static string Key(int id) => "user-state:" + id;

    public async Task ValidateAsync(CookieValidatePrincipalContext ctx)
    {
        var principal = ctx.Principal;
        var id = principal?.UserId();
        if (id == null) { ctx.RejectPrincipal(); return; }

        var state = await cache.GetOrCreateAsync(Key(id.Value), async e =>
        {
            e.AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(30);
            var db = ctx.HttpContext.RequestServices.GetRequiredService<CloneEbayDbContext>();
            return await db.Users.AsNoTracking().Where(u => u.Id == id)
                .Select(u => new State(u.Role, u.IsLocked, u.SellerStatus, u.AdminLevel, u.Username, u.AvatarUrl))
                .FirstOrDefaultAsync();
        });

        if (state == null || state.Locked)
        {
            ctx.RejectPrincipal();
            await ctx.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return;
        }

        var changed = !principal!.IsInRole(state.Role ?? Roles.Buyer)
                      || principal.FindFirstValue(ClaimNames.SellerStatus) != state.SellerStatus
                      || principal.AdminLevel() != state.AdminLevel
                      || principal.Identity?.Name != state.Name
                      || principal.FindFirstValue(ClaimNames.Avatar) != state.Avatar;
        if (changed)
        {
            var user = new User
            {
                Id = id.Value, Username = state.Name, Email = principal.FindFirstValue(ClaimTypes.Email),
                Role = state.Role, SellerStatus = state.SellerStatus, AdminLevel = state.AdminLevel, AvatarUrl = state.Avatar,
            };
            ctx.ReplacePrincipal(PrincipalFactory.Create(user, principal.HasClaim(ClaimNames.TwoFactor, "true")));
            ctx.ShouldRenew = true;
        }
    }
}
