using CloneEbay.Services.Interaction;
using CloneEbay.Services.Messaging;
using CloneEbay.Services.Orders;
using CloneEbay.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace CloneEbay.Web.ViewComponents;

public record NavCounts(int Cart, int Notifications, int Messages);

public class NavCountsViewComponent(CartService cart, NotificationService notifications, ChatService chat) : ViewComponent
{
    public async Task<IViewComponentResult> InvokeAsync()
    {
        var id = UserClaimsPrincipal.UserId();
        if (id == null)
            return View(new NavCounts(LocalCart.Read(Request).Sum(e => e.Quantity), 0, 0));
        return View(new NavCounts(await cart.CountAsync(id.Value), await notifications.UnreadCountAsync(id.Value),
            await chat.UnreadCountAsync(id.Value)));
    }
}
