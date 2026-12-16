using System.Security.Cryptography;
using System.Text;
using CloneEbay.Data.Entities;
using CloneEbay.Services.Messaging;
using CloneEbay.Services.Orders;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Caching.Memory;

namespace CloneEbay.Web.Infrastructure;

/// <summary>Sign-in, guest-cart merge, and the e-mail code for admin two-factor sign-in.</summary>
public class SignInHelper(CartService cart, IMemoryCache cache, IDataProtectionProvider dp, IEmailSender email,
    IConfiguration config, IWebHostEnvironment env)
{
    private const string PendingCookie = "ce_2fa";
    private readonly ITimeLimitedDataProtector _protector = dp.CreateProtector("CloneEbay.TwoFactor.v1").ToTimeLimitedDataProtector();

    public bool ShowDevCodes => env.IsDevelopment() && config.GetValue("Admin:ShowDevCodes", true);

    public bool NeedsTwoFactor(User u) => u.Role == Roles.Admin && config.GetValue("Admin:RequireTwoFactor", true);

    public async Task SignInAsync(HttpContext http, User u, bool remember, bool twoFactor = false)
    {
        await http.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, PrincipalFactory.Create(u, twoFactor),
            new AuthenticationProperties { IsPersistent = remember });
        var local = LocalCart.Read(http.Request);
        if (local.Count > 0)
        {
            await cart.MergeAsync(u.Id, local);
            LocalCart.Clear(http.Response);
        }
    }

    /// <summary>Makes a 6-digit code, e-mails it and remembers the pending sign-in in a protected cookie.</summary>
    public async Task<string> StartTwoFactorAsync(HttpContext http, User u, bool remember)
    {
        var code = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");
        cache.Set(Key(u.Id), new Pending(Hash(code), 0), TimeSpan.FromMinutes(5));
        var payload = _protector.Protect($"{u.Id}|{remember}", TimeSpan.FromMinutes(5));
        http.Response.Cookies.Append(PendingCookie, payload,
            new CookieOptions { HttpOnly = true, Secure = http.Request.IsHttps, SameSite = SameSiteMode.Strict, MaxAge = TimeSpan.FromMinutes(5) });
        await email.SendAsync(u.Email!, "Your CloneEbay admin sign-in code",
            $"<p>Your sign-in code is <b style=\"font-size:20px\">{code}</b>. It is valid for 5 minutes.</p>");
        return code;
    }

    public (int UserId, bool Remember)? ReadPending(HttpContext http)
    {
        if (!http.Request.Cookies.TryGetValue(PendingCookie, out var raw)) return null;
        try
        {
            var p = _protector.Unprotect(raw).Split('|');
            return (int.Parse(p[0]), bool.Parse(p[1]));
        }
        catch { return null; }
    }

    /// <summary>Checks the code. Max 5 tries.</summary>
    public bool CheckCode(int userId, string code)
    {
        if (!cache.TryGetValue(Key(userId), out Pending? p) || p == null) return false;
        if (p.Attempts >= 5) { cache.Remove(Key(userId)); return false; }
        if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(Hash(code.Trim())), Encoding.ASCII.GetBytes(p.CodeHash)))
        {
            cache.Set(Key(userId), p with { Attempts = p.Attempts + 1 }, TimeSpan.FromMinutes(5));
            return false;
        }
        cache.Remove(Key(userId));
        return true;
    }

    public void ClearPending(HttpContext http) => http.Response.Cookies.Delete(PendingCookie);

    private record Pending(string CodeHash, int Attempts);
    private static string Key(int id) => "2fa:" + id;
    private static string Hash(string code) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(code)));
}
