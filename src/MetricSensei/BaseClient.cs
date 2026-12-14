// The HTTP side both clients share: sign-in headers, version pinning, errors, retries, paging and job polling.

using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace MetricSensei;

/// <summary>
/// The HTTP side both clients share: sign-in headers, version pinning, errors, retries, paging and job polling.
/// AdminClient and GatewayClient (generated from the APIs' contracts) are thin: each method names its operation
/// and hands its arguments to <see cref="CallAsync"/> here.
/// </summary>
/// <remarks>
/// Arguments are an anonymous object (<c>new { client = "acme", limit = 50 }</c>) or a dictionary, keyed by the
/// contract's own names ("body" holds a body that isn't a plain object, "extraBody" further free fields of one
/// that is); null values are left out. Answers are <see cref="Response"/>s; <c>response.Object()</c> reads the JSON.
/// </remarks>
public abstract class BaseClient
{
    /// <summary>The header that pins an API version.</summary>
    public const string VersionHeader = "Metric-Sensei-Version";

    /// <summary>The header that names the client whose data the gateway reads.</summary>
    public const string ClientHeader = "Metric-Sensei-Client";

    /// <summary>The header that makes a create or a send happen once.</summary>
    public const string IdempotencyHeader = "Idempotency-Key";

    /// <summary>The version of this package.</summary>
    public const string SdkVersion = "2026.1205.11";

    private static readonly TimeSpan MaxRetryWait = TimeSpan.FromSeconds(60);
    private static readonly HashSet<string> LocalHosts = new() { "localhost", "127.0.0.1", "::1", "[::1]" };
    private static readonly HashSet<int> RetryStatuses = new() { 429, 502, 503, 504 };

    private readonly bool _sendsClient;
    private readonly int _maxRetries;
    private readonly TimeSpan _timeout;
    private readonly ITransport _transport;
    private readonly string? _userAgent;
    private readonly Func<TimeSpan, CancellationToken, Task> _sleep;

    /// <summary>A client from its options, with the API's own address, version and whether it sends the client header.</summary>
    protected BaseClient(ClientOptions? options, string defaultBaseUrl, string defaultVersion, bool sendsClient)
        : this(options ??= new ClientOptions(), CredentialsFrom(options, Environment.GetEnvironmentVariable),
            options.BaseUrl, options.Client, defaultBaseUrl, defaultVersion, sendsClient)
    {
    }

    /// <summary>A client sharing <paramref name="credentials"/>, with its own address and client (MetricSenseiClient uses this).</summary>
    private protected BaseClient(ClientOptions options, Credentials credentials, string? baseUrl, string? client,
        string defaultBaseUrl, string defaultVersion, bool sendsClient)
    {
        Options = options;
        Credentials = credentials;
        var trimmed = (baseUrl ?? "").TrimEnd('/');
        BaseUrl = trimmed.Length == 0 ? defaultBaseUrl : trimmed;
        HttpsOnly(BaseUrl);
        Version = string.IsNullOrEmpty(options.Version) ? defaultVersion : options.Version == "latest" ? null : options.Version;
        Client = client;
        _sendsClient = sendsClient;
        _maxRetries = options.MaxRetries;
        _timeout = options.Timeout;
        _transport = options.Transport ?? new HttpTransport();
        _userAgent = options.UserAgent;
        _sleep = options.Sleep;
    }

    /// <summary>The options this client was made with.</summary>
    protected ClientOptions Options { get; }

    /// <summary>The API's address.</summary>
    public string BaseUrl { get; }

    /// <summary>The pinned API version (null means the latest).</summary>
    public string? Version { get; }

    /// <summary>How this client signs in (never shows a secret or a token).</summary>
    public Credentials Credentials { get; }

    /// <summary>The client whose data the gateway reads, or null.</summary>
    public string? Client { get; }

    /// <summary>
    /// The sign-in a client was given: credentials, else a key ID and secret, else a token, else the environment
    /// (read through <paramref name="env"/>).
    /// </summary>
    internal static Credentials CredentialsFrom(ClientOptions o, Func<string, string?> env)
    {
        if (o.Credentials != null)
        {
            return o.Credentials;
        }
        if (!string.IsNullOrEmpty(o.KeyId) || !string.IsNullOrEmpty(o.Secret))
        {
            return new KeyCredentials(o.KeyId ?? "", o.Secret ?? "", o.SignRequests, o.Region);
        }
        if (o.TokenSource != null)
        {
            return new BearerAuth(o.TokenSource);
        }
        if (!string.IsNullOrEmpty(o.Token))
        {
            return new BearerAuth(o.Token);
        }
        var envKey = env("METRICSENSEI_KEY_ID");
        var envSecret = env("METRICSENSEI_SECRET");
        if (!string.IsNullOrEmpty(envKey) && !string.IsNullOrEmpty(envSecret))
        {
            return new KeyCredentials(envKey, envSecret, o.SignRequests, o.Region);
        }
        var envToken = env("METRICSENSEI_TOKEN");
        if (!string.IsNullOrEmpty(envToken))
        {
            return new BearerAuth(envToken);
        }
        throw new ArgumentException("Sign in with KeyId and Secret (or a token): none was given.");
    }

