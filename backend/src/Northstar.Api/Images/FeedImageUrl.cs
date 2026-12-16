using System.Text.RegularExpressions;

namespace Northstar.Api.Images;

/// <summary>Picks a larger rendition for feeds that serve thumbnails; exact-host gated, everything else is returned unchanged.</summary>
public static partial class FeedImageUrl
{
    private const int NprMaxWidth = 1200;

    [GeneratedRegex(@"^/ace/standard/[0-9]+/", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex BbcPath();

    [GeneratedRegex(@"/resize/([0-9]{1,6})x[0-9]{1,6}!/", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex NprResize();

    /// <summary>Only the path is rewritten, by string splice on the original text, so signatures and escaped query parts survive.</summary>
    public static string Normalize(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return url;
        var host = uri.Host;
        var pathStart = url.IndexOf("//", StringComparison.Ordinal) is var s and >= 0 ? url.IndexOf('/', s + 2) : -1;
        if (pathStart < 0) return url;
        var qi = url.IndexOfAny(['?', '#'], pathStart);
        var pathEnd = qi < 0 ? url.Length : qi;
        var path = url[pathStart..pathEnd];
        if (host == "ichef.bbci.co.uk")
        {
            var m = BbcPath().Match(path);
            return m.Success ? url[..pathStart] + "/ace/standard/976/" + path[m.Length..] + url[pathEnd..] : url;
        }
        if (host == "npr.brightspotcdn.com")
        {
            var m = NprResize().Match(path);
            if (m.Success && int.TryParse(m.Groups[1].Value, out var w) && w > NprMaxWidth)
                return url[..pathStart] + path[..m.Index] + "/resize/1200x/" + path[(m.Index + m.Length)..] + url[pathEnd..];
        }
        return url;
    }
}
