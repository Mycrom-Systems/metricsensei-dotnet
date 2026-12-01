// Signing in with a key ID and secret: short-lived tokens that renew themselves, and signed requests.

using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Xunit;

namespace MetricSensei.Tests;

/// <summary>Signing in with a key ID and secret: short-lived tokens that renew themselves, and signed requests.</summary>
public class AuthTests
{
    /// <summary>A time the test moves by hand.</summary>
    private sealed class Clock
    {
        public Clock(long seconds) => Now = DateTimeOffset.FromUnixTimeSeconds(seconds);

        public DateTimeOffset Now { get; set; }
    }

    private static JsonObject Cases() => JsonNode.Parse(File.ReadAllText("sigv4_cases.json"))!.AsObject();

    private static KeyCredentials Keys(Clock clock, bool sign) =>
        new("msk_u_0123456789abcdef", "s3cret/with+chars=", sign, SigV4.Region, () => clock.Now);

    private static JsonObject TokenAnswer(string token, int lasts) =>
        new() { ["access_token"] = token, ["token_type"] = "Bearer", ["expires_in"] = lasts };

    private static JsonObject ErrorAnswer(string code) =>
        new() { ["error"] = new JsonObject { ["code"] = code, ["message"] = code + " happened", ["request_id"] = "r" } };

    private static AdminClient Admin(FakeTransport fake, Credentials credentials) => new(fake.Options(credentials: credentials));

    private static bool IsExchange(FakeTransport.Sent sent) => sent.Path.EndsWith("/oauth/token", StringComparison.Ordinal);

    private static List<string> Used(FakeTransport fake) =>
        fake.SentRequests.Where(s => !IsExchange(s)).Select(s => s.Headers["authorization"]).ToList();

    [Fact]
    public void SignaturesMatchTheSharedCases()
    {
        var all = Cases();
        foreach (var item in all["cases"]!.AsArray())
        {
            var c = item!.AsObject();
            var headers = c["headers"]!.AsObject().ToDictionary(h => h.Key, h => (string)h.Value!);
            var output = SigV4.Headers((string)c["method"]!, (string)c["url"]!, headers,
                Encoding.UTF8.GetBytes((string)c["body"]!), (string)all["key_id"]!, (string)all["secret"]!,
                (string)c["region"]!, DateTimeOffset.FromUnixTimeSeconds((long)all["now"]!));
            Assert.Equal((string)c["authorization"]!, output["Authorization"]);
            Assert.Equal((string)c["x_amz_date"]!, output["X-Amz-Date"]);
            Assert.Equal((string)c["content_sha256"]!, output["X-Amz-Content-Sha256"]);
        }
    }

    [Fact]
    public async Task TheSecretIsSwappedForATokenOnceAndKept()
    {
        var fake = new FakeTransport();
        fake.Reply(200, TokenAnswer("msst_one", 1800));
        var client = Admin(fake, Keys(new Clock(1_000_000), false));
        await client.ListClientsAsync();
        await client.ListClientsAsync();
        Assert.Equal(3, fake.SentRequests.Count);
        var exchange = fake.SentRequests[0];
        Assert.True(IsExchange(exchange));
        Assert.Equal("POST", exchange.Method);
        Assert.Equal("grant_type=client_credentials", exchange.Body);
        var basic = Encoding.UTF8.GetString(Convert.FromBase64String(exchange.Headers["authorization"].Split(' ')[1]));
        var parts = basic.Split(':', 2);
        Assert.Equal("msk_u_0123456789abcdef", WebUtility.UrlDecode(parts[0]));
        Assert.Equal("s3cret/with+chars=", WebUtility.UrlDecode(parts[1]));
        foreach (var sent in fake.SentRequests.Skip(1))
        {
            Assert.Equal("Bearer msst_one", sent.Headers["authorization"]);
            Assert.DoesNotContain("s3cret", string.Join(" ", sent.Headers.Values) + sent.Url + sent.Body);
        }
    }

    [Fact]
    public async Task ATokenIsRenewedAMinuteBeforeItRunsOut()
    {
        var clock = new Clock(1_000_000);
        var fake = new FakeTransport();
        fake.Reply(200, TokenAnswer("msst_one", 900));
        var client = Admin(fake, Keys(clock, false));
        await client.ListClientsAsync();
        clock.Now = clock.Now.AddSeconds(839);
        await client.ListClientsAsync();
        clock.Now = clock.Now.AddSeconds(2);
        fake.Reply(200, TokenAnswer("msst_two", 1800));
        await client.ListClientsAsync();
        Assert.Equal(new[] { "Bearer msst_one", "Bearer msst_one", "Bearer msst_two" }, Used(fake));
    }

