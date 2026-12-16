using System.Net;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication.BearerToken;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Options;
using Npgsql;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Identity;
using Northstar.Api.Ai;
using Northstar.Api.Auth;
using Microsoft.EntityFrameworkCore;
using Anthropic;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Northstar.Api.Data;
using Northstar.Api.Endpoints;
using Northstar.Api.Geo;
using Northstar.Api.Images;
using Northstar.Api.Import;
using Northstar.Api.Ingestion;
using Northstar.Api.Stories;

var builder = WebApplication.CreateBuilder(args);
// OpenTelemetry + /health and /alive (Development only); telemetry is exported only when OTEL_EXPORTER_OTLP_ENDPOINT is set.
builder.AddServiceDefaults();

var connectionString = builder.Configuration.GetConnectionString("Northstar");
if (string.IsNullOrWhiteSpace(connectionString))
    throw new InvalidOperationException(
        "ConnectionStrings:Northstar is not configured. Set it via appsettings, user-secrets, or the ConnectionStrings__Northstar environment variable.");

if (!builder.Environment.IsDevelopment()) ProductionChecks.RequireConfig(builder.Configuration);

builder.Services.AddDbContext<NorthstarDbContext>(o => o
    .UseNpgsql(connectionString)
    .UseSnakeCaseNamingConvention());

var requireConfirmedEmail = builder.Configuration.GetValue<bool?>("Auth:RequireConfirmedEmail")
    ?? !builder.Environment.IsDevelopment();
var sameSiteText = builder.Configuration["Auth:CookieSameSite"] ?? "Lax";
if (!Enum.TryParse<SameSiteMode>(sameSiteText, true, out var sameSite) ||
    sameSite is not (SameSiteMode.Lax or SameSiteMode.Strict or SameSiteMode.None))
    throw new InvalidOperationException($"Auth:CookieSameSite '{sameSiteText}' is invalid. Use Lax, Strict or None.");
// SameSite=None is only honoured by browsers on Secure cookies, so None forces Secure even in Development.
var cookieSecure = builder.Environment.IsDevelopment() && sameSite != SameSiteMode.None
    ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always;
var authStrictPerMinute = builder.Configuration.GetValue("RateLimits:AuthStrictPerMinute", 10);
var authLoosePerMinute = builder.Configuration.GetValue("RateLimits:AuthLoosePerMinute", 60);
var mePerMinute = builder.Configuration.GetValue("RateLimits:MePerMinute", 60);
var requireHttps = builder.Configuration.GetValue<bool?>("Auth:RequireHttps") ?? !builder.Environment.IsDevelopment();
var stampValidationMinutes = builder.Configuration.GetValue("Auth:SecurityStampValidationMinutes", 5);

// Forwarded headers are trusted only from configured proxies; with none configured the framework default
// (loopback only) applies, so a direct client can never spoof its address or scheme.
builder.Services.Configure<ForwardedHeadersOptions>(o =>
{
    o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    o.ForwardLimit = 1;
    var proxies = builder.Configuration.GetSection("Proxy:KnownProxies").Get<string[]>() ?? [];
    var networks = builder.Configuration.GetSection("Proxy:KnownNetworks").Get<string[]>() ?? [];
    if (proxies.Length == 0 && networks.Length == 0) return;
    o.KnownProxies.Clear();
    o.KnownIPNetworks.Clear();
    foreach (var p in proxies)
        o.KnownProxies.Add(IPAddress.TryParse(p, out var ip) ? ip
            : throw new InvalidOperationException($"Proxy:KnownProxies entry '{p}' is not an IP address."));
    foreach (var n in networks)
    {
        var parts = n.Split('/');
        if (parts.Length != 2 || !IPAddress.TryParse(parts[0], out var prefix) || !int.TryParse(parts[1], out var len))
            throw new InvalidOperationException($"Proxy:KnownNetworks entry '{n}' is not CIDR notation.");
        o.KnownIPNetworks.Add(new System.Net.IPNetwork(prefix, len));
    }
});

