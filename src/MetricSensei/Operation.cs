// Where one operation's arguments go.

using System;
using System.Collections.Generic;

namespace MetricSensei;

/// <summary>
/// Where one operation's arguments go: its method and address, and which arguments fill the address (<c>p:</c>),
/// the query (<c>q:</c>), headers (<c>h:</c>) and the JSON body (<c>b:</c>). <c>whole</c> means the body is the
/// argument "body" itself, <c>extra</c> that "extraBody" holds further free fields of the body, <c>key</c> that the
/// operation gets an Idempotency-Key. The generated clients write these; you only need one to call an operation
/// this version of the package doesn't know.
/// </summary>
public sealed record Operation(string Method, string Path, IReadOnlyList<string> PathParams,
    IReadOnlyList<string> Query, IReadOnlyList<string> HeaderArgs, IReadOnlyList<string> Body, bool WholeBody,
    bool ExtraBody, bool TakesKey)
{
    /// <summary>An operation from its method, address and parts written as above.</summary>
    public static Operation Of(string method, string path, params string[] parts)
    {
        List<string> pathParams = new(), query = new(), headers = new(), body = new();
        bool whole = false, extra = false, key = false;
        foreach (var part in parts)
        {
            switch (part)
            {
                case "whole": whole = true; break;
                case "extra": extra = true; break;
                case "key": key = true; break;
                default:
                    if (part.Length < 3 || part[1] != ':')
                    {
                        throw new ArgumentException("Unknown part " + part);
                    }
                    var name = part[2..];
                    (part[0] switch
                    {
                        'p' => pathParams,
                        'q' => query,
                        'h' => headers,
                        'b' => body,
                        _ => throw new ArgumentException("Unknown part " + part),
                    }).Add(name);
                    break;
            }
        }
        return new Operation(method, path, pathParams, query, headers, body, whole, extra, key);
    }
}

/// <summary>
/// Options for one call. <c>IdempotencyKey</c>: the key a create or a send carries on every try (a new one is made
/// when you give none), so the API does it once even when the answer is lost and the call is tried again.
/// </summary>
public sealed record RequestOptions(string? IdempotencyKey = null);
