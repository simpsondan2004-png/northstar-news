using Northstar.Api.Geo;
using Northstar.Api.Stories;

namespace Northstar.Tests;

public class ClustererEdgeTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.FromUnixTimeMilliseconds(1_800_000_000_000);
    private static readonly PlaceMatcher NoPlaces = new([]);
    private const long Hour = 3_600_000, Day = 24 * Hour;

    private static DateTimeOffset At(long ms) => DateTimeOffset.FromUnixTimeMilliseconds(ms);

    private static ClusterArticle A(string url, string title, long? published, long retrieved = 1_799_000_000_000) =>
        new(url, title, "", "pub", published is null ? null : At(published.Value), At(retrieved));

    [Fact]
    public void Prune_Exactly7Days_Kept_Plus1ms_Pruned()
    {
        var nowMs = Now.ToUnixTimeMilliseconds();
        var r = Clusterer.Build([A("kept", "alpha beta gamma", nowMs - 7 * Day), A("gone", "delta epsilon zeta", nowMs - 7 * Day - 1)], Now, NoPlaces);
        Assert.Equal(["kept"], r.Clusters.SelectMany(c => c.Items.Select(i => i.Url)));
        Assert.Equal(["gone"], r.PrunedUrls);
    }

    private const string T = "alpha beta gamma delta";

    [Fact]
    public void Window_Exactly72h_NotJoined_Minus1ms_Joined()
    {
        var b = Now.ToUnixTimeMilliseconds() - 5 * Day;
        Assert.Equal(2, Clusterer.Build([A("a", T, b), A("b", T, b + 72 * Hour)], Now, NoPlaces).Clusters.Count);
        Assert.Single(Clusterer.Build([A("a", T, b), A("b", T, b + 72 * Hour - 1)], Now, NoPlaces).Clusters);
    }

    [Fact]
    public void Ratio_N3_ExactlyHalf_Joins_N2_DoesNot()
    {
        var b = Now.ToUnixTimeMilliseconds() - Day;
        // 3 shared words, min(size)=6 -> 0.5 joins
        Assert.Single(Clusterer.Build([A("a", "alpha beta gamma one two three", b), A("b", "alpha beta gamma four five six", b + 1)], Now, NoPlaces).Clusters);
        // 2 shared words of 2 -> ratio 1 but n < 3
        Assert.Equal(2, Clusterer.Build([A("a", "alpha beta", b), A("b", "alpha beta", b + 1)], Now, NoPlaces).Clusters.Count);
    }

    [Fact]
    public void Id_Is_Sha256Prefix_Of_FirstUrl()
    {
        var r = Clusterer.Build([A("https://example.com/a", T, Now.ToUnixTimeMilliseconds() - Hour)], Now, NoPlaces);
        Assert.Equal("2dce0a4c5044", r.Clusters[0].Id);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0L)]
    public void NullOrEpochZeroPublished_FallsBackToRetrieved(long? published)
    {
        var retrieved = Now.ToUnixTimeMilliseconds() - Hour;
        var c = Assert.Single(Clusterer.Build([A("a", T, published, retrieved)], Now, NoPlaces).Clusters);
        Assert.Equal(retrieved, c.First.ToUnixTimeMilliseconds());
    }

    [Fact]
    public void TiedTimestamps_InputOrderDecidesClusterId()
    {
        var t = Now.ToUnixTimeMilliseconds() - Hour;
        var x = A("https://x", T, t); var y = A("https://y", T, t);
        Assert.NotEqual(Clusterer.Build([x, y], Now, NoPlaces).Clusters[0].Id, Clusterer.Build([y, x], Now, NoPlaces).Clusters[0].Id);
    }
}
