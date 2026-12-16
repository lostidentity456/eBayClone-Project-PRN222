using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using CloneEbay.Services.Accounts;
using CloneEbay.Services.Catalog;
using CloneEbay.Services.Orders;
using CloneEbay.Services.Shipping;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace CloneEbay.Web.Infrastructure;

public class JwtOptions
{
    public string Issuer { get; set; } = "CloneEbay";
    public string Audience { get; set; } = "CloneEbay.Api";
    public string Key { get; set; } = "change-me-jwt-signing-key-at-least-32-bytes!!";
    public int ExpiresMinutes { get; set; } = 60;

    public SymmetricSecurityKey SigningKey() => new(Encoding.UTF8.GetBytes(Key));
}

public record TokenRequest(string Email, string Password);

/// <summary>
/// REST API for mobile apps and other services. Uses JWT bearer tokens.
/// The carrier webhook uses an API key in the X-Api-Key header.
/// </summary>
public static class ApiEndpoints
{
    public static void MapCloneEbayApi(this WebApplication app)
    {
        var api = app.MapGroup("/api").RequireRateLimiting("api").DisableAntiforgery();

        api.MapPost("/auth/token", async (TokenRequest req, AccountService accounts, IOptions<JwtOptions> jwt, HttpContext http) =>
        {
            var r = await accounts.ValidateLoginAsync(req.Email, req.Password, http.Connection.RemoteIpAddress?.ToString());
            if (!r.Ok) return Results.Problem(r.Error, statusCode: 401);
            var u = r.Value!;
            var o = jwt.Value;
            var token = new JwtSecurityToken(o.Issuer, o.Audience,
                [
                    new Claim(ClaimTypes.NameIdentifier, u.Id.ToString()),
                    new Claim(ClaimTypes.Name, u.Username ?? ""),
                    new Claim(ClaimTypes.Role, u.Role ?? "buyer"),
                ],
                expires: DateTime.UtcNow.AddMinutes(o.ExpiresMinutes),
                signingCredentials: new SigningCredentials(o.SigningKey(), SecurityAlgorithms.HmacSha256));
            return Results.Ok(new { access_token = new JwtSecurityTokenHandler().WriteToken(token), expires_in = o.ExpiresMinutes * 60 });
        });

        api.MapGet("/products", async (CatalogService catalog, string? q, int? categoryId, decimal? minPrice, decimal? maxPrice,
            string? format, string? sort, int page = 1, int pageSize = 24) =>
            Results.Ok(await catalog.SearchAsync(new ProductFilter
            {
                Q = q, CategoryId = categoryId, MinPrice = minPrice, MaxPrice = maxPrice, Format = format, Sort = sort,
                Page = page, PageSize = pageSize,
            })));

        api.MapGet("/products/{id:int}", async (int id, CatalogService catalog) =>
        {
            var d = await catalog.DetailAsync(id);
            return d == null ? Results.NotFound() : Results.Ok(new
            {
                d.Product.Id, d.Product.Title, d.Product.Description, d.Product.Price, Images = d.Product.ImageList,
                d.Product.IsAuction, d.Product.AuctionEndTime, Category = d.Product.Category?.Name, d.SellerName,
                d.AvgRating, d.ReviewCount, d.Stock, d.TopBid,
            });
        });

        api.MapGet("/orders/mine", async (ClaimsPrincipal user, OrderService orders, int page = 1) =>
        {
            var list = await orders.ListAsync(user.UserId(), null, null, page);
            return Results.Ok(new
            {
                list.Page, list.TotalPages, list.TotalCount,
                Items = list.Items.Select(o => new { o.Id, o.OrderDate, o.Status, o.TotalPrice, Items = o.Items.Count }),
            });
        }).RequireAuthorization(p => p.AddAuthenticationSchemes(JwtBearerDefaults.AuthenticationScheme).RequireAuthenticatedUser());

        // Simulated carrier calls this to push delivery status: { "trackingNumber": "...", "status": "Delivered" | "Failed" | "InTransit" }
        api.MapPost("/shipping/webhook", async (HttpContext http, CarrierUpdate body, OrderService orders,
            IOptions<ShippingOptions> options, ILogger<ShippingService> logger) =>
        {
            if (!http.Request.Headers.TryGetValue("X-Api-Key", out var key) || key != options.Value.WebhookApiKey)
            {
                logger.LogWarning("Carrier webhook rejected: bad API key from {Ip}", http.Connection.RemoteIpAddress);
                return Results.Unauthorized();
            }
            var r = await orders.CarrierUpdateAsync(body.TrackingNumber, body.Status);
            logger.LogInformation("Carrier webhook {Tracking} -> {Status}: {Ok}", body.TrackingNumber, body.Status, r.Ok);
            return r.Ok ? Results.Ok() : Results.BadRequest(new { error = r.Error });
        });
    }

    public record CarrierUpdate(string TrackingNumber, string Status);
}