    [Fact]
    public async Task AnUnknownTokenIsRenewedOnceAndTheCallTriedAgain()
    {
        var fake = new FakeTransport();
        fake.Reply(200, TokenAnswer("msst_one", 1800));
        fake.Reply(401, ErrorAnswer("unauthorized"));
        fake.Reply(200, TokenAnswer("msst_two", 1800));
        fake.Reply(200, new JsonObject { ["clients"] = new JsonArray() });
        var answer = await Admin(fake, Keys(new Clock(1_000_000), false)).ListClientsAsync();
        Assert.Equal("{\"clients\":[]}", answer.Text());
        Assert.Equal(4, fake.SentRequests.Count);
        Assert.Equal("Bearer msst_two", fake.SentRequests[3].Headers["authorization"]);
    }

    [Fact]
    public async Task OnlyOneRenewalPerCall()
    {
        var fake = new FakeTransport();
        fake.Reply(200, TokenAnswer("msst_one", 1800));
        fake.Reply(401, ErrorAnswer("unauthorized"));
        fake.Reply(200, TokenAnswer("msst_two", 1800));
        fake.Reply(401, ErrorAnswer("unauthorized"));
        var error = await Assert.ThrowsAsync<ApiException>(() => Admin(fake, Keys(new Clock(1_000_000), false)).ListClientsAsync());
        Assert.Equal("unauthorized", error.Code);
        Assert.Equal("authentication", error.Kind);
        Assert.Equal(4, fake.SentRequests.Count);
    }

    [Theory]
    [InlineData("key_suspended")]
    [InlineData("key_expired")]
    [InlineData("key_retired")]
    [InlineData("bad_signature")]
    public async Task ASuspendedExpiredOrRetiredKeyIsNeverRetried(string code)
    {
        var fake = new FakeTransport();
        fake.Reply(200, TokenAnswer("msst_one", 1800));
        fake.Reply(401, ErrorAnswer(code));
        var error = await Assert.ThrowsAsync<ApiException>(() => Admin(fake, Keys(new Clock(1_000_000), false)).ListClientsAsync());
        Assert.Equal(code, error.Code);
        Assert.Equal(2, fake.SentRequests.Count);
    }

    [Fact]
    public async Task ARefusedSecretUsesOauthsOwnError()
    {
        var fake = new FakeTransport();
        fake.Reply(401, new JsonObject { ["error"] = "invalid_client", ["error_description"] = "That key ID and secret don't match." });
        var error = await Assert.ThrowsAsync<ApiException>(() => Admin(fake, Keys(new Clock(1_000_000), false)).ListClientsAsync());
        Assert.Equal("invalid_client", error.Code);
        Assert.Contains("don't match", error.PlainMessage);
        Assert.Single(fake.SentRequests);
    }

    [Fact]
    public async Task BothApisShareOneToken()
    {
        var fake = new FakeTransport();
        fake.Reply(200, TokenAnswer("msst_one", 1800));
        var ms = new MetricSenseiClient(fake.Options(keyId: "msk_u_0123456789abcdef", secret: "s", client: "acme"));
        await ms.Admin.ListClientsAsync();
        await ms.Gateway.ListConnectionsAsync();
        await ms.ForClient("other").Gateway.ListConnectionsAsync();
        Assert.Single(fake.SentRequests, IsExchange);
        Assert.False(fake.SentRequests[1].Headers.ContainsKey("metric-sensei-client"), "the Admin API got the client header");
        Assert.Equal("acme", fake.SentRequests[2].Headers["metric-sensei-client"]);
        Assert.Equal("other", fake.SentRequests[3].Headers["metric-sensei-client"]);
    }

    [Fact]
    public async Task SignedRequestsCarryNoTokenAndSignEveryTry()
    {
        var all = Cases();
        var clock = new Clock((long)all["now"]!);
        var fake = new FakeTransport { OnWait = null };
        fake.OnWait = () => clock.Now = clock.Now.AddSeconds(1);
        fake.Reply(503, new JsonObject { ["error"] = new JsonObject { ["code"] = "unavailable", ["message"] = "x", ["retryable"] = true } });
        var client = new GatewayClient(fake.Options(credentials: Keys(clock, true), client: "acme"));
        await client.ListConnectionsAsync();
        Assert.Equal(2, fake.SentRequests.Count);
        var sha = (string)all["cases"]![0]!["content_sha256"]!;
        foreach (var sent in fake.SentRequests)
        {
            var auth = sent.Headers["authorization"];
            Assert.StartsWith("AWS4-HMAC-SHA256 Credential=msk_u_0123456789abcdef/", auth);
            Assert.Contains("metric-sensei-client", auth);
            Assert.Equal(sha, sent.Headers["x-amz-content-sha256"]);
        }
        Assert.NotEqual(fake.SentRequests[0].Headers["x-amz-date"], fake.SentRequests[1].Headers["x-amz-date"]);
    }

