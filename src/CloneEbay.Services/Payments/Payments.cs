using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Options;

namespace CloneEbay.Services.Payments;

public class PaymentOptions
{
    /// <summary>Secret key that signs payment tokens (HMAC-SHA256). Change it in production.</summary>
    public string SecretKey { get; set; } = "change-me-payment-secret-key-0123456789";
    /// <summary>Orders that are not paid after this time are cancelled automatically.</summary>
    public int PendingTimeoutMinutes { get; set; } = 30;
    public int TokenLifetimeMinutes { get; set; } = 15;
}

public record PaymentStartRequest(int UserId, IReadOnlyList<int> OrderIds, decimal Amount);

/// <summary>RedirectUrl == null means no redirect (for example COD).</summary>
public record PaymentStart(string? RedirectUrl, string InitialStatus);

public record PaymentToken(int UserId, IReadOnlyList<int> OrderIds, decimal Amount, DateTimeOffset ExpiresAt);

/// <summary>
/// Plug-in point for a payment provider. Add a new class that implements this interface and
/// register it in DI: PaymentService finds it by <see cref="Method"/>.
/// </summary>
public interface IPaymentGateway
{
    string Method { get; }
    string DisplayName { get; }
    PaymentStart Start(PaymentStartRequest request);
}

public class CodGateway : IPaymentGateway
{
    public string Method => Data.Entities.PaymentMethods.Cod;
    public string DisplayName => "Cash on delivery (COD)";
    public PaymentStart Start(PaymentStartRequest request) => new(null, Data.Entities.PaymentStatuses.Pending);
}

/// <summary>
/// Simulated PayPal: the buyer goes to a local sandbox page and approves the payment there.
/// The token is signed with the secret key, so nobody can change the amount or the order ids.
/// </summary>
public class PayPalSimulatorGateway(IOptions<PaymentOptions> options) : IPaymentGateway
{
    private readonly PaymentOptions _o = options.Value;

    public string Method => Data.Entities.PaymentMethods.PayPal;
    public string DisplayName => "PayPal (simulated sandbox)";

    public PaymentStart Start(PaymentStartRequest r) =>
        new("/Payment/PayPalSandbox?token=" + Uri.EscapeDataString(CreateToken(r)), Data.Entities.PaymentStatuses.Pending);

    public string CreateToken(PaymentStartRequest r)
    {
        var exp = DateTimeOffset.UtcNow.AddMinutes(_o.TokenLifetimeMinutes).ToUnixTimeSeconds();
        var payload = $"{r.UserId}|{string.Join(',', r.OrderIds)}|{r.Amount.ToString(System.Globalization.CultureInfo.InvariantCulture)}|{exp}";
        var p = WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(payload));
        return p + "." + Sign(p);
    }

    public PaymentToken? ReadToken(string? token)
    {
        if (string.IsNullOrEmpty(token)) return null;
        var parts = token.Split('.');
        if (parts.Length != 2) return null;
        var expected = Encoding.ASCII.GetBytes(Sign(parts[0]));
        if (!CryptographicOperations.FixedTimeEquals(expected, Encoding.ASCII.GetBytes(parts[1]))) return null;
        try
        {
            var f = Encoding.UTF8.GetString(WebEncoders.Base64UrlDecode(parts[0])).Split('|');
            var t = new PaymentToken(int.Parse(f[0]), f[1].Split(',').Select(int.Parse).ToList(),
                decimal.Parse(f[2], System.Globalization.CultureInfo.InvariantCulture),
                DateTimeOffset.FromUnixTimeSeconds(long.Parse(f[3])));
            return t.ExpiresAt < DateTimeOffset.UtcNow ? null : t;
        }
        catch (FormatException) { return null; }
    }

    private string Sign(string data)
    {
        using var h = new HMACSHA256(Encoding.UTF8.GetBytes(_o.SecretKey));
        return WebEncoders.Base64UrlEncode(h.ComputeHash(Encoding.UTF8.GetBytes(data)));
    }
}
