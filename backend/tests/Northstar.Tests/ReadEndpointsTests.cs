using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Northstar.Api.Data;
using Northstar.Api.Import;
using Northstar.Api.Stories;

namespace Northstar.Tests;

[Collection("pg")]
public class ReadEndpointsTests(PgFixture pg)
{
    private static readonly string Fx = Path.Combine(AppContext.BaseDirectory, "Fixtures");

    /// <summary>Boots a fresh database, imports the parity input and rebuilds stories at the parity "now".</summary>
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

    private static async Task<JsonElement> GetJsonAsync(HttpClient client, string url) =>
        await client.GetFromJsonAsync<JsonElement>(url);

    private static List<string> Ids(JsonElement cards) =>
        cards.EnumerateArray().Select(e => e.GetProperty("id").GetString()!).ToList();

    private static List<string> ClusterIds(JsonElement expected) =>
        expected.GetProperty("clusters").EnumerateArray().Select(c => c.GetProperty("id").GetString()!).ToList();

    private static string TitleOf(JsonElement input, string url) =>
        input.EnumerateArray().First(e => e[0].GetString() == url)[1].GetProperty("title").GetString()!;

    private static bool ChainHas(Dictionary<int, GeoArea> areas, int code, int target)
    {
        int? cur = code;
        while (cur is { } c && areas.TryGetValue(c, out var a))
        {
            if (c == target) return true;
            cur = a.ParentCode;
        }
        return false;
    }

    [Fact]
    public async Task Front_MatchesParityOrder()
    {
        var (h, exp, _) = await SeedAsync();
        using var client = h.Factory.CreateClient();
        var front = await GetJsonAsync(client, "/api/front");
        var clusters = exp.GetProperty("clusters").EnumerateArray().ToList();

        Assert.Equal(clusters[0].GetProperty("id").GetString(), front.GetProperty("justIn").GetProperty("id").GetString());
        Assert.Equal(ClusterIds(exp).Take(15), Ids(front.GetProperty("latest")));

        var expectedLead = clusters
            .OrderByDescending(c => c.GetProperty("publishers").GetInt32())
            .ThenByDescending(c => c.GetProperty("last").GetInt64())
            .Take(5).Select(c => c.GetProperty("id").GetString()!).ToList();
        Assert.Equal(expectedLead, Ids(front.GetProperty("lead")));
    }

    [Fact]
    public async Task Front_MostCoveredAndLimitedCoverage_FilterAndOrder()
    {
        var (h, exp, _) = await SeedAsync();
        using var client = h.Factory.CreateClient();
        var front = await GetJsonAsync(client, "/api/front");
        var clusters = exp.GetProperty("clusters").EnumerateArray().ToList();

        var most = front.GetProperty("mostCovered").EnumerateArray().ToList();
        Assert.Equal(Math.Min(9, clusters.Count(c => c.GetProperty("publishers").GetInt32() > 1)), most.Count);
        Assert.All(most, c => Assert.True(c.GetProperty("publishers").GetInt32() > 1));
        var pubs = most.Select(c => c.GetProperty("publishers").GetInt32()).ToList();
        Assert.Equal(pubs.OrderByDescending(p => p), pubs);

        var limited = front.GetProperty("limitedCoverage").EnumerateArray().ToList();
        Assert.Equal(9, limited.Count);
        Assert.All(limited, c => Assert.Equal(1, c.GetProperty("publishers").GetInt32()));
    }

