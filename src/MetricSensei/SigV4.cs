// Signature Version 4, the way both APIs check it.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace MetricSensei;

/// <summary>
/// Signature Version 4, the way both APIs check it: service and region "metricsensei".
/// </summary>
/// <remarks>
/// The canonical request follows AWS's rules for services other than S3: the path is encoded once more (the APIs
/// accept it encoded once or twice), the query is decoded, re-encoded and sorted, and the payload hash is the real
/// body's SHA-256 (never UNSIGNED-PAYLOAD, which is refused). Besides host, x-amz-date and x-amz-content-sha256,
/// content-type, idempotency-key, metric-sensei-client and metric-sensei-version are signed when a request carries
/// them, so nobody on the way can change which client, version or idempotency key it names.
/// </remarks>
public static class SigV4
{
    /// <summary>The service name both APIs check.</summary>
    public const string Service = "metricsensei";

    /// <summary>The region in a signature's scope: always "metricsensei".</summary>
    public const string Region = "metricsensei";

    private static readonly HashSet<string> SignedExtra =
        new() { "content-type", "idempotency-key", "metric-sensei-client", "metric-sensei-version" };

    /// <summary>RFC 3986 encoding as SigV4 wants it: everything but A-Z a-z 0-9 - _ . ~ as %XX.</summary>
    public static string Encode(string value, bool keepSlash = false)
    {
        var output = new StringBuilder();
        foreach (var b in Encoding.UTF8.GetBytes(value))
        {
            var c = (char)b;
            if ((c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '-' || c == '_'
                || c == '.' || c == '~' || (c == '/' && keepSlash))
            {
                output.Append(c);
            }
            else
            {
                output.Append('%').Append(b.ToString("X2", CultureInfo.InvariantCulture));
            }
        }
        return output.ToString();
    }

    /// <summary>A query string in SigV4's canonical form: each name and value decoded, encoded again, sorted.</summary>
    public static string CanonicalQuery(string? query)
    {
        var pairs = new List<(string Name, string Value)>();
        foreach (var item in (query ?? "").TrimStart('?').Split('&'))
        {
            if (item.Length == 0)
            {
                continue;
            }
            var eq = item.IndexOf('=');
            var name = eq < 0 ? item : item[..eq];
            var value = eq < 0 ? "" : item[(eq + 1)..];
            pairs.Add((Encode(Uri.UnescapeDataString(name)), Encode(Uri.UnescapeDataString(value))));
        }
        return string.Join("&", pairs.OrderBy(p => p.Name, StringComparer.Ordinal)
            .ThenBy(p => p.Value, StringComparer.Ordinal).Select(p => p.Name + "=" + p.Value));
    }

    /// <summary><paramref name="headers"/> plus X-Amz-Date, X-Amz-Content-Sha256 and the Authorization header.</summary>
    public static Dictionary<string, string> Headers(string method, string url, IReadOnlyDictionary<string, string> headers,
        byte[]? body, string keyId, string secret, string region, DateTimeOffset now)
    {
        var uri = new Uri(url);
        var amzDate = now.UtcDateTime.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
        var day = amzDate[..8];
        var payload = Hex(SHA256.HashData(body ?? Array.Empty<byte>()));
        var host = uri.IsDefaultPort ? uri.Host.ToLowerInvariant() : uri.Host.ToLowerInvariant() + ":" + uri.Port;
        var output = new Dictionary<string, string>();
        foreach (var (name, value) in headers)
        {
            var lower = name.ToLowerInvariant();
            if (lower is not ("authorization" or "x-amz-date" or "x-amz-content-sha256"))
            {
                output[name] = value;
            }
        }
        output["X-Amz-Date"] = amzDate;
        output["X-Amz-Content-Sha256"] = payload;
        var signed = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["host"] = host,
            ["x-amz-date"] = amzDate,
            ["x-amz-content-sha256"] = payload,
        };
        foreach (var (name, value) in output)
        {
            var lower = name.ToLowerInvariant();
            if (SignedExtra.Contains(lower))
            {
                signed[lower] = Regex.Replace(value.Trim(), @"\s+", " ");
            }
        }
        var canonicalHeaders = string.Concat(signed.Select(h => h.Key + ":" + h.Value + "\n"));
        var names = string.Join(";", signed.Keys);
        var path = string.IsNullOrEmpty(uri.AbsolutePath) ? "/" : uri.AbsolutePath;
        var canonical = string.Join("\n", method.ToUpperInvariant(), Encode(path, keepSlash: true),
            CanonicalQuery(uri.Query), canonicalHeaders, names, payload);
        var scope = $"{day}/{region}/{Service}/aws4_request";
        var toSign = string.Join("\n", "AWS4-HMAC-SHA256", amzDate, scope,
            Hex(SHA256.HashData(Encoding.UTF8.GetBytes(canonical))));
        var key = Encoding.UTF8.GetBytes("AWS4" + secret);
        foreach (var part in new[] { day, region, Service, "aws4_request" })
        {
            key = HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(part));
        }
        var signature = Hex(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(toSign)));
        output["Authorization"] = $"AWS4-HMAC-SHA256 Credential={keyId}/{scope}, SignedHeaders={names}, Signature={signature}";
        return output;
    }

    private static string Hex(byte[] data) => Convert.ToHexString(data).ToLowerInvariant();
}
