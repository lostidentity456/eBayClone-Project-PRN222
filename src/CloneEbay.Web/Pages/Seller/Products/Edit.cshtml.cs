using System.ComponentModel.DataAnnotations;
using CloneEbay.Data.Entities;
using CloneEbay.Services.Catalog;
using CloneEbay.Services.Selling;
using CloneEbay.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace CloneEbay.Web.Pages.Seller.Products;

[EnableRateLimiting("listing")]
public class EditModel(SellerService seller, CatalogService catalog, ImageStorage images, ILogger<EditModel> logger,
    CloneEbay.Services.Finance.FinanceService finance, CloneEbay.Services.Limits.LimitService limits,
    CloneEbay.Services.Common.CaptchaVerifier captcha) : AppPageModel
{
    [BindProperty] public InputModel Input { get; set; } = new();
    [BindProperty] public List<IFormFile> Uploads { get; set; } = [];
    public List<Category> Categories { get; private set; } = [];
    public CloneEbay.Services.Finance.FeeQuote? Estimate { get; private set; }
    public int FreeListingsLeft { get; private set; }
    public CloneEbay.Services.Limits.LimitStatus? Limits { get; private set; }
    public decimal InsertionFee => finance.Opt.InsertionFee;

    private async Task LoadFeesAsync()
    {
        FreeListingsLeft = (await finance.SummaryAsync(Me)).FreeListingsLeft;
        Limits = await limits.StatusAsync(Me);
        if (Input.Price > 0) Estimate = await finance.EstimateAsync(Me, Input.Price, Input.CategoryId);
    }

    public class InputModel
    {
        public int Id { get; set; }
        [Required, StringLength(255, MinimumLength = 5)] public string Title { get; set; } = "";
        [StringLength(8000)] public string? Description { get; set; }
        [Range(0.01, 1_000_000), Display(Name = "Price / start price ($)")] public decimal Price { get; set; }
        [Range(1, int.MaxValue, ErrorMessage = "Choose a category."), Display(Name = "Category")] public int CategoryId { get; set; }
        public string? Condition { get; set; } = "New";
        [Range(0, 100_000), Display(Name = "Quantity in stock")] public int Quantity { get; set; } = 1;
        [Display(Name = "Sell by auction")] public bool IsAuction { get; set; }
        [Display(Name = "Auction ends at")] public DateTime? AuctionEndTime { get; set; }
        [Range(0.01, 1_000_000), Display(Name = "Reserve price ($, optional)")] public decimal? ReservePrice { get; set; }
        [Range(0.01, 1_000_000), Display(Name = "Buy it now price ($, optional)")] public decimal? BuyItNowPrice { get; set; }
        /// <summary>Current image URLs, one per line. The seller can also paste image links.</summary>
        [Display(Name = "Image links (one per line)")] public string? ImageUrls { get; set; }
    }

    public async Task<IActionResult> OnGetAsync(int? id)
    {
        Categories = await catalog.CategoriesAsync();
        if (id != null)
        {
            var p = await seller.ProductAsync(Me, id.Value);
            if (p == null) return NotFound();
            Input = new InputModel
            {
                Id = p.Id, Title = p.Title ?? "", Description = p.Description, Price = p.Price ?? 0, CategoryId = p.CategoryId ?? 0,
                Condition = p.Condition, Quantity = p.Inventory?.Quantity ?? 0, IsAuction = p.IsAuction == true,
                AuctionEndTime = p.AuctionEndTime, ImageUrls = p.Images,
                ReservePrice = p.ReservePrice, BuyItNowPrice = p.BuyItNowPrice,
            };
        }
        else Input.AuctionEndTime = DateTime.Now.AddDays(7).Date.AddHours(20);
        await LoadFeesAsync();
        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        Categories = await catalog.CategoriesAsync();
        await LoadFeesAsync();
        if (Uploads.Count > 8) ModelState.AddModelError("Uploads", "Max 8 images.");
        if (!ModelState.IsValid) return Page();
        if (Input.Id == 0)   // anti-spam: only new listings need the check
        {
            var bot = await captcha.VerifyAsync(Request.Form[CloneEbay.Services.Common.CaptchaVerifier.FormField], HttpContext.Connection.RemoteIpAddress?.ToString());
            if (bot != null) { ModelState.AddModelError(CloneEbay.Services.Common.CaptchaVerifier.FormField, bot); return Page(); }
        }

        var urls = (Input.ImageUrls ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(u => u.StartsWith('/') || Uri.TryCreate(u, UriKind.Absolute, out var x) && x.Scheme is "http" or "https").ToList();
        foreach (var f in Uploads.Where(f => f.Length > 0))
        {
            var r = await images.SaveAsync(f, "products");
            if (!r.Ok) { ModelState.AddModelError("Uploads", $"{f.FileName}: {r.Error}"); return Page(); }
            urls.Add(r.Value!);
        }

        var result = await seller.SaveProductAsync(Me, new ProductInput
        {
            Id = Input.Id, Title = Input.Title, Description = Input.Description, Price = Input.Price, CategoryId = Input.CategoryId,
            Condition = Input.Condition, Quantity = Input.Quantity, IsAuction = Input.IsAuction, AuctionEndTime = Input.AuctionEndTime,
            ReservePrice = Input.ReservePrice, BuyItNowPrice = Input.BuyItNowPrice, Images = urls,
        });
        if (!result.Ok)
        {
            logger.LogWarning("Listing failed for seller {SellerId}: {Error}", Me, result.Error);
            ModelState.AddModelError("", result.Error!);
            return Page();
        }
        Flash(Input.Id == 0 ? "Your item is listed." : "Your changes are saved.");
        return Redirect("/Seller/Products");
    }
}
