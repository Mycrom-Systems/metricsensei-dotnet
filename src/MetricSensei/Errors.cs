// The errors this package throws: ApiException (the API said no), ConnectionException (no answer), and a job
// that failed or took too long.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json.Nodes;

namespace MetricSensei;

/// <summary>Every error this package throws.</summary>
public class MetricSenseiException : Exception
{
    /// <summary>An error with a message.</summary>
    public MetricSenseiException(string message) : base(message) { }

    /// <summary>An error with a message and its cause.</summary>
    public MetricSenseiException(string message, Exception? inner) : base(message, inner) { }
}

/// <summary>A request that got no answer, after every try.</summary>
public class ConnectionException : MetricSenseiException
{
    /// <summary>No answer, and why.</summary>
    public ConnectionException(string message, Exception? inner) : base(message, inner) { }
}

/// <summary>Background work that ended with status "failed"; <see cref="Job"/> is its last job object.</summary>
public class JobFailedException : MetricSenseiException
{
    /// <summary>The failed job.</summary>
    public JobFailedException(JsonObject job) : base($"The job {job["id"]} failed.") => Job = job;

    /// <summary>The job object as last read.</summary>
    public JsonObject Job { get; }
}

/// <summary>Background work still unfinished when the wait ran out; it carries on, so wait again or read it later.</summary>
public class JobTimeoutException : MetricSenseiException
{
    /// <summary>The unfinished job.</summary>
    public JobTimeoutException(JsonObject job) : base($"The job {job["id"]} hasn't finished yet.") => Job = job;

    /// <summary>The job object as last read.</summary>
    public JsonObject Job { get; }
}

/// <summary>
/// An error answer. Both APIs answer every failure with one object,
/// <c>{"error": {code, message, request_id, field, retryable, provider_status}}</c>; its fields are here, and
/// <see cref="Kind"/> names the class (bad_request, authentication, payment_required, permission_denied,
/// not_found, conflict, rate_limit, server, other).
/// </summary>
/// <remarks>
/// Codes worth knowing: 401 unauthorized (renewed once by itself), invalid_client (a key ID and secret that don't
/// match), key_suspended, key_expired, key_retired, bad_signature; 403 ip_not_allowed, signature_required.
/// </remarks>
public class ApiException : MetricSenseiException
{
    /// <summary>An error answer's parts. <paramref name="headers"/> have lower-case names.</summary>
    public ApiException(int status, string code, string message, string? requestId, string? field, bool retryable,
        int? providerStatus, JsonNode? body, IReadOnlyDictionary<string, string> headers)
        : base($"{code} ({status}): {message}")
    {
        Status = status;
        Code = code;
        PlainMessage = message;
        RequestId = requestId;
        Field = field;
        Retryable = retryable;
        ProviderStatus = providerStatus;
        Body = body;
        Headers = headers;
    }

    /// <summary>The HTTP status.</summary>
    public int Status { get; }

    /// <summary>The error's code, such as <c>not_found</c> or <c>unauthorized</c>.</summary>
    public string Code { get; }

    /// <summary>The API's own message, without the code and status.</summary>
    public string PlainMessage { get; }

    /// <summary>The request's ID, worth quoting to support.</summary>
    public string? RequestId { get; }

    /// <summary>The argument the error is about, when it is about one.</summary>
    public string? Field { get; }

    /// <summary>Whether the API says another try may work.</summary>
    public bool Retryable { get; }

    /// <summary>The status a provider (an ad network, a store ...) answered, when the error came from one.</summary>
    public int? ProviderStatus { get; }

    /// <summary>The parsed answer body.</summary>
    public JsonNode? Body { get; }

    /// <summary>The answer's headers, with lower-case names.</summary>
    public IReadOnlyDictionary<string, string> Headers { get; }

    /// <summary>Reads an error answer (both APIs' error object, or OAuth's own shape from the token address).</summary>
    public static ApiException From(int status, JsonNode? body, IReadOnlyDictionary<string, string> headers)
    {
        string? code = null, message = null, requestId = null, field = null;
        bool retryable = false;
        int? provider = null;
        if (body is JsonObject top)
        {
            if (top["error"] is JsonValue plain && plain.TryGetValue(out string? oauth))
            {
                code = oauth;
                message = Text(top["error_description"]);
            }
            else if (top["error"] is JsonObject error)
            {
                code = Text(error["code"]);
                message = Text(error["message"]);
                requestId = Text(error["request_id"]);
                field = Text(error["field"]);
                retryable = error["retryable"] is JsonValue r && r.TryGetValue(out bool yes) && yes;
                if (error["provider_status"] is JsonValue p && p.TryGetValue(out double number))
                {
                    provider = (int)number;
                }
            }
        }
        if (requestId == null)
        {
            headers.TryGetValue("metric-sensei-request-id", out requestId);
        }
        return new ApiException(status, code ?? "http_error", message ?? $"The API answered HTTP {status}.",
            requestId, field, retryable, provider, body, headers);
    }

    private static string? Text(JsonNode? node) =>
        node is JsonValue v && v.TryGetValue(out string? s) && s.Length > 0 ? s : null;

    /// <summary>The class of error, from its status.</summary>
    public string Kind => Status switch
    {
        400 => "bad_request",
        401 => "authentication",
        402 => "payment_required",
        403 => "permission_denied",
        404 => "not_found",
        409 => "conflict",
        429 => "rate_limit",
        >= 500 => "server",
        _ => "other",
    };

    /// <summary>How long Retry-After asks to wait, or null when it doesn't say.</summary>
    public TimeSpan? RetryAfter
    {
        get
        {
            if (!Headers.TryGetValue("retry-after", out var value) || string.IsNullOrWhiteSpace(value))
            {
                return null;
            }
            if (double.TryParse(value.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds))
            {
                return TimeSpan.FromSeconds(Math.Max(0, seconds));
            }
            if (DateTimeOffset.TryParse(value.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at))
            {
                var left = at - DateTimeOffset.UtcNow;
                return left < TimeSpan.Zero ? TimeSpan.Zero : left;
            }
            return null;
        }
    }
}
