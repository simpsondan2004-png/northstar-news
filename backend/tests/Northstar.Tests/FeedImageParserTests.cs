using Northstar.Api.Images;
using Northstar.Api.Ingestion;

namespace Northstar.Tests;

public class FeedImageParserTests
{
    private static ParsedItem One(string inner) =>
        Assert.Single(FeedParser.Parse($"<rss><channel><item><title>T</title><link>https://example.com/a</link>{inner}</item></channel></rss>"));

    private static ParsedImage? Img(string inner) => One(inner).Image;

    [Fact]
    public void Bbc_Thumbnail_IsResizedTo976()
    {
        var i = Img("""<media:thumbnail width="240" height="135" url="https://ichef.bbci.co.uk/ace/standard/240/cpsprodpb/6a2b/live/785240d0-f937-11f1-8195-9b194497d3ab.jpg"/>""");
        Assert.Equal("https://ichef.bbci.co.uk/ace/standard/976/cpsprodpb/6a2b/live/785240d0-f937-11f1-8195-9b194497d3ab.jpg", i!.Url);
        Assert.Null(i.Credit);
    }

    [Fact]
    public void Guardian_PicksWidest_DecodesAmp_KeepsSignature_AndStripsCreditPrefix()
    {
        string C(int w) => $"""<media:content width="{w}" url="https://i.guim.co.uk/img/media/x/7200.jpg?width={w}&amp;quality=85&amp;auto=format&amp;fit=max&amp;s=SIG{w}"><media:credit scheme="urn:ebu">Photograph: Bernat Armangué/AP</media:credit></media:content>""";
        var i = Img(C(140) + C(700) + C(460));
        Assert.Equal("https://i.guim.co.uk/img/media/x/7200.jpg?width=700&quality=85&auto=format&fit=max&s=SIG700", i!.Url);
        Assert.Equal("Bernat Armangué/AP", i.Credit);
    }

    [Fact]
    public void France24_ThumbnailAndEnclosure_AreUnchanged()
    {
        const string u = "https://s.france24.com/media/display/ID/w:1024/p:16x9/X.jpg";
        var i = Img($"""<media:thumbnail url="{u}"/><enclosure url="{u}" type="image/jpeg" length="0"/>""");
        Assert.Equal(u, i!.Url);
        Assert.Equal(u, Img($"""<enclosure url="{u}" type="image/jpeg" length="0"/>""")!.Url);
    }

    private const string NprBig = "https://npr.brightspotcdn.com/dims3/default/strip/false/crop/5878x3918+0+0/resize/5878x3918!/quality/85/format/webp/?url=https%3A%2F%2Fmedia.npr.org%2Fa%2Fb.jpg";

    [Fact]
    public void Npr_ContentEncoded_ApostropheAlt_ResizedWithoutReencoding_IgnoresPixel()
    {
        var i = Img($"""
            <content:encoded><![CDATA[<img src='{NprBig}' alt='President Trump at the 2026 G20 Leaders' Summit at Trump National Doral Miami'/><p>Text</p><img src='https://media.npr.org/include/images/tracking/npr-rss-pixel.png?story=nx-s1-6078237' />]]></content:encoded>
            """);
        Assert.Equal("https://npr.brightspotcdn.com/dims3/default/strip/false/crop/5878x3918+0+0/resize/1200x/quality/85/format/webp/?url=https%3A%2F%2Fmedia.npr.org%2Fa%2Fb.jpg", i!.Url);
        Assert.Equal("President Trump at the 2026 G20 Leaders' Summit at Trump National Doral Miami", i.Alt);
    }

    [Fact]
    public void Npr_UndefinedSrcPlusPixel_GivesNoImage_ButItemIsKept()
    {
        var it = One("""<content:encoded><![CDATA[<img src='undefined' alt='x'/><img src='https://media.npr.org/include/images/tracking/npr-rss-pixel.png?story=1' />]]></content:encoded>""");
        Assert.Null(it.Image);
        Assert.Equal("T", it.Title);
    }

    [Fact]
    public void EscapedHtmlDescription_IsSearched_DoubleQuotesAndAltOrder()
    {
        var i = Img("<description>&lt;img alt=&quot;A cat&quot; width=&quot;300&quot; src=&quot;https://x.test/c.jpg?a=1&amp;amp;b=2&quot;&gt;</description>");
        Assert.Equal("https://x.test/c.jpg?a=1&b=2", i!.Url);
        Assert.Equal("A cat", i.Alt);
    }

    [Fact]
    public void ContentEncoded_BeatsDescription()
    {
        var i = Img("<description><![CDATA[<img src=\"https://x.test/d.jpg\">]]></description><content:encoded><![CDATA[<img src=\"https://x.test/c.jpg\">]]></content:encoded>");
        Assert.Equal("https://x.test/c.jpg", i!.Url);
    }