    [Fact]
    public async Task ASignedRequestPutsTheQueryInTheAddressAsSigned()
    {
        var all = Cases();
        var now = DateTimeOffset.FromUnixTimeSeconds((long)all["now"]!);
        var fake = new FakeTransport();
        await Admin(fake, Keys(new Clock(now.ToUnixTimeSeconds()), true))
            .ListClientsAsync(new Dictionary<string, object?> { ["limit"] = 5, ["cursor"] = "a/b c" });
        var sent = fake.SentRequests[0];
        Assert.EndsWith("/clients?limit=5&cursor=a%2Fb%20c", sent.Url);
        var plain = sent.Headers.Where(h => h.Key != "authorization" && !h.Key.StartsWith("x-amz-", StringComparison.Ordinal))
            .ToDictionary(h => h.Key, h => h.Value);
        var want = SigV4.Headers("GET", sent.Url, plain, Array.Empty<byte>(), (string)all["key_id"]!,
            (string)all["secret"]!, SigV4.Region, now);
        Assert.Equal(want["Authorization"], sent.Headers["authorization"]);
        Assert.Contains("metric-sensei-version", want["Authorization"]);
    }

    [Fact]
    public async Task AReplayedSignatureIsSignedAgainOnce()
    {
        var fake = new FakeTransport();
        fake.Reply(401, ErrorAnswer("replayed_request"));
        fake.Reply(200, new JsonObject { ["ok"] = true });
        await Admin(fake, Keys(new Clock(1_000_000), true)).ListClientsAsync();
        Assert.Equal(2, fake.SentRequests.Count);
    }

    [Fact]
    public async Task SignatureRequiredIsReturnedAsItIs()
    {
        var fake = new FakeTransport();
        fake.Reply(200, TokenAnswer("msst_one", 1800));
        fake.Reply(403, ErrorAnswer("signature_required"));
        var error = await Assert.ThrowsAsync<ApiException>(() => Admin(fake, Keys(new Clock(1_000_000), false)).ListClientsAsync());
        Assert.Equal("signature_required", error.Code);
        Assert.Equal("permission_denied", error.Kind);
    }

    [Fact]
    public void KeysComeFromTheEnvironment()
    {
        var env = new Dictionary<string, string?> { ["METRICSENSEI_KEY_ID"] = "msk_s_0011223344556677", ["METRICSENSEI_SECRET"] = "from-env" };
        var found = BaseClient.CredentialsFrom(new ClientOptions(), name => env.GetValueOrDefault(name));
        Assert.Equal("msk_s_0011223344556677", Assert.IsType<KeyCredentials>(found).KeyId);
        var token = BaseClient.CredentialsFrom(new ClientOptions(), name => name == "METRICSENSEI_TOKEN" ? "t" : null);
        Assert.Equal("t", Assert.IsType<BearerAuth>(token).Token());
    }

    [Fact]
    public void NoSignInAtAllIsRefused()
    {
        Assert.Throws<ArgumentException>(() => BaseClient.CredentialsFrom(new ClientOptions(), _ => null));
        Assert.Throws<ArgumentException>(() => new AdminClient(new ClientOptions { KeyId = "msk_u_1" }));
    }

    [Fact]
    public void TheSecretIsNeverShown()
    {
        var keys = Keys(new Clock(0), false);
        keys.Remember(TokenAnswer("msst_kept", 1800));
        var shown = keys + " " + new BearerAuth("msst_bearer") + " " + new ClientOptions { Secret = "s3cret", Token = "msst_x" };
        Assert.DoesNotContain("s3cret", shown);
        Assert.DoesNotContain("msst_", shown);
    }

    [Fact]
    public void PlainHttpIsRefused()
    {
        Assert.Throws<ArgumentException>(() => new AdminClient(new ClientOptions { Token = "t", BaseUrl = "http://api.example.com" }));
        _ = new AdminClient(new ClientOptions { Token = "t", BaseUrl = "http://localhost:8080" });
    }
}
