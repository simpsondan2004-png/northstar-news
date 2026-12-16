using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Northstar.Api.Data;
using Northstar.Api.Images;
using Northstar.Api.Import;
using Northstar.Api.Ingestion;
using Northstar.Api.Stories;
using Microsoft.Extensions.DependencyInjection;

namespace Northstar.Tests;

[Collection("pg")]
public class IngestionTests(PgFixture pg)
{
    private const string FeedUrl = "https://feed.test/bbc.xml";
    private const string A1 = "https://news.test/a1", A2 = "https://news.test/a2";

    [Fact]
    public async Task TitleChange_CreatesOneRevision_KeepsRetrievedAt_AndRebuildsStory()
    {
        await using var h = await Harness.CreateAsync(pg);
        await h.UseFeedsAsync(("BBC News", FeedUrl));
        h.FeedResponses[FeedUrl] = (HttpStatusCode.OK, Harness.Rss(
            ("Quake hits coastal city", A1, "Sat, 12 Dec 2026 10:00:00 GMT"), ("Budget talks stall", A2, "Sat, 12 Dec 2026 09:00:00 GMT")));
        var first = await h.RunAsync();
        Assert.Equal(1, first.FeedsOk);
        Assert.Equal(2, first.Stories);
        var t0 = h.Time.GetUtcNow();

        h.Time.Advance(TimeSpan.FromMinutes(15));
        h.FeedResponses[FeedUrl] = (HttpStatusCode.OK, Harness.Rss(
            ("Quake hits coastal city hard", A1, "Sat, 12 Dec 2026 10:00:00 GMT"), ("Budget talks stall", A2, "Sat, 12 Dec 2026 09:00:00 GMT")));
        var second = await h.RunAsync();
        Assert.Equal(2, second.Stories);

        await h.QueryAsync(async db =>
        {
            var rev = await db.HeadlineRevisions.Include(r => r.Article).SingleAsync();
            Assert.Equal("Quake hits coastal city", rev.Title);
            Assert.Equal(h.Time.GetUtcNow(), rev.Until);
            Assert.Equal(A1, rev.Article.Url);
            Assert.Equal("Quake hits coastal city hard", rev.Article.Title);
            Assert.Equal(t0, rev.Article.RetrievedAt);
            var story = await db.Stories.Include(s => s.LeadArticle).SingleAsync(s => s.LeadArticle!.Url == A1);
            Assert.Equal("Quake hits coastal city hard", story.LeadArticle!.Title);
            Assert.Equal(2, await db.Articles.CountAsync());
            var feed = await db.Feeds.SingleAsync(f => f.Name == "BBC News");
            Assert.True(feed.LastOk); Assert.Equal(2, feed.LastItems); Assert.Null(feed.LastError);
            return 0;
        });
        // unchanged third run adds no revision
        await h.RunAsync();
        Assert.Equal(1, await h.QueryAsync(db => db.HeadlineRevisions.CountAsync()));
    }

    [Fact]
    public async Task FeedFailure_IsRecorded_AndOtherFeedsStillProcessed()
    {
        await using var h = await Harness.CreateAsync(pg);
        await h.UseFeedsAsync(("BBC News", FeedUrl), ("NPR", "https://feed.test/bad.xml"));
        h.FeedResponses[FeedUrl] = (HttpStatusCode.OK, Harness.Rss(("Quake hits coastal city", A1, "Sat, 12 Dec 2026 10:00:00 GMT")));
        h.FeedResponses["https://feed.test/bad.xml"] = (HttpStatusCode.InternalServerError, "");
        var s = await h.RunAsync();
        Assert.Equal(1, s.FeedsOk); Assert.Equal(1, s.FeedsFailed);
        Assert.Equal(3, h.Feeds.CallsTo("bad.xml"));
        await h.QueryAsync(async db =>
        {
            var bad = await db.Feeds.SingleAsync(f => f.Name == "NPR");
            Assert.False(bad.LastOk); Assert.Equal("HTTP 500", bad.LastError); Assert.NotNull(bad.LastAt);
            Assert.True((await db.Feeds.SingleAsync(f => f.Name == "BBC News")).LastOk);
            Assert.Equal(1, await db.Articles.CountAsync());
            return 0;
        });
    }

