using Northstar.Api.Data;
using Northstar.Api.Geo;
using Northstar.Api.Stories;

namespace Northstar.Api.Endpoints;

public static class GeoEndpoints
{
    public static IEndpointRouteBuilder MapGeoEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/geo", async (NorthstarDbContext db, GeoCache cache, CancellationToken ct) =>
        {
            var snap = await cache.GetAsync(db, ct);
            return Results.Ok(snap.Roots.Select(r => Tree(snap, r)).ToList());
        })
            .Produces<List<GeoNodeDto>>();

        app.MapGet("/api/geo/{code:int}", async (int code, StoryQueries queries, CancellationToken ct) =>
        {
            var area = await queries.AreaAsync(code, ct);
            return area is null
                ? Results.Problem(statusCode: StatusCodes.Status404NotFound, title: "Unknown geo code")
                : Results.Ok(area);
        })
            .Produces<GeoAreaDto>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        return app;
    }

    private static GeoNodeDto Tree(GeoSnapshot snap, GeoNode node) =>
        new(node.Code, node.Name, node.IsCountry, snap.ChildrenOf(node.Code).Select(c => Tree(snap, c)).ToList());
}
