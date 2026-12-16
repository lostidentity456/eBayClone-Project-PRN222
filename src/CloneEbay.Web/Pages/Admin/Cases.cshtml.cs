using CloneEbay.Services.Cases;
using CloneEbay.Web.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CloneEbay.Web.Pages.Admin;

[Authorize(Policy = Policies.AdminSupport)]
public class CasesModel(CaseService cases) : AppPageModel
{
    [BindProperty(SupportsGet = true)] public string Show { get; set; } = "escalated";
    public List<CaseRow> Rows { get; private set; } = [];
    public (int Open, int Escalated) Counts { get; private set; }

    public async Task OnGetAsync()
    {
        Counts = await cases.CountsAsync(null);
        Rows = await cases.ListAsync(null, null, escalatedOnly: Show == "escalated", openOnly: Show == "open");
    }
}
