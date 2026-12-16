using CloneEbay.Data;
using CloneEbay.Data.Entities;
using CloneEbay.Services.Interaction;
using CloneEbay.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CloneEbay.Web.Pages.Chat;

public class IndexModel(ChatService chat, CloneEbayDbContext db) : AppPageModel
{
    public List<ChatContact> Contacts { get; private set; } = [];
    public User? Other { get; private set; }
    public List<Message> Messages { get; private set; } = [];
    public int MyId => Me;

    public async Task OnGetAsync(int? with)
    {
        Contacts = await chat.ContactsAsync(Me);
        with ??= Contacts.FirstOrDefault()?.UserId;
        if (with != null && with != Me)
        {
            Other = await db.Users.AsNoTracking().Include(u => u.Store).FirstOrDefaultAsync(u => u.Id == with);
            if (Other != null)
            {
                Messages = await chat.ConversationAsync(Me, Other.Id);
                await chat.MarkReadAsync(Me, Other.Id);
                if (Contacts.All(c => c.UserId != Other.Id))
                    Contacts.Insert(0, new ChatContact(Other.Id, ChatService.DisplayName(Other), Other.AvatarUrl, null, null, 0));
            }
        }
    }

    /// <summary>Loads older messages (infinite scroll up).</summary>
    public async Task<IActionResult> OnGetOlderAsync(int with, int before) =>
        new JsonResult((await chat.ConversationAsync(Me, with, before)).Select(m => new
        {
            id = m.Id, senderId = m.SenderId, content = m.Content, timestamp = m.Timestamp,
        }));
}
