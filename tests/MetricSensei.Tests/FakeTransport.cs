// A fake transport for the tests: answers from a queue of prepared answers (200 {} once it is empty).

using System.Text;
using System.Text.Json.Nodes;

namespace MetricSensei.Tests;

/// <summary>A fake transport for the tests: answers from a queue of prepared answers (200 {} once it is empty).</summary>
internal sealed class FakeTransport : ITransport
{
    /// <summary>One request as it was sent.</summary>
    internal sealed record Sent(string Method, string Url, string Path, Dictionary<string, string> Query,
        Dictionary<string, string> Headers, string? Body);

    private sealed record Prepared(int Status, JsonNode? Body, Dictionary<string, string> Headers, bool NoAnswer = false);

    private readonly Queue<Prepared> _queue = new();

    /// <summary>Every request sent, in order.</summary>
    public List<Sent> SentRequests { get; } = new();

    /// <summary>Every wait asked for, in order (none is really waited).</summary>
    public List<TimeSpan> Waits { get; } = new();

    /// <summary>Run at each wait (tests move their clock with it).</summary>
    public Action? OnWait { get; set; }

    /// <summary>Queues one answer.</summary>
    public void Reply(int status, JsonNode? body, Dictionary<string, string>? headers = null) =>
        _queue.Enqueue(new Prepared(status, body, headers ?? new()));

    /// <summary>Queues a request that gets no answer.</summary>
    public void Fail() => _queue.Enqueue(new Prepared(0, null, new(), NoAnswer: true));

    /// <inheritdoc/>
    public Task<TransportAnswer> SendAsync(string method, string url, IReadOnlyDictionary<string, string> headers,
        byte[]? body, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var uri = new Uri(url);
        var query = new Dictionary<string, string>();
        foreach (var item in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = item.IndexOf('=');
            query[Uri.UnescapeDataString(item[..eq])] = Uri.UnescapeDataString(item[(eq + 1)..]);
        }
        var lower = headers.ToDictionary(h => h.Key.ToLowerInvariant(), h => h.Value);
        SentRequests.Add(new Sent(method, url, uri.GetLeftPart(UriPartial.Path), query, lower,
            body == null ? null : Encoding.UTF8.GetString(body)));
        var next = _queue.Count == 0 ? new Prepared(200, new JsonObject(), new()) : _queue.Dequeue();
        if (next.NoAnswer)
        {
            throw new IOException("connection reset");
        }
        var payload = next.Body == null || next.Status == 204 ? Array.Empty<byte>() : Encoding.UTF8.GetBytes(next.Body.ToJsonString());
        return Task.FromResult(new TransportAnswer(next.Status, next.Headers, payload));
    }

    /// <summary>Options on this fake, with waits noted instead of waited.</summary>
    public ClientOptions Options(string? token = null, Credentials? credentials = null, string? client = null,
        string? keyId = null, string? secret = null) => new()
    {
        Transport = this,
        Token = token,
        Credentials = credentials,
        Client = client,
        KeyId = keyId,
        Secret = secret,
        Sleep = (wait, _) =>
        {
            Waits.Add(wait);
            OnWait?.Invoke();
            return Task.CompletedTask;
        },
    };
}
