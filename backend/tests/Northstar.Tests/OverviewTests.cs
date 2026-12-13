using System.Net;
using Microsoft.Extensions.Configuration;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Northstar.Api.Ai;
using Northstar.Api.Data;
using Northstar.Api.Import;
using Northstar.Api.Stories;

namespace Northstar.Tests;

[Collection("pg")]
public class OverviewTests(PgFixture pg)
{
    private static readonly string Fx = Path.Combine(AppContext.BaseDirectory, "Fixtures");

    /// <summary>Valid model output with one good point and one point whose source does not exist.</summary>
    private const string DefaultJson = """{"points":[{"text":"Both report it.","sources":[1]},{"text":"Bad source.","sources":[9999]}]}""";

    private sealed class FakeModel : IOverviewModel
    {
        public int Calls;
        public Func<CancellationToken, Task<OverviewModelResult>> Respond = _ => Task.FromResult(new OverviewModelResult("end_turn", DefaultJson));

        public async Task<OverviewModelResult> CompareAsync(string system, string userJson, CancellationToken ct)
        {
            Interlocked.Increment(ref Calls);
            return await Respond(ct);
        }
    }

    private sealed class Env(WebApplicationFactory<Program> factory, Harness h, FakeModel model) : IAsyncDisposable
    {
        public WebApplicationFactory<Program> Factory = factory;
        public Harness H = h;
        public FakeModel Model = model;
        public ValueTask DisposeAsync() => Factory.DisposeAsync();
    }