    /// <summary>Refuses a plain http address (other than this computer), which would send the token unencrypted.</summary>
    private static void HttpsOnly(string url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri)
            && (uri.Scheme == "https" || (uri.Scheme == "http" && LocalHosts.Contains(uri.Host))))
        {
            return;
        }
        throw new ArgumentException($"The API address must start with https:// (got {url}).");
    }

    /// <summary>The User-Agent header: this package and its version, then yours.</summary>
    protected string Agent() => "metricsensei-dotnet/" + SdkVersion + (_userAgent != null ? " " + _userAgent : "");

    /// <summary>The headers every call carries apart from the sign-in.</summary>
    protected Dictionary<string, string> BaseHeaders()
    {
        var headers = new Dictionary<string, string>
        {
            ["Accept"] = "application/json",
            ["User-Agent"] = Agent(),
        };
        if (Version != null)
        {
            headers[VersionHeader] = Version;
        }
        if (_sendsClient && !string.IsNullOrEmpty(Client))
        {
            headers[ClientHeader] = Client;
        }
        return headers;
    }

    /// <summary>
    /// Runs one operation and returns its answer. A create or a send gets an Idempotency-Key (yours in
    /// <paramref name="options"/>, or a new one), the same for every try, so a retry is never done twice.
    /// </summary>
    public Task<Response> CallAsync(Operation op, object? args = null, RequestOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        var values = Arguments(args);
        var path = op.Path;
        foreach (var name in op.PathParams)
        {
            values.TryGetValue(name, out var value);
            if (value == null || Text(value).Length == 0)
            {
                throw new ArgumentException(name + " is required.");
            }
            path = path.Replace("{" + name + "}", SigV4.Encode(Text(value)));
        }
        var pairs = new List<(string, string)>();
        foreach (var name in op.Query)
        {
            AddQuery(pairs, name, values.GetValueOrDefault(name));
        }
        var headers = BaseHeaders();
        foreach (var name in op.HeaderArgs)
        {
            if (values.GetValueOrDefault(name) is { } header)
            {
                headers[name] = Text(header);
            }
        }
        byte[]? body = null;
        if (op.WholeBody)
        {
            if (values.GetValueOrDefault("body") is { } whole)
            {
                body = JsonBytes(whole);
            }
        }
        else if (op.Body.Count > 0 || op.ExtraBody)
        {
            var payload = new JsonObject();
            if (op.ExtraBody && values.GetValueOrDefault("extraBody") is { } extra)
            {
                foreach (var (name, value) in Arguments(extra))
                {
                    payload[name] = ToNode(value);
                }
            }
            foreach (var name in op.Body)
            {
                if (values.GetValueOrDefault(name) is { } value)
                {
                    payload[name] = ToNode(value);
                }
            }
            body = Encoding.UTF8.GetBytes(payload.ToJsonString());
        }
        if (body != null)
        {
            headers["Content-Type"] = "application/json";
        }
        if (op.TakesKey)
        {
            var key = options?.IdempotencyKey;
            headers[IdempotencyHeader] = string.IsNullOrEmpty(key) ? Guid.NewGuid().ToString() : key;
        }
        // The query is written exactly as the signature reads it (%20, never +), so a signed request is sent byte
        // for byte as signed.
        var url = new StringBuilder(BaseUrl).Append(path);
        for (var i = 0; i < pairs.Count; i++)
        {
            url.Append(i == 0 ? '?' : '&').Append(SigV4.Encode(pairs[i].Item1)).Append('=')
                .Append(SigV4.Encode(pairs[i].Item2));
        }
        return SendAsync(op.Method, url.ToString(), headers, body, cancellationToken);
    }

    /// <summary>
    /// Sends a request, trying again after retryable errors: an answer whose error says retryable, a 429, a 502,
    /// 503 or 504, and a request that got no answer. The wait is Retry-After when given, else it doubles from half
    /// a second.
    /// </summary>
    protected async Task<Response> SendAsync(string method, string url, Dictionary<string, string> headers, byte[]? body,
        CancellationToken cancellationToken)
    {
        var renewed = false;
        var safe = Guarded(method, headers);
        for (var attempt = 0; ; attempt++)
        {
            var (sent, used) = await SignedInAsync(method, url, headers, body, cancellationToken).ConfigureAwait(false);
            TransportAnswer answer;
            try
            {
                answer = await _transport.SendAsync(method, url, sent, body, _timeout, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception e) when (e is IOException or HttpRequestException)
            {
                if (attempt >= _maxRetries || !safe)
                {
                    throw new ConnectionException("No answer: " + e.Message, e);
                }
                await _sleep(Backoff(attempt), cancellationToken).ConfigureAwait(false);
                continue;
            }
            if (answer.Status is >= 200 and < 300)
            {
                return new Response(answer.Status, answer.Headers, answer.Body);
            }
            var error = ApiException.From(answer.Status, Parse(answer.Body), answer.Headers);
            if (!renewed && Again(error, used))
            {
                renewed = true;
                attempt--; // signing in again is not one of the retries
                continue;
            }
            if (attempt >= _maxRetries || !Retryable(error) || (!safe && error.Status != 429))
            {
                throw error;
            }
            await _sleep(WaitFor(error, attempt), cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Whether sending a request twice is safe: anything but a PATCH, or a PATCH carrying an Idempotency-Key. A
    /// PATCH may add to what is there, so without a key one that may have run is never sent again; only one a 429
    /// turned away (nothing was done) is.
    /// </summary>
    private static bool Guarded(string method, Dictionary<string, string> headers) =>
        !string.Equals(method, "PATCH", StringComparison.OrdinalIgnoreCase)
        || headers.Keys.Any(name => string.Equals(name, "Idempotency-Key", StringComparison.OrdinalIgnoreCase));

    private static bool Retryable(ApiException e) => e.Retryable || RetryStatuses.Contains(e.Status);

    private static TimeSpan WaitFor(ApiException e, int attempt) =>
        e.RetryAfter is { } asked ? (asked > MaxRetryWait ? MaxRetryWait : asked) : Backoff(attempt);

    /// <summary>One try's headers with its sign-in, and the token used (so a refusal forgets it).</summary>
    private async Task<(Dictionary<string, string>, string?)> SignedInAsync(string method, string url,
        Dictionary<string, string> headers, byte[]? body, CancellationToken cancellationToken)
    {
        string token;
        if (Credentials is KeyCredentials key)
        {
            if (key.SignRequests)
            {
                return (key.Sign(method, url, headers, body), null);
            }
            token = key.Current() ?? key.Remember(await ExchangeAsync(key, cancellationToken).ConfigureAwait(false));
        }
        else
        {
            token = ((BearerAuth)Credentials).Token();
        }
        var output = new Dictionary<string, string>(headers) { ["Authorization"] = "Bearer " + token };
        return (output, token);
    }

    /// <summary>True when the sign-in, not the request, was the trouble and one more try signed in afresh can work.</summary>
    private bool Again(ApiException e, string? token)
    {
        if (Credentials is not KeyCredentials key)
        {
            return false;
        }
        if (key.SignRequests)
        {
            return e.Code == "replayed_request";
        }
        if (e.Code != "unauthorized")
        {
            return false;
        }
        key.Forget(token);
        return true;
    }

    /// <summary>
    /// Swaps the secret for a short-lived token: the answer of POST /oauth/token (tried again after no answer, a
    /// 429 or a 5xx; a refused secret is an error at once).
    /// </summary>
    private async Task<JsonNode?> ExchangeAsync(KeyCredentials key, CancellationToken cancellationToken)
    {
        var url = KeyCredentials.TokenUrl(BaseUrl);
        var headers = key.ExchangeHeaders(Agent());
        var body = Encoding.UTF8.GetBytes("grant_type=client_credentials");
        for (var attempt = 0; ; attempt++)
        {
            TransportAnswer answer;
            try
            {
                answer = await _transport.SendAsync("POST", url, headers, body, _timeout, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception e) when (e is IOException or HttpRequestException)
            {
                if (attempt >= _maxRetries)
                {
                    throw new ConnectionException("No answer: " + e.Message, e);
                }
                await _sleep(Backoff(attempt), cancellationToken).ConfigureAwait(false);
                continue;
            }
            if (answer.Status is >= 200 and < 300)
            {
                return Parse(answer.Body);
            }
            var error = ApiException.From(answer.Status, Parse(answer.Body), answer.Headers);
            if (attempt >= _maxRetries || !Retryable(error))
            {
                throw error;
            }
            await _sleep(WaitFor(error, attempt), cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// GETs an address the API gave us (a job's status_url), which must be on this API's host: the token is never
    /// sent anywhere else.
    /// </summary>
    public Task<Response> GetUrlAsync(string url, CancellationToken cancellationToken = default)
    {
        var baseUri = new Uri(BaseUrl);
        var origin = baseUri.GetLeftPart(UriPartial.Authority);
        var target = url.StartsWith('/') && !url.StartsWith("//", StringComparison.Ordinal) ? origin + url : url;
        if (!Uri.TryCreate(target, UriKind.Absolute, out var found) || found.Scheme != baseUri.Scheme
            || !string.Equals(found.Host, baseUri.Host, StringComparison.OrdinalIgnoreCase) || found.Port != baseUri.Port)
        {
            throw new ArgumentException($"{url} is not on {origin}; refusing to send the token there.");
        }
        return SendAsync("GET", target, BaseHeaders(), null, cancellationToken);
    }

    /// <summary>
    /// Every item of a list, fetching page after page as the loop asks for them (cursor in, next_cursor out).
    /// <paramref name="key"/> is the answer's field that holds the items; null means the one field that is a list.
    /// </summary>
    protected async IAsyncEnumerable<JsonNode?> PaginateAsync(Func<Dictionary<string, object?>, Task<Response>> page,
        string? key, object? args, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var values = Arguments(args);
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var found = (await page(values).ConfigureAwait(false)).Object();
            var field = key ?? ListField(found);
            if (found[field] is JsonArray items)
            {
                foreach (var item in items.ToList())
                {
                    yield return item?.DeepClone();
                }
            }
            var cursor = found["next_cursor"] is JsonValue c && c.TryGetValue(out string? text) ? text : null;
            var more = !(found["has_more"] is JsonValue h && h.TryGetValue(out bool flag) && !flag);
            if (string.IsNullOrEmpty(cursor) || !more)
            {
                yield break;
            }
            values = new Dictionary<string, object?>(values) { ["cursor"] = cursor };
        }
    }

    /// <summary>
    /// Waits for background work to finish and returns its job object. Operations that start work which carries
    /// on after the answer answer <c>{job: {id, status, status_url, result_url}}</c>; pass that answer (a
    /// <see cref="Response"/> or its parsed JSON). status_url is read every <paramref name="poll"/> (default 2
    /// seconds) until the status is done or failed; a failed job throws <see cref="JobFailedException"/> unless
    /// <paramref name="keepFailed"/>, and one still running after <paramref name="timeout"/> (default 10 minutes)
    /// throws <see cref="JobTimeoutException"/>.
    /// </summary>
    public async Task<JsonObject> WaitForJobAsync(object answer, TimeSpan? timeout = null, TimeSpan? poll = null,
        bool keepFailed = false, CancellationToken cancellationToken = default)
    {
        var top = answer is Response r ? r.Json() : answer as JsonNode;
        var inner = top is JsonObject o && o["job"] is JsonObject j ? j : top;
        if (inner is not JsonObject map || map["status_url"] is not JsonValue)
        {
            throw new ArgumentException("This answer has no job (no status_url).");
        }
        var job = (JsonObject)map.DeepClone();
        var limit = timeout ?? TimeSpan.FromMinutes(10);
        var every = poll ?? TimeSpan.FromSeconds(2);
        var waited = TimeSpan.Zero;
        while (Status(job) is not ("done" or "failed"))
        {
            if (waited >= limit)
            {
                throw new JobTimeoutException(job);
            }
            await _sleep(every, cancellationToken).ConfigureAwait(false);
            waited += every;
            var latest = (await GetUrlAsync((string)job["status_url"]!, cancellationToken).ConfigureAwait(false)).Object();
            if (latest["job"] is not JsonObject fresh)
            {
                job["status"] = "done"; // no work running any more: nothing left to wait for
                break;
            }
            foreach (var (name, value) in fresh.ToList())
            {
                job[name] = value?.DeepClone();
            }
        }
        if (Status(job) == "failed" && !keepFailed)
        {
            throw new JobFailedException(job);
        }
        return job;
    }

    private static string? Status(JsonObject job) =>
        job["status"] is JsonValue v && v.TryGetValue(out string? s) ? s : null;

    /// <summary>Reads the result of finished background work: what its result_url answers.</summary>
    public Task<Response> JobResultAsync(JsonObject job, CancellationToken cancellationToken = default)
    {
        if (job["result_url"] is not JsonValue v || !v.TryGetValue(out string? url))
        {
            throw new ArgumentException("This job has no result_url.");
        }
        return GetUrlAsync(url, cancellationToken);
    }

    /// <summary>Arguments as a dictionary: from a dictionary, a JSON object or an object's public properties.</summary>
    internal static Dictionary<string, object?> Arguments(object? args)
    {
        var output = new Dictionary<string, object?>();
        switch (args)
        {
            case null:
                break;
            case IDictionary<string, object?> typed:
                foreach (var (name, value) in typed)
                {
                    output[name] = value;
                }
                break;
            case JsonObject json:
                foreach (var (name, value) in json)
                {
                    output[name] = value;
                }
                break;
            case IDictionary plain:
                foreach (DictionaryEntry entry in plain)
                {
                    output[Convert.ToString(entry.Key, CultureInfo.InvariantCulture)!] = entry.Value;
                }
                break;
            default:
                foreach (var property in args.GetType().GetProperties())
                {
                    if (property.CanRead && property.GetIndexParameters().Length == 0)
                    {
                        output[property.Name] = property.GetValue(args);
                    }
                }
                break;
        }
        foreach (var name in output.Where(p => p.Value == null).Select(p => p.Key).ToList())
        {
            output.Remove(name);
        }
        return output;
    }

    /// <summary>Adds one query argument: a list comma-joined, a dictionary or object spread as further arguments (sorted by name).</summary>
    private static void AddQuery(List<(string, string)> pairs, string name, object? value)
    {
        switch (value)
        {
            case null:
                return;
            case string or JsonValue:
                pairs.Add((name, Text(value)));
                return;
            case JsonArray array:
                pairs.Add((name, string.Join(",", array.Select(item => Text(item)))));
                return;
            case IDictionary or JsonObject:
                foreach (var (key, inner) in Arguments(value).OrderBy(p => p.Key, StringComparer.Ordinal))
                {
                    AddQuery(pairs, key, inner);
                }
                return;
            case IEnumerable list:
                pairs.Add((name, string.Join(",", list.Cast<object?>().Select(item => Text(item)))));
                return;
            default:
                if (value.GetType().IsPrimitive || value is decimal or DateTime or DateTimeOffset or Guid or Enum)
                {
                    pairs.Add((name, Text(value)));
                    return;
                }
                foreach (var (key, inner) in Arguments(value).OrderBy(p => p.Key, StringComparer.Ordinal))
                {
                    AddQuery(pairs, key, inner);
                }
                return;
        }
    }

    /// <summary>A value as the APIs read it in an address: numbers in invariant culture, true/false in lower case.</summary>
    public static string Text(object? value) => value switch
    {
        null => "",
        string s => s,
        bool b => b ? "true" : "false",
        JsonValue v when v.TryGetValue(out string? s) => s,
        JsonNode node => node.ToJsonString(),
        DateTime d => d.ToString("o", CultureInfo.InvariantCulture),
        DateTimeOffset d => d.ToString("o", CultureInfo.InvariantCulture),
        double d => d.ToString("R", CultureInfo.InvariantCulture),
        float f => f.ToString("R", CultureInfo.InvariantCulture),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? "",
    };

    private static JsonNode? ToNode(object? value) =>
        value is JsonNode node ? node.DeepClone() : JsonSerializer.SerializeToNode(value);

    private static byte[] JsonBytes(object value) =>
        Encoding.UTF8.GetBytes(ToNode(value)?.ToJsonString() ?? "null");

    /// <summary>An answer's body: parsed JSON, null when empty, a JSON string holding the text when it isn't JSON.</summary>
    internal static JsonNode? Parse(byte[]? body)
    {
        if (body == null || body.Length == 0)
        {
            return null;
        }
        try
        {
            return JsonNode.Parse(body);
        }
        catch (JsonException)
        {
            return JsonValue.Create(Encoding.UTF8.GetString(body));
        }
    }

    /// <summary>The wait before the next try: 0.5 s, 1 s, 2 s ... with a little spread.</summary>
    private static TimeSpan Backoff(int attempt) =>
        TimeSpan.FromSeconds(Math.Min(60.0, 0.5 * Math.Pow(2, attempt)) * (1 + Random.Shared.NextDouble() / 4));

    /// <summary>The one field of a page that is a list.</summary>
    private static string ListField(JsonObject page)
    {
        var lists = page.Where(p => p.Value is JsonArray).Select(p => p.Key).OrderBy(k => k, StringComparer.Ordinal).ToList();
        if (lists.Count != 1)
        {
            throw new InvalidOperationException(
                $"Can't tell which field holds the items (lists: {string.Join(", ", lists)}); page through it yourself.");
        }
        return lists[0];
    }
}
