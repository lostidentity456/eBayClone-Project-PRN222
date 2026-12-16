using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CloneEbay.Web.Infrastructure;

/// <summary>Base class for pages: current user id and flash messages.</summary>
public abstract class AppPageModel : PageModel
{
    protected int Me => User.UserId() ?? throw new InvalidOperationException("Not signed in");
    protected int? MeOrNull => User.UserId();

    protected void Flash(string message) => TempData["Flash"] = message;
    protected void FlashError(string message) => TempData["FlashError"] = message;

    protected IActionResult Back(string? fallback = null)
    {
        var referer = Request.Headers.Referer.ToString();
        if (!string.IsNullOrEmpty(referer) && Uri.TryCreate(referer, UriKind.Absolute, out var u) && u.Host == Request.Host.Host)
            return Redirect(u.PathAndQuery);
        return LocalRedirect(fallback ?? "/");
    }

    protected IActionResult FromResult(CloneEbay.Services.Common.Result r, string okMessage)
    {
        if (r.Ok) Flash(okMessage); else FlashError(r.Error!);
        return RedirectToPage();
    }
}

public record PagerModel(int Page, int TotalPages, int TotalCount = 0);
