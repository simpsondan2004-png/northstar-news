using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using System.Net.Http.Json;
using System.Text.Json;
using Npgsql;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Northstar.Api.Data;
using Testcontainers.PostgreSql;

namespace Northstar.Tests;

public class SeedingIntegrationTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _pg = new PostgreSqlBuilder("postgres:17").Build();
    private WebApplicationFactory<Program> _factory = null!;
    private int ExpectedFeeds;

    public async Task InitializeAsync()
    {
        await _pg.StartAsync();
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseSetting("ConnectionStrings:Northstar", _pg.GetConnectionString());
            b.UseSetting("Ingest:Enabled", "false");
        });
        ExpectedFeeds = JsonDocument.Parse(await File.ReadAllTextAsync(
            Path.Combine(AppContext.BaseDirectory, "seed", "feeds.json"))).RootElement.GetArrayLength();
    }

    public async Task DisposeAsync()
    {
        await _factory.DisposeAsync();
        await _pg.DisposeAsync();
    }

    [Fact]
    public async Task StartupMigratesAndSeeds_AndSeedingTwiceIsIdempotent()
    {
        using var client = _factory.CreateClient(); // boots the app: migrate + seed
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<NorthstarDbContext>();

        Assert.Equal(ExpectedFeeds, await db.Feeds.CountAsync());
        var geo = await db.GeoAreas.CountAsync();
        Assert.True(geo > 200, $"expected >200 geo areas, got {geo}");
        var uk = await db.GeoAreas.SingleAsync(g => g.Code == 826);
        Assert.Contains("Britain", uk.Aliases);
        Assert.True(uk.IsCountry);
        Assert.Equal(154, uk.ParentCode);

        await scope.ServiceProvider.GetRequiredService<Seeder>().SeedAsync();
        await scope.ServiceProvider.GetRequiredService<Seeder>().SeedAsync();

        Assert.Equal(ExpectedFeeds, await db.Feeds.CountAsync());
        Assert.Equal(geo, await db.GeoAreas.CountAsync());

        var health = await client.GetFromJsonAsync<JsonElement>("/api/health");
        Assert.Equal(ExpectedFeeds, health.GetProperty("feeds").GetArrayLength());
        Assert.Equal(geo, health.GetProperty("m49Entries").GetInt32());
    }

    // Runs against a fresh empty database (migrated, not seeded) inside the same container.
    private async Task<ServiceProvider> NewEmptyDbAsync(string name, string? feedsFile = null)
    {
        await using (var admin = new NpgsqlConnection(_pg.GetConnectionString()))
        {
            await admin.OpenAsync();
            await using var cmd = new NpgsqlCommand($"CREATE DATABASE \"{name}\"", admin);
            await cmd.ExecuteNonQueryAsync();
        }
        var cs = new NpgsqlConnectionStringBuilder(_pg.GetConnectionString()) { Database = name, Pooling = false }.ConnectionString;
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IHostEnvironment>(new FakeEnv());
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder()
            .AddInMemoryCollection([new("Seed:FeedsFile", feedsFile)]).Build());
        services.AddDbContext<NorthstarDbContext>(o => o.UseNpgsql(cs).UseSnakeCaseNamingConvention());
        services.AddScoped<Seeder>();
        var sp = services.BuildServiceProvider();
        using var scope = sp.CreateScope();
        await scope.ServiceProvider.GetRequiredService<NorthstarDbContext>().Database.MigrateAsync();
        return sp;
    }

    private sealed class FakeEnv : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Test";
        public string ApplicationName { get; set; } = "Test";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = null!;
    }

    [Fact]
    public async Task ConcurrentSeeding_DoesNotThrow_AndProducesCorrectCounts()
    {
        await using var sp = await NewEmptyDbAsync("concurrent_seed");
        async Task Run()
        {
            using var scope = sp.CreateScope();
            await scope.ServiceProvider.GetRequiredService<Seeder>().SeedAsync();
        }
        await Task.WhenAll(Run(), Run(), Run());

        using var check = sp.CreateScope();
        var db = check.ServiceProvider.GetRequiredService<NorthstarDbContext>();
        Assert.Equal(ExpectedFeeds, await db.Feeds.CountAsync());
        Assert.True(await db.GeoAreas.CountAsync() > 200);
    }

    [Fact]
    public async Task Seeding_InsertsMissingFeeds_WithoutOverwritingExisting()
    {
        using var client = _factory.CreateClient();
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<NorthstarDbContext>();
        var seeder = scope.ServiceProvider.GetRequiredService<Seeder>();

        var bbc = await db.Feeds.SingleAsync(f => f.Name == "BBC News");
        db.Feeds.Remove(bbc);
        var npr = await db.Feeds.SingleAsync(f => f.Name == "NPR");
        npr.Lean = Lean.CentreRight;
        npr.Enabled = false;
        var uk = await db.GeoAreas.SingleAsync(g => g.Code == 826);
        uk.Name = "Custom UK";
        await db.SaveChangesAsync();

        await seeder.SeedAsync();

        db.ChangeTracker.Clear();
        Assert.Equal(ExpectedFeeds, await db.Feeds.CountAsync());
        Assert.True(await db.Feeds.AnyAsync(f => f.Name == "BBC News"));
        var nprAfter = await db.Feeds.SingleAsync(f => f.Name == "NPR");
        Assert.Equal(Lean.CentreRight, nprAfter.Lean);
        Assert.Equal("Centre-right", await db.Database
            .SqlQuery<string>($"SELECT lean AS \"Value\" FROM feeds WHERE name = 'NPR'").SingleAsync());
        Assert.False(nprAfter.Enabled);
        Assert.Equal("Custom UK", (await db.GeoAreas.SingleAsync(g => g.Code == 826)).Name);
    }

    [Fact]
    public async Task Seeding_UnknownLean_ThrowsNamingTheFeed_AndSeedsNothing()
    {
        var file = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(file, """
                [{ "name": "Good", "url": "https://example.com/g", "lean": "Centre-left" },
                 { "name": "Typo", "url": "https://example.com/t", "lean": "Center" }]
                """);
            await using var sp = await NewEmptyDbAsync("bad_lean_seed", file);
            using var scope = sp.CreateScope();
            var ex = await Assert.ThrowsAsync<InvalidOperationException>(
                () => scope.ServiceProvider.GetRequiredService<Seeder>().SeedAsync());
            Assert.Contains("'Typo'", ex.Message);
            Assert.Contains("'Center'", ex.Message);

            using var check = sp.CreateScope();
            Assert.Equal(0, await check.ServiceProvider.GetRequiredService<NorthstarDbContext>().Feeds.CountAsync());
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public async Task DeletingReferencedGeoArea_Throws()
    {
        using var client = _factory.CreateClient();
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<NorthstarDbContext>();

        var user = new ApplicationUser { UserName = "u1", Email = "u1@example.com" };
        db.Users.Add(user);
        db.FollowedPlaces.Add(new FollowedPlace { UserId = user.Id, M49Code = 826 });
        await db.SaveChangesAsync();

        db.ChangeTracker.Clear(); // untrack dependents so the database FK (not EF cascade logic) is what rejects the delete
        db.GeoAreas.Remove(await db.GeoAreas.SingleAsync(g => g.Code == 826));
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    [Fact]
    public async Task DeletingFeedWithArticles_Throws()
    {
        using var client = _factory.CreateClient();
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<NorthstarDbContext>();

        var feed = await db.Feeds.FirstAsync();
        db.Articles.Add(new Article { Url = "https://example.com/a", FeedId = feed.Id, Title = "t", RetrievedAt = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync();

        db.ChangeTracker.Clear();
        db.Feeds.Remove(await db.Feeds.SingleAsync(f => f.Id == feed.Id));
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    [Fact]
    public async Task NonUtcOffset_IsRejectedByNpgsql_CallersMustConvertToUtc()
    {
        using var client = _factory.CreateClient();
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<NorthstarDbContext>();
        var feed = await db.Feeds.FirstAsync();

        var local = new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.FromHours(2));
        db.Articles.Add(new Article { Url = "https://example.com/offset", FeedId = feed.Id, Title = "t", RetrievedAt = local });
        // Documented behaviour: timestamptz requires offset 0; callers must call ToUniversalTime().
        await Assert.ThrowsAnyAsync<Exception>(() => db.SaveChangesAsync());

        db.ChangeTracker.Clear();
        db.Articles.Add(new Article { Url = "https://example.com/offset", FeedId = feed.Id, Title = "t", RetrievedAt = local.ToUniversalTime() });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var back = await db.Articles.SingleAsync(a => a.Url == "https://example.com/offset");
        Assert.Equal(local, back.RetrievedAt);
        Assert.Equal(TimeSpan.Zero, back.RetrievedAt.Offset);
    }
}
