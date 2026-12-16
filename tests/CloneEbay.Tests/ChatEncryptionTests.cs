using CloneEbay.Data;
using CloneEbay.Data.Entities;
using CloneEbay.Services.Interaction;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace CloneEbay.Tests;

public class ChatEncryptionTests
{
    private static readonly IDataProtectionProvider Keys = new EphemeralDataProtectionProvider();

    private static CloneEbayDbContext NewDb() =>
        new(new DbContextOptionsBuilder<CloneEbayDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    private static MessageCrypto Crypto(IDataProtectionProvider? p = null) => new(p ?? Keys, NullLogger<MessageCrypto>.Instance);

    private static async Task<(CloneEbayDbContext Db, ChatService Chat, int A, int B)> SetupAsync()
    {
        var db = NewDb();
        var a = new User { Username = "a", Email = "a@x" };
        var b = new User { Username = "b", Email = "b@x" };
        db.Users.AddRange(a, b);
        await db.SaveChangesAsync();
        return (db, new ChatService(db, NullLogger<ChatService>.Instance, Crypto()), a.Id, b.Id);
    }

    [Fact]
    public async Task Database_holds_only_cipher_text_and_users_see_plain_text()
    {
        var (db, chat, a, b) = await SetupAsync();
        var sent = await chat.SendAsync(a, b, "My address is 12 Tran Phu");
        Assert.True(sent.Ok);
        Assert.Equal("My address is 12 Tran Phu", sent.Value!.Content);

        var stored = await db.Messages.AsNoTracking().SingleAsync();
        Assert.StartsWith(MessageCrypto.Prefix, stored.Content);
        Assert.DoesNotContain("Tran Phu", stored.Content);

        Assert.Equal("My address is 12 Tran Phu", (await chat.ConversationAsync(b, a)).Single().Content);
        Assert.Equal("My address is 12 Tran Phu", (await chat.ContactsAsync(b)).Single().LastMessage);
    }

    [Fact]
    public async Task Same_text_gives_different_cipher_text()
    {
        var c = Crypto();
        Assert.NotEqual(c.Protect("hello"), c.Protect("hello"));
    }

    [Fact]
    public async Task Old_plain_rows_are_readable_then_encrypted_once()
    {
        var (db, chat, a, b) = await SetupAsync();
        db.Messages.Add(new Message { SenderId = a, ReceiverId = b, Content = "old plain text", Timestamp = DateTime.Now });
        await db.SaveChangesAsync();
        Assert.Equal("old plain text", (await chat.ConversationAsync(a, b)).Single().Content);

        Assert.Equal(1, await Crypto().EncryptOldMessagesAsync(db));
        Assert.Equal(0, await Crypto().EncryptOldMessagesAsync(db));   // nothing is encrypted twice
        Assert.True(MessageCrypto.IsEncrypted((await db.Messages.AsNoTracking().SingleAsync()).Content));
        Assert.Equal("old plain text", (await chat.ConversationAsync(a, b)).Single().Content);
    }

    [Fact]
    public void Wrong_key_or_changed_text_shows_a_placeholder()
    {
        var stored = Crypto().Protect("secret");
        Assert.Equal(MessageCrypto.Unreadable, Crypto(new EphemeralDataProtectionProvider()).Unprotect(stored));
        Assert.Equal(MessageCrypto.Unreadable, Crypto().Unprotect(stored[..^4] + "AAAA"));
        Assert.Null(Crypto().Unprotect(null));
    }
}
