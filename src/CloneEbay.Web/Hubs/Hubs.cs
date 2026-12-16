using CloneEbay.Services.Interaction;
using CloneEbay.Web.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;

namespace CloneEbay.Web.Hubs;

/// <summary>Pushes notifications to the browser (bell icon). The server only sends.</summary>
[Authorize]
public class NotificationHub : Hub;

/// <summary>Real-time chat between buyer and seller. Messages are stored in the Message table.</summary>
[Authorize]
public class ChatHub(ChatService chat, ILogger<ChatHub> logger) : Hub
{
    public async Task<object> Send(int receiverId, string content)
    {
        var me = Context.User!.UserId()!.Value;
        var r = await chat.SendAsync(me, receiverId, content);
        if (!r.Ok)
        {
            logger.LogWarning("Chat send rejected for {UserId}: {Error}", me, r.Error);
            return new { ok = false, error = r.Error };
        }
        var dto = new { id = r.Value!.Id, senderId = me, receiverId, content = r.Value.Content, timestamp = r.Value.Timestamp };
        await Clients.Users(me.ToString(), receiverId.ToString()).SendAsync("message", dto);
        return new { ok = true, message = dto };
    }

    public async Task MarkRead(int otherId)
    {
        var me = Context.User!.UserId()!.Value;
        await chat.MarkReadAsync(me, otherId);
    }

    public Task Typing(int receiverId) =>
        Clients.User(receiverId.ToString()).SendAsync("typing", Context.User!.UserId());
}
