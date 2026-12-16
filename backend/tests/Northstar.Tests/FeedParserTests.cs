using Northstar.Api.Ingestion;

namespace Northstar.Tests;

public class FeedParserTests
{
    [Fact]
    public void Rss_Cdata_And_DoubleEncodedEntities()
    {
        var xml = """
            <rss><channel><item>
              <title><![CDATA[Fish &amp;amp; chips &#8217;n&#x27; more]]></title>
              <link>https://example.com/a</link>
              <description>&lt;p&gt;Hello   &amp;nbsp;world&lt;/p&gt;</description>
              <pubDate>Tue, 09 Dec 2026 10:00:00 GMT</pubDate>
            </item></channel></rss>
            """;
        var i = Assert.Single(FeedParser.Parse(xml));
        Assert.Equal("Fish & chips ’n' more", i.Title);
        Assert.Equal("https://example.com/a", i.Url);
        Assert.Equal("Hello world", i.Summary);
        Assert.Equal(new DateTimeOffset(2026, 12, 9, 10, 0, 0, TimeSpan.Zero), i.Published);
    }

    [Fact]
    public void Atom_LinkHref_And_Updated()
    {
        var xml = """
            <feed><entry><title>Gov news</title>
            <link href="https://www.gov.uk/x?a=1&amp;b=2"/>
            <summary>Sum</summary><updated>2026-12-09T10:00:00+01:00</updated></entry></feed>
            """;
        var i = Assert.Single(FeedParser.Parse(xml));
        Assert.Equal("https://www.gov.uk/x?a=1&b=2", i.Url);
        Assert.Equal("Sum", i.Summary);
        Assert.Equal(new DateTimeOffset(2026, 12, 9, 9, 0, 0, TimeSpan.Zero), i.Published);
        Assert.Equal(TimeSpan.Zero, i.Published!.Value.Offset);
    }

    [Fact]
    public void Rdf_ItemWithAttributes_And_DcDate()
    {
        var xml = """
            <rdf:RDF><item rdf:about="https://dw.com/1"><title>DW story</title><link>https://dw.com/1</link>
            <description>d</description><dc:date>2026-12-09T10:00:00Z</dc:date></item></rdf:RDF>
            """;
        var i = Assert.Single(FeedParser.Parse(xml));
        Assert.Equal(new DateTimeOffset(2026, 12, 9, 10, 0, 0, TimeSpan.Zero), i.Published);
    }

    [Fact]
    public void Skips_NonHttpLink_And_MissingTitle()
    {
        var xml = "<rss><item><title>A</title><link>ftp://x/y</link></item><item><title></title><link>https://a/b</link></item><item><title>B</title><link>https://a/c</link></item></rss>";
        var i = Assert.Single(FeedParser.Parse(xml));
        Assert.Equal("B", i.Title);
    }

    [Fact]
    public void Summary_Truncated_To_280()
    {
        var xml = $"<rss><item><title>T</title><link>https://a/b</link><description>{new string('x', 500)}</description></item></rss>";
        Assert.Equal(280, Assert.Single(FeedParser.Parse(xml)).Summary.Length);
    }

    [Theory]
    [InlineData("<description>By Reuters staff</description>", "Reuters")]
    [InlineData("<description>x</description><dc:creator>AFP</dc:creator>", "AFP")]
    [InlineData("<description>NotReuters</description>", null)]
    public void Wire_Detection(string inner, string? wire)
    {
        var xml = $"<rss><item><title>T</title><link>https://a/b</link>{inner}</item></rss>";
        Assert.Equal(wire, Assert.Single(FeedParser.Parse(xml)).Wire);
    }

    [Fact]
    public void NoItems_Throws()
    {
        var ex = Assert.Throws<FeedParseException>(() => FeedParser.Parse("<rss></rss>"));
        Assert.Equal("no items in feed", ex.Message);
    }

    [Theory]
    [InlineData("garbage")]
    [InlineData("")]
    public void UnparseableDate_IsNull(string date)
    {
        var xml = $"<rss><item><title>T</title><link>https://a/b</link><pubDate>{date}</pubDate></item></rss>";
        Assert.Null(Assert.Single(FeedParser.Parse(xml)).Published);
    }

    [Theory]
    [InlineData("Tue, 09 Dec 2026 05:00:00 EST", 10)]
    [InlineData("Tue, 09 Dec 2026 10:00:00 +0000", 10)]
    [InlineData("Tue, 09 Dec 2026 11:00:00 +0100", 10)]
    public void Rfc822_Zones(string date, int utcHour)
    {
        var r = FeedParser.ParseDate(date)!.Value;
        Assert.Equal(new DateTimeOffset(2026, 12, 9, utcHour, 0, 0, TimeSpan.Zero), r);
        Assert.Equal(TimeSpan.Zero, r.Offset);
    }

