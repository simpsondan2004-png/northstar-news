using Microsoft.EntityFrameworkCore;
using Northstar.Api.Ai;
using Northstar.Api.Data;
using Northstar.Api.Endpoints;
using Northstar.Api.Geo;

namespace Northstar.Api.Stories;

/// <summary>
/// Read side of the JSON API. Every public method that issues more than one statement runs inside
/// ReadSnapshot.RunAsync (REPEATABLE READ), so it sees one consistent set of stories.
/// </summary>
public sealed class StoryQueries(NorthstarDbContext db, GeoCache geo, OverviewService overview)
{
    public const int MaxQueryLength = 100;
    public static readonly LeanBucket[] LeanOrder = Enum.GetValues<LeanBucket>();
    private const string LikeEscape = "\\";

    public Task<FrontDto> FrontAsync(CancellationToken ct) =>
        ReadSnapshot.RunAsync(db, () => FrontCoreAsync(null, ct), ct);

    /// <summary>Live lead title of the story, or null if it no longer exists.</summary>
    public Task<string?> LeadTitleAsync(string id, CancellationToken ct) =>
        db.Stories.AsNoTracking().Where(s => s.Id == id).Select(s => s.LeadArticle!.Title).FirstOrDefaultAsync(ct);

    /// <summary>The user's saved stories, newest saved first, joined to live cards inside one snapshot.</summary>
    public Task<List<SavedStoryDto>> SavedAsync(string userId, CancellationToken ct) =>
        ReadSnapshot.RunAsync(db, async () =>
        {
            var saved = await db.SavedStories.AsNoTracking().Where(s => s.UserId == userId)
                .OrderByDescending(s => s.SavedAt).ThenBy(s => s.StoryId).ToListAsync(ct);
            var cards = await LoadCardsAsync(saved.Select(s => s.StoryId).ToList(), ct);
            return saved.Select(s => cards.TryGetValue(s.StoryId, out var c)
                ? new SavedStoryDto(s.StoryId, string.IsNullOrEmpty(c.Title) ? s.TitleAtSave : c.Title, s.SavedAt, true, c)
                : new SavedStoryDto(s.StoryId, s.TitleAtSave, s.SavedAt, false, null)).ToList();
        }, ct);

    /// <summary>Stories located in any area at or below one of the user's followed places, in rank order.</summary>
    public Task<StoryListDto> FollowedFeedAsync(string userId, int limit, CancellationToken ct) =>
        ReadSnapshot.RunAsync(db, async () =>
        {
            var followed = await db.FollowedPlaces.AsNoTracking().Where(f => f.UserId == userId)
                .Select(f => f.M49Code).ToListAsync(ct);
            if (followed.Count == 0) return new StoryListDto([]);
            var snap = await geo.GetAsync(db, ct);
            var areaCodes = followed.SelectMany(snap.DescendantsOrSelf).Distinct().ToList();
            var ids = await db.Stories.AsNoTracking()
                .Where(s => s.Places.Any(p => areaCodes.Contains(p.M49Code)))
                .OrderBy(s => s.Rank).Take(limit).Select(s => s.Id).ToListAsync(ct);
            return new StoryListDto(Pick(ids, await LoadCardsAsync(ids, ct)));
        }, ct);

    /// <summary>Null when the area code is unknown.</summary>
    public Task<GeoAreaDto?> AreaAsync(int code, CancellationToken ct) =>
        ReadSnapshot.RunAsync<GeoAreaDto?>(db, async () =>
        {
            var snap = await geo.GetAsync(db, ct);
            var node = snap.Get(code);
            if (node is null) return null;
            var front = await FrontCoreAsync(snap.DescendantsOrSelf(code), ct);
            return new GeoAreaDto(
                new AreaDto(node.Code, node.Name, node.IsCountry, node.Code.ToString("D3")),
                snap.Chain(code).Select(n => new GeoRef(n.Code, n.Name)).ToList(),
                snap.ChildrenOf(code).Select(n => new GeoRef(n.Code, n.Name)).ToList(),
                front);
        }, ct);

