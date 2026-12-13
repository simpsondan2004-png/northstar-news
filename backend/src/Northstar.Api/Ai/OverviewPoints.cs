using System.Text.Json;
using Northstar.Api.Endpoints;

namespace Northstar.Api.Ai;

/// <summary>Maps stored points to API DTOs. Refs are returned as stored; Sources are recomputed against the current items.</summary>
public static class OverviewPoints
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static string Serialize(IReadOnlyList<StoredPoint> points) => JsonSerializer.Serialize(points, Json);

    /// <summary>Null when the stored JSON is unreadable or predates stored refs (callers treat that as a cache miss).</summary>
    public static List<StoredPoint>? Deserialize(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            var stored = JsonSerializer.Deserialize<List<StoredPoint>>(json, Json);
            return stored is null || stored.Any(p => p.Refs is null) ? null : stored;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Null when nothing usable is cached. A hash mismatch means the story's items changed: also a miss.</summary>
    public static IReadOnlyList<OverviewPointDto>? FromStored(
        string? json, string? storedHash, IReadOnlyList<(string Publisher, string Url)> items)
    {
        if (storedHash != OverviewPrompt.ItemsHash(items.Select(i => i.Url))) return null;
        return Deserialize(json) is { } stored ? ToDto(stored, items) : null;
    }

    public static IReadOnlyList<OverviewPointDto> ToDto(IEnumerable<StoredPoint> points, IReadOnlyList<(string Publisher, string Url)> items)
    {
        var indexByUrl = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < items.Count; i++) indexByUrl.TryAdd(items[i].Url, i);

        return points.Select(p =>
        {
            var refs = p.Refs ?? [];
            var sources = refs.Where(r => indexByUrl.ContainsKey(r.Url)).Select(r => indexByUrl[r.Url]).Distinct().ToList();
            return new OverviewPointDto(p.Text, sources, refs.Select(r => new OverviewRefDto(r.Publisher, r.Url)).ToList());
        }).ToList();
    }
}
