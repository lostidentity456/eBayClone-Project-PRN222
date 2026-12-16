using CloneEbay.Data.Entities;
using CloneEbay.Services.Common;
using CloneEbay.Services.Orders;
using CloneEbay.Web.Infrastructure;

namespace CloneEbay.Web.Pages.Orders;

public class IndexModel(OrderService orders, CloneEbay.Services.Feedbacks.FeedbackService feedback) : AppPageModel
{
    public PagedList<OrderTable> Orders { get; private set; } = null!;
    public string? Status { get; private set; }
    /// <summary>Orders where the buyer can still leave feedback.</summary>
    public HashSet<int> NeedFeedback { get; private set; } = [];

    public async Task OnGetAsync(string? status, int page = 1)
    {
        Status = status;
        Orders = await orders.ListAsync(Me, null, status, page, 10);
        NeedFeedback = (await feedback.PendingAsync(Me, CloneEbay.Data.Entities.FeedbackRoles.Buyer)).Select(p => p.OrderId).ToHashSet();
    }
}
