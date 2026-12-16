using CloneEbay.Services.Admin;
using CloneEbay.Web.Infrastructure;

namespace CloneEbay.Web.Pages.Admin;

public class IndexModel(AdminService admin) : AppPageModel
{
    public AdminDashboard D { get; private set; } = null!;
    public List<StatRow> Last7 { get; private set; } = [];

    public async Task OnGetAsync()
    {
        D = await admin.DashboardAsync();
        Last7 = (await admin.StatsAsync("day")).TakeLast(7).ToList();
    }
}
