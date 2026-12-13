namespace Northstar.Api.Auth;

public static class CsrfGuard
{
    public const string HeaderName = "X-Northstar-Client";

    /// <summary>
    /// CSRF defence for cookie authentication. Every request whose method is not GET/HEAD/OPTIONS/TRACE must carry
    /// <c>X-Northstar-Client: 1</c>, on any path and whether or not it is authenticated (this also blocks login CSRF and
    /// cannot be bypassed by path tricks such as a leading double slash). A custom header cannot be sent by a plain
    /// cross-site HTML form, and cross-origin fetch with it triggers a CORS preflight that only the configured origins
    /// pass. Must run after UseCors.
    /// </summary>
    public static IApplicationBuilder UseCsrfGuard(this IApplicationBuilder app) => app.Use(async (ctx, next) =>
    {
        var m = ctx.Request.Method;
        var safe = HttpMethods.IsGet(m) || HttpMethods.IsHead(m) || HttpMethods.IsOptions(m) || HttpMethods.IsTrace(m);
        if (!safe && ctx.Request.Headers[HeaderName] != "1")
        {
            await Results.Problem(statusCode: StatusCodes.Status403Forbidden, title: "Missing client header",
                detail: $"Unsafe requests must send '{HeaderName}: 1'.").ExecuteAsync(ctx);
            return;
        }
        await next();
    });
}
