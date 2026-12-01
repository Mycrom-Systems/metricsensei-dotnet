// A successful answer.

using System.Collections.Generic;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MetricSensei;

/// <summary>A successful answer: its status, headers (lower-case names) and body.</summary>
public sealed class Response
{
    private readonly byte[] _body;

    /// <summary>An answer's parts.</summary>
    public Response(int status, IReadOnlyDictionary<string, string> headers, byte[] body)
    {
        Status = status;
        Headers = headers;
        _body = body;
    }

    /// <summary>The HTTP status.</summary>
    public int Status { get; }

    /// <summary>The headers, with lower-case names.</summary>
    public IReadOnlyDictionary<string, string> Headers { get; }

    /// <summary>One header (any case), or null.</summary>
    public string? Header(string name) => Headers.TryGetValue(name.ToLowerInvariant(), out var v) ? v : null;

    /// <summary>The body as it came.</summary>
    public byte[] Body => (byte[])_body.Clone();

    /// <summary>The body as text.</summary>
    public string Text() => Encoding.UTF8.GetString(_body);

    /// <summary>The body as JSON (null for an empty body).</summary>
    public JsonNode? Json() => _body.Length == 0 ? null : JsonNode.Parse(_body);

    /// <summary>The body as a JSON object (an empty one when it is something else).</summary>
    public JsonObject Object() => Json() as JsonObject ?? new JsonObject();

    /// <summary>The body read into your own type.</summary>
    public T? As<T>() => _body.Length == 0 ? default : JsonSerializer.Deserialize<T>(_body);
}
