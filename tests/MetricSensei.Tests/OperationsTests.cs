// Every generated method, called once: it must send its operation's method, address and arguments.

using System.Reflection;
using System.Text.Json.Nodes;
using Xunit;

namespace MetricSensei.Tests;

/// <summary>
/// Every generated method, called once: it must send its operation's method, address and arguments.
/// operations.json (written by the generator) lists each operation of both APIs with a made-up value for every
/// argument.
/// </summary>
public class OperationsTests
{
    private static JsonObject Operations() => JsonNode.Parse(File.ReadAllText("operations.json"))!.AsObject();

    private static BaseClient ClientFor(string api, FakeTransport fake)
    {
        var options = fake.Options(token: "msst_test", client: "acme");
        return api == "admin" ? new AdminClient(options) : new GatewayClient(options);
    }

    private static Dictionary<string, object?> ArgsOf(JsonObject entry, string skip) =>
        entry["args"]!.AsArray().Select(a => a!.AsObject()).Where(a => (string)a["wire"]! != skip)
            .ToDictionary(a => (string)a["key"]!, a => (object?)a["sample"]?.DeepClone());

    private static object Invoke(BaseClient client, string name, Dictionary<string, object?> args)
    {
        var method = client.GetType().GetMethod(name, new[] { typeof(object), typeof(RequestOptions), typeof(CancellationToken) })
            ?? throw new InvalidOperationException("No method " + name);
        return method.Invoke(client, new object?[] { args, null, CancellationToken.None })!;
    }

    [Fact]
    public async Task EveryMethodSendsItsOperation()
    {
        foreach (var (api, list) in Operations())
        {
            foreach (var item in list!.AsArray())
            {
                var e = item!.AsObject();
                var name = (string)e["name"]!;
                var fake = new FakeTransport();
                if (e["noContent"] is JsonValue nc && (bool)nc)
                {
                    fake.Reply(204, null);
                }
                var client = ClientFor(api, fake);
                await (Task<Response>)Invoke(client, name, ArgsOf(e, ""));
                Assert.Single(fake.SentRequests);
                var sent = fake.SentRequests[0];
                var body = sent.Body == null ? null : JsonNode.Parse(sent.Body);
                var args = e["args"]!.AsArray().Select(a => a!.AsObject()).ToList();
                if (e["tool"] is JsonValue tool)
                {
                    var want = new JsonObject();
                    foreach (var a in args)
                    {
                        want[(string)a["wire"]!] = a["sample"]?.DeepClone();
                    }
                    Assert.Equal("POST", sent.Method);
                    Assert.Equal(client.BaseUrl + "/tools/" + (string)tool!, sent.Path);
                    Assert.True(JsonNode.DeepEquals(want, body), name + " body " + sent.Body);
                    continue;
                }
                var path = (string)e["path"]!;
                var query = new Dictionary<string, string>();
                var fields = new JsonObject();
                JsonNode? whole = null, extra = null;
                var hasWhole = false;
                foreach (var a in args)
                {
                    var wire = (string)a["wire"]!;
                    var sample = a["sample"];
                    switch ((string)a["where"]!)
                    {
                        case "path": path = path.Replace("{" + wire + "}", BaseClient.Text(sample)); break;
                        case "query": query[wire] = BaseClient.Text(sample); break;
                        case "header": Assert.Equal(BaseClient.Text(sample), sent.Headers[wire.ToLowerInvariant()]); break;
                        case "body": fields[wire] = sample?.DeepClone(); break;
                        case "body_whole": whole = sample; hasWhole = true; break;
                        case "body_extra": extra = sample; break;
                        default: throw new InvalidOperationException(a.ToJsonString());
                    }
                }
                Assert.Equal((string)e["method"]!, sent.Method);
                Assert.Equal(client.BaseUrl + path, sent.Path);
                Assert.Equal(query, sent.Query);
                if (hasWhole)
                {
                    Assert.True(JsonNode.DeepEquals(whole, body), name + " body " + sent.Body);
                }
                else if (extra != null || fields.Count > 0)
                {
                    var want = new JsonObject();
                    if (extra is JsonObject more)
                    {
                        foreach (var (k, v) in more)
                        {
                            want[k] = v?.DeepClone();
                        }
                    }
                    foreach (var (k, v) in fields)
                    {
                        want[k] = v?.DeepClone();
                    }
                    Assert.True(JsonNode.DeepEquals(want, body), name + " body " + sent.Body);
                }
                else
                {
                    Assert.Null(sent.Body);
                }
                var takesKey = e["takesKey"] is JsonValue tk && (bool)tk;
                Assert.Equal(takesKey, sent.Headers.ContainsKey("idempotency-key"));
            }
        }
    }

