// How a client is set up.

using System;
using System.Threading;
using System.Threading.Tasks;

namespace MetricSensei;

/// <summary>
/// How a client is set up. Everything is optional; with no sign-in given, METRICSENSEI_KEY_ID and
/// METRICSENSEI_SECRET (or METRICSENSEI_TOKEN) are read from the environment.
/// </summary>
public sealed class ClientOptions
{
    /// <summary>The API key's public ID (msk_u_... or msk_s_...).</summary>
    public string? KeyId { get; init; }

    /// <summary>The API key's secret (mss_...). It is swapped for a short-lived token that renews itself.</summary>
    public string? Secret { get; init; }

    /// <summary>Sign every request with the key (Signature Version 4) instead of using tokens.</summary>
    public bool SignRequests { get; init; }

    /// <summary>The region in signatures' scope; leave it as "metricsensei".</summary>
    public string Region { get; init; } = SigV4.Region;

    /// <summary>A fixed token (a short-lived msst_ token or an OAuth access token you got yourself).</summary>
    public string? Token { get; init; }

    /// <summary>A function that returns the token to send with each request.</summary>
    public Func<string>? TokenSource { get; init; }

    /// <summary>Credentials shared with other clients (they then share one short-lived token).</summary>
    public Credentials? Credentials { get; init; }

    /// <summary>The client whose data the gateway reads (may be left out with a key limited to one client).</summary>
    public string? Client { get; init; }

    /// <summary>The API's address, if not production.</summary>
    public string? BaseUrl { get; init; }

    /// <summary>The API version to pin (default: the one this package was made for; "latest" follows the latest).</summary>
    public string? Version { get; init; }

    /// <summary>How many times a retryable failure is tried again (default 2).</summary>
    public int MaxRetries { get; init; } = 2;

    /// <summary>How long one try may take (default 30 seconds).</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>How requests are sent (default: HttpClient).</summary>
    public ITransport? Transport { get; init; }

    /// <summary>Added to the User-Agent header.</summary>
    public string? UserAgent { get; init; }

    /// <summary>How waits between tries are done (tests).</summary>
    public Func<TimeSpan, CancellationToken, Task> Sleep { get; init; } = Task.Delay;

    /// <summary>Never shows a secret or a token.</summary>
    public override string ToString() => "ClientOptions(...)";
}
