using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Northstar.Api.Data;

namespace Northstar.Api.Import;

/// <summary>One-time import of the Node app's northstar-data.json and northstar-images.json. Idempotent.</summary>
public sealed partial class JsonImporter(NorthstarDbContext db, ILogger<JsonImporter> log)
{
    [GeneratedRegex("^https?://", RegexOptions.IgnoreCase)]
    private static partial Regex HttpUrl();

    [GeneratedRegex("^[0-9a-f]{64}$")]
    private static partial Regex Sha256Hex();

    private static DateTimeOffset Ms(long ms) => DateTimeOffset.FromUnixTimeMilliseconds(ms);

    private static string Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";

    private static string? OptStr(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static bool IsHttpsOrAbsent(string? u) =>
        string.IsNullOrEmpty(u) || u.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

    private static long? OptMs(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? (long)v.GetDouble() : null;

    public async Task<int> ImportArticlesAsync(string path, CancellationToken ct)
    {
        using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(path, ct));
        if (doc.RootElement.ValueKind != JsonValueKind.Array) throw new InvalidOperationException("Articles file must be a JSON array of [url, article] pairs.");
        var feeds = await db.Feeds.ToDictionaryAsync(f => f.Name, StringComparer.Ordinal, ct);
        var seen = (await db.Articles.Select(a => a.Url).ToListAsync(ct)).ToHashSet(StringComparer.Ordinal);
        var added = 0; var skipped = 0;
        foreach (var pair in doc.RootElement.EnumerateArray())
        {
            if (pair.ValueKind != JsonValueKind.Array || pair.GetArrayLength() != 2 ||
                pair[0].ValueKind != JsonValueKind.String || pair[1].ValueKind != JsonValueKind.Object)
            { skipped++; continue; }
            var a = pair[1];
            var url = Str(a, "url");
            if (url.Length == 0) url = pair[0].GetString() ?? "";
            if (!HttpUrl().IsMatch(url) || Str(a, "title").Trim().Length == 0) { skipped++; continue; }
            if (!seen.Add(url)) continue;

            var publisher = Str(a, "publisher");
            if (!feeds.TryGetValue(publisher, out var feed))
            {
                feed = new Feed { Name = publisher, Url = "about:blank", Type = "secondary", Enabled = false };
                db.Feeds.Add(feed);
                feeds[publisher] = feed;
                await db.SaveChangesAsync(ct); // ensures the feed id exists and keeps article insert order intact
            }
            var published = OptMs(a, "published");
            var article = new Article
            {
                Url = url, FeedId = feed.Id, Title = Str(a, "title"), Summary = Str(a, "summary"),
                PublishedAt = published is { } p and not 0 ? Ms(p) : null,
                RetrievedAt = Ms(OptMs(a, "retrieved") ?? 0),
                Wire = OptStr(a, "wire"),
            };
            if (a.TryGetProperty("history", out var h) && h.ValueKind == JsonValueKind.Array)
                foreach (var r in h.EnumerateArray())
                    article.Revisions.Add(new HeadlineRevision { Title = Str(r, "title"), Until = Ms(OptMs(r, "until") ?? 0) });
            db.Articles.Add(article);
            if (++added % 500 == 0) await db.SaveChangesAsync(ct);
        }
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();
        log.LogInformation("Imported {Count} articles from {Path} ({Skipped} invalid entries skipped)", added, path, skipped);
        return added;
    }

    public async Task<int> ImportImagesAsync(string path, CancellationToken ct)
    {
        using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(path, ct));
        if (doc.RootElement.ValueKind != JsonValueKind.Object) throw new InvalidOperationException("Images file must be a JSON object keyed by query hash.");
        var existing = (await db.ImageCache.Select(i => i.QueryHash).ToListAsync(ct)).ToHashSet(StringComparer.Ordinal);
        var added = 0; var skipped = 0;
        foreach (var p in doc.RootElement.EnumerateObject())
        {
            if (!Sha256Hex().IsMatch(p.Name) || p.Value.ValueKind != JsonValueKind.Object) { skipped++; continue; }
            var v = p.Value;
            var image = v.TryGetProperty("image", out var im) && im.ValueKind == JsonValueKind.Object ? im : (JsonElement?)null;
            // Image url/source end up in client-facing links: only https is accepted, anything else skips the entry.
            if (image is { } chk && (!IsHttpsOrAbsent(OptStr(chk, "url")) || !IsHttpsOrAbsent(OptStr(chk, "source")))) { skipped++; continue; }
            if (!existing.Add(p.Name)) continue;
            var licenseUrl = image is { } i1 ? OptStr(i1, "licenseUrl") : null;
            db.ImageCache.Add(new ImageCacheEntry
            {
                QueryHash = p.Name,
                FetchedAt = Ms(OptMs(v, "at") ?? 0),
                Failed = v.TryGetProperty("failed", out var f) && f.ValueKind == JsonValueKind.True,
                Url = image is { } i2 ? OptStr(i2, "url") : null,
                Source = image is { } i3 ? OptStr(i3, "source") : null,
                Title = image is { } i4 ? OptStr(i4, "title") : null,
                Artist = image is { } i5 ? OptStr(i5, "artist") : null,
                License = image is { } i6 ? OptStr(i6, "license") : null,
                LicenseUrl = string.IsNullOrEmpty(licenseUrl) ? null : licenseUrl,
            });
            added++;
        }
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();
        log.LogInformation("Imported {Count} image cache entries from {Path} ({Skipped} invalid entries skipped)", added, path, skipped);
        return added;
    }
}
