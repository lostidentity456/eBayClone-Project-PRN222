using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CloneEbay.Web.Pages;

[IgnoreAntiforgeryToken]
public class StatusModel : PageModel
{
    public int Code { get; private set; }
    public string Title { get; private set; } = "";
    public string Text { get; private set; } = "";

    public void OnGet(int code) => Set(code);
    public void OnPost(int code) => Set(code);

    private void Set(int code)
    {
        Code = code;
        (Title, Text) = code switch
        {
            404 => ("Page not found", "The page or item does not exist, or it was removed."),
            403 => ("Access denied", "You do not have permission to open this page."),
            429 => ("Too many requests", "You sent too many requests in a short time. Please wait a minute and try again."),
            400 => ("Bad request", "The request is not valid. Please reload the page and try again."),
            _ => ("Error " + code, "The request could not be completed."),
        };
    }
}
