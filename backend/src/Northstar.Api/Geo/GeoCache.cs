using Microsoft.EntityFrameworkCore;
using Northstar.Api.Data;

namespace Northstar.Api.Geo;

public sealed record GeoNode(int Code, string Name, int? ParentCode, bool IsCountry);

/// <summary>Immutable in-memory view of geo_areas: lookups, children (sorted by name) and descendant sets.</summary>
public sealed class GeoSnapshot
{
    private readonly Dictionary<int, GeoNode> _byCode;
    private readonly Dictionary<int, List<GeoNode>> _children = [];
    private readonly List<GeoNode> _roots = [];

    public GeoSnapshot(IEnumerable<GeoNode> nodes)
    {
        _byCode = nodes.ToDictionary(n => n.Code);
        foreach (var n in _byCode.Values)
        {
            if (n.ParentCode is { } p)
            {
                if (!_children.TryGetValue(p, out var list)) _children[p] = list = [];
                list.Add(n);
            }
            else _roots.Add(n);
        }
        foreach (var list in _children.Values) list.Sort(ByName);
        _roots.Sort(ByName);
    }

    private static int ByName(GeoNode a, GeoNode b) => StringComparer.InvariantCulture.Compare(a.Name, b.Name);

    public IReadOnlyList<GeoNode> Roots => _roots;
    public bool Contains(int code) => _byCode.ContainsKey(code);
    public GeoNode? Get(int code) => _byCode.GetValueOrDefault(code);

    public IReadOnlyList<GeoNode> ChildrenOf(int code) =>
        _children.TryGetValue(code, out var list) ? list : [];

    /// <summary>Root-first ancestry including the area itself; empty if the code is unknown.</summary>
    public IReadOnlyList<GeoNode> Chain(int code)
    {
        var chain = new List<GeoNode>();
        var seen = new HashSet<int>();
        for (var n = Get(code); n is not null && seen.Add(n.Code); n = n.ParentCode is { } p ? Get(p) : null)
            chain.Insert(0, n);
        return chain;
    }

    /// <summary>The code and every area below it. A story whose places contain any of these is inside the area.</summary>
    public List<int> DescendantsOrSelf(int code)
    {
        var result = new List<int>();
        var seen = new HashSet<int>();
        var stack = new Stack<int>();
        stack.Push(code);
        while (stack.Count > 0)
        {
            var c = stack.Pop();
            if (!seen.Add(c)) continue;
            result.Add(c);
            foreach (var k in ChildrenOf(c)) stack.Push(k.Code);
        }
        return result;
    }

    /// <summary>
    /// Descendant set of every area whose name contains <paramref name="lowerTerm"/> (already lower-cased).
    /// A story matches a name search when one of its places has such an ancestor-or-self.
    /// </summary>
    public List<int> DescendantsOfNameMatches(string lowerTerm) =>
        _byCode.Values.Where(n => n.Name.ToLowerInvariant().Contains(lowerTerm, StringComparison.Ordinal))
            .SelectMany(n => DescendantsOrSelf(n.Code)).Distinct().ToList();
}

/// <summary>
/// Singleton cache of the geo tree. geo_areas only changes at seeding (startup), so it is loaded once and never
/// invalidated; a re-seed requires an app restart for the cache to pick it up.
/// </summary>
public sealed class GeoCache
{
    private volatile GeoSnapshot? _snapshot;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public async Task<GeoSnapshot> GetAsync(NorthstarDbContext db, CancellationToken ct)
    {
        if (_snapshot is { } s) return s;
        await _gate.WaitAsync(ct);
        try
        {
            if (_snapshot is { } s2) return s2;
            var nodes = await db.GeoAreas.AsNoTracking()
                .Select(g => new GeoNode(g.Code, g.Name, g.ParentCode, g.IsCountry)).ToListAsync(ct);
            var snap = new GeoSnapshot(nodes);
            if (nodes.Count > 0) _snapshot = snap; // do not cache an empty (not yet seeded) table
            return snap;
        }
        finally
        {
            _gate.Release();
        }
    }
}
