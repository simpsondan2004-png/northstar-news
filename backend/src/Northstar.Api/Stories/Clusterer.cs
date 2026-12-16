using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Northstar.Api.Geo;

namespace Northstar.Api.Stories;

public sealed record ClusterArticle(string Url, string Title, string Summary, string Publisher, DateTimeOffset? Published, DateTimeOffset Retrieved);

public sealed record StoryCluster(string Id, IReadOnlyList<ClusterArticle> Items, DateTimeOffset First, DateTimeOffset Last,
    int PublisherCount, IReadOnlyList<PlaceHit> Places);

public sealed record ClusterResult(IReadOnlyList<StoryCluster> Clusters, IReadOnlySet<string> PrunedUrls);

/// <summary>Port of STOP/words/when/build (northstar.mjs 104-122). Arithmetic is done in epoch milliseconds like JS.</summary>
public static class Clusterer
{
    private static readonly HashSet<string> Stop = new(
        "the a an and or of to in on for with at by from as is are was were be it its that this after over says say said new how why what who will has have not but us uk live news amid into more than".Split(' '),
        StringComparer.Ordinal);

    private static readonly Regex WordRx = new(@"[\p{L}\p{N}]+", RegexOptions.CultureInvariant);
    private const long Day = 86_400_000, Window = 72L * 3_600_000;

    public static HashSet<string> Words(string t)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match m in WordRx.Matches(t.ToLowerInvariant()))
            if (m.Length > 1 && !Stop.Contains(m.Value)) set.Add(m.Value);
        return set;
    }

    private static long When(ClusterArticle a)
    {
        var p = a.Published?.ToUnixTimeMilliseconds() ?? 0;
        return p != 0 ? p : a.Retrieved.ToUnixTimeMilliseconds();
    }

    private sealed class Work(string id, HashSet<string> words, ClusterArticle first, long when)
    {
        public string Id = id; public HashSet<string> Words = words; public List<ClusterArticle> Items = [first];
        public long First = when, Last = when;
    }

    /// <summary>
    /// Clusters articles. Ties in the effective timestamp (published, else retrieved) are broken by input order, exactly like the
    /// JS original (Map insertion order, stable sort), so callers MUST pass articles in first-seen order
    /// (e.g. ORDER BY articles.id); a different input order can change cluster membership and ids.
    /// </summary>
    public static ClusterResult Build(IEnumerable<ClusterArticle> articles, DateTimeOffset now, PlaceMatcher matcher)
    {
        var nowMs = now.ToUnixTimeMilliseconds();
        var pruned = new HashSet<string>(StringComparer.Ordinal);
        var kept = new List<ClusterArticle>();
        foreach (var a in articles)
        {
            if (nowMs - When(a) > 7 * Day) pruned.Add(a.Url); else kept.Add(a);
        }

        var work = new List<Work>();
        foreach (var a in kept.OrderBy(When)) // stable
        {
            var w = Words(a.Title);
            var wa = When(a);
            Work? hit = null;
            foreach (var c in work)
            {
                var n = w.Count(c.Words.Contains);
                if (wa - c.First < Window && n >= 3 && (double)n / Math.Min(w.Count, c.Words.Count) >= 0.5) { hit = c; break; }
            }
            if (hit is not null) { hit.Items.Add(a); hit.Last = wa; }
            else work.Add(new Work(Hash(a.Url), w, a, wa));
        }

        var clusters = work.Select(c => new StoryCluster(
            c.Id, c.Items,
            DateTimeOffset.FromUnixTimeMilliseconds(c.First), DateTimeOffset.FromUnixTimeMilliseconds(c.Last),
            c.Items.Select(i => i.Publisher).Distinct(StringComparer.Ordinal).Count(),
            matcher.Places(string.Join(". ", c.Items.Select(i => i.Title)), string.Join(". ", c.Items.Select(i => i.Summary)))))
            .OrderByDescending(c => c.Last.ToUnixTimeMilliseconds())
            .ToList();
        return new ClusterResult(clusters, pruned);
    }

    private static string Hash(string url) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(url))).ToLowerInvariant()[..12];
}
