using System.Threading.RateLimiting;
using CloneEbay.Data;
using CloneEbay.Data.Entities;
using CloneEbay.Services;
using CloneEbay.Services.Admin;
using CloneEbay.Services.Common;
using CloneEbay.Services.Messaging;
using CloneEbay.Web.Hubs;
using CloneEbay.Web.Infrastructure;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using Serilog;
using Serilog.Events;

var builder = WebApplication.CreateBuilder(args);

// ---------- Logging: console + daily file. Each line has the RequestId, so a user can report it.
builder.Host.UseSerilog((ctx, cfg) => cfg
    .ReadFrom.Configuration(ctx.Configuration)
    .MinimumLevel.Information()
    .MinimumLevel.Override("Microsoft.AspNetCore", LogEventLevel.Warning)
    .MinimumLevel.Override("Microsoft.EntityFrameworkCore", LogEventLevel.Warning)
    .Enrich.FromLogContext()
    .WriteTo.Console(outputTemplate: "[{Timestamp:HH:mm:ss} {Level:u3}] {Message:lj}{NewLine}{Exception}")
    .WriteTo.File(Path.Combine(ctx.HostingEnvironment.ContentRootPath, "logs", "app-.log"), rollingInterval: RollingInterval.Day,
        outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff} [{Level:u3}] [{RequestId}] {SourceContext}: {Message:lj} {Properties:j}{NewLine}{Exception}"));

// ---------- Data + services
builder.Services.AddDbContext<CloneEbayDbContext>(o =>
    o.UseSqlServer(builder.Configuration.GetConnectionString("CloneEbayDB"),
        sql => sql.EnableRetryOnFailure(3).UseQuerySplittingBehavior(QuerySplittingBehavior.SplitQuery)));
builder.Services.AddCloneEbayServices(builder.Configuration);
builder.Services.Configure<JwtOptions>(builder.Configuration.GetSection("Jwt"));

builder.Services.AddSingleton<UserSessionValidator>();
builder.Services.AddSingleton<IUserChangeSignal>(sp => sp.GetRequiredService<UserSessionValidator>());
builder.Services.AddSingleton<SecureAuditLog>();
builder.Services.AddSingleton<ISecureAuditLog>(sp => sp.GetRequiredService<SecureAuditLog>());
builder.Services.AddSingleton<IRealtimeNotifier, SignalRNotifier>();
builder.Services.AddSingleton<ImageStorage>();
builder.Services.AddScoped<SignInHelper>();
builder.Services.AddHostedService<OrderTimeoutWorker>();
builder.Services.AddHostedService<AuctionWorker>();

// Keys are kept in a folder, so several app instances behind the load balancer can share the same cookies.
builder.Services.AddDataProtection()
    .SetApplicationName("CloneEbay")
    .PersistKeysToFileSystem(new DirectoryInfo(builder.Configuration["DataProtection:KeyPath"]
        ?? Path.Combine(builder.Environment.ContentRootPath, "App_Data", "keys")));

// ---------- Authentication: cookie for pages, JWT bearer for /api
var jwt = builder.Configuration.GetSection("Jwt").Get<JwtOptions>() ?? new JwtOptions();
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(o =>
    {
        o.LoginPath = "/Account/Login";
        o.LogoutPath = "/Account/Logout";
        o.AccessDeniedPath = "/Account/AccessDenied";
        o.Cookie.Name = "ce_auth";
        o.Cookie.HttpOnly = true;
        o.Cookie.SecurePolicy = builder.Environment.IsDevelopment() ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always;
        o.Cookie.SameSite = SameSiteMode.Lax;
        o.SlidingExpiration = true;
        o.ExpireTimeSpan = TimeSpan.FromDays(7);
        o.Events.OnValidatePrincipal = ctx =>
            ctx.HttpContext.RequestServices.GetRequiredService<UserSessionValidator>().ValidateAsync(ctx);
    })
    .AddJwtBearer(o => o.TokenValidationParameters = new TokenValidationParameters
    {
        ValidIssuer = jwt.Issuer, ValidAudience = jwt.Audience, IssuerSigningKey = jwt.SigningKey(),
        ValidateIssuer = true, ValidateAudience = true, ValidateLifetime = true, ValidateIssuerSigningKey = true,
    });

builder.Services.AddAuthorizationBuilder()
    .AddPolicy(Policies.Seller, p => p.RequireAuthenticatedUser().RequireAssertion(c => c.User.IsSeller()))
    .AddPolicy(Policies.Admin, p => p.RequireRole(Roles.Admin))
    .AddPolicy(Policies.AdminMonitor, p => p.RequireAssertion(c => c.User.CanMonitor()))
    .AddPolicy(Policies.AdminSupport, p => p.RequireAssertion(c => c.User.CanSupport()))
    .AddPolicy(Policies.SuperAdmin, p => p.RequireAssertion(c => c.User.IsAdmin() && c.User.AdminLevel() == AdminLevels.Super));

// ---------- Rate limiting
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    static string Key(HttpContext c) => c.User.UserId()?.ToString() ?? c.Connection.RemoteIpAddress?.ToString() ?? "anon";
    var perMinute = builder.Configuration.GetValue("RateLimit:PerMinute", 600);
    var apiPerMinute = builder.Configuration.GetValue("RateLimit:ApiPerMinute", 120);

    o.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(c =>
        RateLimitPartition.GetFixedWindowLimiter(Key(c), _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = perMinute, Window = TimeSpan.FromMinutes(1),
        }));
    o.AddPolicy("auth", c => RateLimitPartition.GetFixedWindowLimiter(c.Connection.RemoteIpAddress?.ToString() ?? "anon",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 20, Window = TimeSpan.FromMinutes(1) }));
    o.AddPolicy("listing", c => RateLimitPartition.GetSlidingWindowLimiter(Key(c),
        _ => new SlidingWindowRateLimiterOptions { PermitLimit = 60, Window = TimeSpan.FromMinutes(10), SegmentsPerWindow = 5 }));
    o.AddPolicy("api", c => RateLimitPartition.GetFixedWindowLimiter(Key(c),
        _ => new FixedWindowRateLimiterOptions { PermitLimit = apiPerMinute, Window = TimeSpan.FromMinutes(1) }));
    o.OnRejected = (ctx, _) =>
    {
        Log.Warning("Rate limit hit by {Key} on {Path}", Key(ctx.HttpContext), ctx.HttpContext.Request.Path);
        return ValueTask.CompletedTask;
    };
});

