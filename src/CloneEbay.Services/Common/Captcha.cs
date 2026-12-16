using System.Net.Http.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CloneEbay.Services.Common;

public class CaptchaOptions
{
    /// <summary>Off by default. Turn it on and set real keys from https://www.google.com/recaptcha/admin.</summary>
    public bool Enabled { get; set; }
    public string SiteKey { get; set; } = "";
    public string SecretKey { get; set; } = "";
    public string VerifyUrl { get; set; } = "https://www.google.com/recaptcha/api/siteverify";
}

/// <summary>Checks a Google reCAPTCHA v2 ("I'm not a robot") answer on the server.</summary>
public class CaptchaVerifier(HttpClient http, IOptions<CaptchaOptions> options, ILogger<CaptchaVerifier> logger)
{
    public const string FormField = "g-recaptcha-response";
    private CaptchaOptions O => options.Value;

    public bool Enabled => O.Enabled && O.SiteKey.Length > 0 && O.SecretKey.Length > 0;
    public string SiteKey => O.SiteKey;

    /// <summary>Returns null when the answer is good (or the check is off), else the error text for the user.</summary>
    public async Task<string?> VerifyAsync(string? token, string? remoteIp, CancellationToken ct = default)
    {
        if (!Enabled) return null;
        if (string.IsNullOrWhiteSpace(token)) return "Tick the box \"I'm not a robot\".";
        try
        {
            var form = new Dictionary<string, string> { ["secret"] = O.SecretKey, ["response"] = token };
            if (!string.IsNullOrEmpty(remoteIp)) form["remoteip"] = remoteIp;
            using var resp = await http.PostAsync(O.VerifyUrl, new FormUrlEncodedContent(form), ct);
            resp.EnsureSuccessStatusCode();
            var r = await resp.Content.ReadFromJsonAsync<Answer>(ct);
            if (r?.Success == true) return null;
            logger.LogWarning("Captcha failed: {Codes}", string.Join(",", r?.ErrorCodes ?? []));
            return "The \"I'm not a robot\" check failed. Try again.";
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            // Fail closed: without the check, spam bots could pass.
            logger.LogWarning(ex, "Captcha service could not be reached");
            return "We could not check \"I'm not a robot\" now. Try again in a minute.";
        }
    }

    private record Answer(
        [property: JsonPropertyName("success")] bool Success,
        [property: JsonPropertyName("error-codes")] string[]? ErrorCodes);
}