    [Fact]
    public async Task EveryListHasAnIteratorThatFollowsTheCursor()
    {
        foreach (var (api, list) in Operations())
        {
            foreach (var item in list!.AsArray())
            {
                var e = item!.AsObject();
                if (e["iterator"] is not JsonValue iteratorName)
                {
                    continue;
                }
                var iterator = (string)iteratorName!;
                var key = e["listKey"] is JsonValue lk && ((string?)lk)?.Length > 0 ? (string)lk! : "items";
                var fake = new FakeTransport();
                fake.Reply(200, new JsonObject { [key] = new JsonArray(1, 2), ["next_cursor"] = "next-page", ["has_more"] = true });
                fake.Reply(200, new JsonObject { [key] = new JsonArray(3), ["next_cursor"] = null, ["has_more"] = false });
                var items = (IAsyncEnumerable<JsonNode?>)Invoke(ClientFor(api, fake), iterator, ArgsOf(e, "cursor"));
                var found = new List<int>();
                await foreach (var node in items)
                {
                    found.Add((int)node!);
                }
                Assert.Equal(new[] { 1, 2, 3 }, found);
                Assert.Equal(2, fake.SentRequests.Count);
                var cursor = e["tool"] != null
                    ? (string?)JsonNode.Parse(fake.SentRequests[1].Body!)!["cursor"]
                    : fake.SentRequests[1].Query["cursor"];
                Assert.Equal("next-page", cursor);
            }
        }
    }

