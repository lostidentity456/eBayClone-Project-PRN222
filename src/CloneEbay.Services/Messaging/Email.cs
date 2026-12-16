using System.Net;
using System.Net.Mail;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CloneEbay.Services.Messaging;

public class EmailOptions
{
    /// <summary>Folder for saved e-mails when no SMTP server is set (development).</summary>
    public string PickupFolder { get; set; } = "App_Data/emails";
    public string From { get; set; } = "no-reply@cloneebay.local";
    public string? SmtpHost { get; set; }
    public int SmtpPort { get; set; } = 587;
    public string? SmtpUser { get; set; }
    public string? SmtpPassword { get; set; }
    public bool SmtpSsl { get; set; } = true;
}

public interface IEmailSender
{
    Task SendAsync(string to, string subject, string htmlBody);
}

/// <summary>
/// Sends e-mail by SMTP when SmtpHost is set. Otherwise it saves each e-mail as an .html file
/// in the pickup folder, so you can open it in a browser during development.
/// </summary>
public partial class EmailSender(IOptions<EmailOptions> options, ILogger<EmailSender> logger) : IEmailSender
{
    private readonly EmailOptions _o = options.Value;

    public async Task SendAsync(string to, string subject, string htmlBody)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(_o.SmtpHost))
            {
                using var client = new SmtpClient(_o.SmtpHost, _o.SmtpPort) { EnableSsl = _o.SmtpSsl };
                if (!string.IsNullOrEmpty(_o.SmtpUser))
                    client.Credentials = new NetworkCredential(_o.SmtpUser, _o.SmtpPassword);
                using var msg = new MailMessage(_o.From, to, subject, htmlBody) { IsBodyHtml = true };
                await client.SendMailAsync(msg);
            }
            else
            {
                Directory.CreateDirectory(_o.PickupFolder);
                var safe = SafeName().Replace(to, "_");
                var file = Path.Combine(_o.PickupFolder, $"{DateTime.Now:yyyyMMdd-HHmmss-fff}-{safe}.html");
                var html = $"""
                    <html><head><meta charset="utf-8"><title>{WebUtility.HtmlEncode(subject)}</title></head>
                    <body style="font-family:sans-serif">
                    <p><b>To:</b> {WebUtility.HtmlEncode(to)}<br><b>Subject:</b> {WebUtility.HtmlEncode(subject)}</p><hr>
                    {htmlBody}
                    </body></html>
                    """;
                await File.WriteAllTextAsync(file, html);
            }
            logger.LogInformation("Email sent to {To}: {Subject}", to, subject);
        }
        catch (Exception ex)
        {
            // E-mail must never break the main flow (order, payment...). Log and continue.
            logger.LogError(ex, "Email to {To} failed: {Subject}", to, subject);
        }
    }

    [GeneratedRegex(@"[^a-zA-Z0-9@._-]")]
    private static partial Regex SafeName();
}
