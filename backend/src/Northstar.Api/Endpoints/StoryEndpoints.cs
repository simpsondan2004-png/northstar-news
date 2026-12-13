using System.Security.Claims;
using Northstar.Api.Ai;
using Northstar.Api.Stories;

namespace Northstar.Api.Endpoints;

public static class StoryEndpoints
{
    /// <summary>Parsed by hand so a non-integer limit is a 400 ProblemDetails rather than an unhandled binding exception. Null defaults to 60.</summary>
    internal static bool TryParseLimit(string? limit, out int value)
    {
        value = 60;
        return limit is null || int.TryParse(limit, System.Globalization.NumberStyles.Integer,
            System.Globalization.CultureInfo.InvariantCulture, out value);
    }

    public static IEndpointRouteBuilder MapStoryEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/front", async (StoryQueries queries, CancellationToken ct) =>
            Results.Ok(await queries.FrontAsync(ct)))
            .Produces<FrontDto>();

        app.MapGet("/api/stories", async (StoryQueries queries, int? geo, string? q, string? limit, CancellationToken ct) =>
        {
            if (!TryParseLimit(limit, out var parsedLimit))
                return Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: "Invalid limit");
            var list = await queries.ListAsync(geo, q, Math.Clamp(parsedLimit, 1, 100), ct);
            return list is null
                ? Results.Problem(statusCode: StatusCodes.Status404NotFound, title: "Unknown geo code")
                : Results.Ok(list);
        })
            .Produces<StoryListDto>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound);

        app.MapGet("/api/stories/{id}", async (string id, StoryQueries queries, CancellationToken ct) =>
        {
            if (!StoryId.IsValid(id))
                return Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: "Invalid story id");
            var story = await queries.DetailAsync(id, ct);
            return story is null
                ? Results.Problem(statusCode: StatusCodes.Status404NotFound, title: "Story not found")
                : Results.Ok(story);
        })
            .Produces<StoryDetailDto>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound);

        // Anonymous, like the Node version. CsrfGuard still requires X-Northstar-Client on this POST.
        app.MapPost("/api/stories/{id}/overview", async (string id, HttpContext http, OverviewService overview, CancellationToken ct) =>
        {
            if (!StoryId.IsValid(id))
                return Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: "Invalid story id");
            if (!overview.Enabled)
                return Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable,
                    title: "Overview analysis is not configured", extensions: new Dictionary<string, object?> { ["enabled"] = false });
            var inputs = await overview.LoadInputsAsync(id, ct);
            if (inputs is null)
                return Results.Problem(statusCode: StatusCodes.Status404NotFound, title: "Story not found");

            try
            {
                var userId = http.User.FindFirstValue(ClaimTypes.NameIdentifier);
                var result = await overview.GetOrCreateAsync(inputs, userId, ct);
                var refs = inputs.Items.Select(i => (i.Publisher, i.Url)).ToList();
                return Results.Ok(new OverviewDto(true, OverviewPoints.ToDto(result.Points, refs)));
            }
            catch (OverviewLimitException)
            {
                return Results.Problem(statusCode: StatusCodes.Status429TooManyRequests, title: "Hourly analysis limit reached");
            }
            catch (OverviewFailedException ex)
            {
                return Results.Problem(statusCode: StatusCodes.Status502BadGateway, title: "Analysis failed", detail: ex.Message);
            }
        })
            .Produces<OverviewDto>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status502BadGateway)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .RequireRateLimiting("overview");

        return app;
    }
}
