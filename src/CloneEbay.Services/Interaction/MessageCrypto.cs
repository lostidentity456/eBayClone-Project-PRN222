using CloneEbay.Data;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace CloneEbay.Services.Interaction;

/// <summary>
/// Encrypts chat messages before they go into the Message table (ASP.NET Data Protection: AES-256-CBC + HMACSHA256,
/// keys in the shared key ring). A database dump or a DBA cannot read the chats. Rows without the prefix are old
/// plain text and are read as they are, until <see cref="EncryptOldMessagesAsync"/> encrypts them.
/// </summary>
public class MessageCrypto(IDataProtectionProvider provider, ILogger<MessageCrypto> logger)
{
    public const string Prefix = "enc1:";
    public const string Unreadable = "[This message cannot be read.]";
    private readonly IDataProtector protector = provider.CreateProtector("CloneEbay.Chat.Message.v1");

    public static bool IsEncrypted(string? s) => s != null && s.StartsWith(Prefix, StringComparison.Ordinal);

    public string Protect(string plain) => Prefix + protector.Protect(plain);

    public string? Unprotect(string? stored)
    {
        if (!IsEncrypted(stored)) return stored;
        try { return protector.Unprotect(stored![Prefix.Length..]); }
        catch (System.Security.Cryptography.CryptographicException ex)
        {
            // For example: the key ring was lost or changed. Show a placeholder, do not break the chat page.
            logger.LogError(ex, "A chat message cannot be decrypted");
            return Unreadable;
        }
    }

    /// <summary>Encrypts the rows that are still plain text. Returns the number of rows changed.</summary>
    public async Task<int> EncryptOldMessagesAsync(CloneEbayDbContext db, int batch = 500)
    {
        var total = 0;
        while (true)
        {
            var rows = await db.Messages.Where(m => m.Content != null && !m.Content.StartsWith(Prefix))
                .OrderBy(m => m.Id).Take(batch).ToListAsync();
            if (rows.Count == 0) break;
            foreach (var m in rows) m.Content = Protect(m.Content!);
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
            total += rows.Count;
        }
        if (total > 0) logger.LogInformation("Encrypted {Count} old chat messages", total);
        return total;
    }
}
