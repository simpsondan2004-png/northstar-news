using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;

namespace Northstar.Tests;

[Collection("pg")]
public class ProductionStartupTests(PgFixture pg)
{
    private static readonly (string, string)[] Valid =
    [
        ("AllowedHosts", "news.example.org"),
        ("App:PublicBaseUrl", "https://news.example.org"),
        ("Auth:RequireConfirmedEmail", "false"),
    ];

    private static WebApplicationFactory<Program> Prod(Harness h, params (string Key, string Value)[] overrides)
    {
        var settings = Valid.Where(v => overrides.All(o => o.Key != v.Item1)).Concat(overrides.Select(o => (o.Key, o.Value))).ToList();
        return h.Factory.WithWebHostBuilder(b =>
        {
            b.UseSetting("environment", "Production");
            foreach (var (k, v) in settings) b.UseSetting(k, v);
        });
    }

    private static async Task AssertFailsAsync(WebApplicationFactory<Program> f, string messagePart)
    {
        using var _ = f;
        var ex = await Assert.ThrowsAnyAsync<Exception>(() => { f.CreateClient().Dispose(); return Task.CompletedTask; });
        for (Exception? e = ex; e is not null; e = e.InnerException)
            if (e is InvalidOperationException && e.Message.Contains(messagePart)) return;
        Assert.Fail($"Expected an InvalidOperationException containing '{messagePart}', got: {ex}");
    }

    [Fact]
    public async Task ValidProductionConfig_Starts()
    {
        await using var h = await Harness.CreateAsync(pg);
        using var f = Prod(h);
        using var c = f.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://news.example.org") });
        Assert.Equal(System.Net.HttpStatusCode.OK, (await c.GetAsync("/api/health")).StatusCode);
    }

    [Theory]
    [InlineData("localhost")]
    [InlineData("*")]
    [InlineData("")]
    [InlineData("news.example.org;*")]
    public async Task BadAllowedHosts_FailsStartup(string hosts)
    {
        await using var h = await Harness.CreateAsync(pg);
        await AssertFailsAsync(Prod(h, ("AllowedHosts", hosts)), "AllowedHosts");
    }

    [Fact]
    public async Task AllowedHosts_CanBeWaivedExplicitly()
    {
        await using var h = await Harness.CreateAsync(pg);
        using var f = Prod(h, ("AllowedHosts", "*"), ("Startup:AllowAnyHost", "true"));
        f.CreateClient().Dispose();
    }

    [Theory]
    [InlineData("")]
    [InlineData("news.example.org")]
    [InlineData("ftp://news.example.org")]
    public async Task BadPublicBaseUrl_FailsStartup(string url)
    {
        await using var h = await Harness.CreateAsync(pg);
        await AssertFailsAsync(Prod(h, ("App:PublicBaseUrl", url)), "App:PublicBaseUrl");
    }

    [Fact]
    public async Task PublicBaseUrl_CanBeWaivedExplicitly()
    {
        await using var h = await Harness.CreateAsync(pg);
        using var f = Prod(h, ("App:PublicBaseUrl", ""), ("Startup:SkipPublicBaseUrlCheck", "true"));
        f.CreateClient().Dispose();
    }

    [Fact]
    public async Task ConfirmedEmailWithLoggingSender_FailsStartup()
    {
        await using var h = await Harness.CreateAsync(pg);
        await AssertFailsAsync(Prod(h, ("Auth:RequireConfirmedEmail", "true")), "Auth__RequireConfirmedEmail=false");
        // unset defaults to required outside Development
        await AssertFailsAsync(Prod(h, ("Auth:RequireConfirmedEmail", "")), "Auth__RequireConfirmedEmail=false");
    }

    [Fact]
    public async Task Health_HidesFeedErrors_OutsideDevelopment()
    {
        await using var h = await Harness.CreateAsync(pg);
        await h.QueryAsync(async db =>
        {
            var f = await db.Feeds.OrderBy(f => f.Id).FirstAsync();
            f.Enabled = true; f.LastOk = false; f.LastError = "connect to 10.0.0.5 refused";
            await db.SaveChangesAsync();
            return 0;
        });
        using var f = Prod(h);
        using var c = f.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://news.example.org") });
        var body = await c.GetFromJsonAsync<JsonElement>("/api/health");
        Assert.Equal("degraded", body.GetProperty("status").GetString());
        var feed = body.GetProperty("feeds")[0];
        Assert.Equal(JsonValueKind.Null, feed.GetProperty("error").ValueKind);
        Assert.False(feed.GetProperty("ok").GetBoolean());
    }
}
