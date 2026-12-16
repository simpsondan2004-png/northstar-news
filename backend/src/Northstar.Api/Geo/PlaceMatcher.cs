using System.Text.RegularExpressions;
using Northstar.Api.Geo;

namespace Northstar.Api.Geo;

/// <summary>An area in the geo hierarchy; Aliases only matter for countries.</summary>
public sealed record PlaceArea(int Code, string Name, int? ParentCode, bool IsCountry, IReadOnlyList<string> Aliases);

public sealed record PlaceHit(int Code, string Confidence);

/// <summary>
/// Port of northstar.mjs lines 57-69 (matchers, chain, places). Matchers are sorted by name length descending with a stable sort,
/// so equal-length names keep input order: areas must be supplied in M49 CSV order (GeoArea.LoadOrder ascending) for
/// deterministic, JS-identical results.
/// </summary>
public sealed class PlaceMatcher
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);
    private static readonly Regex Parens = new(@"\s*\(.*?\)", RegexOptions.CultureInvariant | RegexOptions.Compiled, Timeout);
    private readonly List<(Regex Re, int Code)> _matchers = [];
    private readonly Dictionary<int, PlaceArea> _geo = [];

    public PlaceMatcher(IEnumerable<PlaceArea> areas)
    {
        var list = areas.ToList();
        foreach (var a in list) _geo.TryAdd(a.Code, a);
        var all = new List<(int Len, Regex Re, int Code)>();
        foreach (var g in list.Where(g => g.IsCountry))
        {
            var names = new[] { Parens.Replace(g.Name, "") }.Concat(g.Aliases).Distinct(StringComparer.Ordinal);
            foreach (var n in names)
                all.Add((n.Length, new Regex($@"(?<![\p{{L}}]){Regex.Escape(n)}(?![\p{{L}}])", RegexOptions.CultureInvariant | RegexOptions.Compiled, Timeout), g.Code));
        }
        // OrderBy is stable, matching JS Array.sort
        foreach (var (_, re, code) in all.OrderByDescending(x => x.Len)) _matchers.Add((re, code));
    }

    public static PlaceMatcher FromM49(IEnumerable<M49Entry> entries, IReadOnlyDictionary<int, string[]>? aliases = null)
    {
        aliases ??= M49Loader.Aliases;
        return new PlaceMatcher(entries.Select(e => new PlaceArea(e.Code, e.Name, e.ParentCode, e.IsCountry,
            aliases.TryGetValue(e.Code, out var al) ? al : [])));
    }

    /// <summary>Root-first ancestry including the area itself; empty if code is unknown.</summary>
    public IReadOnlyList<PlaceArea> Chain(int code)
    {
        var outList = new List<PlaceArea>();
        for (var g = _geo.GetValueOrDefault(code); g is not null; g = g.ParentCode is { } p ? _geo.GetValueOrDefault(p) : null)
            outList.Insert(0, g);
        return outList;
    }

    public IReadOnlyList<PlaceHit> Places(string title, string summary)
    {
        var found = new List<PlaceHit>();
        var seen = new HashSet<int>();
        foreach (var (text, confidence) in new[] { (title, "headline"), (summary, "summary mention") })
        {
            var rest = text;
            foreach (var (re, code) in _matchers)
                rest = re.Replace(rest, _ =>
                {
                    if (seen.Add(code)) found.Add(new PlaceHit(code, confidence));
                    return " ";
                });
        }
        return found;
    }
}
