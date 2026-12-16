using Microsoft.EntityFrameworkCore;
using Northstar.Api.Data;
using Northstar.Api.Images;
using Northstar.Api.Stories;

namespace Northstar.Api.Ingestion;

public sealed record IngestSummary(bool Skipped, int FeedsOk, int FeedsFailed, int Articles, int Stories, TimeSpan Duration);

/// <summary>One full ingest cycle: fetch feeds, upsert articles, rebuild stories, prune caches, fetch images.</summary>
public sealed class IngestionRunner(
    NorthstarDbContext db, FeedFetcher fetcher, StoryRebuilder rebuilder, WikimediaImageService images,
    TimeProvider time, ILogger<IngestionRunner> log)
{
    public async Task<IngestSummary> RunAsync(CancellationToken ct)
    {
        var started = time.GetTimestamp();

        await using var lease = await IngestLock.TryAcquireAsync(db.Database.GetConnectionString()!, ct);
        if (lease is null)
        {
            log.LogInformation("Ingest skipped: another instance holds the advisory lock");
            return new IngestSummary(true, 0, 0, 0, 0, time.GetElapsedTime(started));
        }

        var (ok, failed, articleCount) = await FetchAndUpsertAsync(ct);
        var stories = await rebuilder.RebuildAsync(ct);

        var now = time.GetUtcNow().ToUniversalTime();
        var overviewCutoff = now.AddDays(-8);
        var callCutoff = now.AddHours(-1);
        await db.AiOverviews.Where(o => o.CreatedAt < overviewCutoff).ExecuteDeleteAsync(ct);
        await db.AiCalls.Where(c => c.At < callCutoff).ExecuteDeleteAsync(ct);

        var linked = await images.EnrichAsync(db, ct);
        var total = await db.Articles.CountAsync(ct);
        var elapsed = time.GetElapsedTime(started);
        log.LogInformation(
            "Ingest done: feeds ok={Ok} failed={Failed}, {Fetched} items fetched, {Articles} articles, {Stories} stories, {Images} images linked, {Ms} ms",
            ok, failed, articleCount, total, stories, linked, (long)elapsed.TotalMilliseconds);
        return new IngestSummary(false, ok, failed, total, stories, elapsed);
    }

    private async Task<(int Ok, int Failed, int Items)> FetchAndUpsertAsync(CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        var feeds = await db.Feeds.Where(f => f.Enabled).OrderBy(f => f.Id).ToListAsync(ct);
        var results = await Task.WhenAll(feeds.Select(f => fetcher.FetchAsync(f.Url, ct)));
        var now = time.GetUtcNow().ToUniversalTime();

        var urls = results.Where(r => r.Ok).SelectMany(r => r.Items!).Select(i => i.Url).Distinct(StringComparer.Ordinal).ToList();
        var existing = new Dictionary<string, Article>(StringComparer.Ordinal);
        foreach (var chunk in urls.Chunk(2000))
        {
            var part = chunk;
            foreach (var a in await db.Articles.Where(a => part.Contains(a.Url)).ToListAsync(ct)) existing[a.Url] = a;
        }

        int ok = 0, failed = 0, items = 0;
        for (var i = 0; i < feeds.Count; i++)
        {
            var feed = feeds[i]; var r = results[i];
            feed.LastAt = now;
            if (!r.Ok)
            {
                failed++; feed.LastOk = false; feed.LastError = r.Error; feed.LastItems = null;
                log.LogWarning("Feed failed: {Feed}: {Error}", feed.Name, r.Error);
                continue;
            }
            ok++; feed.LastOk = true; feed.LastError = null; feed.LastItems = r.Items!.Count;
            items += r.Items.Count;
            foreach (var it in r.Items)
            {
                if (!existing.TryGetValue(it.Url, out var a))
                {
                    existing[it.Url] = a = new Article { Url = it.Url, Title = it.Title, RetrievedAt = now };
                    db.Articles.Add(a);
                }
                else if (a.Title != it.Title)
                {
                    db.HeadlineRevisions.Add(new HeadlineRevision { Article = a, Title = a.Title, Until = now });
                    a.Title = it.Title;
                }
                a.Summary = it.Summary;
                a.PublishedAt = it.Published?.ToUniversalTime();
                a.Wire = it.Wire;
                if (it.Image is { } img) { a.ImageUrl = img.Url; a.ImageAlt = img.Alt; a.ImageCredit = img.Credit; } // none: keep the stored one
                a.FeedId = feed.Id;
            }
        }
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();
        return (ok, failed, items);
    }
}
