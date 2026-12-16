using Microsoft.AspNetCore.TestHost;
using System.Net;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Northstar.Api.Data;
using Northstar.Api.Ingestion;
using Npgsql;
using Testcontainers.PostgreSql;

namespace Northstar.Tests;

public sealed class PgFixture : IAsyncLifetime
{
    public PostgreSqlContainer Pg { get; } = new PostgreSqlBuilder("postgres:17").WithCommand("-c", "max_connections=1000").Build();
    public Task InitializeAsync() => Pg.StartAsync();
    public Task DisposeAsync() => Pg.DisposeAsync().AsTask();

    public async Task<string> NewDatabaseAsync()
    {
        var name = "t_" + Guid.NewGuid().ToString("N");
        await using var admin = new NpgsqlConnection(Pg.GetConnectionString());
        await admin.OpenAsync();
        await using var cmd = new NpgsqlCommand($"CREATE DATABASE \"{name}\"", admin);
        await cmd.ExecuteNonQueryAsync();
        // Every test boots its own host (and so its own Npgsql pool per database) and many are never disposed:
        // cap pool size, release idle connections quickly and allow slow connects so a loaded machine cannot exhaust the server.
        return new NpgsqlConnectionStringBuilder(Pg.GetConnectionString())
            { Database = name, MaxPoolSize = 10, ConnectionIdleLifetime = 5, ConnectionPruningInterval = 2, Timeout = 60 }.ConnectionString;
    }
}

[CollectionDefinition("pg")]
public class PgCollection : ICollectionFixture<PgFixture>;

public sealed class StubHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond) : HttpMessageHandler
{
    public int Calls;
    public List<string> Urls { get; } = [];
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        Interlocked.Increment(ref Calls);
        lock (Urls) Urls.Add(request.RequestUri!.ToString());
        return await respond(request);
    }
    public int CallsTo(string urlPart) { lock (Urls) return Urls.Count(u => u.Contains(urlPart)); }
}

/// <summary>TestServer has no remote address; the API rejects rate-limited requests without one, so give every request loopback.</summary>
public sealed class FakeClientIpFilter : IStartupFilter
{
    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        app.Use((ctx, n) => { ctx.Connection.RemoteIpAddress ??= IPAddress.Loopback; return n(ctx); });
        next(app);
    };
}

public sealed class Harness : IAsyncDisposable
{
    public WebApplicationFactory<Program> Factory = null!;
    public FakeTimeProvider Time = new(new DateTimeOffset(2026, 12, 13, 12, 0, 0, TimeSpan.Zero));
    public StubHandler Feeds = null!;
    public StubHandler Wiki = null!;
    public Dictionary<string, (HttpStatusCode Status, string Body)> FeedResponses = [];
    public Func<HttpRequestMessage, Task<HttpResponseMessage>>? FeedOverride;
    public Func<HttpRequestMessage, Task<HttpResponseMessage>>? WikiOverride;
    public string ConnectionString = "";

    public static async Task<Harness> CreateAsync(PgFixture pg, DateTimeOffset? start = null, bool wikiSearch = true)
    {
        var h = new Harness();
        if (start is { } st) h.Time = new FakeTimeProvider(st);
        var cs = await pg.NewDatabaseAsync();
        h.ConnectionString = cs;
        h.Feeds = new StubHandler(async req =>
        {
            if (h.FeedOverride is { } o) return await o(req);
            return h.FeedResponses.TryGetValue(req.RequestUri!.ToString(), out var r)
                ? new HttpResponseMessage(r.Status) { Content = new StringContent(r.Body, Encoding.UTF8, "application/xml") }
                : new HttpResponseMessage(HttpStatusCode.NotFound);
        });
        h.Wiki = new StubHandler(req => h.WikiOverride is { } o ? o(req) : Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(WikiJson, Encoding.UTF8, "application/json"),
        }));
        h.Factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseSetting("ConnectionStrings:Northstar", cs);
            b.UseSetting("Ingest:Enabled", "false");
            b.ConfigureTestServices(s =>
            {
                s.AddSingleton<TimeProvider>(h.Time);
                s.AddTransient<IStartupFilter, FakeClientIpFilter>();
                s.AddSingleton(new FeedFetcherOptions { RetryBaseDelay = TimeSpan.Zero });
                s.AddSingleton(new Northstar.Api.Images.WikimediaOptions { RequestDelayMs = 0, IsDevelopment = true, SearchEnabled = wikiSearch });
                s.AddHttpClient<FeedFetcher>().ConfigurePrimaryHttpMessageHandler(() => h.Feeds);
                s.AddHttpClient<Northstar.Api.Images.WikimediaImageService>().ConfigurePrimaryHttpMessageHandler(() => h.Wiki);
            });
        });
        h.Factory.CreateClient().Dispose(); // boots host: migrate + seed
        return h;
    }

    public const string WikiJson = """
        {"query":{"pages":[{"title":"File:Example photo.jpg","imageinfo":[{"thumburl":"https://upload.wikimedia.org/x.jpg",
        "descriptionurl":"https://commons.wikimedia.org/wiki/File:Example_photo.jpg",
        "extmetadata":{"Artist":{"value":"<a href=\"x\">Jane Doe</a>"},"LicenseShortName":{"value":"CC BY 4.0"},
        "LicenseUrl":{"value":"https://creativecommons.org/licenses/by/4.0"}}}]}]}}
        """;

    public async Task UseFeedsAsync(params (string Name, string Url)[] feeds)
    {
        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<NorthstarDbContext>();
        foreach (var f in await db.Feeds.ToListAsync())
        {
            var m = feeds.Where(x => x.Name == f.Name).ToList();
            f.Enabled = m.Count > 0;
            if (m.Count > 0) f.Url = m[0].Url;
        }
        await db.SaveChangesAsync();
    }

    public async Task<IngestSummary> RunAsync()
    {
        using var scope = Factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<IngestionRunner>().RunAsync(CancellationToken.None);
    }

    public async Task<T> QueryAsync<T>(Func<NorthstarDbContext, Task<T>> f)
    {
        using var scope = Factory.Services.CreateScope();
        return await f(scope.ServiceProvider.GetRequiredService<NorthstarDbContext>());
    }

    public static string Rss(params (string Title, string Url, string? Date)[] items) =>
        "<?xml version=\"1.0\"?><rss version=\"2.0\"><channel><title>t</title>" +
        string.Concat(items.Select(i =>
            $"<item><title>{i.Title}</title><link>{i.Url}</link><description>Summary of {i.Title}</description>" +
            (i.Date is null ? "" : $"<pubDate>{i.Date}</pubDate>") + "</item>")) +
        "</channel></rss>";

    public ValueTask DisposeAsync() => Factory.DisposeAsync();
}