    [Fact]
    public async Task OldArticles_ArePruned_WithTheirStories()
    {
        await using var h = await Harness.CreateAsync(pg);
        await h.UseFeedsAsync(("BBC News", FeedUrl));
        h.FeedResponses[FeedUrl] = (HttpStatusCode.OK, Harness.Rss(("Quake hits coastal city", A1, "Sat, 12 Dec 2026 10:00:00 GMT")));
        await h.RunAsync();
        Assert.Equal(1, await h.QueryAsync(db => db.Articles.CountAsync()));

        h.Time.Advance(TimeSpan.FromDays(8));
        h.FeedResponses[FeedUrl] = (HttpStatusCode.OK, Harness.Rss(("Budget talks stall", A2, "Sun, 20 Dec 2026 09:00:00 GMT")));
        var s = await h.RunAsync();
        Assert.Equal(1, s.Stories);
        await h.QueryAsync(async db =>
        {
            Assert.Equal([A2], await db.Articles.Select(a => a.Url).ToListAsync());
            Assert.Equal(1, await db.Stories.CountAsync());
            Assert.Equal(1, await db.StoryArticles.CountAsync());
            return 0;
        });
    }

    [Fact]
    public async Task StoryImage_SurvivesRebuild_WithoutRefetching()
    {
        await using var h = await Harness.CreateAsync(pg);
        await h.UseFeedsAsync(("BBC News", FeedUrl));
        h.FeedResponses[FeedUrl] = (HttpStatusCode.OK, Harness.Rss(("Quake hits coastal city", A1, "Sat, 12 Dec 2026 10:00:00 GMT")));
        await h.RunAsync();
        Assert.Equal(1, h.Wiki.Calls);
        var hash = WikimediaImageService.QueryHash(WikimediaImageService.ImageQuery("Quake hits coastal city"));
        await h.QueryAsync(async db =>
        {
            Assert.Equal(hash, (await db.Stories.SingleAsync()).ImageQueryHash);
            var img = await db.ImageCache.SingleAsync();
            Assert.Equal("Jane Doe", img.Artist); Assert.Equal("CC BY 4.0", img.License);
            Assert.Equal("Example photo.jpg", img.Title);
            Assert.Equal("https://creativecommons.org/licenses/by/4.0", img.LicenseUrl);
            Assert.Contains("gsrsearch=quake+hits+coastal+city", h.Wiki.Urls[0]);
            return 0;
        });

        h.Time.Advance(TimeSpan.FromMinutes(15));
        await h.RunAsync();
        Assert.Equal(1, h.Wiki.Calls);
        Assert.Equal(hash, await h.QueryAsync(async db => (await db.Stories.SingleAsync()).ImageQueryHash));
    }

