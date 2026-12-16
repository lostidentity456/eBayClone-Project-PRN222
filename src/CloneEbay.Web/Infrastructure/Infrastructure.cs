using System.Net;
using System.Text.Json;
using CloneEbay.Services.Common;
using CloneEbay.Services.Messaging;
using CloneEbay.Services.Orders;
using CloneEbay.Web.Hubs;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.SignalR;

namespace CloneEbay.Web.Infrastructure;

/// <summary>SignalR implementation of the real-time notifier.</summary>
public class SignalRNotifier(IHubContext<NotificationHub> hub) : IRealtimeNotifier
{
    public Task NotifyUserAsync(int userId, NotificationDto n) =>
        hub.Clients.User(userId.ToString()).SendAsync("notification", n);

    public Task NotifyAllAsync(NotificationDto n) => hub.Clients.All.SendAsync("notification", n);
}

/// <summary>
/// Sensitive events go to their own daily file in logs/secure. Each line is encrypted with ASP.NET Core
/// Data Protection, so only this application (with its key ring) can read it.
/// </summary>
public class SecureAuditLog : ISecureAuditLog
{
    private readonly IDataProtector _protector;
    private readonly string _folder;
    private readonly Lock _lock = new();

    public SecureAuditLog(IDataProtectionProvider dp, IWebHostEnvironment env)
    {
        _protector = dp.CreateProtector("CloneEbay.SecureAuditLog.v1");
        _folder = Path.Combine(env.ContentRootPath, "logs", "secure");
        Directory.CreateDirectory(_folder);
    }

    public void Write(string category, string message)
    {
        var line = $"{DateTime.Now:O}|{category}|{_protector.Protect(message)}";
        lock (_lock) File.AppendAllText(Path.Combine(_folder, $"audit-{DateTime.Now:yyyyMMdd}.log"), line + Environment.NewLine);
    }

    public IEnumerable<(DateTime Time, string Category, string Message)> ReadDay(DateTime day, int max = 500)
    {
        var file = Path.Combine(_folder, $"audit-{day:yyyyMMdd}.log");
        if (!File.Exists(file)) yield break;
        string[] lines;
        lock (_lock) lines = File.ReadAllLines(file);
        foreach (var l in lines.Reverse().Take(max))
        {
            var p = l.Split('|', 3);
            if (p.Length < 3) continue;
            string text;
            try { text = _protector.Unprotect(p[2]); }
            catch { text = "(cannot decrypt)"; }
            yield return (DateTime.Parse(p[0]), p[1], text);
        }
    }

    public IEnumerable<DateTime> Days() =>
        Directory.GetFiles(_folder, "audit-*.log")
            .Select(f => DateTime.ParseExact(Path.GetFileNameWithoutExtension(f)[6..], "yyyyMMdd", null))
            .OrderByDescending(d => d);
}

/// <summary>Guest cart kept in a cookie ("local cart"). It is merged into the server cart at sign-in.</summary>
public static class LocalCart
{
    private const string CookieName = "ce_cart";

    public static List<CartEntry> Read(HttpRequest req)
    {
        if (!req.Cookies.TryGetValue(CookieName, out var raw) || string.IsNullOrEmpty(raw)) return [];
        try
        {
            return JsonSerializer.Deserialize<List<CartEntry>>(WebUtility.UrlDecode(raw))?
                .Where(e => e.Quantity > 0).Take(50).ToList() ?? [];
        }
        catch (JsonException) { return []; }
    }

    public static void Write(HttpResponse res, List<CartEntry> items) =>
        res.Cookies.Append(CookieName, WebUtility.UrlEncode(JsonSerializer.Serialize(items)), new CookieOptions
        {
            HttpOnly = true, Secure = res.HttpContext.Request.IsHttps, SameSite = SameSiteMode.Lax, Expires = DateTimeOffset.Now.AddDays(30), IsEssential = true,
        });

    public static void Clear(HttpResponse res) => res.Cookies.Delete(CookieName);

    public static void Add(HttpRequest req, HttpResponse res, int productId, int qty, int max)
    {
        var items = Read(req);
        var e = items.FirstOrDefault(x => x.ProductId == productId);
        items.RemoveAll(x => x.ProductId == productId);
        items.Add(new CartEntry(productId, Math.Clamp((e?.Quantity ?? 0) + qty, 1, max)));
        Write(res, items);
    }

    public static void Set(HttpRequest req, HttpResponse res, int productId, int qty)
    {
        var items = Read(req);
        var idx = items.FindIndex(x => x.ProductId == productId);
        if (idx < 0) return;
        if (qty <= 0) items.RemoveAt(idx);
        else items[idx] = items[idx] with { Quantity = qty };
        Write(res, items);
    }
}

/// <summary>Saves uploaded images to wwwroot/uploads after it checks the size, the extension and the file signature.</summary>
public class ImageStorage(IWebHostEnvironment env, ILogger<ImageStorage> logger)
{
    public const long MaxBytes = 3 * 1024 * 1024;
    private static readonly Dictionary<string, byte[][]> Signatures = new()
    {
        [".jpg"] = [[0xFF, 0xD8, 0xFF]],
        [".jpeg"] = [[0xFF, 0xD8, 0xFF]],
        [".png"] = [[0x89, 0x50, 0x4E, 0x47]],
        [".gif"] = [[0x47, 0x49, 0x46, 0x38]],
        [".webp"] = [[0x52, 0x49, 0x46, 0x46]],
    };

