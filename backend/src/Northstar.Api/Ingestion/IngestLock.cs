using Npgsql;

namespace Northstar.Api.Ingestion;

/// <summary>
/// Session-level Postgres advisory lock shared by the ingest cycle and the importer. Uses a dedicated, non-pooled
/// connection so disposing it ends the session, which frees the lock even if an explicit unlock fails.
/// </summary>
public static class IngestLock
{
    public const long Key = Northstar.Api.Data.AdvisoryLocks.Ingest;

    /// <summary>Returns the held lock, or null if another session holds it.</summary>
    public static async Task<IAsyncDisposable?> TryAcquireAsync(string connectionString, CancellationToken ct)
    {
        var conn = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(connectionString) { Pooling = false }.ConnectionString);
        try
        {
            await conn.OpenAsync(ct);
            await using var cmd = new NpgsqlCommand("SELECT pg_try_advisory_lock(@k)", conn);
            cmd.Parameters.AddWithValue("k", Key);
            if ((bool)(await cmd.ExecuteScalarAsync(ct))!) return new Handle(conn);
        }
        catch
        {
            await conn.DisposeAsync();
            throw;
        }
        await conn.DisposeAsync();
        return null;
    }

    /// <summary>Waits until the lock is available.</summary>
    public static async Task<IAsyncDisposable> AcquireAsync(string connectionString, CancellationToken ct)
    {
        while (true)
        {
            if (await TryAcquireAsync(connectionString, ct) is { } l) return l;
            await Task.Delay(TimeSpan.FromSeconds(1), ct);
        }
    }

    private sealed class Handle(NpgsqlConnection conn) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            try
            {
                await using var cmd = new NpgsqlCommand("SELECT pg_advisory_unlock(@k)", conn);
                cmd.Parameters.AddWithValue("k", Key);
                await cmd.ExecuteScalarAsync(CancellationToken.None);
            }
            catch { /* closing the non-pooled session releases the lock anyway */ }
            finally { await conn.DisposeAsync(); }
        }
    }
}
