using System.Data;
using Microsoft.EntityFrameworkCore;

namespace Northstar.Api.Data;

public static class ReadSnapshot
{
    /// <summary>
    /// Runs a read that issues several statements inside one REPEATABLE READ transaction, so every
    /// statement sees the same snapshot even if ingestion replaces stories concurrently.
    /// Do not nest calls: EF cannot begin a second transaction on the same context.
    /// </summary>
    public static async Task<T> RunAsync<T>(NorthstarDbContext db, Func<Task<T>> read, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        await db.Database.ExecuteSqlRawAsync("SET TRANSACTION READ ONLY", ct);
        var result = await read();
        await tx.CommitAsync(ct);
        return result;
    }
}