    [Theory]
    [InlineData("Tue, 09 Dec 2026 11:00:00 GMT+0100", 10, 0)]
    [InlineData("Tue, 09 Dec 2026 11:00:00 GMT+01:00", 10, 0)]
    [InlineData("Tue, 09 Dec 2026 10:00:00 GMT (Greenwich)", 10, 0)]
    [InlineData("Tue, 09 Dec 2026 11:00:00 +0100 (CET)", 10, 0)]
    [InlineData("Sat Dec 13 2026 10:23:45 GMT+0100 (CET)", 9, 23)]
    [InlineData("Sat Dec 13 2026 10:23:45 GMT+0000 (Coordinated Universal Time)", 10, 23)]
    public void ParseDate_Tolerance(string date, int utcHour, int minute)
    {
        var r = FeedParser.ParseDate(date)!.Value;
        Assert.Equal(TimeSpan.Zero, r.Offset);
        Assert.Equal(utcHour, r.Hour);
        Assert.Equal(minute, r.Minute);
    }

    [Fact]
    public void ParseDate_Hour24_RollsToNextDay()
    {
        Assert.Equal(new DateTimeOffset(2026, 12, 10, 0, 0, 0, TimeSpan.Zero), FeedParser.ParseDate("Tue, 09 Dec 2026 24:00:00 GMT"));
        Assert.Null(FeedParser.ParseDate("Tue, 09 Dec 2026 24:30:00 GMT"));
    }

    [Fact]
    public void ParseDate_OffsetlessIso_IsUtc_And_TruncatedToMs()
    {
        var r = FeedParser.ParseDate("2026-12-09T10:00:00.1239999")!.Value;
        Assert.Equal(TimeSpan.Zero, r.Offset);
        Assert.Equal(new DateTimeOffset(2026, 12, 9, 10, 0, 0, 123, TimeSpan.Zero), r);
        Assert.Equal(0, r.Ticks % TimeSpan.TicksPerMillisecond);
    }

    [Fact]
    public void Hostile_UnclosedItems_ParseQuickly()
    {
        var xml = "<item>" + string.Concat(Enumerable.Repeat("<item ", 40000));
        var sw = System.Diagnostics.Stopwatch.StartNew();
        Assert.Throws<FeedParseException>(() => FeedParser.Parse(xml));
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), $"took {sw.Elapsed}");
    }

    [Fact]
    public void Blocks_EndAtFirstMatchingClose_AndMixedNames()
    {
        var xml = "<rss><item><title>A</title><link>https://a/1</link></item><entry x='1'><title>B</title><link>https://a/2</link></entry>" +
                  "<items><title>no</title></items><item><title>C</title><link>https://a/3</link></item></rss>";
        Assert.Equal(["A", "B", "C"], FeedParser.Parse(xml).Select(i => i.Title));
    }

    [Fact]
    public void Summary_Truncation_DoesNotSplitSurrogatePair()
    {
        var xml = $"<rss><item><title>T</title><link>https://a/b</link><description>{new string('x', 279)}\U0001F600</description></item></rss>";
        var s = Assert.Single(FeedParser.Parse(xml)).Summary;
        Assert.Equal(new string('x', 279), s);
    }

    [Theory]
    [InlineData("a&#0;b", "a&#0;b")]
    [InlineData("a&#xD800;b", "a&#xD800;b")]
    [InlineData("a&#xdfff;b", "a&#xdfff;b")]
    [InlineData("&#X41;&#65;&#x41;", "AAA")]
    public void Decode_NumericEdgeCases(string input, string expected) => Assert.Equal(expected, FeedParser.Decode(input));

    [Fact]
    public void Clean_StripsNulAndLoneSurrogates()
    {
        Assert.Equal("ab\U0001F600c", FeedParser.Clean("a\0b\U0001F600\uD800c\uDC00"));
    }

    [Fact]
    public void Atom_MultipleLinks_FirstHrefWins()
    {
        var xml = """<feed><entry><title>T</title><link rel="self" href="https://a/self"/><link rel="alternate" href="https://a/alt"/></entry></feed>""";
        Assert.Equal("https://a/self", Assert.Single(FeedParser.Parse(xml)).Url);
        var xml2 = """<feed><entry><title>T</title><link rel="self"/><link href="https://a/second"/></entry></feed>""";
        Assert.Equal("https://a/second", Assert.Single(FeedParser.Parse(xml2)).Url);
    }
}