    [Fact]
    public void NoMethodIsMissingFromTheList()
    {
        foreach (var (api, list) in Operations())
        {
            var known = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var item in list!.AsArray())
            {
                known.Add((string)item!["name"]!);
                if (item["iterator"] is JsonValue it)
                {
                    known.Add((string)it!);
                }
            }
            var type = api == "admin" ? typeof(AdminClient) : typeof(GatewayClient);
            var have = new SortedSet<string>(type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                .Select(m => m.Name).Where(n => n is not ("CallToolAsync" or "ForClient")), StringComparer.Ordinal);
            Assert.Equal(known, have);
        }
    }

    [Fact]
    public async Task WaitForJobPollsTheStatusAddress()
    {
        var fake = new FakeTransport();
        fake.Reply(200, new JsonObject
        {
            ["job"] = new JsonObject
            {
                ["id"] = "j1", ["status"] = "running", ["status_url"] = "https://api.metricsensei.com/jobs/j1",
                ["result_url"] = "/jobs/j1/result",
            },
        });
        fake.Reply(200, new JsonObject { ["job"] = new JsonObject { ["status"] = "done" } });
        fake.Reply(200, new JsonObject { ["rows"] = new JsonArray(1) });
        var client = ClientFor("admin", fake);
        var started = await client.CallAsync(Operation.Of("POST", "/start"));
        var job = await client.WaitForJobAsync(started);
        Assert.Equal("done", (string)job["status"]!);
        Assert.Equal("{\"rows\":[1]}", (await client.JobResultAsync(job)).Text());
        Assert.Equal(new[] { TimeSpan.FromSeconds(2) }, fake.Waits);
        await Assert.ThrowsAsync<ArgumentException>(() => client.GetUrlAsync("https://elsewhere.example.com/x"));
    }

    [Fact]
    public async Task AFailedJobThrowsWithItsJob()
    {
        var client = ClientFor("admin", new FakeTransport());
        var answer = new JsonObject { ["job"] = new JsonObject { ["id"] = "j2", ["status"] = "failed", ["status_url"] = "/jobs/j2" } };
        var error = await Assert.ThrowsAsync<JobFailedException>(() => client.WaitForJobAsync(answer));
        Assert.Equal("j2", (string)error.Job["id"]!);
    }

    [Fact]
    public async Task RetriesAfterNoAnswerThenGivesUp()
    {
        var fake = new FakeTransport();
        fake.Fail();
        fake.Fail();
        fake.Fail();
        var client = ClientFor("admin", fake);
        await Assert.ThrowsAsync<ConnectionException>(() => client.CallAsync(Operation.Of("GET", "/x")));
        Assert.Equal(3, fake.SentRequests.Count);
        Assert.Equal(2, fake.Waits.Count);
    }

    /// <summary>A PATCH may add to what is there: without an Idempotency-Key it is sent again only after a 429.</summary>
    [Fact]
    public async Task APatchWithoutAKeyIsSentAgainOnlyAfterARateLimit()
    {
        static JsonObject Busy(string code) =>
            new() { ["error"] = new JsonObject { ["code"] = code, ["message"] = "x", ["retryable"] = true } };
        var fake = new FakeTransport();
        var client = ClientFor("admin", fake);
        var patch = Operation.Of("PATCH", "/me/profile");
        fake.Reply(503, Busy("unavailable"));
        await Assert.ThrowsAnyAsync<ApiException>(() => client.CallAsync(patch));
        Assert.Single(fake.SentRequests);
        fake.Fail();
        await Assert.ThrowsAsync<ConnectionException>(() => client.CallAsync(patch));
        Assert.Equal(2, fake.SentRequests.Count);
        fake.Reply(429, Busy("rate_limited"));
        await client.CallAsync(patch);
        Assert.Equal(4, fake.SentRequests.Count);
        fake.Reply(503, Busy("unavailable"));
        await client.CallAsync(Operation.Of("PATCH", "/me/profile", "key"));
        Assert.Equal(6, fake.SentRequests.Count);
    }

    [Fact]
    public async Task ACreateKeepsOneIdempotencyKeyOnEveryTry()
    {
        var fake = new FakeTransport();
        fake.Reply(503, new JsonObject { ["error"] = new JsonObject { ["code"] = "unavailable", ["message"] = "x", ["retryable"] = true } },
            new Dictionary<string, string> { ["retry-after"] = "1" });
        var client = (GatewayClient)ClientFor("gateway", fake);
        await client.CallToolAsync("search_tools", new { query = "ads" }, new RequestOptions("mine"));
        Assert.Equal("mine", fake.SentRequests[0].Headers["idempotency-key"]);
        Assert.Equal("mine", fake.SentRequests[1].Headers["idempotency-key"]);
        Assert.Equal("{\"query\":\"ads\"}", fake.SentRequests[0].Body);
        Assert.Equal(new[] { TimeSpan.FromSeconds(1) }, fake.Waits);
    }

    [Fact]
    public async Task AnonymousObjectsAndDictionariesAreArguments()
    {
        var fake = new FakeTransport();
        var client = ClientFor("admin", fake);
        await client.CallAsync(Operation.Of("GET", "/x/{id}", "p:id", "q:limit", "q:on", "q:tags", "q:missing"),
            new { id = "a b", limit = 2.5, on = true, tags = new[] { "x", "y" }, missing = (string?)null });
        Assert.Equal("https://api.metricsensei.com/x/a%20b?limit=2.5&on=true&tags=x%2Cy", fake.SentRequests[0].Url);
    }
}
