using System.Net;
using CloneEbay.Services.Common;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace CloneEbay.Tests;

public class CaptchaTests
{
    private sealed class FakeGoogle(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public string? LastBody;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            LastBody = r.Content == null ? null : await r.Content.ReadAsStringAsync(ct);
            return answer(r);
        }
    }

    private static (CaptchaVerifier V, FakeGoogle G) Make(string json, bool enabled = true, HttpStatusCode code = HttpStatusCode.OK)
    {
        var g = new FakeGoogle(_ => new HttpResponseMessage(code) { Content = new StringContent(json) });
        var o = Options.Create(new CaptchaOptions { Enabled = enabled, SiteKey = "site", SecretKey = "secret" });
        return (new CaptchaVerifier(new HttpClient(g), o, NullLogger<CaptchaVerifier>.Instance), g);
    }

    [Fact]
    public async Task Off_means_always_ok() =>
        Assert.Null(await Make("{}", enabled: false).V.VerifyAsync(null, null));

    [Fact]
    public async Task Missing_answer_fails_without_calling_google()
    {
        var (v, g) = Make("""{"success":true}""");
        Assert.NotNull(await v.VerifyAsync("", null));
        Assert.Null(g.LastBody);
    }

    [Fact]
    public async Task Good_answer_passes_and_sends_secret_and_ip()
    {
        var (v, g) = Make("""{"success":true}""");
        Assert.Null(await v.VerifyAsync("tok", "1.2.3.4"));
        Assert.Contains("secret=secret", g.LastBody);
        Assert.Contains("response=tok", g.LastBody);
        Assert.Contains("remoteip=1.2.3.4", g.LastBody);
    }

    [Fact]
    public async Task Bad_answer_fails() =>
        Assert.NotNull(await Make("""{"success":false,"error-codes":["invalid-input-response"]}""").V.VerifyAsync("tok", null));

    [Fact]
    public async Task Google_down_fails_closed() =>
        Assert.NotNull(await Make("oops", code: HttpStatusCode.BadGateway).V.VerifyAsync("tok", null));
}