// Keys must live in the database so cookies and tokens survive restarts and work on every instance.
// TODO(production): also protect the key ring at rest with ProtectKeysWith* (certificate, Azure Key Vault, ...).
builder.Services.AddDataProtection().SetApplicationName("northstar").PersistKeysToDbContext<NorthstarDbContext>();
var overviewPerHour = builder.Configuration.GetValue("RateLimits:OverviewPerHour", 30);

builder.Services.AddIdentityApiEndpoints<ApplicationUser>(o =>
    {
        o.User.RequireUniqueEmail = true;
        o.Lockout.AllowedForNewUsers = true;
        o.Lockout.MaxFailedAccessAttempts = 10;
        o.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
        o.SignIn.RequireConfirmedEmail = requireConfirmedEmail;
        o.Password.RequiredLength = 12;
        o.Password.RequiredUniqueChars = 4;
    })
    .AddEntityFrameworkStores<NorthstarDbContext>();
builder.Services.AddSingleton<IEmailSender<ApplicationUser>, LoggingEmailSender>();
builder.Services.Configure<DataProtectionTokenProviderOptions>(o => o.TokenLifespan = TimeSpan.FromHours(2));
// Short-lived bearer access tokens bound the window in which a revoked session's bearer token still works.
builder.Services.Configure<BearerTokenOptions>(IdentityConstants.BearerScheme, o => o.BearerTokenExpiration = TimeSpan.FromMinutes(15));
builder.Services.Configure<SecurityStampValidatorOptions>(o => o.ValidationInterval = TimeSpan.FromMinutes(stampValidationMinutes));
builder.Services.ConfigureApplicationCookie(o =>
{
    o.Cookie.Name = "northstar.auth";
    o.Cookie.HttpOnly = true;
    o.Cookie.SecurePolicy = cookieSecure;
    o.Cookie.SameSite = sameSite;
    o.ExpireTimeSpan = TimeSpan.FromDays(14);
    o.SlidingExpiration = true;
    // This is an API: never redirect to a login page.
    o.Events.OnRedirectToLogin = ctx => { ctx.Response.StatusCode = StatusCodes.Status401Unauthorized; return Task.CompletedTask; };
    o.Events.OnRedirectToAccessDenied = ctx => { ctx.Response.StatusCode = StatusCodes.Status403Forbidden; return Task.CompletedTask; };
});
builder.Services.AddAuthorization();
// One global limiter picks the budget by path, because MapIdentityApi maps every identity route in a single group:
//  - "auth-strict": credential-guessing / mail-sending routes, per client IP
//  - "auth-loose":  all other /api/auth routes (refresh, confirmEmail, manage/*, logout), per client IP
//  - "me-writes":   unsafe /api/me requests, per authenticated user id
// UseRateLimiter runs after UseAuthentication on purpose: the per-user partition needs ctx.User.
var strictAuthRoutes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    { "login", "register", "forgotPassword", "resetPassword", "resendConfirmationEmail" };
static RateLimitPartition<string> Fixed(string key, int permits, TimeSpan window) =>
    RateLimitPartition.GetFixedWindowLimiter(key, _ => new FixedWindowRateLimiterOptions
        { PermitLimit = permits, Window = window, QueueLimit = 0 });
// Unknown client address: never share a bucket, reject (zero permits).
static RateLimitPartition<string> NoAddress() => Fixed("no-address", 0, TimeSpan.FromMinutes(1));
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(ctx =>
    {
        var path = ctx.Request.Path;
        if (path.StartsWithSegments("/api/auth", out var rest))
        {
            if (ClientIp.PartitionKey(ctx) is not { } ip) return NoAddress();
            var route = rest.Value?.Trim('/') ?? "";
            return strictAuthRoutes.Contains(route)
                ? Fixed("auth-strict:" + ip, authStrictPerMinute, TimeSpan.FromMinutes(1))
                : Fixed("auth-loose:" + ip, authLoosePerMinute, TimeSpan.FromMinutes(1));
        }
        var m = ctx.Request.Method;
        var unsafeMethod = !(HttpMethods.IsGet(m) || HttpMethods.IsHead(m) || HttpMethods.IsOptions(m) || HttpMethods.IsTrace(m));
        if (unsafeMethod && path.StartsWithSegments("/api/me") &&
            ctx.User.FindFirstValue(ClaimTypes.NameIdentifier) is { } uid)
            return Fixed("me-writes:" + uid, mePerMinute, TimeSpan.FromMinutes(1));
        return RateLimitPartition.GetNoLimiter("none");
    });
    o.AddPolicy("overview", ctx => ClientIp.PartitionKey(ctx) is { } ip
        ? Fixed("overview:" + ip, overviewPerHour, TimeSpan.FromHours(1))
        : NoAddress());
    o.OnRejected = async (c, _) =>
        await Results.Problem(statusCode: StatusCodes.Status429TooManyRequests, title: "Too many requests").ExecuteAsync(c.HttpContext);
});

