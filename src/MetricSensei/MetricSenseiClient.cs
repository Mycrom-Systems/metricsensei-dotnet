// Both APIs with one sign-in.

namespace MetricSensei;

/// <summary>
/// Both APIs with one sign-in: <see cref="Admin"/> (the Admin API) and <see cref="Gateway"/> (the API/MCP
/// Gateway). With a key ID and secret they share one short-lived token, because a token works on both.
/// </summary>
/// <example>
/// <code>
/// var ms = new MetricSenseiClient(new ClientOptions { KeyId = "msk_u_...", Secret = "mss_..." });
/// await foreach (var c in ms.Admin.IterClientsAsync()) { ... }
/// var rows = await ms.ForClient("acme").Gateway.CallToolAsync("ga4_run_report", new { property_id = "123" });
/// </code>
/// </example>
/// <remarks>BaseUrl in the options is used for the Admin API only; set the gateway's with <c>gatewayBaseUrl</c>.</remarks>
public sealed class MetricSenseiClient
{
    private readonly ClientOptions _options;
    private readonly Credentials _credentials;
    private readonly string? _gatewayBaseUrl;

    /// <summary>Both clients with these options and the gateway's address, if not production.</summary>
    public MetricSenseiClient(ClientOptions? options = null, string? gatewayBaseUrl = null)
        : this(options ??= new ClientOptions(),
            BaseClient.CredentialsFrom(options, System.Environment.GetEnvironmentVariable), gatewayBaseUrl, options.Client)
    {
    }

    private MetricSenseiClient(ClientOptions options, Credentials credentials, string? gatewayBaseUrl, string? client)
    {
        _options = options;
        _credentials = credentials;
        _gatewayBaseUrl = gatewayBaseUrl;
        Admin = new AdminClient(options, credentials, options.BaseUrl, null);
        Gateway = new GatewayClient(options, credentials, gatewayBaseUrl, client);
    }

    /// <summary>The Admin API.</summary>
    public AdminClient Admin { get; }

    /// <summary>The API/MCP Gateway.</summary>
    public GatewayClient Gateway { get; }

    /// <summary>The same sign-in, with the gateway reading <paramref name="client"/>'s data.</summary>
    public MetricSenseiClient ForClient(string client) => new(_options, _credentials, _gatewayBaseUrl, client);
}