    [Fact]
    public async Task ImageLookupErrors_AreNotCached_AndNoResultIsCached()
    {
        await using var h = await Harness.CreateAsync(pg);
        await h.UseFeedsAsync(("BBC News", FeedUrl));
        h.FeedResponses[FeedUrl] = (HttpStatusCode.OK, Harness.Rss(("Quake hits coastal city", A1, "Sat, 12 Dec 2026 10:00:00 GMT")));
        var fail = true;
        var wiki = new StubHandler(_ => Task.FromResult(fail
            ? new HttpResponseMessage(HttpStatusCode.InternalServerError)
            : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"query":{"pages":[]}}""") }));
        // exercise the service directly with its own stub
        using var scope = h.Factory.Services.CreateScope();
        using var client = new HttpClient(wiki);
        var svc = new WikimediaImageService(client, h.Time, new WikimediaThrottle(h.Time),
            new WikimediaOptions { RequestDelayMs = 0, IsDevelopment = true, SearchEnabled = true }, Microsoft.Extensions.Logging.Abstractions.NullLogger<WikimediaImageService>.Instance);
        var db = scope.ServiceProvider.GetRequiredService<NorthstarDbContext>();
        await h.RunAsync(); // story exists (real stub image), then wipe cache to test the service in isolation
        await db.Stories.ExecuteUpdateAsync(u => u.SetProperty(s => s.ImageQueryHash, (string?)null));
        await db.ImageCache.ExecuteDeleteAsync();

        Assert.Equal(0, await svc.EnrichAsync(db, default));
        Assert.Equal(0, await db.ImageCache.CountAsync());
        fail = false;
        Assert.Equal(0, await svc.EnrichAsync(db, default));
        var row = await db.ImageCache.SingleAsync();
        Assert.Null(row.Url); Assert.False(row.Failed);
        var calls = wiki.Calls;
        Assert.Equal(0, await svc.EnrichAsync(db, default));
        Assert.Equal(calls, wiki.Calls);
    }

    [Fact]
    public async Task ConcurrentRuns_OnlyOneProceeds()
    {
        await using var h = await Harness.CreateAsync(pg);
        await h.UseFeedsAsync(("BBC News", FeedUrl));
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        h.FeedOverride = async _ =>
        {
            entered.TrySetResult();
            await release.Task;
            return new HttpResponseMessage(HttpStatusCode.OK)
            { Content = new StringContent(Harness.Rss(("Quake hits coastal city", A1, "Sat, 12 Dec 2026 10:00:00 GMT"))) };
        };
        var run1 = Task.Run(h.RunAsync);
        IngestSummary r1;
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(30));
            var run2 = await h.RunAsync();
            Assert.True(run2.Skipped);
        }
        finally { release.TrySetResult(); }
        r1 = await run1;
        Assert.False(r1.Skipped);
        Assert.Equal(1, r1.Stories);
        Assert.False((await h.RunAsync()).Skipped); // lock released afterwards
    }

    [Fact]
    public async Task Import_ThenCluster_MatchesJsParity_InStoryAndItemOrder()
    {
        var fx = Path.Combine(AppContext.BaseDirectory, "Fixtures");
        var expected = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(fx, "parity-expected.json"))).RootElement;
        await using var h = await Harness.CreateAsync(pg, DateTimeOffset.FromUnixTimeMilliseconds(expected.GetProperty("now").GetInt64()));
        var input = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(fx, "parity-input.json"))).RootElement;

        var firstCluster = expected.GetProperty("clusters")[0];
        var leadUrl = firstCluster.GetProperty("urls")[0].GetString()!;
        var leadTitle = input.EnumerateArray().First(e => e[0].GetString() == leadUrl)[1].GetProperty("title").GetString()!;
        var hash = WikimediaImageService.QueryHash(WikimediaImageService.ImageQuery(leadTitle));
        var nowMs = expected.GetProperty("now").GetInt64();
        var imagesPath = Path.Combine(Path.GetTempPath(), $"ns-images-{Guid.NewGuid():N}.json");
        await File.WriteAllTextAsync(imagesPath, JsonSerializer.Serialize(new Dictionary<string, object>
        {
            [hash] = new { at = nowMs - 86_400_000, image = new { url = "https://upload.wikimedia.org/a.jpg", source = "https://commons.wikimedia.org/wiki/File:a.jpg", title = "a", artist = "x", license = "CC0", licenseUrl = "" } },
            [new string('a', 64)] = new { at = nowMs, image = (object?)null, failed = true },
        }));

        using (var scope = h.Factory.Services.CreateScope())
        {
            var imp = scope.ServiceProvider.GetRequiredService<JsonImporter>();
            Assert.Equal(input.GetArrayLength(), await imp.ImportArticlesAsync(Path.Combine(fx, "parity-input.json"), default));
            Assert.Equal(2, await imp.ImportImagesAsync(imagesPath, default));
            // idempotent
            Assert.Equal(0, await imp.ImportArticlesAsync(Path.Combine(fx, "parity-input.json"), default));
            Assert.Equal(0, await imp.ImportImagesAsync(imagesPath, default));
            await scope.ServiceProvider.GetRequiredService<StoryRebuilder>().RebuildAsync(default);
        }
        File.Delete(imagesPath);

        var exp = expected.GetProperty("clusters").EnumerateArray().ToList();
        await h.QueryAsync(async db =>
        {
            var ids = await db.Database.SqlQueryRaw<string>("SELECT id AS \"Value\" FROM stories ORDER BY rank").ToListAsync();
            var expIds = exp.Select(c => c.GetProperty("id").GetString()!).ToList();
            Assert.Equal(expIds, ids);

            var items = (await db.Database.SqlQueryRaw<string>(
                "SELECT sa.story_id || ' ' || a.url AS \"Value\" FROM story_articles sa JOIN articles a ON a.id = sa.article_id ORDER BY sa.story_id, sa.position").ToListAsync())
                .Select(x => x.Split(' ', 2)).GroupBy(x => x[0]).ToDictionary(g => g.Key, g => g.Select(x => x[1]).ToList());
            foreach (var c in exp)
                Assert.Equal(c.GetProperty("urls").EnumerateArray().Select(u => u.GetString()!), items[c.GetProperty("id").GetString()!]);

            var lead = await db.Stories.Include(s => s.LeadArticle).SingleAsync(s => s.Id == firstCluster.GetProperty("id").GetString());
            Assert.Equal(leadUrl, lead.LeadArticle!.Url);
            Assert.Equal(hash, lead.ImageQueryHash); // fresh imported image cache entry is linked by the cluster pass
            Assert.Equal(firstCluster.GetProperty("publishers").GetInt32(), lead.PublisherCount);
            return 0;
        });
    }

    [Theory]
    [InlineData("Trump’s cyber chief pick bought Oracle shares before announcing $7bn deal", "trump cyber chief pick bought oracle shares announcing 7bn")]
    [InlineData("LIVE: Israel says it struck Gaza — latest updates", "israel struck gaza")]
    [InlineData("  The  and  of  ", "")]
    [InlineData("Élysée: Macron déclare l'état d'urgence à Paris, après les émeutes de 2026 dans toutes les villes de France", "élysée macron déclare état urgence paris après les émeutes")]
    [InlineData("One two three four five six seven eight nine ten eleven", "one two three four five six seven eight nine")]
    [InlineData("Ünïcödé Straße 北京 市长 访问", "ünïcödé straße")]
    public void ImageQuery_MatchesJs(string title, string expected) =>
        Assert.Equal(expected, WikimediaImageService.ImageQuery(title));

    [Fact]
    public void QueryHash_IsSha256Hex() =>
        Assert.Equal("9f86d081884c7d659a2feaa0c55ad015a3bf4f1b2b0b822cd15d6c15b0f00a08", WikimediaImageService.QueryHash("test"));

    [Fact]
    public async Task FeedFetcher_RejectsOversizedBodies_AndRetries()
    {
        var calls = 0;
        var handler = new StubHandler(_ =>
        {
            calls++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(new string('x', 2000)) });
        });
        using var client = new HttpClient(handler);
        var f = new FeedFetcher(client, new FeedFetcherOptions { RetryBaseDelay = TimeSpan.Zero, MaxBodyBytes = 1000 },
            Microsoft.Extensions.Logging.Abstractions.NullLogger<FeedFetcher>.Instance);
        var r = await f.FetchAsync("https://x.test/f", default);
        Assert.False(r.Ok);
        Assert.Equal("response too large", r.Error);
        Assert.Equal(3, calls);
    }
}
