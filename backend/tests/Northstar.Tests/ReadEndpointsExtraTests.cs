using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Northstar.Api.Data;
using Northstar.Api.Import;
using Northstar.Api.Stories;

namespace Northstar.Tests;

[Collection("pg")]
public class ReadEndpointsExtraTests(PgFixture pg)
{
    private static readonly string Fx = Path.Combine(AppContext.BaseDirectory, "Fixtures");

    private async Task<(Harness H, JsonElement Expected, JsonElement Input)> SeedAsync()
    {
        var expected = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(Fx, "parity-expected.json"))).RootElement;
        var input = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(Fx, "parity-input.json"))).RootElement;
        var h = await Harness.CreateAsync(pg, DateTimeOffset.FromUnixTimeMilliseconds(expected.GetProperty("now").GetInt64()));
        using var scope = h.Factory.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<JsonImporter>().ImportArticlesAsync(Path.Combine(Fx, "parity-input.json"), default);
        await scope.ServiceProvider.GetRequiredService<StoryRebuilder>().RebuildAsync(default);
        return (h, expected, input);
    }

    private static Task<JsonElement> GetJsonAsync(HttpClient c, string url) => c.GetFromJsonAsync<JsonElement>(url);

    private static List<string> Ids(JsonElement cards) =>
        cards.EnumerateArray().Select(e => e.GetProperty("id").GetString()!).ToList();

    private static List<JsonElement> Clusters(JsonElement exp) => exp.GetProperty("clusters").EnumerateArray().ToList();

    private static string Id(JsonElement c) => c.GetProperty("id").GetString()!;

    private static IEnumerable<int> PlaceCodes(JsonElement c) =>
        c.GetProperty("places").EnumerateArray().Select(p => p[0].GetInt32());

    /// <summary>A host whose database is unreachable; startup migration is off so it still boots.</summary>
    private static WebApplicationFactory<Program> BrokenDbFactory() =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseSetting("ConnectionStrings:Northstar", "Host=127.0.0.1;Port=1;Database=x;Username=x;Password=x;Timeout=2;Command Timeout=2");
            b.UseSetting("Ingest:Enabled", "false");
            b.UseSetting("Database:MigrateOnStartup", "false");
        });

    private static void AssertSecurityHeaders(HttpResponseMessage r)
    {
        Assert.Equal("nosniff", r.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("default-src 'none'; frame-ancestors 'none'", r.Headers.GetValues("Content-Security-Policy").Single());
        Assert.Equal("no-referrer", r.Headers.GetValues("Referrer-Policy").Single());
    }

    // ---- parity of front lists ----

    [Fact]
    public async Task Front_LeadMostCoveredLimited_MatchJsAlgorithmExactly()
    {
        var (h, exp, _) = await SeedAsync();
        using var client = h.Factory.CreateClient();
        var front = await GetJsonAsync(client, "/api/front");
        var clusters = Clusters(exp);
        var ranked = clusters.OrderByDescending(c => c.GetProperty("publishers").GetInt32())
            .ThenByDescending(c => c.GetProperty("last").GetInt64()).ToList(); // LINQ OrderBy is stable, like JS sort

        Assert.Equal(ranked.Take(5).Select(Id), Ids(front.GetProperty("lead")));
        Assert.Equal(ranked.Where(c => c.GetProperty("publishers").GetInt32() > 1).Take(9).Select(Id), Ids(front.GetProperty("mostCovered")));
        Assert.Equal(clusters.Where(c => c.GetProperty("publishers").GetInt32() == 1).Take(9).Select(Id), Ids(front.GetProperty("limitedCoverage")));
    }

    [Fact]
    public async Task GeoArea_Front_JustInIsAlwaysGlobalRankZero()
    {
        var (h, exp, _) = await SeedAsync();
        using var client = h.Factory.CreateClient();
        var first = Id(Clusters(exp)[0]);
        foreach (var code in new[] { 150, 826, 2 })
        {
            var area = await GetJsonAsync(client, $"/api/geo/{code}");
            Assert.Equal(first, area.GetProperty("front").GetProperty("justIn").GetProperty("id").GetString());
        }
    }

    [Fact]
    public async Task EmptyDatabase_Front_HasNullJustInAndEmptyLists()
    {
        var h = await Harness.CreateAsync(pg);
        using var client = h.Factory.CreateClient();
        var front = await GetJsonAsync(client, "/api/front");
        Assert.Equal(JsonValueKind.Null, front.GetProperty("justIn").ValueKind);
        foreach (var k in new[] { "lead", "latest", "mostCovered", "limitedCoverage" })
            Assert.Equal(0, front.GetProperty(k).GetArrayLength());
    }

    // ---- place order ----

    [Fact]
    public async Task Places_CardAndDetail_FollowParityClusterPlaceOrder()
    {
        var (h, exp, _) = await SeedAsync();
        using var client = h.Factory.CreateClient();
        var multi = Clusters(exp).Where(c => c.GetProperty("places").GetArrayLength() >= 2).Take(25).ToList();
        Assert.True(multi.Count >= 5);
        Assert.Contains(multi, c => c.GetProperty("places").EnumerateArray().Select(p => p[1].GetString()).Distinct().Count() > 1);

        foreach (var c in multi)
        {
            var detail = await GetJsonAsync(client, $"/api/stories/{Id(c)}");
            Assert.Equal(PlaceCodes(c), detail.GetProperty("places").EnumerateArray().Select(p => p.GetProperty("code").GetInt32()));
        }

        var list = await GetJsonAsync(client, "/api/stories?limit=100");
        var byId = list.GetProperty("items").EnumerateArray().ToDictionary(e => e.GetProperty("id").GetString()!);
        var checkedCards = 0;
        foreach (var c in multi.Where(c => byId.ContainsKey(Id(c))))
        {
            Assert.Equal(PlaceCodes(c).Take(4),
                byId[Id(c)].GetProperty("places").EnumerateArray().Select(p => p.GetProperty("code").GetInt32()));
            checkedCards++;
        }
        Assert.True(checkedCards > 0);
    }

    // ---- overview ----

    [Fact]
    public async Task Overview_PointsOnlyWhenItemCountMatches()
    {
        var (h, exp, _) = await SeedAsync();
        using var client = h.Factory.CreateClient();
        var c = Clusters(exp).First(x => x.GetProperty("publishers").GetInt32() > 1);
        var id = Id(c);
        var count = c.GetProperty("urls").GetArrayLength();

        await h.QueryAsync(async db =>
        {
            db.AiOverviews.Add(new AiOverview { StoryId = id, ItemCount = count + 1, Points = """[{"text":"stale","refs":[]}]""", CreatedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync();
            return 0;
        });
        var stale = await GetJsonAsync(client, $"/api/stories/{id}");
        Assert.Equal(JsonValueKind.Null, stale.GetProperty("overview").GetProperty("points").ValueKind);

        await h.QueryAsync(async db =>
        {
            db.AiOverviews.Add(new AiOverview { StoryId = id, ItemCount = count, Points = """[{"text":"fresh","refs":[]}]""",
                ItemsHash = Northstar.Api.Ai.OverviewPrompt.ItemsHash(c.GetProperty("urls").EnumerateArray().Select(u => u.GetString()!)), CreatedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync();
            return 0;
        });
        var fresh = await GetJsonAsync(client, $"/api/stories/{id}");
        var points = fresh.GetProperty("overview").GetProperty("points");
        Assert.Equal(JsonValueKind.Array, points.ValueKind);
        Assert.Equal("fresh", points[0].GetProperty("text").GetString());
    }

    // ---- search ----

    private static bool Has(string? s, string term) => s is not null && s.Contains(term, StringComparison.OrdinalIgnoreCase);

    private async Task<List<string>> OracleSearchAsync(Harness h, string term)
    {
        return await h.QueryAsync(async db =>
        {
            var areas = await db.GeoAreas.AsNoTracking().ToListAsync();
            var matching = areas.Where(a => Has(a.Name, term)).Select(a => a.Code).ToHashSet();
            bool Under(int code)
            {
                int? cur = code;
                var guard = 0;
                while (cur is { } c && guard++ < 20)
                {
                    if (matching.Contains(c)) return true;
                    cur = areas.FirstOrDefault(a => a.Code == c)?.ParentCode;
                }
                return false;
            }
            var arts = await db.StoryArticles.AsNoTracking()
                .Select(sa => new { sa.StoryId, sa.Article.Title, sa.Article.Summary, Feed = sa.Article.Feed.Name }).ToListAsync();
            var textHits = arts.Where(a => Has(a.Title, term) || Has(a.Summary, term) || Has(a.Feed, term)).Select(a => a.StoryId).ToHashSet();
            var placeHits = (await db.StoryPlaces.AsNoTracking().Select(p => new { p.StoryId, p.M49Code }).ToListAsync())
                .Where(p => Under(p.M49Code)).Select(p => p.StoryId).ToHashSet();
            return (await db.Stories.AsNoTracking().OrderBy(s => s.Rank).Select(s => s.Id).ToListAsync())
                .Where(i => textHits.Contains(i) || placeHits.Contains(i)).Take(100).ToList();
        });
    }

    [Fact]
    public async Task Search_MatchesStoriesThroughAncestorPlaceNames()
    {
        var (h, _, _) = await SeedAsync();
        using var client = h.Factory.CreateClient();
        var expected = await OracleSearchAsync(h, "europe");

        // At least one story must match only through its place chain (no article text mentions "europe").
        var viaPlaceOnly = await h.QueryAsync(async db =>
        {
            var textHits = (await db.StoryArticles.AsNoTracking()
                    .Select(sa => new { sa.StoryId, sa.Article.Title, sa.Article.Summary, Feed = sa.Article.Feed.Name }).ToListAsync())
                .Where(a => Has(a.Title, "europe") || Has(a.Summary, "europe") || Has(a.Feed, "europe")).Select(a => a.StoryId).ToHashSet();
            return expected.Where(i => !textHits.Contains(i)).ToList();
        });
        Assert.NotEmpty(viaPlaceOnly);

        var actual = Ids((await GetJsonAsync(client, "/api/stories?q=europe&limit=100")).GetProperty("items"));
        Assert.Equal(expected, actual);
    }

    [Fact]
    public async Task Search_MatchesPublisherName()
    {
        var (h, exp, input) = await SeedAsync();
        using var client = h.Factory.CreateClient();
        var url = Clusters(exp)[0].GetProperty("urls")[0].GetString()!;
        var publisher = input.EnumerateArray().First(e => e[0].GetString() == url)[1].GetProperty("publisher").GetString()!;

        var expected = await OracleSearchAsync(h, publisher);
        Assert.Contains(Id(Clusters(exp)[0]), expected);
        var actual = Ids((await GetJsonAsync(client, $"/api/stories?q={Uri.EscapeDataString(publisher)}&limit=100")).GetProperty("items"));
        Assert.Equal(expected, actual);
    }

    [Fact]
    public async Task Search_LongQueryWithSurrogatePairAtCut_Succeeds()
    {
        var (h, _, _) = await SeedAsync();
        using var client = h.Factory.CreateClient();
        var q = new string('a', StoryQueries.MaxQueryLength - 1) + "\U0001F600b";
        var r = await client.GetAsync($"/api/stories?q={Uri.EscapeDataString(q)}");
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
    }

    // ---- detail ----

    [Fact]
    public async Task Detail_LeanBucketing_CountsPublishersOnce_AndNullOrEmptyIsUnrated()
    {
        var (h, exp, input) = await SeedAsync();
        using var client = h.Factory.CreateClient();
        var c = Clusters(exp).First(x => Id(x) == "49e45368bf02"); // 5 items from 4 publishers
        var urls = c.GetProperty("urls").EnumerateArray().Select(u => u.GetString()!).ToList();
        var pubOf = urls.ToDictionary(u => u, u => input.EnumerateArray().First(e => e[0].GetString() == u)[1].GetProperty("publisher").GetString()!);
        var pubs = urls.Select(u => pubOf[u]).Distinct().ToList();
        Assert.Equal(4, pubs.Count);
        Assert.True(urls.Count > pubs.Count);
        var dup = pubs.First(p => urls.Count(u => pubOf[u] == p) > 1);
        var others = pubs.Where(p => p != dup).ToList();

        await h.QueryAsync(async db =>
        {
            foreach (var f in await db.Feeds.Where(f => pubs.Contains(f.Name)).ToListAsync())
                f.Lean = f.Name == dup || f.Name == others[0] ? "Left" : f.Name == others[1] ? "" : null;
            await db.SaveChangesAsync();
            return 0;
        });

        var detail = await GetJsonAsync(client, $"/api/stories/{Id(c)}");
        var leans = detail.GetProperty("leans").EnumerateArray().ToDictionary(l => l.GetProperty("lean").GetString()!);
        var left = leans["Left"];
        Assert.Equal(2, left.GetProperty("publications").GetInt32());
        Assert.Equal(urls.Count(u => pubOf[u] == dup || pubOf[u] == others[0]), left.GetProperty("items").GetArrayLength());
        Assert.Equal(2, leans["Unrated"].GetProperty("publications").GetInt32());
        Assert.Equal(urls.Count(u => pubOf[u] == others[1] || pubOf[u] == others[2]), leans["Unrated"].GetProperty("items").GetArrayLength());
    }

    [Fact]
    public async Task Cards_CarryLeanCounts_MatchingDetail()
    {
        var (h, exp, input) = await SeedAsync();
        using var client = h.Factory.CreateClient();
        var c = Clusters(exp).First(x => Id(x) == "49e45368bf02"); // 5 items from 4 publishers
        var urls = c.GetProperty("urls").EnumerateArray().Select(u => u.GetString()!).ToList();
        var pubs = urls.Select(u => input.EnumerateArray().First(e => e[0].GetString() == u)[1].GetProperty("publisher").GetString()!)
            .Distinct().ToList();

        await h.QueryAsync(async db =>
        {
            foreach (var f in await db.Feeds.Where(f => pubs.Contains(f.Name)).ToListAsync())
                f.Lean = f.Name == pubs[0] ? "Left" : f.Name == pubs[1] ? "Centre" : null;
            await db.SaveChangesAsync();
            return 0;
        });

        var list = await GetJsonAsync(client, $"/api/stories?q={Uri.EscapeDataString(pubs[0])}");
        var card = list.GetProperty("items").EnumerateArray().First(e => e.GetProperty("id").GetString() == Id(c));
        var cardLeans = card.GetProperty("leans").EnumerateArray()
            .Select(l => (l.GetProperty("lean").GetString()!, l.GetProperty("publications").GetInt32())).ToList();
        Assert.Equal(new[] { ("Left", 1), ("Centre", 1), ("Unrated", 2) }, cardLeans);

        var detail = await GetJsonAsync(client, $"/api/stories/{Id(c)}");
        var detailLeans = detail.GetProperty("leans").EnumerateArray()
            .Select(l => (l.GetProperty("lean").GetString()!, l.GetProperty("publications").GetInt32()))
            .Where(l => l.Item2 > 0).ToList();
        Assert.Equal(detailLeans, cardLeans);
    }

    [Fact]
    public async Task Detail_WiresDistinct_AndHistoryOrderedByUntil()
    {
        var (h, exp, _) = await SeedAsync();
        using var client = h.Factory.CreateClient();
        var c = Clusters(exp).First(x => x.GetProperty("publishers").GetInt32() > 1);
        var urls = c.GetProperty("urls").EnumerateArray().Select(u => u.GetString()!).ToList();
        var t = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

        await h.QueryAsync(async db =>
        {
            var arts = await db.Articles.Where(a => urls.Contains(a.Url)).ToListAsync();
            foreach (var a in arts) a.Wire = "Reuters"; // same wire on every item
            var target = arts.First(a => a.Url == urls[0]);
            db.HeadlineRevisions.Add(new HeadlineRevision { ArticleId = target.Id, Title = "later", Until = t.AddDays(2) });
            db.HeadlineRevisions.Add(new HeadlineRevision { ArticleId = target.Id, Title = "earlier", Until = t.AddDays(1) });
            await db.SaveChangesAsync();
            return 0;
        });

        var detail = await GetJsonAsync(client, $"/api/stories/{Id(c)}");
        Assert.Equal(new[] { "Reuters" }, detail.GetProperty("wires").EnumerateArray().Select(w => w.GetString()));
        var history = detail.GetProperty("items")[0].GetProperty("history").EnumerateArray().Select(r => r.GetProperty("title").GetString()).ToList();
        Assert.Equal(new[] { "earlier", "later" }, history);
    }

    [Fact]
    public void StoryId_RejectsTrailingNewline()
    {
        Assert.True(StoryId.IsValid("abcdef123456"));
        Assert.False(StoryId.IsValid("abcdef123456\n"));
    }

    [Fact]
    public async Task StoryDetail_TrailingNewlineId_Is400()
    {
        var (h, _, _) = await SeedAsync();
        using var client = h.Factory.CreateClient();
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/api/stories/abcdef123456%0A")).StatusCode);
    }

    // ---- limit ----

    [Fact]
    public async Task Limit_IsClamped_AndNonIntegerIs400()
    {
        var (h, _, _) = await SeedAsync();
        using var client = h.Factory.CreateClient();
        Assert.Equal(1, (await GetJsonAsync(client, "/api/stories?limit=0")).GetProperty("items").GetArrayLength());
        Assert.Equal(100, (await GetJsonAsync(client, "/api/stories?limit=500")).GetProperty("items").GetArrayLength());

        var bad = await client.GetAsync("/api/stories?limit=abc");
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        Assert.Equal("application/problem+json", bad.Content.Headers.ContentType?.MediaType);
    }

    // ---- health ----

    [Fact]
    public async Task Health_WithBadConnectionString_Is503Unavailable()
    {
        await using var factory = BrokenDbFactory();
        using var client = factory.CreateClient();
        var r = await client.GetAsync("/api/health");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, r.StatusCode);
        var body = await r.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(body.GetProperty("database").GetBoolean());
        Assert.Equal("unavailable", body.GetProperty("status").GetString());
        Assert.Equal(0, body.GetProperty("articles").GetInt32());
        Assert.Equal(0, body.GetProperty("feeds").GetArrayLength());
    }

    [Fact]
    public async Task Health_FailingFeed_IsDegraded_AndErrorTruncated()
    {
        var (h, _, _) = await SeedAsync();
        using var client = h.Factory.CreateClient();
        await h.QueryAsync(async db =>
        {
            var f = await db.Feeds.OrderBy(f => f.Id).FirstAsync();
            f.Enabled = true; f.LastOk = false; f.LastError = new string('x', 500);
            await db.SaveChangesAsync();
            return 0;
        });
        var r = await client.GetAsync("/api/health");
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        var body = await r.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("degraded", body.GetProperty("status").GetString());
        Assert.Equal(200, body.GetProperty("feeds")[0].GetProperty("error").GetString()!.Length);
    }

    // ---- security headers ----

    [Fact]
    public async Task SecurityHeaders_PresentOn404_400_And500()
    {
        var (h, _, _) = await SeedAsync();
        using var client = h.Factory.CreateClient();
        var notFound = await client.GetAsync("/api/stories/000000000000");
        Assert.Equal(HttpStatusCode.NotFound, notFound.StatusCode);
        AssertSecurityHeaders(notFound);
        var badRequest = await client.GetAsync("/api/stories/nope");
        Assert.Equal(HttpStatusCode.BadRequest, badRequest.StatusCode);
        AssertSecurityHeaders(badRequest);

        await using var broken = BrokenDbFactory();
        using var brokenClient = broken.CreateClient();
        var error = await brokenClient.GetAsync("/api/front");
        Assert.Equal(HttpStatusCode.InternalServerError, error.StatusCode);
        AssertSecurityHeaders(error);
    }

    // ---- CORS ----

    private static WebApplicationFactory<Program> CorsFactory(string cs, params string[] origins) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseSetting("ConnectionStrings:Northstar", cs);
            b.UseSetting("Ingest:Enabled", "false");
            b.UseSetting("Database:MigrateOnStartup", "false");
            for (var i = 0; i < origins.Length; i++) b.UseSetting($"Cors:Origins:{i}", origins[i]);
        });

    private static HttpRequestMessage Preflight(string origin)
    {
        var req = new HttpRequestMessage(HttpMethod.Options, "/api/front");
        req.Headers.Add("Origin", origin);
        req.Headers.Add("Access-Control-Request-Method", "GET");
        return req;
    }

    [Fact]
    public async Task Cors_AllowedOriginIsEchoedWithCredentials_DisallowedGetsNoHeader()
    {
        await using var factory = CorsFactory("Host=127.0.0.1;Database=x", "https://spa.example");
        using var client = factory.CreateClient();

        var ok = await client.SendAsync(Preflight("https://spa.example"));
        Assert.Equal("https://spa.example", ok.Headers.GetValues("Access-Control-Allow-Origin").Single());
        Assert.Equal("true", ok.Headers.GetValues("Access-Control-Allow-Credentials").Single());

        var denied = await client.SendAsync(Preflight("https://evil.example"));
        Assert.False(denied.Headers.Contains("Access-Control-Allow-Origin"));
    }

    [Theory]
    [InlineData("*")]
    [InlineData("https://spa.example/")]
    [InlineData("https://spa.example/app")]
    [InlineData("not a url")]
    public void Cors_InvalidOrigin_FailsAtStartup(string origin)
    {
        using var factory = CorsFactory("Host=127.0.0.1;Database=x", origin);
        var ex = Record.Exception(() => factory.CreateClient());
        Assert.NotNull(ex);
        for (var e = ex; e is not null; e = e.InnerException)
            if (e is InvalidOperationException && e.Message.Contains("Cors:Origins")) return;
        Assert.Fail("Expected InvalidOperationException mentioning Cors:Origins, got: " + ex);
    }
}