builder.Services.AddScoped<Seeder>();
builder.Services.TryAddSingleton(TimeProvider.System);
builder.Services.AddSingleton<FeedFetcherOptions>();
builder.Services.AddSingleton<PlaceMatcherCache>();
builder.Services.AddSingleton(new WikimediaOptions
{
    RequestDelayMs = builder.Configuration.GetValue("Wikimedia:RequestDelayMs", 1000),
    BudgetSeconds = builder.Configuration.GetValue("Wikimedia:BudgetSeconds", 120),
    Contact = builder.Configuration["Wikimedia:Contact"] ?? "",
    IsDevelopment = builder.Environment.IsDevelopment(),
    SearchEnabled = builder.Configuration.GetValue("Wikimedia:SearchEnabled", false),
});
builder.Services.AddSingleton<WikimediaThrottle>();
static SocketsHttpHandler NewHandler() => new()
{
    AutomaticDecompression = DecompressionMethods.All,
    PooledConnectionLifetime = TimeSpan.FromMinutes(5),
};
builder.Services.AddHttpClient<FeedFetcher>(c =>
{
    c.Timeout = Timeout.InfiniteTimeSpan; // per-attempt timeout is enforced by FeedFetcher
    c.DefaultRequestHeaders.UserAgent.ParseAdd("Northstar/1.0 (RSS reader)");
}).ConfigurePrimaryHttpMessageHandler(NewHandler);
builder.Services.AddHttpClient<WikimediaImageService>((sp, c) =>
{
    c.Timeout = Timeout.InfiniteTimeSpan;
    c.MaxResponseContentBufferSize = 4 * 1024 * 1024;
    c.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", sp.GetRequiredService<WikimediaOptions>().UserAgent);
}).ConfigurePrimaryHttpMessageHandler(NewHandler);
builder.Services.AddScoped<StoryRebuilder>();
builder.Services.AddScoped<IngestionRunner>();
builder.Services.AddScoped<JsonImporter>();
if (builder.Configuration.GetValue("Ingest:Enabled", true)) builder.Services.AddHostedService<IngestionService>();
builder.Services.AddSingleton<GeoCache>();
builder.Services.AddScoped<StoryQueries>();

var overviewOptions = OverviewOptions.FromConfiguration(builder.Configuration);
builder.Services.AddSingleton(overviewOptions);
if (overviewOptions.Enabled)
{
    // The key is never logged. Without it the overview endpoint answers 503 and no model is registered.
    builder.Services.AddSingleton(_ => new AnthropicClient
    {
        ApiKey = builder.Configuration["Anthropic:ApiKey"],
        // The SDK timeout applies per attempt (it retries 2x by default); the overall budget is enforced by OverviewService.
        Timeout = TimeSpan.FromSeconds(overviewOptions.AttemptTimeoutSeconds),
    });
    builder.Services.AddSingleton<IOverviewModel, AnthropicOverviewModel>();
}
builder.Services.AddSingleton<OverviewService>();
builder.Services.AddProblemDetails();
builder.Services.AddOpenApi();