    [Fact]
    public async Task StoryDetail_InvalidId_Is400_Unknown_Is404()
    {
        var (h, _, _) = await SeedAsync();
        using var client = h.Factory.CreateClient();
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/api/stories/not-a-story")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/api/stories/ABCDEF123456")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/stories/000000000000")).StatusCode);
    }

    [Fact]
    public async Task StoryDetail_ItemUrls_MatchExpected_ForMultiPublisherCluster()
    {
        var (h, exp, _) = await SeedAsync();
        using var client = h.Factory.CreateClient();
        var c = exp.GetProperty("clusters").EnumerateArray().First(x => x.GetProperty("publishers").GetInt32() > 1);
        var id = c.GetProperty("id").GetString()!;
        var detail = await GetJsonAsync(client, $"/api/stories/{id}");

        Assert.Equal(id, detail.GetProperty("id").GetString());
        Assert.Equal(c.GetProperty("publishers").GetInt32(), detail.GetProperty("publishers").GetInt32());
        var urls = detail.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("url").GetString()!).ToList();
        Assert.Equal(c.GetProperty("urls").EnumerateArray().Select(u => u.GetString()!), urls);

        var leans = detail.GetProperty("leans").EnumerateArray().ToList();
        Assert.Equal(6, leans.Count);
        Assert.Equal(new[] { "Left", "Centre-left", "Centre", "Centre-right", "Right", "Unrated" },
            leans.Select(l => l.GetProperty("lean").GetString()));
        Assert.Equal(urls.Count,
            detail.GetProperty("primarySources").GetArrayLength() + detail.GetProperty("otherSources").GetArrayLength());

        var overview = detail.GetProperty("overview");
        Assert.False(overview.GetProperty("enabled").GetBoolean()); // no Anthropic key in tests
        Assert.Equal(JsonValueKind.Null, overview.GetProperty("points").ValueKind);
        Assert.Equal(JsonValueKind.Array, detail.GetProperty("items")[0].GetProperty("history").ValueKind);
    }

    [Fact]
    public async Task Stories_Query_FindsStoryByTitleWord()
    {
        var (h, exp, input) = await SeedAsync();
        using var client = h.Factory.CreateClient();
        var leadId = exp.GetProperty("clusters")[0].GetProperty("id").GetString();
        var leadTitle = TitleOf(input, exp.GetProperty("clusters")[0].GetProperty("urls")[0].GetString()!);
        var word = Regex.Matches(leadTitle, @"\p{L}{5,}").Select(m => m.Value).OrderByDescending(w => w.Length).First();

        var list = Ids((await GetJsonAsync(client, $"/api/stories?q={Uri.EscapeDataString(word)}")).GetProperty("items"));
        Assert.Contains(leadId, list);
        Assert.Equal(leadId, list[0]); // lead cluster is the highest-ranked match
    }

    [Fact]
    public async Task Stories_PercentInQuery_IsLiteral_NotWildcard()
    {
        var (h, exp, input) = await SeedAsync();
        using var client = h.Factory.CreateClient();

        // Exactly the clusters with a literal "%" in some item's title or summary.
        var withPercent = input.EnumerateArray()
            .Where(e => (e[1].GetProperty("title").GetString() + " " + e[1].GetProperty("summary").GetString()).Contains('%'))
            .Select(e => e[0].GetString()!).ToHashSet();
        var expected = exp.GetProperty("clusters").EnumerateArray()
            .Where(c => c.GetProperty("urls").EnumerateArray().Any(u => withPercent.Contains(u.GetString()!)))
            .Select(c => c.GetProperty("id").GetString()!).ToList();

        var list = Ids((await GetJsonAsync(client, "/api/stories?q=%25")).GetProperty("items"));
        Assert.Equal(expected, list);
        Assert.True(list.Count < ClusterIds(exp).Count);
    }

    [Fact]
    public async Task Stories_GeoFilter_ReturnsOnlyStoriesWhoseChainContainsRegion()
    {
        var (h, _, _) = await SeedAsync();
        using var client = h.Factory.CreateClient();
        var list = Ids((await GetJsonAsync(client, "/api/stories?geo=150&limit=100")).GetProperty("items"));
        Assert.NotEmpty(list);

        await h.QueryAsync(async db =>
        {
            var areas = await db.GeoAreas.AsNoTracking().ToDictionaryAsync(g => g.Code);
            var placesByStory = (await db.StoryPlaces.AsNoTracking().Select(p => new { p.StoryId, p.M49Code }).ToListAsync())
                .GroupBy(p => p.StoryId)
                .ToDictionary(g => g.Key, g => g.Select(x => x.M49Code).ToList());
            var inRegion = placesByStory
                .Where(kv => kv.Value.Any(code => ChainHas(areas, code, 150)))
                .Select(kv => kv.Key).ToHashSet();
            Assert.NotEmpty(inRegion);
            Assert.All(list, id => Assert.Contains(id, inRegion));
            Assert.Equal(Math.Min(100, inRegion.Count), list.Count);
            return 0;
        });
    }

    [Fact]
    public async Task Stories_UnknownGeo_Is404()
    {
        var (h, _, _) = await SeedAsync();
        using var client = h.Factory.CreateClient();
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/stories?geo=999999")).StatusCode);
    }

    [Fact]
    public async Task Geo_Tree_HasRegionsWithSortedChildren()
    {
        var (h, _, _) = await SeedAsync();
        using var client = h.Factory.CreateClient();
        var tree = await GetJsonAsync(client, "/api/geo");
        var europe = tree.EnumerateArray().Single(n => n.GetProperty("code").GetInt32() == 150);
        var kids = europe.GetProperty("children").EnumerateArray().ToList();
        Assert.Contains(kids, k => k.GetProperty("code").GetInt32() == 154);
        var names = kids.Select(k => k.GetProperty("name").GetString()!).ToList();
        Assert.Equal(names.OrderBy(n => n, StringComparer.InvariantCulture), names);
    }

    [Fact]
    public async Task GeoArea_UK_ChainStartsWithEurope_EndsWithUk()
    {
        var (h, _, _) = await SeedAsync();
        using var client = h.Factory.CreateClient();
        var area = await GetJsonAsync(client, "/api/geo/826");
        Assert.Equal(826, area.GetProperty("area").GetProperty("code").GetInt32());
        Assert.Equal("826", area.GetProperty("area").GetProperty("m49").GetString());
        Assert.True(area.GetProperty("area").GetProperty("isCountry").GetBoolean());

        var chain = area.GetProperty("chain").EnumerateArray().ToList();
        Assert.Equal(150, chain[0].GetProperty("code").GetInt32());
        Assert.Equal(826, chain[^1].GetProperty("code").GetInt32());
        Assert.Equal(area.GetProperty("area").GetProperty("name").GetString(), chain[^1].GetProperty("name").GetString());

        Assert.Equal(JsonValueKind.Array, area.GetProperty("children").ValueKind);
        Assert.Equal(JsonValueKind.Object, area.GetProperty("front").ValueKind);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/geo/999999")).StatusCode);
    }

    [Fact]
    public async Task GeoArea_Front_OnlyContainsStoriesInsideArea()
    {
        var (h, _, _) = await SeedAsync();
        using var client = h.Factory.CreateClient();
        var front = await GetJsonAsync(client, "/api/geo/150");
        var ids = Ids(front.GetProperty("front").GetProperty("latest"));
        var listed = Ids((await GetJsonAsync(client, "/api/stories?geo=150&limit=100")).GetProperty("items"));
        Assert.All(ids, id => Assert.Contains(id, listed));
    }

    [Fact]
    public async Task Health_ReportsCounts_AndFeedStatus()
    {
        var (h, _, _) = await SeedAsync();
        using var client = h.Factory.CreateClient();
        var response = await client.GetAsync("/api/health");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var health = await response.Content.ReadFromJsonAsync<JsonElement>();

        Assert.True(health.GetProperty("database").GetBoolean());
        Assert.Contains(health.GetProperty("status").GetString(), new[] { "ok", "degraded" });
        var (articles, stories, geo, feeds) = await h.QueryAsync(async db => (
            await db.Articles.CountAsync(), await db.Stories.CountAsync(), await db.GeoAreas.CountAsync(), await db.Feeds.CountAsync()));
        Assert.Equal(articles, health.GetProperty("articles").GetInt32());
        Assert.Equal(stories, health.GetProperty("stories").GetInt32());
        Assert.Equal(geo, health.GetProperty("m49Entries").GetInt32());
        Assert.Equal(feeds, health.GetProperty("feeds").GetArrayLength());
        Assert.True(health.GetProperty("feeds")[0].TryGetProperty("enabled", out _));
    }

    [Fact]
    public async Task SecurityHeaders_ArePresentOnApiResponses()
    {
        var (h, _, _) = await SeedAsync();
        using var client = h.Factory.CreateClient();
        var response = await client.GetAsync("/api/front");
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("default-src 'none'; frame-ancestors 'none'", response.Headers.GetValues("Content-Security-Policy").Single());
        Assert.Equal("no-referrer", response.Headers.GetValues("Referrer-Policy").Single());
    }
}