    /// <summary>
    /// Null when the geo code is unknown (the endpoint maps this to 404, including geo=unknown-but-numeric codes;
    /// this is intentional, not an empty list). Results are ordered by rank (newest first).
    /// </summary>
    public Task<StoryListDto?> ListAsync(int? geoCode, string? q, int limit, CancellationToken ct) =>
        ReadSnapshot.RunAsync<StoryListDto?>(db, async () =>
        {
            var snap = await geo.GetAsync(db, ct);
            IQueryable<Story> scope = db.Stories.AsNoTracking();

            if (geoCode is { } code)
            {
                if (!snap.Contains(code)) return null;
                var areaCodes = snap.DescendantsOrSelf(code);
                scope = scope.Where(s => s.Places.Any(p => areaCodes.Contains(p.M49Code)));
            }

            var term = NormalizeQuery(q);
            if (term is not null)
            {
                var pattern = "%" + EscapeLike(term) + "%";
                var nameCodes = snap.DescendantsOfNameMatches(term.ToLowerInvariant());
                scope = scope.Where(s =>
                    s.Articles.Any(sa =>
                        EF.Functions.ILike(sa.Article.Title, pattern, LikeEscape) ||
                        EF.Functions.ILike(sa.Article.Summary, pattern, LikeEscape) ||
                        EF.Functions.ILike(sa.Article.Feed.Name, pattern, LikeEscape)) ||
                    s.Places.Any(p => nameCodes.Contains(p.M49Code)));
            }

            var ids = await scope.OrderBy(s => s.Rank).Take(limit).Select(s => s.Id).ToListAsync(ct);
            var cards = await LoadCardsAsync(ids, ct);
            return new StoryListDto(Pick(ids, cards));
        }, ct);

    /// <summary>Null when the story does not exist.</summary>
    public Task<StoryDetailDto?> DetailAsync(string id, CancellationToken ct) =>
        ReadSnapshot.RunAsync<StoryDetailDto?>(db, async () =>
        {
            var story = await db.Stories.AsNoTracking().Where(s => s.Id == id)
                .Select(s => new
                {
                    s.Id, s.FirstAt, s.LastAt, s.PublisherCount, s.ImageQueryHash,
                    LeadTitle = s.LeadArticle!.Title, LeadSummary = s.LeadArticle!.Summary,
                })
                .FirstOrDefaultAsync(ct);
            if (story is null) return null;

            var rows = await db.StoryArticles.AsNoTracking().Where(sa => sa.StoryId == id)
                .OrderBy(sa => sa.Position)
                .Select(sa => new
                {
                    sa.ArticleId, sa.Article.Url, sa.Article.Title, sa.Article.Summary,
                    Publisher = sa.Article.Feed.Name, FeedType = sa.Article.Feed.Type,
                    sa.Article.Feed.Lean, sa.Article.Feed.LeanSource,
                    sa.Article.PublishedAt, sa.Article.RetrievedAt, sa.Article.Wire,
                })
                .ToListAsync(ct);

            var articleIds = rows.Select(r => r.ArticleId).ToList();
            var revisions = (await db.HeadlineRevisions.AsNoTracking()
                    .Where(r => articleIds.Contains(r.ArticleId))
                    .OrderBy(r => r.Until).ThenBy(r => r.Id)
                    .Select(r => new { r.ArticleId, r.Title, r.Until })
                    .ToListAsync(ct))
                .GroupBy(r => r.ArticleId)
                .ToDictionary(g => g.Key, g => g.Select(r => new RevisionDto(r.Title, r.Until)).ToList());

            var items = rows.Select(r => new StoryItemDto(
                    r.Url, r.Title, r.Summary, r.Publisher, r.FeedType, LeanOf(r.Lean), r.LeanSource,
                    r.PublishedAt, r.RetrievedAt, r.Wire,
                    revisions.TryGetValue(r.ArticleId, out var h) ? h : new List<RevisionDto>()))
                .ToList();

            var leans = LeanOrder.Select(lean =>
            {
                var group = items.Where(i => i.Lean == lean).ToList();
                return new LeanGroupDto(lean,
                    group.Select(i => i.Publisher).Distinct(StringComparer.Ordinal).Count(),
                    group.Select(i => new LeanItemDto(i.Publisher, i.LeanSource, i.Url, i.Title)).ToList());
            }).ToList();

            var places = (await db.StoryPlaces.AsNoTracking().Where(p => p.StoryId == id)
                    .OrderBy(p => p.Position)
                    .Select(p => new { p.M49Code, Name = p.Area.Name, p.Confidence })
                    .ToListAsync(ct))
                .Select(p => new PlaceDetail(p.M49Code, p.Name, p.Confidence)).ToList();

            var images = await LoadStoryImagesAsync([(id, story.ImageQueryHash)], ct);

            var cached = await db.AiOverviews.AsNoTracking()
                .Where(o => o.StoryId == id && o.ItemCount == items.Count)
                .Select(o => new { o.Points, o.ItemsHash }).FirstOrDefaultAsync(ct);

            return new StoryDetailDto(
                story.Id, story.LeadTitle ?? "", story.LeadSummary ?? "", story.FirstAt, story.LastAt, story.PublisherCount,
                images.GetValueOrDefault(id),
                places, items, leans,
                items.Where(i => i.FeedType == "primary").ToList(),
                items.Where(i => i.FeedType != "primary").ToList(),
                items.Select(i => i.Wire).Where(w => !string.IsNullOrEmpty(w)).Distinct(StringComparer.Ordinal).Select(w => w!).ToList(),
                new OverviewDto(
                    overview.Enabled,
                    OverviewPoints.FromStored(cached?.Points, cached?.ItemsHash, items.Select(i => (i.Publisher, i.Url)).ToList())));
        }, ct);