var corsOrigins = builder.Configuration.GetSection("Cors:Origins").Get<string[]>() ?? [];
foreach (var origin in corsOrigins)
{
    // Credentialed CORS: wildcards are unsafe, and an origin is scheme://host[:port] with no path or trailing slash.
    if (origin == "*" || !Uri.TryCreate(origin, UriKind.Absolute, out var parsed) ||
        origin != parsed.GetLeftPart(UriPartial.Authority))
        throw new InvalidOperationException(
            $"Cors:Origins entry '{origin}' is invalid. Use exact origins such as https://example.com (no '*', path or trailing slash).");
}
// NOTE (README): cookie auth with cross-site SPAs is fragile (SameSite=None needs Secure and is blocked by many browsers);
// serve the SPA same-site (SameSite=Lax) or use bearer tokens instead.
if (corsOrigins.Length > 0)
    builder.Services.AddCors(o => o.AddPolicy("spa", p => p
        .WithOrigins(corsOrigins).AllowCredentials().AllowAnyHeader().AllowAnyMethod()
        .SetPreflightMaxAge(TimeSpan.FromHours(1))));

var app = builder.Build();

var isImport = args.Length > 0 && args[0] == "import";
if (isImport || app.Configuration.GetValue("Database:MigrateOnStartup", true))
{
    using var scope = app.Services.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<NorthstarDbContext>();
    await db.Database.MigrateAsync();
    await scope.ServiceProvider.GetRequiredService<Seeder>().SeedAsync();
}

if (isImport) return await ImportCommand.RunAsync(app.Services, args);

if (!app.Environment.IsDevelopment())
    ProductionChecks.RequireEmailSender(requireConfirmedEmail, app.Services.GetRequiredService<IEmailSender<ApplicationUser>>());

// Must be the very first middleware so every later component sees the real client address and scheme.
app.UseForwardedHeaders();
if (!app.Environment.IsDevelopment()) app.UseHsts();

// Security headers go first (before the exception handler, which clears headers on 500s) and are applied in
// OnStarting so they survive error handling and also appear on CORS preflight responses.
app.Use(async (ctx, next) =>
{
    ctx.Response.OnStarting(() =>
    {
        var headers = ctx.Response.Headers;
        headers["X-Content-Type-Options"] = "nosniff";
        headers["Content-Security-Policy"] = "default-src 'none'; frame-ancestors 'none'";
        headers["Referrer-Policy"] = "no-referrer";
        return Task.CompletedTask;
    });
    await next();
});
app.UseExceptionHandler();
app.UseStatusCodePages();
if (corsOrigins.Length > 0) app.UseCors("spa");
if (requireHttps)
    app.Use(async (ctx, next) =>
    {
        if (!ctx.Request.IsHttps && !HttpMethods.IsOptions(ctx.Request.Method) && ctx.Request.Path.StartsWithSegments("/api/auth"))
        {
            await Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: "HTTPS required",
                detail: "Authentication endpoints are only served over HTTPS.").ExecuteAsync(ctx);
            return;
        }
        await next();
    });
app.UseCsrfGuard();
app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();

if (app.Environment.IsDevelopment()) app.MapOpenApi();
app.MapDefaultEndpoints();
app.MapHealthEndpoints();
app.MapStoryEndpoints();
app.MapGeoEndpoints();
// Known/accepted risk: POST /api/auth/register reveals whether an email is already registered (duplicate-email
// validation error). Replacing MapIdentityApi's register with a non-enumerating flow is out of scope here.
var auth = app.MapGroup("/api/auth");
auth.MapIdentityApi<ApplicationUser>().AddEndpointFilter(async (ctx, next) =>
{
    var result = await next(ctx);
    // A failed login (bad password, lockout, unconfirmed email, ...) must look identical to avoid account enumeration.
    if ((result is INestedHttpResult nested ? nested.Result : result) is IStatusCodeHttpResult { StatusCode: StatusCodes.Status401Unauthorized } &&
        ctx.HttpContext.Request.Path.Value?.EndsWith("/login", StringComparison.OrdinalIgnoreCase) == true)
        return Results.Problem(statusCode: StatusCodes.Status401Unauthorized, title: "Invalid credentials");
    return result;
});
auth.MapPost("/logout", async (SignInManager<ApplicationUser> signIn) =>
{
    await signIn.SignOutAsync();
    return Results.NoContent();
}).RequireAuthorization();
app.MapMeEndpoints();

app.Run();
return 0;

public partial class Program;
