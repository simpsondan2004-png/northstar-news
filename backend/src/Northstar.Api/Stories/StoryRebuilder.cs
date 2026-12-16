using Microsoft.EntityFrameworkCore;
using Northstar.Api.Data;
using Northstar.Api.Geo;
using Northstar.Api.Images;

namespace Northstar.Api.Stories;

/// <summary>Builds and caches the PlaceMatcher; geo data is static after seeding.</summary>
public sealed class PlaceMatcherCache
{
    private PlaceMatcher? _matcher;

    public async Task<PlaceMatcher> GetAsync(NorthstarDbContext db, CancellationToken ct)
    {
        if (_matcher is { } m) return m;
        // load_order is required: the matcher's stable sort depends on CSV order.
        var areas = await db.GeoAreas.AsNoTracking().OrderBy(g => g.LoadOrder)
            .Select(g => new PlaceArea(g.Code, g.Name, g.ParentCode, g.IsCountry, g.Aliases)).ToListAsync(ct);
        var built = new PlaceMatcher(areas);
        if (areas.Count > 0) _matcher = built;
        return built;
    }
}

/// <summary>Clusters all articles (first-seen order) and atomically replaces stories, story_articles and story_places.</summary>
public sealed class StoryRebuilder(NorthstarDbContext db, PlaceMatcherCache matchers, WikimediaOptions wiki, TimeProvider time, ILogger<StoryRebuilder> log)
{
    public async Task<int> RebuildAsync(CancellationToken ct)
    {
        var now = time.GetUtcNow().ToUniversalTime();
        var rows = await db.Articles.AsNoTracking().OrderBy(a => a.Id)
            .Select(a => new { a.Id, a.Url, a.Title, a.Summary, Publisher = a.Feed.Name, a.PublishedAt, a.RetrievedAt })
            .ToListAsync(ct);
        var ids = rows.ToDictionary(r => r.Url, r => r.Id, StringComparer.Ordinal);
        var matcher = await matchers.GetAsync(db, ct);
        var result = Clusterer.Build(
            rows.Select(r => new ClusterArticle(r.Url, r.Title, r.Summary, r.Publisher, r.PublishedAt, r.RetrievedAt)), now, matcher);

        var cutoff = now - WikimediaImageService.Ttl;
        var freshImages = (await db.ImageCache.AsNoTracking()
            .Where(i => i.FetchedAt > cutoff && !i.Failed && i.Url != null).Select(i => i.QueryHash).ToListAsync(ct)).ToHashSet();

        db.ChangeTracker.Clear();
        await using var tx = await db.Database.BeginTransactionAsync(ct);

        await db.StoryPlaces.ExecuteDeleteAsync(ct);
        await db.StoryArticles.ExecuteDeleteAsync(ct);
        await db.Stories.ExecuteDeleteAsync(ct);

        var pruned = result.PrunedUrls.ToList();
        foreach (var chunk in pruned.Chunk(1000))
        {
            var urls = chunk;
            await db.Articles.Where(a => urls.Contains(a.Url)).ExecuteDeleteAsync(ct); // revisions cascade
        }

        var rank = 0;
        foreach (var c in result.Clusters)
        {
            var q = WikimediaImageService.ImageQuery(c.Items[0].Title);
            var hash = q.Length > 0 ? WikimediaImageService.QueryHash(q) : null;
            var story = new Story
            {
                Id = c.Id, FirstAt = c.First.ToUniversalTime(), LastAt = c.Last.ToUniversalTime(), PublisherCount = c.PublisherCount,
                Rank = rank++, LeadArticleId = ids[c.Items[0].Url],
                ImageQueryHash = wiki.SearchEnabled && hash is not null && freshImages.Contains(hash) ? hash : null,
            };
            for (var i = 0; i < c.Items.Count; i++)
                story.Articles.Add(new StoryArticle { ArticleId = ids[c.Items[i].Url], Position = i });
            for (var i = 0; i < c.Places.Count; i++)
                story.Places.Add(new StoryPlace { M49Code = c.Places[i].Code, Confidence = c.Places[i].Confidence, Position = i });
            db.Stories.Add(story);
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        db.ChangeTracker.Clear();
        log.LogInformation("Rebuilt {Stories} stories from {Articles} articles ({Pruned} pruned)", result.Clusters.Count, rows.Count - pruned.Count, pruned.Count);
        return result.Clusters.Count;
    }
}
