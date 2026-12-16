using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Northstar.Api.Data;
using Northstar.Api.Images;

namespace Northstar.Tests;

[Collection("pg")]
public class ArticleImageTests(PgFixture pg)
{
    private const string Feed1 = "https://feed.test/bbc.xml", Feed2 = "https://feed.test/npr.xml";
    private const string A1 = "https://news.test/a1", A2 = "https://news.test/a2";
    private const string Title = "Quake hits coastal city", Date = "Sat, 12 Dec 2026 10:00:00 GMT";
    private const string Img1 = "https://img.test/one.jpg", Img2 = "https://img.test/two.jpg";

    private static string Rss(string url, string? img, string? credit = null) =>
        "<?xml version=\"1.0\"?><rss version=\"2.0\" xmlns:media=\"http://search.yahoo.com/mrss/\"><channel><title>t</title><item>" +
        $"<title>{Title}</title><link>{url}</link><description>Summary</description><pubDate>{Date}</pubDate>" +
        (img is null ? "" : $"<media:content url=\"{img}\" width=\"700\"><media:credit>Photo: {credit}</media:credit></media:content>") +
        "</item></channel></rss>";

    private static async Task<JsonElement> GetAsync(Harness h, string url) =>
        await h.Factory.CreateClient().GetFromJsonAsync<JsonElement>(url);

    [Fact]
    public async Task Ingest_StoresImage_AndCardAndDetailAgree()
    {
        await using var h = await Harness.CreateAsync(pg);
        await h.UseFeedsAsync(("BBC News", Feed1));
        h.FeedResponses[Feed1] = (HttpStatusCode.OK, Rss(A1, Img1, "Jo Bloggs"));
        await h.RunAsync();
        var a = await h.QueryAsync(db => db.Articles.SingleAsync());
        Assert.Equal(Img1, a.ImageUrl); Assert.Equal("Jo Bloggs", a.ImageCredit); Assert.Null(a.ImageAlt);

        var card = (await GetAsync(h, "/api/stories")).GetProperty("items")[0];
        var detail = await GetAsync(h, "/api/stories/" + card.GetProperty("id").GetString());
        var ci = card.GetProperty("image");
        Assert.Equal(Img1, ci.GetProperty("url").GetString());
        Assert.Equal(A1, ci.GetProperty("source").GetString());
        Assert.Equal("Jo Bloggs", ci.GetProperty("artist").GetString());
        Assert.Equal("BBC News", ci.GetProperty("publisher").GetString());
        Assert.Equal(JsonValueKind.Null, ci.GetProperty("license").ValueKind);
        Assert.Equal(ci.GetRawText(), detail.GetProperty("image").GetRawText());
        Assert.Equal(0, h.Wiki.Calls);
    }

    [Fact]
    public async Task ReIngest_WithoutImage_KeepsStoredOne_AndImagelessArticleGainsOne()
    {
        await using var h = await Harness.CreateAsync(pg);
        await h.UseFeedsAsync(("BBC News", Feed1));
        h.FeedResponses[Feed1] = (HttpStatusCode.OK, Rss(A1, Img1, "Jo"));
        await h.RunAsync();
        h.FeedResponses[Feed1] = (HttpStatusCode.OK, Rss(A1, null));
        await h.RunAsync();
        var a = await h.QueryAsync(db => db.Articles.SingleAsync());
        Assert.Equal(Img1, a.ImageUrl); Assert.Equal("Jo", a.ImageCredit);

        h.FeedResponses[Feed1] = (HttpStatusCode.OK, Rss(A1, Img2, "Al"));
        await h.RunAsync();
        a = await h.QueryAsync(db => db.Articles.SingleAsync());
        Assert.Equal(Img2, a.ImageUrl); Assert.Equal("Al", a.ImageCredit);

        // an article stored before the feature (no image) gets one on the next ingest
        await h.QueryAsync(db => db.Articles.ExecuteUpdateAsync(s => s.SetProperty(x => x.ImageUrl, (string?)null).SetProperty(x => x.ImageCredit, (string?)null)));
        await h.RunAsync();
        Assert.Equal(Img2, (await h.QueryAsync(db => db.Articles.SingleAsync())).ImageUrl);
    }