    /// <summary>
    /// Ranking matches the Node front(): publishers descending, then last descending, ties in rank order.
    /// Must be called inside a snapshot. Null codes means all stories. JustIn is always the global rank-0 story.
    /// </summary>
    private async Task<FrontDto> FrontCoreAsync(List<int>? areaCodes, CancellationToken ct)
    {
        IQueryable<Story> scope = db.Stories.AsNoTracking();
        if (areaCodes is not null) scope = scope.Where(s => s.Places.Any(p => areaCodes.Contains(p.M49Code)));

        var lead = await scope.OrderByDescending(s => s.PublisherCount).ThenByDescending(s => s.LastAt).ThenBy(s => s.Rank)
            .Take(5).Select(s => s.Id).ToListAsync(ct);
        var latest = await scope.OrderBy(s => s.Rank).Take(15).Select(s => s.Id).ToListAsync(ct);
        var mostCovered = await scope.Where(s => s.PublisherCount > 1)
            .OrderByDescending(s => s.PublisherCount).ThenByDescending(s => s.LastAt).ThenBy(s => s.Rank)
            .Take(9).Select(s => s.Id).ToListAsync(ct);
        var limited = await scope.Where(s => s.PublisherCount == 1).OrderBy(s => s.Rank)
            .Take(9).Select(s => s.Id).ToListAsync(ct);
        var justInId = await db.Stories.AsNoTracking().Where(s => s.Rank == 0).Select(s => s.Id).FirstOrDefaultAsync(ct);

        var ids = lead.Concat(latest).Concat(mostCovered).Concat(limited).Append(justInId)
            .Where(id => id is not null).Select(id => id!).Distinct(StringComparer.Ordinal).ToList();
        var cards = await LoadCardsAsync(ids, ct);

        return new FrontDto(
            justInId is not null && cards.TryGetValue(justInId, out var jc) ? jc : null,
            Pick(lead, cards), Pick(latest, cards), Pick(mostCovered, cards), Pick(limited, cards));
    }

    /// <summary>Builds cards for the given stories with one batched query each for stories, places and images.</summary>
    private async Task<Dictionary<string, StoryCard>> LoadCardsAsync(IReadOnlyCollection<string> ids, CancellationToken ct)
    {
        var result = new Dictionary<string, StoryCard>(StringComparer.Ordinal);
        if (ids.Count == 0) return result;

        var rows = await db.Stories.AsNoTracking().Where(s => ids.Contains(s.Id))
            .Select(s => new
            {
                s.Id, s.LastAt, s.PublisherCount, s.ImageQueryHash,
                LeadTitle = s.LeadArticle!.Title, LeadSummary = s.LeadArticle!.Summary,
            })
            .ToListAsync(ct);

        var places = await LoadPlacesAsync(ids, ct);
        var leans = await LoadLeanCountsAsync(ids, ct);
        var images = await LoadStoryImagesAsync(rows.Select(r => (r.Id, r.ImageQueryHash)).ToList(), ct);

        foreach (var r in rows)
        {
            var refs = places.TryGetValue(r.Id, out var p)
                ? p.Take(4).Select(x => new PlaceRef(x.Code, x.Name)).ToList()
                : new List<PlaceRef>();
            var image = images.GetValueOrDefault(r.Id);
            var lean = leans.TryGetValue(r.Id, out var l) ? l : new List<LeanCountDto>();
            result[r.Id] = new StoryCard(r.Id, r.LeadTitle ?? "", r.LeadSummary ?? "", r.LastAt, r.PublisherCount, refs, image, lean);
        }
        return result;
    }

    /// <summary>Distinct publishers per leaning for each story, bucketed exactly as DetailAsync does.</summary>
    private async Task<Dictionary<string, List<LeanCountDto>>> LoadLeanCountsAsync(IReadOnlyCollection<string> ids, CancellationToken ct)
    {
        var rows = await db.StoryArticles.AsNoTracking().Where(sa => ids.Contains(sa.StoryId))
            .Select(sa => new { sa.StoryId, Publisher = sa.Article.Feed.Name, sa.Article.Feed.Lean })
            .Distinct()
            .ToListAsync(ct);
        return rows.GroupBy(r => r.StoryId, StringComparer.Ordinal).ToDictionary(
            g => g.Key,
            g => LeanOrder
                .Select(lean => new LeanCountDto(lean,
                    g.Where(r => LeanOf(r.Lean) == lean).Select(r => r.Publisher).Distinct(StringComparer.Ordinal).Count()))
                .Where(c => c.Publications > 0)
                .ToList(),
            StringComparer.Ordinal);
    }

