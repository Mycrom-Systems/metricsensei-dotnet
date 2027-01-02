# Metric Sensei for .NET

The official .NET SDK for the two Metric Sensei APIs:

- the **Admin API** (`AdminClient`): clients, people, data sources, connections, tracking, billing views and
  the paid services' operations;
- the **API/MCP Gateway** (`GatewayClient`): a client's connected data, read through tools.

It is generated from the APIs' own contracts (Admin API 2026-12-28, gateway
2026-12-05), so every operation has a method named after it (`list_clients` is
`ListClientsAsync`), and it pins those versions so an API change never surprises your code. No dependencies
beyond .NET itself. .NET 10 or newer; every client is safe to share between threads.

## Install

The package is not on NuGet yet, so clone this repository beside your project and reference it:

    git clone --branch v2026.1228.2 https://github.com/Mycrom-Systems/metricsensei-dotnet ../metricsensei-dotnet
    dotnet add reference ../metricsensei-dotnet/src/MetricSensei/MetricSensei.csproj

## Five-minute quickstart

1. **Create a key.** Sign in to the admin page, open your account menu (your picture at the top right),
   choose **API Keys**, then **Create API key**. Copy its key ID (`msk_u_...`) and secret: the secret is shown only once.
   Keep both on a server, never in code you share.

2. **Make a call** (with the key in `METRICSENSEI_KEY_ID` and `METRICSENSEI_SECRET`, `new MetricSenseiClient()`
   finds it by itself).

   ```csharp
   using MetricSensei;

   var ms = new MetricSenseiClient(new ClientOptions
   {
       KeyId = Environment.GetEnvironmentVariable("METRICSENSEI_KEY_ID"),
       Secret = Environment.GetEnvironmentVariable("METRICSENSEI_SECRET"),
   });
   Console.WriteLine((await ms.Admin.GetMyAccessAsync()).Object()); // your clients, your role in each, the token you called with

   await foreach (var client in ms.Admin.IterClientsAsync(new { fields = "client,name" }))
   {
       Console.WriteLine(client);
   }
   ```

3. **Read a client's data.** The Admin API sets things up; the gateway reads a client's data. The same key
   works on both: on the gateway, name the client.

   ```csharp
   var acme = ms.ForClient("acme");

   await foreach (var connection in acme.Gateway.IterConnectionsAsync()) // what is connected
   {
       Console.WriteLine(connection);
   }
   var found = await acme.Gateway.SearchToolsAsync(new { query = "search console top queries" }); // which tools read it
   var one = await acme.Gateway.DescribeToolAsync(new { name = "list_connections" }); // what one takes
   var answer = await acme.Gateway.CallToolAsync("list_connections", new { }); // run any tool by name
   ```

   Every method is `XxxAsync(args, options, cancellationToken)`, all optional. `args` is an anonymous object or
   a dictionary keyed by the contract's own argument names. The answer is a `Response` (`Object()`, `Json()`,
   `Text()`, `As<T>()`, `Status`, `Header()`).

## What the SDK does for you

- **Sign-in with a key.** `KeyId` + `Secret`: the SDK swaps the secret at `/oauth/token` (OAuth 2.0 client
  credentials) for a token that lasts 15 to 60 minutes, keeps it in memory, renews it about a minute before it
  runs out and once more if the API says it is no longer valid, then tries the call again. The secret only ever
  goes to `/oauth/token`. Both clients of a `MetricSenseiClient` share one token.
- **Signed requests.** `SignRequests = true` signs every request instead (Signature Version 4, service and
  region `metricsensei`), so no reusable token travels at all. A key made before signing existed must be
  rotated once first.
- **Other ways in.** `Token` takes a short-lived `msst_...` token or an OAuth access token (`TokenSource` a
  function returning a fresh one for each call). A retired credential is answered `401 key_retired`. The
  gateway also gets `Metric-Sensei-Client` from `Client` (a key limited to one client may leave it out).
- **Versions.** Each client sends `Metric-Sensei-Version` with the version this SDK was generated for.
  `Version = "2026-12-28"` pins a version explicitly, `Version = "latest"` follows the latest. Each
  API lists the versions it still serves at `/versions` (for example https://api.metricsensei.com/versions).
- **Errors.** Every failure is an `ApiException` with the API's own fields (`Status`, `Code`, `PlainMessage`,
  `RequestId`, `Field`, `Retryable`, `Kind`) or a `ConnectionException`, both `MetricSenseiException`s.

  ```csharp
  try
  {
      await ms.Admin.GetClientAsync(new { client = "nope" });
  }
  catch (ApiException error)
  {
      Console.WriteLine($"{error.Code} {error.PlainMessage} {error.RequestId}");
  }
  ```
- **Paging.** Every list takes `limit` and `cursor` and answers `next_cursor` and `has_more`. Each list
  also has an `Iter...Async` method that walks all pages: `await foreach (var c in ms.Admin.IterClientsAsync())`.
- **Safe retries.** Creates and sends carry an `Idempotency-Key` (yours with `new RequestOptions("...")`, or a
  new one), the same on every try, so a retry is never done twice. Calls are tried again (twice by default,
  `MaxRetries`) after an error marked retryable, a `429` (waiting for `Retry-After`) or a `502`/`503`/`504`.
- **Background work.** Operations that start work which finishes later answer a `job`. Wait for it:

  ```csharp
  var started = await ms.Admin.RunReportAsync(new { client = "acme", report = "weekly" });
  var job = await ms.Admin.WaitForJobAsync(started); // polls until done; throws JobFailedException
  var result = await ms.Admin.JobResultAsync(job);
  ```

## Other addresses

    new MetricSenseiClient(new ClientOptions { KeyId = keyId, Secret = secret,
        BaseUrl = "https://api.stage.metricsensei.com" }, "https://gateway.api.stage.metricsensei.com");

## Tests

    dotnet test tests/MetricSensei.Tests

The tests use a fake transport; they never call the APIs.

## Without an SDK

Both APIs answer plain HTTPS, so anything that sends a request works. With curl (7.75 or later signs the
request itself, no token to keep):

```sh
curl -s https://api.metricsensei.com/me --aws-sigv4 "aws:amz:metricsensei:metricsensei" --user "$METRICSENSEI_KEY_ID:$METRICSENSEI_SECRET"
curl -s https://gateway.api.metricsensei.com/connections --aws-sigv4 "aws:amz:metricsensei:metricsensei" \
  --user "$METRICSENSEI_KEY_ID:$METRICSENSEI_SECRET" -H "Metric-Sensei-Client: acme"
```

Postman: import https://api.metricsensei.com/docs/postman.json (Admin API) and https://gateway.api.metricsensei.com/docs/postman.json
(gateway). Each collection signs in with your key by itself.

## Changes

[CHANGELOG.md](CHANGELOG.md) lists what changed in each API version, newest first. It is made from the same
change notes the APIs serve at `/versions`.

## Reference

Every operation, argument and answer: https://api.metricsensei.com/docs (Admin API) and https://gateway.api.metricsensei.com/docs (gateway).

The SDKs for Python, JavaScript and TypeScript, Go, PHP, Java and .NET are made by one generator from the same
contracts and published together, with the same version number, after each release of the APIs. This package
is generated; changes belong in the generator, not in these files.