    [Fact]
    public async Task Story_WhoseLeadHasNoImage_UsesNextArticlesImage_WithItsUrlAndPublisher()
    {
        await using var h = await Harness.CreateAsync(pg);
        await h.UseFeedsAsync(("BBC News", Feed1), ("NPR", Feed2));
        h.FeedResponses[Feed1] = (HttpStatusCode.OK, Rss(A1, Img1, "One"));
        h.FeedResponses[Feed2] = (HttpStatusCode.OK, Rss(A2, Img2, "Two"));
        await h.RunAsync();
        var (leadUrl, otherUrl, otherImg, otherPub) = await h.QueryAsync(async db =>
        {
            var rows = await db.StoryArticles.OrderBy(sa => sa.Position).Select(sa => new { sa.Article.Url, sa.Article.ImageUrl, Pub = sa.Article.Feed.Name }).ToListAsync();
            Assert.Equal(2, rows.Count);
            return (rows[0].Url, rows[1].Url, rows[1].ImageUrl, rows[1].Pub);
        });
        await h.QueryAsync(db => db.Articles.Where(a => a.Url == leadUrl).ExecuteUpdateAsync(s => s.SetProperty(x => x.ImageUrl, (string?)null)));

        var card = (await GetAsync(h, "/api/stories")).GetProperty("items")[0];
        var image = card.GetProperty("image");
        Assert.Equal(otherImg, image.GetProperty("url").GetString());
        Assert.Equal(otherUrl, image.GetProperty("source").GetString());
        Assert.Equal(otherPub, image.GetProperty("publisher").GetString());
        var detail = await GetAsync(h, "/api/stories/" + card.GetProperty("id").GetString());
        Assert.Equal(image.GetRawText(), detail.GetProperty("image").GetRawText());
    }

    [Fact]
    public async Task SearchDisabled_MakesNoWikimediaRequests_AndLinksNoCachedImage()
    {
        await using var h = await Harness.CreateAsync(pg, wikiSearch: false);
        await h.UseFeedsAsync(("BBC News", Feed1));
        var hash = WikimediaImageService.QueryHash(WikimediaImageService.ImageQuery(Title));
        await h.QueryAsync(async db =>
        {
            db.ImageCache.Add(new ImageCacheEntry { QueryHash = hash, FetchedAt = h.Time.GetUtcNow(), Url = "https://upload.wikimedia.org/old.jpg", Source = "https://commons.wikimedia.org/x" });
            await db.SaveChangesAsync();
            return 0;
        });
        h.FeedResponses[Feed1] = (HttpStatusCode.OK, Rss(A1, null));
        await h.RunAsync();
        Assert.Equal(0, h.Wiki.Calls);
        Assert.Null((await h.QueryAsync(db => db.Stories.SingleAsync())).ImageQueryHash);
        var card = (await GetAsync(h, "/api/stories")).GetProperty("items")[0];
        Assert.Equal(JsonValueKind.Null, card.GetProperty("image").ValueKind);
    }

    [Fact]
    public async Task SearchEnabled_SkipsStoriesThatHaveFeedImage_ButSearchesTheRest()
    {
        await using var h = await Harness.CreateAsync(pg);
        await h.UseFeedsAsync(("BBC News", Feed1));
        h.FeedResponses[Feed1] = (HttpStatusCode.OK, Rss(A1, Img1, "x"));
        await h.RunAsync();
        Assert.Equal(0, h.Wiki.Calls);
        h.FeedResponses[Feed1] = (HttpStatusCode.OK, Rss(A1, null));
        await h.QueryAsync(db => db.Articles.ExecuteUpdateAsync(s => s.SetProperty(x => x.ImageUrl, (string?)null)));
        await h.RunAsync();
        Assert.Equal(1, h.Wiki.Calls);
    }
}
