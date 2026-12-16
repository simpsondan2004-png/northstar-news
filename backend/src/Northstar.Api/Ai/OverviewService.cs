using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Northstar.Api.Data;
using Npgsql;

namespace Northstar.Api.Ai;

/// <summary>ItemsHash identifies the ordered first-20 article URLs; the cache is only valid for the same hash.</summary>
public sealed record OverviewInputs(string StoryId, int ItemCount, string ItemsHash, IReadOnlyList<OverviewItem> Items);

public sealed record OverviewResult(IReadOnlyList<StoredPoint> Points);

/// <summary>
/// Generates and caches framing overviews. Singleton: the in-flight map must be shared across requests, so all
/// database work happens in its own scope rather than the caller's.
/// </summary>
public sealed class OverviewService(
    IServiceScopeFactory scopes, OverviewOptions options, TimeProvider time, ILogger<OverviewService> log,
    IOverviewModel? model = null)
{

    private readonly ConcurrentDictionary<Key, Lazy<Task<IReadOnlyList<StoredPoint>>>> inFlight = new();

    private readonly record struct Key(string StoryId, int ItemCount, string ItemsHash);

    public bool Enabled => model is not null && options.Enabled;

    /// <summary>Null when the story does not exist. Items are the first 20 in position order.</summary>
    public async Task<OverviewInputs?> LoadInputsAsync(string storyId, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<NorthstarDbContext>();
        return await ReadSnapshot.RunAsync<OverviewInputs?>(db, async () =>
        {
            if (!await db.Stories.AsNoTracking().AnyAsync(s => s.Id == storyId, ct)) return null;
            var count = await db.StoryArticles.AsNoTracking().CountAsync(sa => sa.StoryId == storyId, ct);
            var items = await db.StoryArticles.AsNoTracking().Where(sa => sa.StoryId == storyId)
                .OrderBy(sa => sa.Position).Take(OverviewPrompt.MaxItems)
                .Select(sa => new OverviewItem(
                    sa.ArticleId, sa.Article.Url, sa.Article.Title, sa.Article.Summary, sa.Article.Feed.Name,
                    sa.Article.PublishedAt ?? sa.Article.RetrievedAt))
                .ToListAsync(ct);
            return new OverviewInputs(storyId, count, OverviewPrompt.ItemsHash(items.Select(i => i.Url)), items);
        }, ct);
    }

    /// <summary>
    /// Returns the cached overview, or runs the model once for this (story, item count, items) even when several
    /// requests (or instances) arrive together. Throws OverviewLimitException or OverviewFailedException.
    /// </summary>
    public async Task<OverviewResult> GetOrCreateAsync(OverviewInputs inputs, string? userId, CancellationToken ct)
    {
        if (!Enabled) throw new InvalidOperationException("Overview is not configured.");
        var key = new Key(inputs.StoryId, inputs.ItemCount, inputs.ItemsHash);

        using (var scope = scopes.CreateScope())
        {
            var cached = await FindStoredAsync(scope.ServiceProvider.GetRequiredService<NorthstarDbContext>(), key, ct);
            if (cached is not null) return new OverviewResult(cached);
        }

        var lazy = inFlight.GetOrAdd(key, k => new Lazy<Task<IReadOnlyList<StoredPoint>>>(
            () => ComputeAsync(k, inputs.Items, userId)));
        try
        {
            // The shared work is not cancelled by any one caller; each caller just stops waiting.
            var points = await lazy.Value.WaitAsync(ct);
            return new OverviewResult(points);
        }
        catch (Exception ex) when (ex is not (OverviewLimitException or OverviewFailedException or OperationCanceledException))
        {
            // e.g. a database error or unreadable stored row: never surface as a 500 with internals.
            log.LogError(ex, "Overview generation failed unexpectedly for story {StoryId}", key.StoryId);
            throw new OverviewFailedException("The analysis failed. Try again later.");
        }
    }

    private async Task<IReadOnlyList<StoredPoint>> ComputeAsync(Key key, IReadOnlyList<OverviewItem> items, string? userId)
    {
        var self = inFlight.TryGetValue(key, out var l) ? l : null;
        try
        {
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<NorthstarDbContext>();

            // Cross-instance dedupe: whoever gets the lock first pays; the others find the stored result.
            await using var keyLock = await AcquireKeyLockAsync(db, $"{key.StoryId}:{key.ItemCount}");

            var cached = await FindStoredAsync(db, key, CancellationToken.None);
            if (cached is not null) return cached;

            await ReserveCallAsync(db, userId);
            var points = await CallModelAsync(key.StoryId, items);
            return await StoreAsync(db, key, points);
        }
        finally
        {
            // Remove only our own entry (the key may already belong to a newer computation).
            if (self is not null) inFlight.TryRemove(new KeyValuePair<Key, Lazy<Task<IReadOnlyList<StoredPoint>>>>(key, self));
        }
    }

    /// <summary>
    /// Session-level advisory lock on a dedicated non-pooled connection (like IngestLock): closing the connection
    /// releases it even if the explicit unlock fails.
    /// </summary>
    private async Task<IAsyncDisposable> AcquireKeyLockAsync(NorthstarDbContext db, string name)
    {
        var cs = db.Database.GetConnectionString()!;
        var conn = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(cs) { Pooling = false }.ConnectionString);
        try
        {
            using var wait = new CancellationTokenSource(TimeSpan.FromSeconds(options.TimeoutSeconds));
            await conn.OpenAsync(wait.Token);
            await using var cmd = new NpgsqlCommand("SELECT pg_advisory_lock(@ns, hashtext(@k))", conn);
            cmd.Parameters.AddWithValue("ns", AdvisoryLocks.OverviewKeyNamespace);
            cmd.Parameters.AddWithValue("k", name);
            await cmd.ExecuteScalarAsync(wait.Token);
            return conn; // NpgsqlConnection is IAsyncDisposable
        }
        catch (OperationCanceledException)
        {
            await conn.DisposeAsync();
            log.LogWarning("Timed out waiting for the overview lock for {Name}", name);
            throw new OverviewFailedException("The analysis timed out. Try again later.");
        }
        catch
        {
            await conn.DisposeAsync();
            throw;
        }
    }

    /// <summary>
    /// Counts calls in the last hour under an advisory lock and records this one. Commits before the model call.
    /// Uses the database clock so instances with skewed clocks agree.
    /// </summary>
    private static async Task ReserveCallAsync(NorthstarDbContext db, string? userId, int hourlyLimit)
    {
        await using var tx = await db.Database.BeginTransactionAsync(CancellationToken.None);
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({AdvisoryLocks.OverviewLimit})");

        var used = await db.Database
            .SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM ai_calls WHERE at >= now() - interval '1 hour'")
            .SingleAsync();
        if (used >= hourlyLimit) throw new OverviewLimitException();

        await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO ai_calls (user_id, at) VALUES ({userId}, now())");
        await tx.CommitAsync();
    }

    private Task ReserveCallAsync(NorthstarDbContext db, string? userId) => ReserveCallAsync(db, userId, options.HourlyLimit);

    private async Task<IReadOnlyList<StoredPoint>> CallModelAsync(string storyId, IReadOnlyList<OverviewItem> items)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(options.TimeoutSeconds));
        OverviewModelResult result;
        try
        {
            result = await model!.CompareAsync(OverviewPrompt.SystemPrompt, OverviewPrompt.BuildUserJson(items), timeout.Token);
        }
        catch (OperationCanceledException)
        {
            log.LogWarning("Overview model call timed out for story {StoryId}", storyId);
            throw new OverviewFailedException("The analysis timed out. Try again later.");
        }

        if (result.Model is { Length: > 0 } answered && !string.Equals(answered, options.Model, StringComparison.Ordinal))
            log.LogInformation("Overview for story {StoryId} was answered by {Answered} instead of {Requested} (server-side fallback)",
                storyId, answered, options.Model);

        if (result.StopReason == "refusal")
        {
            log.LogInformation("Overview model declined story {StoryId}: category {Category}, {Explanation}",
                storyId, result.StopCategory ?? "unknown", result.StopExplanation);
            throw new OverviewFailedException("The model declined to compare this story");
        }
        if (result.StopReason == "max_tokens")
        {
            log.LogWarning("Overview output truncated for story {StoryId}", storyId);
            throw new OverviewFailedException("Analysis was cut off");
        }
        return OverviewPrompt.ParsePoints(result.Text, items);
    }

    /// <summary>Inserts or replaces the row for (story, item count); a stale hash from a rebuilt story is overwritten.</summary>
    private async Task<IReadOnlyList<StoredPoint>> StoreAsync(NorthstarDbContext db, Key key, IReadOnlyList<StoredPoint> points)
    {
        var existing = await db.AiOverviews.FindAsync([key.StoryId, key.ItemCount], CancellationToken.None);
        if (existing is null)
        {
            existing = new AiOverview { StoryId = key.StoryId, ItemCount = key.ItemCount };
            db.AiOverviews.Add(existing);
        }
        existing.Points = OverviewPoints.Serialize(points);
        existing.ItemsHash = key.ItemsHash;
        existing.CreatedAt = time.GetUtcNow();
        await db.SaveChangesAsync();
        return points;
    }

    private static async Task<IReadOnlyList<StoredPoint>?> FindStoredAsync(NorthstarDbContext db, Key key, CancellationToken ct)
    {
        var row = await db.AiOverviews.AsNoTracking()
            .Where(o => o.StoryId == key.StoryId && o.ItemCount == key.ItemCount)
            .Select(o => new { o.Points, o.ItemsHash }).FirstOrDefaultAsync(ct);
        // Wrong hash (story rebuilt with different items) or a legacy/corrupt row: treat as a miss.
        return row is null || row.ItemsHash != key.ItemsHash ? null : OverviewPoints.Deserialize(row.Points);
    }
}
