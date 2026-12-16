using CloneEbay.Services.Admin;
using CloneEbay.Web.Infrastructure;

namespace CloneEbay.Web.Pages.Admin;

public class StatsModel(AdminService admin) : AppPageModel
{
    public string Period { get; private set; } = "month";
    public List<StatRow> Rows { get; private set; } = [];

    public async Task OnGetAsync(string? period)
    {
        Period = period is "day" or "quarter" ? period : "month";
        Rows = await admin.StatsAsync(Period);
    }
}
