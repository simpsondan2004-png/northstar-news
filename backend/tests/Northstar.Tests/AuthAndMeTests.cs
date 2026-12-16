using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Northstar.Api.Auth;
using Northstar.Api.Data;
using Northstar.Api.Import;
using Northstar.Api.Stories;

namespace Northstar.Tests;

[Collection("pg")]
public class AuthAndMeTests(PgFixture pg)
{
    private const string Pw = "Passw0rd!xyz1";
    private static readonly string Fx = Path.Combine(AppContext.BaseDirectory, "Fixtures");

    private sealed class Env(WebApplicationFactory<Program> factory, Harness h) : IDisposable
    {
        public WebApplicationFactory<Program> Factory = factory;
        public Harness H = h;
        public void Dispose() { Factory.Dispose(); }
    }

    private async Task<Env> StartAsync(bool confirmed = false, int rateLimit = 1000, int looseLimit = 1000, int meLimit = 1000,
        params (string Key, string Value)[] extra)
    {
        var expected = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(Fx, "parity-expected.json"))).RootElement;
        var h = await Harness.CreateAsync(pg, DateTimeOffset.FromUnixTimeMilliseconds(expected.GetProperty("now").GetInt64()));
        using (var scope = h.Factory.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<JsonImporter>().ImportArticlesAsync(Path.Combine(Fx, "parity-input.json"), default);
            await scope.ServiceProvider.GetRequiredService<StoryRebuilder>().RebuildAsync(default);
        }
        var f = h.Factory.WithWebHostBuilder(b =>
        {
            b.UseSetting("Auth:RequireConfirmedEmail", confirmed ? "true" : "false");
            b.UseSetting("RateLimits:AuthStrictPerMinute", rateLimit.ToString());
            b.UseSetting("RateLimits:AuthLoosePerMinute", looseLimit.ToString());
            b.UseSetting("RateLimits:MePerMinute", meLimit.ToString());
            b.UseSetting("Auth:SecurityStampValidationMinutes", "0");
            foreach (var (k, v) in extra) b.UseSetting(k, v);
        });
        return new Env(f, h);
    }

    private static HttpClient NewClient(Env e, bool header = true)
    {
        var c = e.Factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        if (header) c.DefaultRequestHeaders.Add("X-Northstar-Client", "1");
        return c;
    }

    private static async Task<HttpClient> LoggedInAsync(Env e, string email)
    {
        var c = NewClient(e);
        Assert.Equal(HttpStatusCode.OK, (await c.PostAsJsonAsync("/api/auth/register", new { email, password = Pw })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await c.PostAsJsonAsync("/api/auth/login?useCookies=true", new { email, password = Pw })).StatusCode);
        return c;
    }

    private static async Task<List<string>> StoryIdsAsync(HttpClient c)
    {
        var j = await c.GetFromJsonAsync<JsonElement>("/api/stories?limit=100");
        return j.GetProperty("items").EnumerateArray().Select(x => x.GetProperty("id").GetString()!).ToList();
    }

    private static Task<HttpResponseMessage> Put(HttpClient c, string url) => c.PutAsync(url, null);

    [Fact]
    public async Task Cookie_Flow_And_Unauthenticated_Is401_NotRedirect()
    {
        using var e = await StartAsync();
        var anon = e.Factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.GetAsync("/api/me")).StatusCode);

        var c = await LoggedInAsync(e, "a@example.com");
        var me = await c.GetFromJsonAsync<JsonElement>("/api/me");
        Assert.Equal("a@example.com", me.GetProperty("email").GetString());
        Assert.False(string.IsNullOrEmpty(me.GetProperty("id").GetString()));

        var patch = await c.PatchAsJsonAsync("/api/me", new { displayName = "  Ann  " });
        Assert.Equal("Ann", (await patch.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("displayName").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PatchAsJsonAsync("/api/me", new { displayName = new string('x', 81) })).StatusCode);
        // absent property leaves the name alone
        var untouched = await c.PatchAsJsonAsync("/api/me", new { });
        Assert.Equal("Ann", (await untouched.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("displayName").GetString());
        // control / format characters rejected, NFC applied
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PatchAsJsonAsync("/api/me", new { displayName = "A\u0007b" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PatchAsJsonAsync("/api/me", new { displayName = "A\u200Bb" })).StatusCode);
        var nfc = await c.PatchAsJsonAsync("/api/me", new { displayName = "Jose\u0301" });
        Assert.Equal("Jos\u00e9", (await nfc.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("displayName").GetString());
        var cleared = await c.PatchAsJsonAsync("/api/me", new { displayName = (string?)null });
        Assert.Equal(JsonValueKind.Null, (await cleared.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("displayName").ValueKind);
    }

    [Fact]
    public async Task Cookie_Attributes_AreHardened()
    {
        using var e = await StartAsync();
        var c = NewClient(e);
        await c.PostAsJsonAsync("/api/auth/register", new { email = "c@example.com", password = Pw });
        var r = await c.PostAsJsonAsync("/api/auth/login?useCookies=true", new { email = "c@example.com", password = Pw });
        var cookie = r.Headers.GetValues("Set-Cookie").First(v => v.StartsWith("northstar.auth="));
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=lax", cookie, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Bearer_Flow_Works()
    {
        using var e = await StartAsync();
        var c = NewClient(e);
        await c.PostAsJsonAsync("/api/auth/register", new { email = "b@example.com", password = Pw });
        var login = await c.PostAsJsonAsync("/api/auth/login", new { email = "b@example.com", password = Pw });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var token = (await login.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString()!;

        var bare = e.Factory.CreateClient();
        var req = new HttpRequestMessage(HttpMethod.Get, "/api/me");
        req.Headers.Authorization = new("Bearer", token);
        var res = await bare.SendAsync(req);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal("b@example.com", (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("email").GetString());
    }

    [Fact]
    public async Task UnsafeRequest_WithoutClientHeader_Is403()
    {
        using var e = await StartAsync();
        var c = await LoggedInAsync(e, "d@example.com");
        var ids = await StoryIdsAsync(c);
        var noHeader = NewClient(e, header: false);
        Assert.Equal(HttpStatusCode.Forbidden, (await noHeader.PutAsync($"/api/me/saved/{ids[0]}", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await noHeader.PostAsJsonAsync("/api/auth/login?useCookies=true", new { email = "d@example.com", password = Pw })).StatusCode);
        // safe methods need no header
        Assert.Equal(HttpStatusCode.OK, (await noHeader.GetAsync("/api/stories?limit=1")).StatusCode);
    }

    [Fact]
    public async Task Saved_Lifecycle_And_Survives_StoryDeletion()
    {
        using var e = await StartAsync();
        var c = await LoggedInAsync(e, "s@example.com");
        var ids = await StoryIdsAsync(c);
        var id = ids[0];

        Assert.Equal(HttpStatusCode.BadRequest, (await Put(c, "/api/me/saved/nope")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.DeleteAsync("/api/me/saved/nope")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Put(c, "/api/me/saved/000000000000")).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await Put(c, $"/api/me/saved/{id}")).StatusCode);
        var first = (await c.GetFromJsonAsync<JsonElement>("/api/me/saved"))[0];
        Assert.Equal(id, first.GetProperty("storyId").GetString());
        Assert.True(first.GetProperty("available").GetBoolean());
        Assert.Equal(id, first.GetProperty("card").GetProperty("id").GetString());
        var savedAt = first.GetProperty("savedAt").GetDateTimeOffset();
        var liveTitle = first.GetProperty("title").GetString();

        e.H.Time.Advance(TimeSpan.FromMinutes(5));
        Assert.Equal(HttpStatusCode.NoContent, (await Put(c, $"/api/me/saved/{id}")).StatusCode);
        var again = await c.GetFromJsonAsync<JsonElement>("/api/me/saved");
        Assert.Equal(1, again.GetArrayLength());
        Assert.Equal(savedAt, again[0].GetProperty("savedAt").GetDateTimeOffset());

        // newest saved first
        Assert.Equal(HttpStatusCode.NoContent, (await Put(c, $"/api/me/saved/{ids[1]}")).StatusCode);
        Assert.Equal(ids[1], (await c.GetFromJsonAsync<JsonElement>("/api/me/saved"))[0].GetProperty("storyId").GetString());

        using (var scope = e.Factory.Services.CreateScope())
            await scope.ServiceProvider.GetRequiredService<NorthstarDbContext>().Stories.Where(s => s.Id == id).ExecuteDeleteAsync();
        var after = (await c.GetFromJsonAsync<JsonElement>("/api/me/saved")).EnumerateArray().First(x => x.GetProperty("storyId").GetString() == id);
        Assert.False(after.GetProperty("available").GetBoolean());
        Assert.Equal(liveTitle, after.GetProperty("title").GetString());
        Assert.Equal(JsonValueKind.Null, after.GetProperty("card").ValueKind);

        Assert.Equal(HttpStatusCode.NoContent, (await c.DeleteAsync($"/api/me/saved/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await c.DeleteAsync($"/api/me/saved/{id}")).StatusCode);
        Assert.Equal(1, (await c.GetFromJsonAsync<JsonElement>("/api/me/saved")).GetArrayLength());
    }

    [Fact]
    public async Task Follows_Feed_And_Isolation()
    {
        using var e = await StartAsync();
        var a = await LoggedInAsync(e, "fa@example.com");
        var b = await LoggedInAsync(e, "fb@example.com");

        Assert.Equal(HttpStatusCode.NotFound, (await Put(a, "/api/me/follows/999999")).StatusCode);
        Assert.Equal(0, (await a.GetFromJsonAsync<JsonElement>("/api/me/feed")).GetProperty("items").GetArrayLength());

        Assert.Equal(HttpStatusCode.NoContent, (await Put(a, "/api/me/follows/150")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Put(a, "/api/me/follows/150")).StatusCode);
        var follows = await a.GetFromJsonAsync<JsonElement>("/api/me/follows");
        Assert.Equal(1, follows.GetArrayLength());
        Assert.Equal(150, follows[0].GetProperty("code").GetInt32());
        Assert.False(follows[0].GetProperty("isCountry").GetBoolean());
        Assert.Equal(150, follows[0].GetProperty("chain").EnumerateArray().Last().GetProperty("code").GetInt32());

        var feed = (await a.GetFromJsonAsync<JsonElement>("/api/me/feed?limit=100")).GetProperty("items")
            .EnumerateArray().Select(x => x.GetProperty("id").GetString()!).ToList();

        List<string> expected;
        int total;
        using (var scope = e.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<NorthstarDbContext>();
            var areas = await db.GeoAreas.AsNoTracking().ToDictionaryAsync(g => g.Code);
            bool Has(int code)
            {
                int? cur = code;
                while (cur is { } c && areas.TryGetValue(c, out var ar)) { if (c == 150) return true; cur = ar.ParentCode; }
                return false;
            }
            var places = await db.StoryPlaces.AsNoTracking().Select(p => new { p.StoryId, p.M49Code }).ToListAsync();
            var hit = places.Where(p => Has(p.M49Code)).Select(p => p.StoryId).ToHashSet();
            expected = await db.Stories.AsNoTracking().OrderBy(s => s.Rank).Select(s => s.Id).Where(id => hit.Contains(id)).ToListAsync();
            total = await db.Stories.CountAsync();
        }
        Assert.NotEmpty(expected);
        Assert.Equal(expected, feed);
        Assert.True(feed.Count < total);
        Assert.Equal(1, (await a.GetFromJsonAsync<JsonElement>("/api/me/feed?limit=1")).GetProperty("items").GetArrayLength());
        Assert.Equal(HttpStatusCode.BadRequest, (await a.GetAsync("/api/me/feed?limit=abc")).StatusCode);

        // user B sees nothing of A's
        var sid = (await StoryIdsAsync(a))[0];
        await Put(a, $"/api/me/saved/{sid}");
        Assert.Equal(0, (await b.GetFromJsonAsync<JsonElement>("/api/me/saved")).GetArrayLength());
        Assert.Equal(0, (await b.GetFromJsonAsync<JsonElement>("/api/me/follows")).GetArrayLength());
        Assert.Equal(0, (await b.GetFromJsonAsync<JsonElement>("/api/me/feed")).GetProperty("items").GetArrayLength());

        Assert.Equal(HttpStatusCode.NoContent, (await a.DeleteAsync("/api/me/follows/150")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await a.DeleteAsync("/api/me/follows/150")).StatusCode);
        Assert.Equal(0, (await a.GetFromJsonAsync<JsonElement>("/api/me/follows")).GetArrayLength());
    }

    [Fact]
    public async Task Unconfirmed_Login_Is401_WhenConfirmationRequired()
    {
        using var e = await StartAsync(confirmed: true);
        var c = NewClient(e);
        Assert.Equal(HttpStatusCode.OK, (await c.PostAsJsonAsync("/api/auth/register", new { email = "u@example.com", password = Pw })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await c.PostAsJsonAsync("/api/auth/login?useCookies=true", new { email = "u@example.com", password = Pw })).StatusCode);
    }

    [Fact]
    public async Task Auth_RateLimit_Returns429()
    {
        using var e = await StartAsync(rateLimit: 3);
        var c = NewClient(e);
        var codes = new List<HttpStatusCode>();
        for (var i = 0; i < 5; i++)
            codes.Add((await c.PostAsJsonAsync("/api/auth/login", new { email = "x@example.com", password = Pw })).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, codes[^1]);
        Assert.DoesNotContain(HttpStatusCode.TooManyRequests, codes.Take(3));
        var last = await c.PostAsJsonAsync("/api/auth/login", new { email = "x@example.com", password = Pw });
        Assert.Equal(429, (await last.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("status").GetInt32());
    }

    private static Task<HttpResponseMessage> DeleteMe(HttpClient c, object? body)
    {
        var req = new HttpRequestMessage(HttpMethod.Delete, "/api/me");
        if (body is not null) req.Content = JsonContent.Create(body);
        return c.SendAsync(req);
    }

    [Fact]
    public async Task DeleteMe_RequiresPassword_ThenRemovesUserAndRows()
    {
        using var e = await StartAsync();
        var c = await LoggedInAsync(e, "del@example.com");
        await Put(c, "/api/me/follows/150");
        await Put(c, $"/api/me/saved/{(await StoryIdsAsync(c))[0]}");

        Assert.Equal(HttpStatusCode.BadRequest, (await DeleteMe(c, null)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await DeleteMe(c, new { password = "" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await DeleteMe(c, new { password = "Wrong-passw0rd!!" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync("/api/me")).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await DeleteMe(c, new { password = Pw })).StatusCode);
        using (var scope = e.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<NorthstarDbContext>();
            Assert.Equal(0, await db.Users.CountAsync(u => u.Email == "del@example.com"));
            Assert.Equal(0, await db.SavedStories.CountAsync());
            Assert.Equal(0, await db.FollowedPlaces.CountAsync());
        }
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync("/api/me")).StatusCode);
    }

    [Fact]
    public async Task DeleteMe_WrongPasswords_LockTheAccount()
    {
        using var e = await StartAsync();
        var c = await LoggedInAsync(e, "lock@example.com");
        for (var i = 0; i < 10; i++)
            Assert.Equal(HttpStatusCode.Forbidden, (await DeleteMe(c, new { password = "Wrong-passw0rd!!" })).StatusCode);
        // locked out: even the right password is refused, the account survives, and login is refused too
        Assert.Equal(HttpStatusCode.Forbidden, (await DeleteMe(c, new { password = Pw })).StatusCode);
        using (var scope = e.Factory.Services.CreateScope())
            Assert.Equal(1, await scope.ServiceProvider.GetRequiredService<NorthstarDbContext>().Users.CountAsync(u => u.Email == "lock@example.com"));
        var other = NewClient(e);
        Assert.Equal(HttpStatusCode.Unauthorized, (await other.PostAsJsonAsync("/api/auth/login?useCookies=true", new { email = "lock@example.com", password = Pw })).StatusCode);
    }

    [Fact]
    public async Task Logout_EndsSession_AndRequiresAuth()
    {
        using var e = await StartAsync();
        var anon = NewClient(e);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.PostAsync("/api/auth/logout", null)).StatusCode);

        var c = await LoggedInAsync(e, "out@example.com");
        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync("/api/me")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await c.PostAsync("/api/auth/logout", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync("/api/me")).StatusCode);
    }

    [Fact]
    public async Task RevokeAll_InvalidatesOtherSessions()
    {
        using var e = await StartAsync();
        var first = await LoggedInAsync(e, "rev@example.com");
        var second = NewClient(e);
        Assert.Equal(HttpStatusCode.OK, (await second.PostAsJsonAsync("/api/auth/login?useCookies=true", new { email = "rev@example.com", password = Pw })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await second.GetAsync("/api/me")).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await first.PostAsync("/api/me/sessions/revoke-all", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await second.GetAsync("/api/me")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await first.GetAsync("/api/me")).StatusCode);
    }

    [Fact]
    public async Task Cookie_IssuedByOneInstance_IsAcceptedByAnother_ViaSharedDataProtectionKeys()
    {
        using var e = await StartAsync();
        var c = NewClient(e);
        await c.PostAsJsonAsync("/api/auth/register", new { email = "dp@example.com", password = Pw });
        var login = await c.PostAsJsonAsync("/api/auth/login?useCookies=true", new { email = "dp@example.com", password = Pw });
        var cookie = login.Headers.GetValues("Set-Cookie").First(v => v.StartsWith("northstar.auth=")).Split(';')[0];

        using var second = e.Factory.WithWebHostBuilder(_ => { }); // separate host + key ring cache, same database
        var bare = second.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        var req = new HttpRequestMessage(HttpMethod.Get, "/api/me");
        req.Headers.Add("Cookie", cookie);
        var res = await bare.SendAsync(req);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal("dp@example.com", (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("email").GetString());

        using var scope = e.Factory.Services.CreateScope();
        Assert.True(await scope.ServiceProvider.GetRequiredService<NorthstarDbContext>().DataProtectionKeys.AnyAsync());
    }

    private sealed class ListProvider(List<string> lines) : ILoggerProvider
    {
        public ILogger CreateLogger(string category) => new L(lines, category);
        public void Dispose() { }
        private sealed class L(List<string> lines, string cat) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;
            public void Log<TState>(LogLevel l, EventId id, TState state, Exception? ex, Func<TState, Exception?, string> f)
            {
                lock (lines) lines.Add(cat + "|" + f(state, ex));
            }
        }
    }

    [Fact]
    public async Task ForgedHost_DoesNotControlLoggedConfirmationLink()
    {
        using var e = await StartAsync(extra: ("App:PublicBaseUrl", "https://news.example.org"));
        var lines = new List<string>();
        using var f = e.Factory.WithWebHostBuilder(b => b.ConfigureServices(s => s.AddLogging(l => l.AddProvider(new ListProvider(lines)))));
        var c = f.CreateClient();
        var req = new HttpRequestMessage(HttpMethod.Post, "/api/auth/register") { Content = JsonContent.Create(new { email = "h@example.com", password = Pw }) };
        req.Headers.Add("X-Northstar-Client", "1");
        req.Headers.Host = "evil.example";
        Assert.Equal(HttpStatusCode.OK, (await c.SendAsync(req)).StatusCode);

        string[] snapshot;
        lock (lines) snapshot = lines.ToArray();
        var line = Assert.Single(snapshot, l => l.Contains("DEV email (confirmation)"));
        Assert.Contains("https://news.example.org/api/auth/confirmEmail?", line);
        Assert.DoesNotContain("evil.example", line);
    }

    [Theory]
    [InlineData("https://evil.example/api/auth/confirmEmail?userId=1&amp;code=x#f", "https://news.example.org", "https://news.example.org/api/auth/confirmEmail?userId=1&amp;code=x#f")]
    [InlineData("http://evil.example:81/a?b=c", "http://localhost:5140/", "http://localhost:5140/a?b=c")]
    public void PublicLinks_ReplacesOnlyAuthority(string link, string baseUrl, string expected) =>
        Assert.Equal(expected, PublicLinks.Rewrite(link, baseUrl));

    [Fact]
    public void PublicLinks_WithoutValidBase_ReturnsNull()
    {
        Assert.Null(PublicLinks.Rewrite("https://x/a", ""));
        Assert.Null(PublicLinks.Rewrite("https://x/a", "not a url"));
        Assert.Null(PublicLinks.Rewrite("not a link", "https://ok.example"));
    }

    [Fact]
    public void ClientIp_Ipv4AsIs_Ipv6Masked_UnknownIsNull()
    {
        static DefaultHttpContext Ctx(string? ip) { var c = new DefaultHttpContext(); c.Connection.RemoteIpAddress = ip is null ? null : IPAddress.Parse(ip); return c; }
        Assert.Equal("203.0.113.9", ClientIp.PartitionKey(Ctx("203.0.113.9")));
        Assert.Equal("203.0.113.9", ClientIp.PartitionKey(Ctx("::ffff:203.0.113.9")));
        Assert.Equal(ClientIp.PartitionKey(Ctx("2001:db8:1:2::1")), ClientIp.PartitionKey(Ctx("2001:db8:1:2:aaaa:bbbb:cccc:dddd")));
        Assert.NotEqual(ClientIp.PartitionKey(Ctx("2001:db8:1:2::1")), ClientIp.PartitionKey(Ctx("2001:db8:1:3::1")));
        Assert.Null(ClientIp.PartitionKey(Ctx(null)));
    }

    [Fact]
    public async Task Login_Failures_AreIndistinguishable_IncludingLockoutAndUnconfirmed()
    {
        using var e = await StartAsync(confirmed: true);
        var c = NewClient(e);
        await c.PostAsJsonAsync("/api/auth/register", new { email = "enum@example.com", password = Pw });

        async Task<string> Body(string email, string pw)
        {
            var r = await c.PostAsJsonAsync("/api/auth/login", new { email, password = pw });
            Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);
            return await r.Content.ReadAsStringAsync();
        }
        var unknown = await Body("nobody@example.com", Pw);
        var unconfirmed = await Body("enum@example.com", Pw);
        var wrong = await Body("enum@example.com", "Wrong-passw0rd!!");
        foreach (var b in new[] { unknown, unconfirmed, wrong })
        {
            Assert.Contains("Invalid credentials", b);
            Assert.DoesNotContain("NotAllowed", b);
            Assert.DoesNotContain("LockedOut", b);
        }
        for (var i = 0; i < 12; i++) await Body("enum@example.com", "Wrong-passw0rd!!");
        var locked = await Body("enum@example.com", Pw);
        Assert.DoesNotContain("LockedOut", locked);
        Assert.Contains("Invalid credentials", locked);
    }

    [Fact]
    public async Task Register_RejectsShortPassword()
    {
        using var e = await StartAsync();
        var c = NewClient(e);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync("/api/auth/register", new { email = "p@example.com", password = "Passw0rd!x" })).StatusCode);
    }

    [Fact]
    public async Task RateLimits_LoginIsStrict_RefreshIsLoose_PerClientIp()
    {
        using var e = await StartAsync(rateLimit: 3, looseLimit: 20);
        var c = NewClient(e);
        var logins = new List<HttpStatusCode>();
        for (var i = 0; i < 5; i++) logins.Add((await c.PostAsJsonAsync("/api/auth/login", new { email = "x@example.com", password = Pw })).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, logins[^1]);
        Assert.DoesNotContain(HttpStatusCode.TooManyRequests, logins.Take(3));

        for (var i = 0; i < 10; i++)
            Assert.NotEqual(HttpStatusCode.TooManyRequests, (await c.PostAsJsonAsync("/api/auth/refresh", new { refreshToken = "nope" })).StatusCode);

        // a different client address (via the trusted loopback proxy) has its own strict bucket
        var other = new HttpRequestMessage(HttpMethod.Post, "/api/auth/login") { Content = JsonContent.Create(new { email = "x@example.com", password = Pw }) };
        other.Headers.Add("X-Northstar-Client", "1");
        other.Headers.Add("X-Forwarded-For", "198.51.100.7");
        Assert.NotEqual(HttpStatusCode.TooManyRequests, (await c.SendAsync(other)).StatusCode);
    }

    [Fact]
    public async Task RateLimits_MeWrites_ArePerUser()
    {
        using var e = await StartAsync(meLimit: 3);
        var a = await LoggedInAsync(e, "ma@example.com");
        var b = await LoggedInAsync(e, "mb@example.com");
        var codes = new List<HttpStatusCode>();
        for (var i = 0; i < 5; i++) codes.Add((await Put(a, "/api/me/follows/150")).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, codes[^1]);
        Assert.Equal(HttpStatusCode.NoContent, (await Put(b, "/api/me/follows/150")).StatusCode);
        // reads are not limited
        for (var i = 0; i < 5; i++) Assert.Equal(HttpStatusCode.OK, (await a.GetAsync("/api/me")).StatusCode);
    }

    [Fact]
    public async Task Csrf_DoubleSlashPath_DoesNotBypass()
    {
        using var e = await StartAsync();
        var c = await LoggedInAsync(e, "cs@example.com");
        var id = (await StoryIdsAsync(c))[0];
        var url = new Uri($"http://localhost//api/me/saved/{id}");

        var noHeader = NewClient(e, header: false);
        Assert.Equal(HttpStatusCode.Forbidden, (await noHeader.PutAsync(url, null)).StatusCode);

        var res = await c.PutAsync(url, null);
        Assert.True(res.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden, $"got {res.StatusCode}");
        Assert.Equal(0, (await c.GetFromJsonAsync<JsonElement>("/api/me/saved")).GetArrayLength());
    }

    [Fact]
    public async Task Production_RejectsPlainHttpAuth_ButServesReads()
    {
        using var e = await StartAsync();
        using var prod = e.Factory.WithWebHostBuilder(b =>
        {
            b.UseSetting("environment", "Production");
            b.UseSetting("AllowedHosts", "news.example.org");
            b.UseSetting("App:PublicBaseUrl", "https://news.example.org");
        });
        var c = prod.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("http://news.example.org") });
        c.DefaultRequestHeaders.Add("X-Northstar-Client", "1");
        var r = await c.PostAsJsonAsync("/api/auth/login", new { email = "a@example.com", password = Pw });
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Contains("HTTPS required", await r.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync("/api/stories?limit=1")).StatusCode);

        // behind a trusted proxy the forwarded scheme counts
        var req = new HttpRequestMessage(HttpMethod.Post, "/api/auth/login") { Content = JsonContent.Create(new { email = "a@example.com", password = Pw }) };
        req.Headers.Add("X-Forwarded-Proto", "https");
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.SendAsync(req)).StatusCode);
    }

    [Fact]
    public async Task Cors_Preflight_IsCachedForAnHour()
    {
        using var e = await StartAsync(extra: ("Cors:Origins:0", "https://app.example.com"));
        var c = e.Factory.CreateClient();
        var req = new HttpRequestMessage(HttpMethod.Options, "/api/me");
        req.Headers.Add("Origin", "https://app.example.com");
        req.Headers.Add("Access-Control-Request-Method", "PUT");
        var res = await c.SendAsync(req);
        Assert.Equal("3600", res.Headers.GetValues("Access-Control-Max-Age").Single());
    }

    private sealed class CapturingLogger : ILogger<LoggingEmailSender>
    {
        public List<string> Lines = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel l, EventId id, TState state, Exception? ex, Func<TState, Exception?, string> f) => Lines.Add(f(state, ex));
    }

    private sealed class FakeEnv(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;
        public string ApplicationName { get; set; } = "t";
        public string ContentRootPath { get; set; } = "";
        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = null!;
    }

    [Theory]
    [InlineData("Production", false)]
    [InlineData("Development", true)]
    public async Task EmailSender_LogsLinkAndAddressOnlyInDevelopment(string env, bool dev)
    {
        var log = new CapturingLogger();
        var cfg = new Microsoft.Extensions.Configuration.ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["App:PublicBaseUrl"] = "https://news.example.org" }).Build();
        var sender = new LoggingEmailSender(log, new FakeEnv(env), cfg);
        await sender.SendConfirmationLinkAsync(new ApplicationUser(), "zed@example.com", "https://x/confirm?code=SECRET");
        await sender.SendPasswordResetCodeAsync(new ApplicationUser(), "zed@example.com", "SECRET");
        Assert.Equal(dev, log.Lines.Any(l => l.Contains("SECRET")));
        Assert.Equal(dev, log.Lines.Any(l => l.Contains("zed@example.com")));
        Assert.All(log.Lines, l => Assert.Contains(dev ? "zed@example.com" : "z***@example.com", l));
        Assert.All(log.Lines, l => Assert.DoesNotContain("https://x/", l));
        Assert.Contains("confirmation", log.Lines[0]);
    }
}