    public async Task<Result<string>> SaveAsync(IFormFile file, string folder)
    {
        var ext = Path.GetExtension(file.FileName).ToLowerInvariant();
        if (!Signatures.TryGetValue(ext, out var sigs)) return Result<string>.Fail("Only JPG, PNG, GIF and WEBP images are allowed.");
        if (file.Length == 0 || file.Length > MaxBytes) return Result<string>.Fail("Each image must be smaller than 3 MB.");

        var header = new byte[8];
        await using (var s = file.OpenReadStream())
        {
            var read = await s.ReadAsync(header);
            if (!sigs.Any(sig => read >= sig.Length && header.Take(sig.Length).SequenceEqual(sig)))
                return Result<string>.Fail("The file is not a valid image.");
        }

        var dir = Path.Combine(env.WebRootPath, "uploads", folder);
        Directory.CreateDirectory(dir);
        var name = Guid.NewGuid().ToString("N") + ext;
        await using (var target = File.Create(Path.Combine(dir, name)))
            await file.CopyToAsync(target);
        logger.LogInformation("Image uploaded: {Folder}/{Name} ({Bytes} bytes)", folder, name, file.Length);
        return Result<string>.Success($"/uploads/{folder}/{name}");
    }
}

/// <summary>Cancels unpaid orders after the payment timeout (every minute).</summary>
public class OrderTimeoutWorker(IServiceScopeFactory scopes, ILogger<OrderTimeoutWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        do
        {
            try
            {
                using var scope = scopes.CreateScope();
                var n = await scope.ServiceProvider.GetRequiredService<OrderService>().CancelExpiredAsync(stoppingToken);
                if (n > 0) logger.LogInformation("Auto-cancelled {Count} unpaid orders", n);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Order timeout job failed");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}

/// <summary>
/// Closes ended auctions (makes the winner's order) and ends old second chance offers. Runs every 30 seconds.
/// With more than one server, each auction is still closed only once (see AuctionService.CloseAsync).
/// </summary>
public class AuctionWorker(IServiceScopeFactory scopes, ILogger<AuctionWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
        do
        {
            try
            {
                using var scope = scopes.CreateScope();
                var auctions = scope.ServiceProvider.GetRequiredService<CloneEbay.Services.Auctions.AuctionService>();
                var closed = await auctions.CloseEndedAsync(stoppingToken);
                var expired = await auctions.ExpireOffersAsync(stoppingToken);
                var cases = await scope.ServiceProvider.GetRequiredService<CloneEbay.Services.Cases.CaseService>()
                    .ProcessDeadlinesAsync(stoppingToken);
                var (entries, payouts) = await scope.ServiceProvider.GetRequiredService<CloneEbay.Services.Finance.FinanceService>()
                    .RunAsync(stoppingToken);
                if (closed + expired + cases + entries + payouts > 0)
                    logger.LogInformation("Background job: {Closed} auctions closed, {Expired} offers expired, {Cases} returns/cases updated, " +
                        "{Entries} ledger entries, {Payouts} payouts", closed, expired, cases, entries, payouts);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Auction job failed");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}

/// <summary>
/// Admin pages are open only from an internal IP address, or after two-factor sign-in (e-mail code).
/// </summary>
public class AdminAccessMiddleware(RequestDelegate next, IConfiguration config, ILogger<AdminAccessMiddleware> logger)
{
    public async Task InvokeAsync(HttpContext ctx)
    {
        if (ctx.Request.Path.StartsWithSegments("/Admin", StringComparison.OrdinalIgnoreCase) && ctx.User.IsAdmin())
        {
            var ip = ctx.Connection.RemoteIpAddress;
            var internalNets = config.GetSection("Admin:InternalNetworks").Get<string[]>() ?? ["127.0.0.1", "::1"];
            var isInternal = ip != null && (IPAddress.IsLoopback(ip) ||
                internalNets.Any(n => ip.ToString().StartsWith(n, StringComparison.Ordinal)));
            var has2fa = ctx.User.HasClaim(ClaimNames.TwoFactor, "true");
            var require2fa = config.GetValue("Admin:RequireTwoFactor", true);
            if ((require2fa && !has2fa) || (!require2fa && !isInternal && !has2fa))
            {
                logger.LogWarning("Admin access denied for user {UserId} from {Ip}", ctx.User.UserId(), ip);
                ctx.Response.Redirect("/Account/AccessDenied?reason=admin");
                return;
            }
        }
        await next(ctx);
    }
}

public class DbHealthCheck(CloneEbay.Data.CloneEbayDbContext db) : Microsoft.Extensions.Diagnostics.HealthChecks.IHealthCheck
{
    public async Task<Microsoft.Extensions.Diagnostics.HealthChecks.HealthCheckResult> CheckHealthAsync(
        Microsoft.Extensions.Diagnostics.HealthChecks.HealthCheckContext context, CancellationToken ct = default) =>
        await db.Database.CanConnectAsync(ct)
            ? Microsoft.Extensions.Diagnostics.HealthChecks.HealthCheckResult.Healthy()
            : Microsoft.Extensions.Diagnostics.HealthChecks.HealthCheckResult.Unhealthy("Database is not reachable");
}