    [Fact]
    public void Http_IsRejected_AndFallsThroughToNextSource()
    {
        Assert.Null(Img("""<media:thumbnail url="http://x.test/a.jpg"/>"""));
        var i = Img("""<media:thumbnail url="http://x.test/a.jpg"/><enclosure url="https://x.test/e.jpg" type="image/png"/>""");
        Assert.Equal("https://x.test/e.jpg", i!.Url);
    }

    [Fact]
    public void VideoMediaContent_IsNeverPicked()
    {
        var i = Img("""
            <media:content url="https://x.test/v.mp4" medium="video" width="1920"/>
            <media:content url="https://x.test/v2.mp4" type="video/mp4" width="1280"/>
            <media:content url="https://x.test/p.jpg" medium="image" width="100"/>
            """);
        Assert.Equal("https://x.test/p.jpg", i!.Url);
        Assert.Null(Img("""<media:content url="https://x.test/v.mp4" type="video/mp4"/>"""));
    }

    [Fact]
    public void BadWidestCandidate_FallsToNextWidest_AndMissingWidthCountsAsZero()
    {
        var i = Img("""<media:content url="http://x.test/big.jpg" width="900"/><media:content url="https://x.test/none.jpg"/><media:content url="https://x.test/mid.jpg" width="300"/>""");
        Assert.Equal("https://x.test/mid.jpg", i!.Url);
    }

    [Fact]
    public void TrackingPixelsAndTinyImgs_AreSkipped_AttributeOrderAndQuotesFree()
    {
        var i = Img("""<description><![CDATA[<img height="1" src="https://x.test/a.jpg"><img src='https://x.test/pixel.gif'><img width='1' src='https://x.test/b.jpg'><img alt='ok' src='https://x.test/good.jpg' width='640'>]]></description>""");
        Assert.Equal("https://x.test/good.jpg", i!.Url);
        Assert.Equal("ok", i.Alt);
    }

    [Fact]
    public void Credit_PrefixVariants_AndLengthCaps()
    {
        string Cr(string t) => Img($"""<media:content url="https://x.test/a.jpg"><media:credit>{t}</media:credit></media:content>""")!.Credit!;
        Assert.Equal("Jo Bloggs", Cr("PHOTO:  Jo Bloggs"));
        Assert.Equal("Jo Bloggs", Cr("image: Jo Bloggs"));
        Assert.Null(Img("""<media:content url="https://x.test/a.jpg"><media:credit>Photo:</media:credit></media:content>""")!.Credit);
        Assert.Equal(300, Cr(new string('a', 400)).Length);
        var emoji = Cr(new string('a', 299) + "\U0001F600" + "zzz");
        Assert.Equal(299, emoji.Length);
    }

    [Fact]
    public void LongUrl_AndMalformedMarkup_NeverFailTheItem()
    {
        Assert.Null(Img($"""<media:thumbnail url="https://x.test/{new string('a', 2100)}.jpg"/>"""));
        var it = One("<media:content url=\"https://x.test/a.jpg><media:thumbnail url='><img src=");
        Assert.Equal("T", it.Title);
    }
}

public class FeedImageUrlTests
{
    [Theory]
    [InlineData("https://ichef.bbci.co.uk/ace/standard/240/a/b.jpg", "https://ichef.bbci.co.uk/ace/standard/976/a/b.jpg")]
    [InlineData("https://ichef.bbci.co.uk/ace/standard/1024/a/b.jpg?x=1", "https://ichef.bbci.co.uk/ace/standard/976/a/b.jpg?x=1")]
    [InlineData("https://ichef.bbci.co.uk/news/240/a.jpg", "https://ichef.bbci.co.uk/news/240/a.jpg")]
    [InlineData("https://evil.test/ace/standard/240/a.jpg", "https://evil.test/ace/standard/240/a.jpg")]
    [InlineData("https://npr.brightspotcdn.com/dims3/x/resize/5878x3918!/q/?url=https%3A%2F%2Fa%2Fresize%2F9000x1!%2F", "https://npr.brightspotcdn.com/dims3/x/resize/1200x/q/?url=https%3A%2F%2Fa%2Fresize%2F9000x1!%2F")]
    [InlineData("https://npr.brightspotcdn.com/dims3/x/resize/1200x800!/q/", "https://npr.brightspotcdn.com/dims3/x/resize/1200x800!/q/")]
    [InlineData("https://npr.brightspotcdn.com/dims3/x/resize/800x600!/q/", "https://npr.brightspotcdn.com/dims3/x/resize/800x600!/q/")]
    [InlineData("https://i.guim.co.uk/img/a.jpg?width=140&quality=85&s=SIG", "https://i.guim.co.uk/img/a.jpg?width=140&quality=85&s=SIG")]
    [InlineData("not a url", "not a url")]
    public void Normalize(string input, string expected) => Assert.Equal(expected, FeedImageUrl.Normalize(input));
}
