using CloneEbay.Services.Cases;
using CloneEbay.Web.Infrastructure;

namespace CloneEbay.Web.Pages.Cases;

public class IndexModel(CaseService cases) : AppPageModel
{
    public List<CaseRow> Sent { get; private set; } = [];
    public List<CaseRow> Received { get; private set; } = [];
    public int Defects { get; private set; }

    public async Task OnGetAsync()
    {
        Sent = await cases.ListAsync(buyerId: Me, sellerId: null);
        if (User.IsSeller())
        {
            Received = await cases.ListAsync(buyerId: null, sellerId: Me);
            Defects = await cases.SellerDefectsAsync(Me);
        }
    }
}