// ---------- Web
builder.Services.AddRazorPages(o =>
{
    o.Conventions.AuthorizeFolder("/Account");
    o.Conventions.AllowAnonymousToPage("/Account/Login");
    o.Conventions.AllowAnonymousToPage("/Account/Register");
    o.Conventions.AllowAnonymousToPage("/Account/VerifyEmail");
    o.Conventions.AllowAnonymousToPage("/Account/LoginTwoFactor");
    o.Conventions.AllowAnonymousToPage("/Account/AccessDenied");
    o.Conventions.AuthorizeFolder("/Checkout");
    o.Conventions.AuthorizeFolder("/Payment");
    o.Conventions.AuthorizeFolder("/Orders");
    o.Conventions.AuthorizeFolder("/Cases");
    o.Conventions.AuthorizeFolder("/Notifications");
    o.Conventions.AuthorizeFolder("/Chat");
    o.Conventions.AuthorizeFolder("/Feedback");
    o.Conventions.AuthorizeFolder("/Seller", Policies.Seller);
    o.Conventions.AuthorizeFolder("/Admin", Policies.Admin);
});
builder.Services.AddSignalR();
builder.Services.AddHealthChecks().AddCheck<DbHealthCheck>("database");
builder.Services.AddResponseCompression(o => o.EnableForHttps = true);
builder.Services.Configure<ForwardedHeadersOptions>(o =>
{
    // Behind Nginx / Kubernetes ingress: trust X-Forwarded-For and X-Forwarded-Proto.
    o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    o.KnownIPNetworks.Clear();
    o.KnownProxies.Clear();
});

var app = builder.Build();

// ---------- Database: create it if it does not exist, then add demo data.
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<CloneEbayDbContext>();
    if (app.Configuration.GetValue("Database:EnsureCreated", true)) await db.Database.EnsureCreatedAsync();
    if (app.Configuration.GetValue("Database:Seed", true)) await DbSeeder.SeedAsync(db);
    // Chat text is stored encrypted; this encrypts rows from the seed or from older versions.
    await scope.ServiceProvider.GetRequiredService<CloneEbay.Services.Interaction.MessageCrypto>().EncryptOldMessagesAsync(db);
}

app.UseForwardedHeaders();
app.UseExceptionHandler("/Error");
if (!app.Environment.IsDevelopment()) app.UseHsts();
app.UseStatusCodePagesWithReExecute("/Status/{0}");
app.UseSerilogRequestLogging(o =>
{
    // 5xx = server error, 4xx = client error: easy to filter in the log.
    o.GetLevel = (ctx, _, ex) => ex != null || ctx.Response.StatusCode >= 500 ? LogEventLevel.Error
        : ctx.Response.StatusCode >= 400 ? LogEventLevel.Warning : LogEventLevel.Information;
    o.EnrichDiagnosticContext = (diag, ctx) =>
    {
        diag.Set("UserId", ctx.User.UserId());
        diag.Set("ClientIp", ctx.Connection.RemoteIpAddress?.ToString());
        diag.Set("ErrorSide", ctx.Response.StatusCode >= 500 ? "server" : ctx.Response.StatusCode >= 400 ? "client" : "none");
    };
});
app.UseHttpsRedirection();
app.UseResponseCompression();
app.Use(async (ctx, next) =>
{
    ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
    ctx.Response.Headers["X-Frame-Options"] = "SAMEORIGIN";
    ctx.Response.Headers["Referrer-Policy"] = "strict-origin-when-cross-origin";
    ctx.Response.Headers["X-Request-Id"] = ctx.TraceIdentifier;
    await next();
});
app.UseStaticFiles();
app.UseRouting();
app.UseAuthentication();
app.UseRateLimiter();
app.UseAuthorization();
app.UseMiddleware<AdminAccessMiddleware>();

app.MapHealthChecks("/health");
app.MapRazorPages();
app.MapHub<ChatHub>("/hubs/chat");
app.MapHub<NotificationHub>("/hubs/notifications");
app.MapCloneEbayApi();

app.Run();

public partial class Program;
