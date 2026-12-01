// Sending one HTTP request: the interface tests replace, and the default on HttpClient.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace MetricSensei;

/// <summary>What came back: the status, the headers with lower-case names, and the body.</summary>
public sealed record TransportAnswer(int Status, IReadOnlyDictionary<string, string> Headers, byte[] Body);

/// <summary>
/// Sends one HTTP request. <see cref="HttpTransport"/> is the default; tests pass their own. A transport must not
/// follow redirects: a token is never sent to another address. An <see cref="IOException"/> or
/// <see cref="HttpRequestException"/> means no answer.
/// </summary>
public interface ITransport
{
    /// <summary>Sends one request (<paramref name="body"/> may be null) and returns what came back.</summary>
    Task<TransportAnswer> SendAsync(string method, string url, IReadOnlyDictionary<string, string> headers,
        byte[]? body, TimeSpan timeout, CancellationToken cancellationToken);
}

/// <summary>The default transport: HttpClient, never following redirects.</summary>
public sealed class HttpTransport : ITransport
{
    private static readonly HttpClient Shared = new(new SocketsHttpHandler { AllowAutoRedirect = false })
    {
        Timeout = System.Threading.Timeout.InfiniteTimeSpan,
    };

    private readonly HttpClient _http;

    /// <summary>A transport on a shared HttpClient.</summary>
    public HttpTransport() : this(Shared) { }

    /// <summary>A transport on your HttpClient (its handler should not follow redirects).</summary>
    public HttpTransport(HttpClient http) => _http = http;

    /// <inheritdoc/>
    public async Task<TransportAnswer> SendAsync(string method, string url, IReadOnlyDictionary<string, string> headers,
        byte[]? body, TimeSpan timeout, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), url);
        if (body != null)
        {
            request.Content = new ByteArrayContent(body);
        }
        foreach (var (name, value) in headers)
        {
            if (name.Equals("Content-Type", StringComparison.OrdinalIgnoreCase))
            {
                request.Content ??= new ByteArrayContent(Array.Empty<byte>());
                request.Content.Headers.TryAddWithoutValidation(name, value);
            }
            else
            {
                request.Headers.TryAddWithoutValidation(name, value);
            }
        }
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(timeout);
        try
        {
            using var answer = await _http.SendAsync(request, limit.Token).ConfigureAwait(false);
            var found = new Dictionary<string, string>();
            foreach (var header in answer.Headers.Concat(answer.Content.Headers))
            {
                found[header.Key.ToLowerInvariant()] = string.Join(", ", header.Value);
            }
            var bytes = await answer.Content.ReadAsByteArrayAsync(limit.Token).ConfigureAwait(false);
            return new TransportAnswer((int)answer.StatusCode, found, bytes);
        }
        catch (OperationCanceledException e) when (!cancellationToken.IsCancellationRequested)
        {
            throw new IOException("The request took longer than " + timeout.TotalSeconds + " seconds.", e);
        }
    }
}
