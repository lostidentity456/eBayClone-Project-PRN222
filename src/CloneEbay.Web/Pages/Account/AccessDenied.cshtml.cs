using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CloneEbay.Web.Pages.Account;

public class AccessDeniedModel : PageModel
{
    public string? Reason { get; private set; }
    public void OnGet(string? reason) => Reason = reason;
}
