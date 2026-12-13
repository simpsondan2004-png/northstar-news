using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Northstar.Api.Data;

namespace Northstar.Api.Endpoints;

public static class HealthEndpoints
{
    public static IEndpointRouteBuilder MapHealthEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/health", async (NorthstarDbContext db, IHostEnvironment env, CancellationToken ct) =>
        {
            try
            {
                var health = await ReadSnapshot.RunAsync(db, async () =>
                {
                    var articles = await db.Articles.CountAsync(ct);
                    var stories = await db.Stories.CountAsync(ct);
                    var m49 = await db.GeoAreas.CountAsync(ct);
                    var feeds = await db.Feeds.AsNoTracking().OrderBy(f => f.Id)
                        .Select(f => new FeedStatusDto(f.Name, f.Enabled, f.LastOk, f.LastAt, f.LastItems, f.LastError == null || f.LastError.Length <= 200 ? f.LastError : f.LastError.Substring(0, 200)))
                        .ToListAsync(ct);
                    // "degraded" when an enabled feed's last fetch failed; feeds never fetched yet are not counted.
                    // Raw fetch errors can leak internal hostnames/addresses: only expose them while developing.
                    if (!env.IsDevelopment()) feeds = feeds.Select(f => f with { Error = null }).ToList();
                    var allOk = feeds.All(f => !f.Enabled || f.Ok != false);
                    return new HealthDto(allOk ? "ok" : "degraded", true, articles, stories, m49, feeds);
                }, ct);
                return Results.Ok(health);
            }
            // EF may wrap the provider exception (e.g. "likely due to a transient failure"), so check the inner one too.
            catch (Exception ex) when (ex is DbException || ex.InnerException is DbException)
            {
                return Results.Json(new HealthDto("unavailable", false, 0, 0, 0, []), statusCode: StatusCodes.Status503ServiceUnavailable);
            }
        })
            .Produces<HealthDto>()
            .Produces<HealthDto>(StatusCodes.Status503ServiceUnavailable);

        return app;
    }
}
