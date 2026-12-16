using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Northstar.Api.Data;
using Northstar.Api.Images;
using Northstar.Api.Import;
using Northstar.Api.Ingestion;

namespace Northstar.Tests;

[Collection("pg")]
public class IngestionHardeningTests(PgFixture pg)
{
    private const string FeedUrl = "https://feed.test/a.xml", FeedUrl2 = "https://feed.test/b.xml";
    private const string Date = "Sat, 12 Dec 2026 10:00:00 GMT";

    private sealed class EndlessStream(int length) : Stream
    {
        private int _left = length;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count)
        {
            var n = Math.Min(count, _left);
            Array.Fill(buffer, (byte)'x', offset, n);
            _left -= n;
            return n;
        }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Fact]
    public async Task DuplicateUrl_WithinAndAcrossFeeds_YieldsOneArticle()
    {
        await using var h = await Harness.CreateAsync(pg);
        await h.UseFeedsAsync(("BBC News", FeedUrl), ("NPR", FeedUrl2));
        const string u = "https://news.test/dup";
        h.FeedResponses[FeedUrl] = (HttpStatusCode.OK, Harness.Rss(("Quake hits coastal city", u, Date), ("Quake hits coastal city", u, Date)));
        h.FeedResponses[FeedUrl2] = (HttpStatusCode.OK, Harness.Rss(("Quake hits coastal city", u, Date)));
        var s = await h.RunAsync();
        Assert.Equal(2, s.FeedsOk);
        Assert.Equal(1, await h.QueryAsync(db => db.Articles.CountAsync()));
    }

    [Fact]
    public async Task FeedFetcher_BodyCap_AppliesToNonSeekableStreamWithoutContentLength()
    {
        using var client = new HttpClient(new StubHandler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            { Content = new StreamContent(new EndlessStream(50_000)) })));
        var f = new FeedFetcher(client, new FeedFetcherOptions { RetryBaseDelay = TimeSpan.Zero, MaxBodyBytes = 1000, MaxAttempts = 1 },
            NullLogger<FeedFetcher>.Instance);
        var r = await f.FetchAsync("https://x.test/f", default);
        Assert.False(r.Ok);
        Assert.Equal("response too large", r.Error);
    }

    [Fact]
    public async Task TiedStories_KeepRankOrder_AfterEnrichment()
    {
        await using var h = await Harness.CreateAsync(pg);
        await h.UseFeedsAsync(("BBC News", FeedUrl));
        h.FeedResponses[FeedUrl] = (HttpStatusCode.OK, Harness.Rss(
            ("Quake hits coastal city", "https://news.test/1", Date), ("Budget talks stall", "https://news.test/2", Date),
            ("Election results delayed", "https://news.test/3", Date), ("Flood warning issued", "https://news.test/4", Date)));
        h.WikiOverride = _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError)); // rebuild without images
        await h.RunAsync();
        Task<List<string>> Order() => h.QueryAsync(db => db.Database.SqlQueryRaw<string>("SELECT id AS \"Value\" FROM stories ORDER BY rank").ToListAsync());
        var before = await Order();
        Assert.Equal(4, before.Count);
        Assert.Equal(Enumerable.Range(0, 4), await h.QueryAsync(db => db.Stories.OrderBy(s => s.Rank).Select(s => s.Rank).ToListAsync()));

        h.WikiOverride = null; // enrich now succeeds and sets images
        await h.RunAsync();
        Assert.True(await h.QueryAsync(db => db.Stories.AllAsync(s => s.ImageQueryHash != null)));
        Assert.Equal(before, await Order());
    }

    [Fact]
    public async Task Wikimedia429_AbortsBatch_SetsThrottle_AndResumesAfterRetryAfter()
    {
        await using var h = await Harness.CreateAsync(pg);
        await h.UseFeedsAsync(("BBC News", FeedUrl));
        h.FeedResponses[FeedUrl] = (HttpStatusCode.OK, Harness.Rss(
            ("Quake hits coastal city", "https://news.test/1", Date), ("Budget talks stall", "https://news.test/2", Date),
            ("Election results delayed", "https://news.test/3", Date)));
        h.WikiOverride = _ =>
        {
            var r = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            r.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(60));
            return Task.FromResult(r);
        };
        await h.RunAsync();
        Assert.Equal(1, h.Wiki.Calls); // batch aborted after the first 429
        var throttle = h.Factory.Services.GetRequiredService<WikimediaThrottle>();
        Assert.True(throttle.IsBackedOff);
        Assert.Equal(0, await h.QueryAsync(db => db.ImageCache.CountAsync())); // failures are never cached

        await h.RunAsync();
        Assert.Equal(1, h.Wiki.Calls); // still backed off: no HTTP call

        h.WikiOverride = null;
        h.Time.Advance(TimeSpan.FromSeconds(61));
        Assert.False(throttle.IsBackedOff);
        await h.RunAsync();
        Assert.True(h.Wiki.Calls > 1);
        Assert.Equal(3, await h.QueryAsync(db => db.Stories.CountAsync(s => s.ImageQueryHash != null)));
    }

    [Fact]
    public async Task Import_SkipsInvalidEntries_AndMalformedJsonExitsWithOne()
    {
        await using var h = await Harness.CreateAsync(pg);
        var dir = Directory.CreateTempSubdirectory("ns-import-").FullName;
        try
        {
            var articles = Path.Combine(dir, "a.json");
            await File.WriteAllTextAsync(articles, """
                [["https://ok.test/1",{"url":"https://ok.test/1","title":"Good one","publisher":"P","summary":"s","retrieved":1}],
                 5, ["x"], [1,{"title":"t"}], ["https://ok.test/2",{"title":""}], ["ftp://bad.test/3",{"title":"t"}],
                 ["https://ok.test/4", 7], ["https://ok.test/5", {"title":"   "}]]
                """);
            var images = Path.Combine(dir, "i.json");
            await File.WriteAllTextAsync(images, $$"""{"not-a-hash":{"at":1},"{{new string('b', 64)}}":{"at":1,"failed":true},"{{new string('c', 64)}}":5}""");
            using (var scope = h.Factory.Services.CreateScope())
            {
                var imp = scope.ServiceProvider.GetRequiredService<JsonImporter>();
                Assert.Equal(1, await imp.ImportArticlesAsync(articles, default));
                Assert.Equal(1, await imp.ImportImagesAsync(images, default));
            }

            var bad = Path.Combine(dir, "bad.json");
            await File.WriteAllTextAsync(bad, "{ not json");
            Assert.Equal(1, await ImportCommand.RunAsync(h.Factory.Services, ["import", "--articles", bad]));
            await File.WriteAllTextAsync(bad, "{}"); // wrong shape
            Assert.Equal(1, await ImportCommand.RunAsync(h.Factory.Services, ["import", "--articles", bad]));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task Import_WhileIngestLockHeld_ExitsWithOne()
    {
        await using var h = await Harness.CreateAsync(pg);
        var dir = Directory.CreateTempSubdirectory("ns-import-").FullName;
        try
        {
            var path = Path.Combine(dir, "a.json");
            await File.WriteAllTextAsync(path, "[]");
            await using (var held = await IngestLock.TryAcquireAsync(h.ConnectionString, default))
            {
                Assert.NotNull(held);
                Assert.Equal(1, await ImportCommand.RunAsync(h.Factory.Services, ["import", "--articles", path]));
            }
            Assert.Equal(0, await ImportCommand.RunAsync(h.Factory.Services, ["import", "--articles", path]));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task Import_SkipsImagesWithNonHttpsUrlOrSource()
    {
        await using var h = await Harness.CreateAsync(pg);
        var path = Path.Combine(Path.GetTempPath(), $"ns-img-{Guid.NewGuid():N}.json");
        try
        {
            await File.WriteAllTextAsync(path, $$$$"""
                {"{{{{new string('a', 64)}}}}":{"at":1,"image":{"url":"http://x.test/a.jpg","source":"https://x.test/s","title":"t","artist":"a","license":"CC0"}},
                 "{{{{new string('b', 64)}}}}":{"at":1,"image":{"url":"https://x.test/b.jpg","source":"javascript:alert(1)","title":"t","artist":"a","license":"CC0"}},
                 "{{{{new string('c', 64)}}}}":{"at":1,"image":{"url":"https://x.test/c.jpg","source":"https://x.test/s","title":"t","artist":"a","license":"CC0"}}}
                """);
            using var scope = h.Factory.Services.CreateScope();
            var imp = scope.ServiceProvider.GetRequiredService<Northstar.Api.Import.JsonImporter>();
            Assert.Equal(1, await imp.ImportImagesAsync(path, default));
            Assert.Equal(new string('c', 64), (await h.QueryAsync(db => db.ImageCache.SingleAsync())).QueryHash);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task Wikimedia_RejectsNonHttpsDescriptionUrl()
    {
        await using var h = await Harness.CreateAsync(pg);
        const string json = """{"query":{"pages":[{"title":"File:X.jpg","imageinfo":[{"thumburl":"https://upload.wikimedia.org/x.jpg","descriptionurl":"http://commons.wikimedia.org/wiki/File:X.jpg","extmetadata":{}}]}]}}""";
        var wiki = new StubHandler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) }));
        using var client = new HttpClient(wiki);
        var svc = new Northstar.Api.Images.WikimediaImageService(client, h.Time, new Northstar.Api.Images.WikimediaThrottle(h.Time),
            new Northstar.Api.Images.WikimediaOptions { RequestDelayMs = 0, IsDevelopment = true, SearchEnabled = true },
            Microsoft.Extensions.Logging.Abstractions.NullLogger<Northstar.Api.Images.WikimediaImageService>.Instance);
        await h.UseFeedsAsync(("BBC News", "https://feed.test/bbc.xml"));
        h.FeedResponses["https://feed.test/bbc.xml"] = (HttpStatusCode.OK, Harness.Rss(("Quake hits coastal city", "https://news.test/a1", "Sat, 12 Dec 2026 10:00:00 GMT")));
        await h.RunAsync();
        using var scope = h.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<NorthstarDbContext>();
        await db.Stories.ExecuteUpdateAsync(u => u.SetProperty(s => s.ImageQueryHash, (string?)null));
        await db.ImageCache.ExecuteDeleteAsync();
        await svc.EnrichAsync(db, default);
        Assert.True(wiki.Calls > 0);
        Assert.All(await db.ImageCache.ToListAsync(), r => Assert.Null(r.Url));
    }
}