    private async Task<Dictionary<string, List<PlaceRow>>> LoadPlacesAsync(IReadOnlyCollection<string> ids, CancellationToken ct)
    {
        var rows = await db.StoryPlaces.AsNoTracking().Where(p => ids.Contains(p.StoryId))
            .OrderBy(p => p.Position)
            .Select(p => new { p.StoryId, p.M49Code, Name = p.Area.Name, p.Confidence })
            .ToListAsync(ct);
        return rows.GroupBy(r => r.StoryId, StringComparer.Ordinal).ToDictionary(
            g => g.Key,
            g => g.Select(p => new PlaceRow(p.M49Code, p.Name, p.Confidence)).ToList(),
            StringComparer.Ordinal);
    }

    private sealed record PlaceRow(int Code, string Name, string Confidence);

    /// <summary>
    /// One image per story: the feed image of the first article (by position) that has one, else the linked cache entry.
    /// Two batched queries for any number of stories.
    /// </summary>
    private async Task<Dictionary<string, ImageDto>> LoadStoryImagesAsync(IReadOnlyCollection<(string Id, string? Hash)> stories, CancellationToken ct)
    {
        var ids = stories.Select(s => s.Id).ToList();
        var result = new Dictionary<string, ImageDto>(StringComparer.Ordinal);
        if (ids.Count == 0) return result;
        var feed = await db.StoryArticles.AsNoTracking()
            .Where(sa => ids.Contains(sa.StoryId) && sa.Article.ImageUrl != null &&
                !db.StoryArticles.Any(o => o.StoryId == sa.StoryId && o.Position < sa.Position && o.Article.ImageUrl != null))
            .Select(sa => new
            {
                sa.StoryId, sa.Position, Url = sa.Article.ImageUrl!, ArticleUrl = sa.Article.Url,
                sa.Article.ImageAlt, sa.Article.ImageCredit, Publisher = sa.Article.Feed.Name,
            })
            .ToListAsync(ct);
        foreach (var f in feed.OrderBy(f => f.Position))
            result.TryAdd(f.StoryId, new ImageDto(f.Url, f.ArticleUrl, f.ImageAlt, f.ImageCredit, null, null, f.Publisher));

        var hashes = stories.Where(s => s.Hash is not null && !result.ContainsKey(s.Id)).Select(s => s.Hash!).Distinct(StringComparer.Ordinal).ToList();
        var cached = await LoadImagesAsync(hashes, ct);
        foreach (var (id, hash) in stories)
            if (!result.ContainsKey(id) && hash is not null && cached.TryGetValue(hash, out var img)) result[id] = img;
        return result;
    }

    private async Task<Dictionary<string, ImageDto>> LoadImagesAsync(IReadOnlyCollection<string> hashes, CancellationToken ct)
    {
        var result = new Dictionary<string, ImageDto>(StringComparer.Ordinal);
        if (hashes.Count == 0) return result;
        var rows = await db.ImageCache.AsNoTracking()
            .Where(i => hashes.Contains(i.QueryHash) && !i.Failed && i.Url != null)
            .Select(i => new { i.QueryHash, i.Url, i.Source, i.Title, i.Artist, i.License, i.LicenseUrl })
            .ToListAsync(ct);
        foreach (var i in rows)
            result[i.QueryHash] = new ImageDto(i.Url!, i.Source, i.Title, i.Artist, i.License, i.LicenseUrl, null);
        return result;
    }

    private static List<StoryCard> Pick(IEnumerable<string> ids, Dictionary<string, StoryCard> cards) =>
        ids.Where(cards.ContainsKey).Select(id => cards[id]).ToList();

    private static LeanBucket LeanOf(Lean? lean) => lean is { } l ? (LeanBucket)l : LeanBucket.Unrated;

    private static string? NormalizeQuery(string? q)
    {
        var t = (q ?? "").Trim();
        if (t.Length > MaxQueryLength)
        {
            var cut = char.IsHighSurrogate(t[MaxQueryLength - 1]) ? MaxQueryLength - 1 : MaxQueryLength; // keep surrogate pairs whole
            t = t[..cut];
        }
        return t.Length == 0 ? null : t;
    }

    /// <summary>Escapes LIKE wildcards so user input is matched literally.</summary>
    private static string EscapeLike(string s) =>
        s.Replace("\\", "\\\\", StringComparison.Ordinal)
         .Replace("%", "\\%", StringComparison.Ordinal)
         .Replace("_", "\\_", StringComparison.Ordinal);
}
