using System.Text.Json;
using Northstar.Api.Geo;
using Northstar.Api.Stories;

namespace Northstar.Tests;

public class ParityTests
{
    private static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));

    private static PlaceMatcher Matcher()
    {
        var csv = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "seed", "m49.csv"));
        return PlaceMatcher.FromM49(M49Loader.Load(csv), M49Loader.Aliases);
    }

    private static string Flat(IEnumerable<PlaceHit> p) => string.Join(",", p.Select(h => $"{h.Code}:{h.Confidence}"));
    private static string Flat(JsonElement p) => string.Join(",", p.EnumerateArray().Select(h => $"{h[0].GetInt32()}:{h[1].GetString()}"));

    [Fact]
    public void ClustersMatchJsOutputExactly()
    {
        var input = JsonDocument.Parse(Fixture("parity-input.json")).RootElement;
        var expected = JsonDocument.Parse(Fixture("parity-expected.json")).RootElement;
        var now = DateTimeOffset.FromUnixTimeMilliseconds(expected.GetProperty("now").GetInt64());

        var articles = input.EnumerateArray().Select(e =>
        {
            var o = e[1];
            var pub = o.GetProperty("published");
            return new ClusterArticle(o.GetProperty("url").GetString()!, o.GetProperty("title").GetString()!,
                o.GetProperty("summary").GetString()!, o.GetProperty("publisher").GetString()!,
                pub.ValueKind == JsonValueKind.Null ? null : DateTimeOffset.FromUnixTimeMilliseconds(pub.GetInt64()),
                DateTimeOffset.FromUnixTimeMilliseconds(o.GetProperty("retrieved").GetInt64()));
        }).ToList();

        var result = Clusterer.Build(articles, now, Matcher());
        var exp = expected.GetProperty("clusters").EnumerateArray().ToList();

        Assert.Equal(exp.Count, result.Clusters.Count);
        for (var i = 0; i < exp.Count; i++)
        {
            var c = result.Clusters[i]; var e = exp[i];
            Assert.Equal(e.GetProperty("id").GetString(), c.Id);
            Assert.Equal(e.GetProperty("urls").EnumerateArray().Select(u => u.GetString()), c.Items.Select(a => a.Url));
            Assert.Equal(e.GetProperty("first").GetInt64(), c.First.ToUnixTimeMilliseconds());
            Assert.Equal(e.GetProperty("last").GetInt64(), c.Last.ToUnixTimeMilliseconds());
            Assert.Equal(e.GetProperty("publishers").GetInt32(), c.PublisherCount);
            Assert.Equal(Flat(e.GetProperty("places")), Flat(c.Places));
        }
    }

    [Fact]
    public void PlacesCasesMatchJs()
    {
        var expected = JsonDocument.Parse(Fixture("parity-expected.json")).RootElement;
        var m = Matcher();
        var cases = expected.GetProperty("placesCases").EnumerateArray().ToList();
        Assert.NotEmpty(cases);
        foreach (var c in cases)
            Assert.Equal(Flat(c.GetProperty("result")),
                Flat(m.Places(c.GetProperty("title").GetString()!, c.GetProperty("summary").GetString()!)));
    }

    [Fact]
    public void ChainIsRootFirst()
    {
        var chain = Matcher().Chain(826);
        Assert.True(chain.Count >= 2);
        Assert.Equal(826, chain[^1].Code);
        Assert.Null(chain[0].ParentCode);
    }
}