    private async Task<Env> StartAsync(bool keyed = true, int hourlyLimit = 30, int perHour = 1000)
    {
        var expected = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(Fx, "parity-expected.json"))).RootElement;
        var h = await Harness.CreateAsync(pg, DateTimeOffset.FromUnixTimeMilliseconds(expected.GetProperty("now").GetInt64()));
        using (var scope = h.Factory.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<JsonImporter>().ImportArticlesAsync(Path.Combine(Fx, "parity-input.json"), default);
            await scope.ServiceProvider.GetRequiredService<StoryRebuilder>().RebuildAsync(default);
        }

        var model = new FakeModel();
        var f = h.Factory.WithWebHostBuilder(b =>
        {
            b.UseSetting("RateLimits:OverviewPerHour", perHour.ToString());
            b.UseSetting("Anthropic:HourlyLimit", hourlyLimit.ToString());
            if (keyed)
            {
                b.UseSetting("Anthropic:ApiKey", "test-key");
                b.ConfigureTestServices(s =>
                {
                    s.RemoveAll<IOverviewModel>();
                    s.AddSingleton<IOverviewModel>(model);
                });
            }
        });
        return new Env(f, h, model);
    }

    private static HttpClient NewClient(Env e, bool header = true)
    {
        var c = e.Factory.CreateClient();
        if (header) c.DefaultRequestHeaders.Add("X-Northstar-Client", "1");
        return c;
    }

    private static async Task<List<string>> StoryIdsAsync(Env e, int count)
    {
        using var scope = e.H.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<NorthstarDbContext>();
        return await db.Stories.AsNoTracking().OrderBy(s => s.Rank).Select(s => s.Id).Take(count).ToListAsync();
    }

    private static Task<HttpResponseMessage> PostAsync(HttpClient c, string id) =>
        c.PostAsync($"/api/stories/{id}/overview", null);

    [Fact]
    public async Task NoKey_Returns503_AndDetailReportsDisabled()
    {
        await using var e = await StartAsync(keyed: false);
        var id = (await StoryIdsAsync(e, 1))[0];
        using var client = NewClient(e);

        var post = await PostAsync(client, id);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, post.StatusCode);
        var body = await post.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(body.GetProperty("enabled").GetBoolean());
        Assert.Equal(0, e.Model.Calls);

        var detail = await client.GetFromJsonAsync<JsonElement>($"/api/stories/{id}");
        Assert.False(detail.GetProperty("overview").GetProperty("enabled").GetBoolean());
        Assert.Equal(JsonValueKind.Null, detail.GetProperty("overview").GetProperty("points").ValueKind);
    }

    [Fact]
    public async Task Success_Returns0BasedSources_StoresOnce_AndSecondPostUsesCache()
    {
        await using var e = await StartAsync();
        var id = (await StoryIdsAsync(e, 1))[0];
        using var client = NewClient(e);

        var first = await PostAsync(client, id);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var body = await first.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(body.GetProperty("enabled").GetBoolean());
        var points = body.GetProperty("points").EnumerateArray().ToList();
        Assert.Single(points); // the point with source 9999 is filtered out
        Assert.Equal("Both report it.", points[0].GetProperty("text").GetString());
        Assert.Equal(new[] { 0 }, points[0].GetProperty("sources").EnumerateArray().Select(x => x.GetInt32()));
        Assert.True(points[0].GetProperty("refs").GetArrayLength() == 1);
        Assert.Equal(1, e.Model.Calls);

        var stored = await e.H.QueryAsync(db => db.AiOverviews.Where(o => o.StoryId == id).ToListAsync());
        Assert.Single(stored);
        var itemCount = await e.H.QueryAsync(db => db.StoryArticles.CountAsync(sa => sa.StoryId == id));
        Assert.Equal(itemCount, stored[0].ItemCount);

        var second = await PostAsync(client, id);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Equal(1, e.Model.Calls);
    }

    [Fact]
    public async Task StoryDetail_ReturnsCachedPoints_AfterSuccess()
    {
        await using var e = await StartAsync();
        var id = (await StoryIdsAsync(e, 1))[0];
        using var client = NewClient(e);
        Assert.Equal(HttpStatusCode.OK, (await PostAsync(client, id)).StatusCode);

        var detail = await client.GetFromJsonAsync<JsonElement>($"/api/stories/{id}");
        var overview = detail.GetProperty("overview");
        Assert.True(overview.GetProperty("enabled").GetBoolean());
        var points = overview.GetProperty("points").EnumerateArray().ToList();
        Assert.Single(points);
        Assert.Equal(new[] { 0 }, points[0].GetProperty("sources").EnumerateArray().Select(x => x.GetInt32()));
        var items = detail.GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(items[0].GetProperty("publisher").GetString(), points[0].GetProperty("refs")[0].GetProperty("publisher").GetString());
        Assert.Equal(items[0].GetProperty("url").GetString(), points[0].GetProperty("refs")[0].GetProperty("url").GetString());
    }

    [Fact]
    public async Task Refusal_Returns502_AndStoresNothing()
    {
        await using var e = await StartAsync();
        e.Model.Respond = _ => Task.FromResult(new OverviewModelResult("refusal", ""));
        var id = (await StoryIdsAsync(e, 1))[0];
        using var client = NewClient(e);

        var post = await PostAsync(client, id);
        Assert.Equal(HttpStatusCode.BadGateway, post.StatusCode);
        var body = await post.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("The model declined to compare this story", body.GetProperty("detail").GetString());
        Assert.Empty(await e.H.QueryAsync(db => db.AiOverviews.Where(o => o.StoryId == id).ToListAsync()));
    }

    [Fact]
    public async Task Truncated_Returns502()
    {
        await using var e = await StartAsync();
        e.Model.Respond = _ => Task.FromResult(new OverviewModelResult("max_tokens", "{\"points\":["));
        var id = (await StoryIdsAsync(e, 1))[0];
        using var client = NewClient(e);

        var post = await PostAsync(client, id);
        Assert.Equal(HttpStatusCode.BadGateway, post.StatusCode);
        var body = await post.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Analysis was cut off", body.GetProperty("detail").GetString());
    }

    [Fact]
    public async Task HourlyLimit_ReturnsSecond429_ForThirdDistinctStory()
    {
        await using var e = await StartAsync(hourlyLimit: 2);
        var ids = await StoryIdsAsync(e, 3);
        using var client = NewClient(e);

        Assert.Equal(HttpStatusCode.OK, (await PostAsync(client, ids[0])).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await PostAsync(client, ids[1])).StatusCode);
        var third = await PostAsync(client, ids[2]);
        Assert.Equal(HttpStatusCode.TooManyRequests, third.StatusCode);
        var body = await third.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Hourly analysis limit reached", body.GetProperty("title").GetString());
        Assert.Equal(2, e.Model.Calls);
    }

    [Fact]
    public async Task ConcurrentPosts_ForSameStory_MakeOneModelCall()
    {
        await using var e = await StartAsync();
        e.Model.Respond = async ct =>
        {
            await Task.Delay(300, ct);
            return new OverviewModelResult("end_turn", DefaultJson);
        };
        var id = (await StoryIdsAsync(e, 1))[0];
        using var client = NewClient(e);

        var responses = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => PostAsync(client, id)));

        Assert.All(responses, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
        Assert.Equal(1, e.Model.Calls);
    }

    [Fact]
    public async Task PerIpRateLimit_Returns429()
    {
        await using var e = await StartAsync(perHour: 2);
        var id = (await StoryIdsAsync(e, 1))[0];
        using var client = NewClient(e);

        Assert.Equal(HttpStatusCode.OK, (await PostAsync(client, id)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await PostAsync(client, id)).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await PostAsync(client, id)).StatusCode);
    }

    [Fact]
    public async Task MissingClientHeader_Returns403()
    {
        await using var e = await StartAsync();
        var id = (await StoryIdsAsync(e, 1))[0];
        using var client = NewClient(e, header: false);

        Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync(client, id)).StatusCode);
        Assert.Equal(0, e.Model.Calls);
    }

    [Fact]
    public async Task UnknownStory_Returns404_AndInvalidId_Returns400()
    {
        await using var e = await StartAsync();
        using var client = NewClient(e);

        Assert.Equal(HttpStatusCode.NotFound, (await PostAsync(client, "000000000000")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync(client, "not-an-id")).StatusCode);
        Assert.Equal(0, e.Model.Calls);
    }

    [Fact]
    public void UserJson_HasPromptShape()
    {
        var start = new DateTimeOffset(2026, 12, 13, 12, 30, 5, 123, TimeSpan.FromHours(2));
        var items = Enumerable.Range(0, 25)
            .Select(i => new OverviewItem(i, $"https://x/{i}", $"Title {i}", $"Summary {i}", "Pub", start.AddMinutes(i)))
            .ToList();

        var json = OverviewPrompt.BuildUserJson(items);
        var array = JsonDocument.Parse(json).RootElement.EnumerateArray().ToList();

        Assert.Equal(20, array.Count);
        Assert.Equal(1, array[0].GetProperty("n").GetInt32());
        Assert.Equal(20, array[19].GetProperty("n").GetInt32());
        Assert.Equal("2026-12-13T10:30:05.123Z", array[0].GetProperty("time").GetString());
        Assert.Equal("Pub", array[0].GetProperty("publisher").GetString());
        Assert.Equal("Title 0", array[0].GetProperty("title").GetString());
        Assert.Equal("Summary 0", array[0].GetProperty("summary").GetString());
        Assert.Equal(new[] { "n", "publisher", "time", "title", "summary" }, array[0].EnumerateObject().Select(p => p.Name));
    }

    private static async Task<string> RichestStoryAsync(Env e) =>
        await e.H.QueryAsync(db => db.StoryArticles.AsNoTracking().GroupBy(sa => sa.StoryId)
            .OrderByDescending(g => g.Count()).Select(g => g.Key).FirstAsync());

    [Fact]
    public async Task ModelFailure_IsNotCached_AndLaterPostCallsModelAgain()
    {
        await using var e = await StartAsync();
        e.Model.Respond = _ => throw new OverviewFailedException("boom");
        var id = (await StoryIdsAsync(e, 1))[0];
        using var client = NewClient(e);

        Assert.Equal(HttpStatusCode.BadGateway, (await PostAsync(client, id)).StatusCode);
        Assert.Empty(await e.H.QueryAsync(db => db.AiOverviews.ToListAsync()));

        e.Model.Respond = _ => Task.FromResult(new OverviewModelResult("end_turn", DefaultJson));
        Assert.Equal(HttpStatusCode.OK, (await PostAsync(client, id)).StatusCode);
        Assert.Equal(2, e.Model.Calls);
    }

    [Fact]
    public async Task UnexpectedException_Returns502_NotAn500()
    {
        await using var e = await StartAsync();
        e.Model.Respond = _ => throw new InvalidOperationException("secret internals");
        var id = (await StoryIdsAsync(e, 1))[0];
        using var client = NewClient(e);

        var post = await PostAsync(client, id);
        Assert.Equal(HttpStatusCode.BadGateway, post.StatusCode);
        Assert.DoesNotContain("secret internals", await post.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task CancelledCaller_DoesNotCancelSharedCall()
    {
        await using var e = await StartAsync();
        e.Model.Respond = async ct =>
        {
            await Task.Delay(800, ct);
            return new OverviewModelResult("end_turn", DefaultJson);
        };
        var id = (await StoryIdsAsync(e, 1))[0];
        using var client = NewClient(e);
        using var cts = new CancellationTokenSource();

        var cancelled = client.PostAsync($"/api/stories/{id}/overview", null, cts.Token);
        await Task.Delay(200);
        var other = PostAsync(client, id);
        await Task.Delay(100);
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled);
        Assert.Equal(HttpStatusCode.OK, (await other).StatusCode);
        Assert.Equal(1, e.Model.Calls);
        Assert.Single(await e.H.QueryAsync(db => db.AiOverviews.ToListAsync()));
    }

    [Fact]
    public async Task ParallelPosts_OnDifferentStories_RespectHourlyLimitExactly()
    {
        const int n = 4;
        await using var e = await StartAsync(hourlyLimit: n - 1);
        var ids = await StoryIdsAsync(e, n);
        Assert.Equal(n, ids.Count);
        using var client = NewClient(e);

        var responses = await Task.WhenAll(ids.Select(id => PostAsync(client, id)));

        Assert.Equal(n - 1, responses.Count(r => r.StatusCode == HttpStatusCode.OK));
        Assert.Equal(1, responses.Count(r => r.StatusCode == HttpStatusCode.TooManyRequests));
        Assert.Equal(n - 1, e.Model.Calls);
    }

    [Fact]
    public async Task HourlyWindow_Expires_UsingStoredCallTimes()
    {
        await using var e = await StartAsync(hourlyLimit: 1);
        var ids = await StoryIdsAsync(e, 2);
        using var client = NewClient(e);

        Assert.Equal(HttpStatusCode.OK, (await PostAsync(client, ids[0])).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await PostAsync(client, ids[1])).StatusCode);

        await e.H.QueryAsync(db => db.Database.ExecuteSqlRawAsync("UPDATE ai_calls SET at = at - interval '61 minutes'"));
        Assert.Equal(HttpStatusCode.OK, (await PostAsync(client, ids[1])).StatusCode);
        Assert.Equal(2, e.Model.Calls);
    }

    [Fact]
    public async Task SameCount_DifferentOrder_Recomputes_AndReplacesTheRow()
    {
        await using var e = await StartAsync();
        var id = await RichestStoryAsync(e);
        using var client = NewClient(e);

        Assert.Equal(HttpStatusCode.OK, (await PostAsync(client, id)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await PostAsync(client, id)).StatusCode);
        Assert.Equal(1, e.Model.Calls);
        var before = (await e.H.QueryAsync(db => db.AiOverviews.Where(o => o.StoryId == id).ToListAsync())).Single().ItemsHash;

        // Same number of items, different order, as after a rebuild.
        await e.H.QueryAsync(db => db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE story_articles SET position = CASE position WHEN 0 THEN 1 WHEN 1 THEN 0 ELSE position END WHERE story_id = {id}"));

        var detail = await client.GetFromJsonAsync<JsonElement>($"/api/stories/{id}");
        Assert.Equal(JsonValueKind.Null, detail.GetProperty("overview").GetProperty("points").ValueKind);

        Assert.Equal(HttpStatusCode.OK, (await PostAsync(client, id)).StatusCode);
        Assert.Equal(2, e.Model.Calls);
        var after = (await e.H.QueryAsync(db => db.AiOverviews.Where(o => o.StoryId == id).ToListAsync())).Single().ItemsHash;
        Assert.NotEqual(before, after);
    }

    [Fact]
    public async Task StoredRefs_SurviveReorder_SourcesAreRecomputedByUrl()
    {
        await using var e = await StartAsync();
        var id = await RichestStoryAsync(e);
        using var client = NewClient(e);
        Assert.Equal(HttpStatusCode.OK, (await PostAsync(client, id)).StatusCode);

        var stored = (await e.H.QueryAsync(db => db.AiOverviews.Where(o => o.StoryId == id).ToListAsync())).Single();
        var points = OverviewPoints.Deserialize(stored.Points)!;
        var url = points[0].Refs![0].Url;

        // A current item list where that URL sits at index 2, one stored ref no longer present.
        var items = new List<(string, string)> { ("A", "u0"), ("B", "u1"), ("C", url) };
        var withGone = points.Select(p => p with { Refs = [.. p.Refs!, new StoredRef(1, "gone", "G")] }).ToList();
        var dto = OverviewPoints.ToDto(withGone, items);
        Assert.Equal(new[] { 2 }, dto[0].Sources);
        Assert.Equal(2, dto[0].Refs.Count); // refs are returned as stored
    }

    [Fact]
    public void LegacyRowWithoutRefs_ReadsAsMiss()
    {
        Assert.Null(OverviewPoints.Deserialize("""[{"text":"x","sources":[0]}]"""));
        Assert.Null(OverviewPoints.Deserialize("not json"));
    }

    [Fact]
    public void Options_ToString_DoesNotContainApiKey()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Anthropic:ApiKey"] = "sk-ant-super-secret" }).Build();
        var options = OverviewOptions.FromConfiguration(config);
        Assert.True(options.Enabled);
        Assert.DoesNotContain("sk-ant-super-secret", options.ToString());
        Assert.Equal(16000, options.MaxTokens);
        Assert.Equal(540, options.TimeoutSeconds);
    }

    [Fact]
    public void UserJson_KeepsNonAsciiUnescaped()
    {
        var items = new[] { new OverviewItem(1, "https://x/1", "Заголовок 東京 \U0001F600", "Résumé", "Päblisher", DateTimeOffset.UnixEpoch) };
        var json = OverviewPrompt.BuildUserJson(items);
        Assert.Contains("Заголовок 東京", json);
        Assert.Contains("Résumé", json);
        Assert.DoesNotContain("\\u0", json);
    }

    [Fact]
    public void ParsePoints_CapsPointsAndTruncatesSurrogateSafely()
    {
        var items = Enumerable.Range(1, 3).Select(i => new OverviewItem(i, $"https://x/{i}", "t", "s", "P", DateTimeOffset.UnixEpoch)).ToList();
        var longText = new string('a', 999) + "\U0001F600" + new string('b', 50); // emoji straddles the 1000 limit
        var many = string.Join(",", Enumerable.Range(0, 30).Select(i => $$"""{"text":"p{{i}}","sources":[1]}"""));
        var parsed = OverviewPrompt.ParsePoints($$"""{"points":[{"text":"{{longText}}","sources":[2,3]},{{many}}]}""", items);

        Assert.Equal(20, parsed.Count);
        Assert.Equal(999, parsed[0].Text.Length);
        Assert.Equal(new[] { "https://x/2", "https://x/3" }, parsed[0].Refs!.Select(r => r.Url));
    }

    // ---- AnthropicOverviewModel against a stub HTTP server, parsed by the real SDK ----

    private static string Message(string stopReason, string text, string model = "claude-sonnet-5-5", string? stopDetails = null) =>
        $$"""
        {"id":"msg_1","type":"message","role":"assistant","model":"{{model}}",
         "content":[{"type":"text","text":{{JsonSerializer.Serialize(text)}}}],
         "stop_reason":"{{stopReason}}","stop_sequence":null,
         "usage":{"input_tokens":10,"output_tokens":10}{{(stopDetails is null ? "" : ",\"stop_details\":" + stopDetails)}}}
        """;

    private static AnthropicOverviewModel SdkModel(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond) =>
        new(new Anthropic.AnthropicClient
        {
            ApiKey = "test-key",
            BaseUrl = "http://stub.invalid",
            MaxRetries = 0,
            HttpClient = new HttpClient(new StubHandler(respond)),
        },
        new OverviewOptions(true, "claude-sonnet-5-5", 30, 540, 16000, 180, null),
        NullLogger<AnthropicOverviewModel>.Instance);

    private static HttpResponseMessage Json(HttpStatusCode code, string body) =>
        new(code) { Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json") };

    [Fact]
    public async Task Sdk_EndTurn_ReturnsPlainStopReasonAndText()
    {
        string? requestBody = null;
        var model = SdkModel(async req =>
        {
            requestBody = await req.Content!.ReadAsStringAsync();
            return Json(HttpStatusCode.OK, Message("end_turn", DefaultJson, "claude-other"));
        });

        var r = await model.CompareAsync("sys", "[]", default);

        Assert.Equal("end_turn", r.StopReason);
        Assert.Equal(DefaultJson, r.Text);
        Assert.Equal("claude-other", r.Model);
        Assert.Contains("\"max_tokens\":16000", requestBody);
    }

    [Fact]
    public async Task Sdk_Refusal_CarriesStopDetails()
    {
        var model = SdkModel(_ => Task.FromResult(Json(HttpStatusCode.OK,
            Message("refusal", "", stopDetails: """{"type":"refusal","category":"cyber","explanation":"nope"}"""))));

        var r = await model.CompareAsync("sys", "[]", default);

        Assert.Equal("refusal", r.StopReason);
        Assert.Equal("cyber", r.StopCategory);
        Assert.Equal("nope", r.StopExplanation);
    }

    [Fact]
    public async Task Sdk_MaxTokens_IsReportedAsMaxTokens()
    {
        var model = SdkModel(_ => Task.FromResult(Json(HttpStatusCode.OK, Message("max_tokens", "{\"points\":["))));
        Assert.Equal("max_tokens", (await model.CompareAsync("sys", "[]", default)).StopReason);
    }

    [Theory]
    [InlineData(529, "The analysis service is busy, try later.")]
    [InlineData(500, "The analysis service is busy, try later.")]
    [InlineData(429, "The analysis service is busy. Try again later.")]
    [InlineData(401, "The analysis service failed. Try again later.")]
    public async Task Sdk_HttpErrors_MapToUserSafeMessages(int status, string message)
    {
        var model = SdkModel(_ => Task.FromResult(Json((HttpStatusCode)status,
            """{"type":"error","error":{"type":"api_error","message":"internal detail"}}""")));

        var ex = await Assert.ThrowsAsync<OverviewFailedException>(() => model.CompareAsync("sys", "[]", default));
        Assert.Equal(message, ex.Message);
    }

    [Fact]
    public async Task Sdk_ConnectionFailure_MapsToConnectionMessage()
    {
        var model = SdkModel(_ => throw new HttpRequestException("no route"));
        var ex = await Assert.ThrowsAsync<OverviewFailedException>(() => model.CompareAsync("sys", "[]", default));
        Assert.Equal("The analysis service could not be reached. Try again later.", ex.Message);
    }
}
