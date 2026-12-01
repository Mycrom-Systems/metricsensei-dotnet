// How a client signs in: a fixed token, or a key ID and secret.

using System;
using System.Collections.Generic;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;

namespace MetricSensei;

/// <summary>
/// How a client signs in: <see cref="BearerAuth"/> (a fixed token, or a function giving a fresh one) or
/// <see cref="KeyCredentials"/> (a key ID and its secret). <c>ToString()</c> never shows a secret or a token.
/// </summary>
public abstract class Credentials
{
    private protected Credentials() { }
}

/// <summary>
/// A fixed token (a short-lived msst_ token or an OAuth access token you got yourself), or a function that returns
/// a fresh one for each request. Sent as <c>Authorization: Bearer</c>.
/// </summary>
public sealed class BearerAuth : Credentials
{
    private readonly Func<string> _source;

    /// <summary>Signs in with a fixed token.</summary>
    public BearerAuth(string token)
    {
        ArgumentException.ThrowIfNullOrEmpty(token);
        _source = () => token;
    }

    /// <summary>Signs in with a function that returns the token to send now.</summary>
    public BearerAuth(Func<string> source) => _source = source ?? throw new ArgumentNullException(nameof(source));

    /// <summary>The token to send now.</summary>
    public string Token() => _source();

    /// <summary>Never shows the token.</summary>
    public override string ToString() => "BearerAuth(...)";
}

/// <summary>
/// A key ID and its secret, with the short-lived token they were last swapped for.
/// </summary>
/// <remarks>
/// Short-lived tokens (the default): the secret is swapped at <c>POST /oauth/token</c> (OAuth 2.0 client
/// credentials) for a token lasting 15 to 60 minutes, kept in memory, renewed about a minute before it runs out
/// and once more if the API says it is no longer valid (code <c>unauthorized</c>). The secret itself only ever goes
/// to /oauth/token. Signed requests (<c>signRequests</c>): every try of every request is signed with Signature
/// Version 4 (service and region <c>metricsensei</c>), so no reusable token travels at all. One KeyCredentials can
/// be shared by several clients (MetricSenseiClient does): they then share one token. It is safe to share between
/// threads.
/// </remarks>
public sealed class KeyCredentials : Credentials
{
    /// <summary>How long before a short-lived token runs out it is renewed.</summary>
    public static readonly TimeSpan RenewBefore = TimeSpan.FromMinutes(1);

    private readonly string _secret;
    private readonly Func<DateTimeOffset> _clock;
    private readonly object _lock = new();
    private string? _token;
    private DateTimeOffset _until = DateTimeOffset.MinValue;

    /// <summary>A key; with <paramref name="signRequests"/> every request is signed instead of using tokens.</summary>
    /// <param name="keyId">The key's public ID (msk_u_... user key, msk_s_... server key).</param>
    /// <param name="secret">The key's secret (mss_...), shown once when the key was made.</param>
    /// <param name="signRequests">Sign every request instead of using short-lived tokens.</param>
    /// <param name="region">The region in signatures' scope; leave it as "metricsensei".</param>
    /// <param name="clock">The clock to read (tests pass a fake).</param>
    public KeyCredentials(string keyId, string secret, bool signRequests = false, string region = SigV4.Region,
        Func<DateTimeOffset>? clock = null)
    {
        if (string.IsNullOrEmpty(keyId) || string.IsNullOrEmpty(secret))
        {
            throw new ArgumentException("Both a key ID and its secret are required.");
        }
        KeyId = keyId;
        _secret = secret;
        SignRequests = signRequests;
        Region = string.IsNullOrEmpty(region) ? SigV4.Region : region;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    /// <summary>The key's public ID.</summary>
    public string KeyId { get; }

    /// <summary>Whether every request is signed instead of using short-lived tokens.</summary>
    public bool SignRequests { get; }

    /// <summary>The region in signatures' scope.</summary>
    public string Region { get; }

    /// <summary>The kept token while it has more than a minute left, else null (time to renew).</summary>
    internal string? Current()
    {
        lock (_lock)
        {
            return _token != null && _clock() < _until - RenewBefore ? _token : null;
        }
    }

    /// <summary>Drops the kept token, only if it is still <paramref name="used"/>.</summary>
    internal void Forget(string? used)
    {
        lock (_lock)
        {
            if (used == null || used == _token)
            {
                _token = null;
                _until = DateTimeOffset.MinValue;
            }
        }
    }

    /// <summary>Keeps the token from an exchange's answer and returns it.</summary>
    internal string Remember(JsonNode? answer)
    {
        var token = answer?["access_token"] is JsonValue t && t.TryGetValue(out string? text) ? text : null;
        if (string.IsNullOrEmpty(token))
        {
            throw new MetricSenseiException("The token answer has no access_token.");
        }
        var seconds = answer?["expires_in"] is JsonValue e && e.TryGetValue(out double s) && s > 0 ? s : 900;
        lock (_lock)
        {
            _token = token;
            _until = _clock() + TimeSpan.FromSeconds(seconds);
            return token;
        }
    }

    /// <summary>Where the secret is swapped for a token: /oauth/token on the API's own host.</summary>
    internal static string TokenUrl(string baseUrl)
    {
        var uri = new Uri(baseUrl);
        return uri.GetLeftPart(UriPartial.Authority) + "/oauth/token";
    }

    /// <summary>The token request's headers: the key ID and secret by HTTP Basic, each form-encoded first.</summary>
    internal Dictionary<string, string> ExchangeHeaders(string userAgent)
    {
        var basic = WebUtility.UrlEncode(KeyId) + ":" + WebUtility.UrlEncode(_secret);
        return new Dictionary<string, string>
        {
            ["Authorization"] = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(basic)),
            ["Content-Type"] = "application/x-www-form-urlencoded",
            ["Accept"] = "application/json",
            ["User-Agent"] = userAgent,
        };
    }

    /// <summary><paramref name="headers"/> plus the Signature Version 4 headers for this one try.</summary>
    internal Dictionary<string, string> Sign(string method, string url, IReadOnlyDictionary<string, string> headers, byte[]? body) =>
        SigV4.Headers(method, url, headers, body, KeyId, _secret, Region, _clock());

    /// <summary>Never shows the secret or the token.</summary>
    public override string ToString() => $"KeyCredentials(key_id={KeyId}, sign_requests={SignRequests})";
}
