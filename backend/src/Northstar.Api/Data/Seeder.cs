using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Northstar.Api.Geo;

namespace Northstar.Api.Data;

public class Seeder(NorthstarDbContext db, IConfiguration config, IHostEnvironment env, ILogger<Seeder> log)
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

    private record FeedSeed(string Name, string Url, string? Type, string? Lean, string? LeanSource, bool? Enabled);

    public async Task SeedAsync(CancellationToken ct = default)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        // Serialises concurrent seeders (e.g. multiple instances starting at once); released at commit/rollback.
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({AdvisoryLocks.Seeder})", ct);
        await SeedGeoAsync(ct);
        await SeedFeedsAsync(ct);
        await tx.CommitAsync(ct);
    }

    private string ResolvePath(string key, string defaultFile)
    {
        var configured = config[key];
        if (string.IsNullOrWhiteSpace(configured)) return Path.Combine(AppContext.BaseDirectory, "seed", defaultFile);
        return Path.IsPathRooted(configured) ? configured : Path.GetFullPath(configured, env.ContentRootPath);
    }

    private async Task SeedGeoAsync(CancellationToken ct)
    {
        var path = ResolvePath("Seed:M49File", "m49.csv");
        if (!File.Exists(path)) { log.LogWarning("M49 file not found at {Path}; geo_areas not seeded", path); return; }

        var entries = M49Loader.Load(await File.ReadAllTextAsync(path, ct));
        var existing = (await db.GeoAreas.Select(g => g.Code).ToListAsync(ct)).ToHashSet();
        var missing = entries.Where(e => !existing.Contains(e.Code)).ToList();
        if (missing.Count == 0) return;
        // Existing rows are never overwritten. EF orders inserts by dependency (parents before children).
        var order = entries.Select((e, i) => (e.Code, i)).ToDictionary(x => x.Code, x => x.i);
        db.GeoAreas.AddRange(missing.Select(e => new GeoArea
        {
            LoadOrder = order[e.Code],
            Code = e.Code,
            Name = e.Name,
            ParentCode = e.ParentCode,
            IsCountry = e.IsCountry,
            Aliases = M49Loader.Aliases.TryGetValue(e.Code, out var a) ? a : [],
        }));
        await db.SaveChangesAsync(ct);
        log.LogInformation("Seeded {Count} geo areas", missing.Count);
    }

    private async Task SeedFeedsAsync(CancellationToken ct)
    {
        var path = ResolvePath("Seed:FeedsFile", "feeds.json");
        if (!File.Exists(path)) { log.LogWarning("Feeds file not found at {Path}; feeds not seeded", path); return; }

        var seeds = JsonSerializer.Deserialize<List<FeedSeed>>(await File.ReadAllTextAsync(path, ct), Json) ?? [];
        var existing = (await db.Feeds.Select(f => f.Name).ToListAsync(ct)).ToHashSet();
        var missing = seeds.Where(s => !existing.Contains(s.Name)).ToList();
        if (missing.Count == 0) return;
        db.Feeds.AddRange(missing.Select(s => new Feed
        {
            Name = s.Name,
            Url = s.Url,
            Type = s.Type ?? "secondary",
            Lean = ParseLean(s, path),
            LeanSource = s.LeanSource,
            Enabled = s.Enabled ?? true,
        }));
        await db.SaveChangesAsync(ct);
        log.LogInformation("Seeded {Count} feeds", missing.Count);
    }

    private static Lean? ParseLean(FeedSeed seed, string path)
    {
        if (seed.Lean is null) return null;
        try { return LeanText.Parse(seed.Lean); }
        catch (FormatException ex)
        {
            throw new InvalidOperationException($"Feed '{seed.Name}' in {path} has an invalid lean. {ex.Message}", ex);
        }
    }
}
