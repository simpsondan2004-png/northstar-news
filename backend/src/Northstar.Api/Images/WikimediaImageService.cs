using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Northstar.Api.Data;
using Northstar.Api.Ingestion;
using Npgsql;

namespace Northstar.Api.Images;

public sealed record EditorialImage(string Url, string Source, string Title, string Artist, string License, string? LicenseUrl);

/// <summary>Port of northstar.mjs 696-854 (findEditorialImage / enrichStoryImages) on top of the image_cache table.</summary>
public sealed partial class WikimediaImageService(
    HttpClient http, TimeProvider time, WikimediaThrottle throttle, WikimediaOptions options, ILogger<WikimediaImageService> log)
{
    public static readonly TimeSpan Ttl = TimeSpan.FromDays(30);
    private const int MaxTargets = 40;
    private static readonly TimeSpan DefaultBackOff = TimeSpan.FromMinutes(5), MaxBackOff = TimeSpan.FromHours(1);

    public enum FetchStatus { Ok, Error, Throttled }
    public readonly record struct FetchOutcome(FetchStatus Status, EditorialImage? Image);

    private static readonly HashSet<string> StopWords = new(
        ("the and for with from after before over says said live latest news update updates what when where will has have into amid " +
         "about their this that are was were").Split(' '), StringComparer.Ordinal);

    [GeneratedRegex(@"[^\p{L}\p{N}\s]")]
    private static partial Regex NonWord();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    public static string ImageQuery(string title)
    {
        var t = NonWord().Replace(title.ToLowerInvariant(), " ");
        return string.Join(' ', Spaces().Split(t).Where(w => w.Length > 2 && !StopWords.Contains(w)).Take(9));
    }

    public static string QueryHash(string query) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(query))).ToLowerInvariant();

    /// <summary>
    /// Looks up Commons. Errors are never cached; a 429/503 additionally records a back-off in the throttle
    /// (Retry-After, default 5 min, capped at 1 h).
    /// </summary>
    public async Task<FetchOutcome> FetchAsync(string query, CancellationToken ct)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(20));
            var qs = new Dictionary<string, string>
            {
                ["action"] = "query", ["generator"] = "search", ["gsrsearch"] = query + " filetype:bitmap", ["gsrnamespace"] = "6", ["gsrlimit"] = "8",
                ["prop"] = "imageinfo", ["iiprop"] = "url|mime|extmetadata", ["iiurlwidth"] = "1200", ["format"] = "json", ["formatversion"] = "2",
            };
            var url = "https://commons.wikimedia.org/w/api.php?" +
                      string.Join('&', qs.Select(kv => $"{kv.Key}={Uri.EscapeDataString(kv.Value).Replace("%20", "+")}"));
            using var res = await http.GetAsync(url, cts.Token);
            if (res.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable)
            {
                var wait = RetryAfter(res);
                throttle.BackOffFor(wait);
                log.LogWarning("Wikimedia returned {Status}; backing off for {Seconds} s", (int)res.StatusCode, (int)wait.TotalSeconds);
                return new FetchOutcome(FetchStatus.Throttled, null);
            }
            if (!res.IsSuccessStatusCode) throw new HttpRequestException("Wikimedia HTTP " + (int)res.StatusCode);
            using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(cts.Token));
            return new FetchOutcome(FetchStatus.Ok, Select(doc.RootElement));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception e)
        {
            log.LogDebug("Image search failed: {Query}: {Error}", query, e.Message);
            return new FetchOutcome(FetchStatus.Error, null);
        }
    }

    private TimeSpan RetryAfter(HttpResponseMessage res)
    {
        var ra = res.Headers.RetryAfter;
        TimeSpan? wait = ra?.Delta ?? (ra?.Date is { } d ? d - time.GetUtcNow() : null);
        if (wait is not { } w || w <= TimeSpan.Zero) return DefaultBackOff;
        return w > MaxBackOff ? MaxBackOff : w;
    }

    private static string Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";

    private static EditorialImage? Select(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("query", out var q) || q.ValueKind != JsonValueKind.Object ||
            !q.TryGetProperty("pages", out var pages) || pages.ValueKind != JsonValueKind.Array) return null;
        foreach (var page in pages.EnumerateArray())
        {
            if (!page.TryGetProperty("imageinfo", out var ii) || ii.ValueKind != JsonValueKind.Array || ii.GetArrayLength() == 0) continue;
            var info = ii[0];
            // Photos only: Commons also holds PDFs/DjVu/SVG whose "thumbnails" are page scans of unrelated documents.
            var mime = Str(info, "mime");
            if (mime.Length > 0 && mime is not ("image/jpeg" or "image/png" or "image/webp")) continue;
            var thumb = Str(info, "thumburl");
            var desc = Str(info, "descriptionurl");
            if (thumb.Length == 0 || desc.Length == 0) continue;
            if (!thumb.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                !desc.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) continue;

            JsonElement meta = default;
            if (info.TryGetProperty("extmetadata", out var m)) meta = m;
            string Meta(string name) =>
                meta.ValueKind == JsonValueKind.Object && meta.TryGetProperty(name, out var f) ? FeedParser.Clean(Str(f, "value")) : "";

            var artist = Meta("Artist") is { Length: > 0 } a ? a : Meta("Credit") is { Length: > 0 } c ? c : "Creator not specified";
            var license = Meta("LicenseShortName") is { Length: > 0 } l ? l : "Check source licence";
            var licenseUrl = meta.ValueKind == JsonValueKind.Object && meta.TryGetProperty("LicenseUrl", out var lu) ? Str(lu, "value") : "";
            var title = Str(page, "title");
            if (title.StartsWith("File:", StringComparison.Ordinal)) title = title[5..];
            return new EditorialImage(thumb, desc, FeedParser.Clean(title), Cut(artist, 300), Cut(license, 100),
                licenseUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ? licenseUrl : null);
        }
        return null;
    }

    private static string Cut(string s, int n) =>
        s.Length <= n ? s : s[..(char.IsHighSurrogate(s[n - 1]) ? n - 1 : n)];

    /// <summary>
    /// Does nothing unless Wikimedia:SearchEnabled. Takes the top 40 stories with no image (feed or cached) by rank, fetches (serially, throttled) those whose query has no fresh cache
    /// entry, then links every imageless story to a fresh cache entry that has an image. Returns stories linked.
    /// </summary>
    public async Task<int> EnrichAsync(NorthstarDbContext db, CancellationToken ct)
    {
        if (!options.SearchEnabled) return 0;
        if (!options.Enabled)
        {
            if (throttle.ClaimNoContactWarning())
                log.LogWarning("Wikimedia:Contact is not configured; image enrichment is disabled. Set it to a contact URL or email for the User-Agent.");
            return 0;
        }
        if (options.IsDevelopment && !options.HasContact && throttle.ClaimNoContactWarning())
            log.LogWarning("Wikimedia:Contact is not configured; using a development User-Agent. Set it before deploying.");
        if (throttle.IsBackedOff)
        {
            log.LogDebug("Wikimedia back-off active until {Until}; skipping image enrichment", throttle.Until);
            return 0;
        }

        var started = time.GetTimestamp();
        var now = time.GetUtcNow().ToUniversalTime();
        var cutoff = now - Ttl;

        var pending = (await db.Stories.AsNoTracking()
                .Where(s => s.ImageQueryHash == null && !s.Articles.Any(a => a.Article.ImageUrl != null))
                .OrderBy(s => s.Rank)
                .Select(s => new { s.Id, Title = s.Articles.Where(a => a.Position == 0).Select(a => a.Article.Title).FirstOrDefault() })
                .ToListAsync(ct))
            .Select(s => (s.Id, Query: ImageQuery(s.Title ?? "")))
            .Select(s => (s.Id, s.Query, Hash: s.Query.Length > 0 ? QueryHash(s.Query) : ""))
            .ToList();
        if (pending.Count == 0) return 0;

        var hashes = pending.Where(p => p.Hash.Length > 0).Select(p => p.Hash).Distinct().ToList();
        var freshSet = (await db.ImageCache.AsNoTracking()
            .Where(i => hashes.Contains(i.QueryHash) && i.FetchedAt > cutoff && !i.Failed)
            .Select(i => i.QueryHash).ToListAsync(ct)).ToHashSet();

        // Same as JS: the top 40 imageless stories, then skip the ones already cached.
        var targets = pending.Take(MaxTargets)
            .Where(p => p.Hash.Length > 0 && !freshSet.Contains(p.Hash))
            .DistinctBy(p => p.Hash).ToList();

        var results = new List<(string Hash, EditorialImage? Image)>();
        int fetched = 0, hits = 0, misses = 0, errors = 0;
        var backedOff = false;
        foreach (var t in targets)
        {
            if (time.GetElapsedTime(started) > TimeSpan.FromSeconds(options.BudgetSeconds))
            {
                log.LogDebug("Wikimedia time budget exhausted");
                break;
            }
            if (fetched > 0 && options.RequestDelayMs > 0) await Task.Delay(options.RequestDelayMs, ct);
            fetched++;
            var r = await FetchAsync(t.Query, ct);
            if (r.Status == FetchStatus.Throttled) { backedOff = true; break; }
            if (r.Status == FetchStatus.Error) { errors++; continue; }
            results.Add((t.Hash, r.Image));
            if (r.Image is null) misses++; else hits++;
        }
        if (fetched > 0)
            log.LogInformation("Wikimedia batch: fetched={Fetched} hits={Hits} misses={Misses} errors={Errors} backedOff={BackedOff}",
                fetched, hits, misses, errors, backedOff);

        if (results.Count > 0)
        {
            var keys = results.Select(r => r.Hash).ToList();
            var existing = await db.ImageCache.Where(i => keys.Contains(i.QueryHash)).ToDictionaryAsync(i => i.QueryHash, ct);
            foreach (var (hash, img) in results)
            {
                if (!existing.TryGetValue(hash, out var row)) db.ImageCache.Add(row = new ImageCacheEntry { QueryHash = hash });
                row.FetchedAt = now; row.Failed = false;
                row.Url = img?.Url; row.Source = img?.Source; row.Title = img?.Title;
                row.Artist = img?.Artist; row.License = img?.License; row.LicenseUrl = img?.LicenseUrl;
            }
            await db.SaveChangesAsync(ct);
        }

        var withImage = (await db.ImageCache.AsNoTracking()
                .Where(i => hashes.Contains(i.QueryHash) && i.FetchedAt > cutoff && !i.Failed && i.Url != null)
                .Select(i => i.QueryHash).ToListAsync(ct)).ToHashSet();
        var link = pending.Where(p => withImage.Contains(p.Hash)).ToList();
        if (link.Count == 0) return 0;
        return await db.Database.ExecuteSqlRawAsync(
            "UPDATE stories s SET image_query_hash = v.h FROM unnest(@ids::text[], @hashes::text[]) AS v(id, h) " +
            "WHERE s.id = v.id AND s.image_query_hash IS NULL",
            [new NpgsqlParameter("ids", link.Select(p => p.Id).ToArray()), new NpgsqlParameter("hashes", link.Select(p => p.Hash).ToArray())], ct);
    }
}
