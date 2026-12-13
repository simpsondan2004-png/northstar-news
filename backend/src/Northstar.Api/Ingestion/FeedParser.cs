using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Northstar.Api.Ingestion;

public sealed record ParsedItem(string Url, string Title, string Summary, DateTimeOffset? Published, string? Wire);

public sealed class FeedParseException(string message) : Exception(message);

/// <summary>Pure port of the ENT/decode/clean/tag helpers and per-item parsing in pull() (northstar.mjs 72-94).</summary>
public static partial class FeedParser
{
    // JS \s (ECMAScript WhiteSpace + LineTerminator) differs slightly from .NET \s, so spell it out.
    private const string WS = @"[\t\n\v\f\r \u00A0\u1680\u2000-\u200A\u2028\u2029\u202F\u205F\u3000\uFEFF]";

    // Accepted divergences from the JS original:
    //  - ToLowerInvariant vs JS toLowerCase differ for a few characters (e.g. dotted capital I, final sigma);
    //  - \p{L} operates on UTF-16 code units, so supplementary-plane letters are not treated as letters;
    //  - Ent is a plain dictionary, so JS prototype lookups (e.g. &constructor;) are not reproduced;
    //  - numeric entities for U+0000 and lone surrogates are left undecoded (JS decodes them; Postgres cannot store them).
    private static readonly Dictionary<string, string> Ent = new(StringComparer.Ordinal)
    {
        ["amp"] = "&", ["lt"] = "<", ["gt"] = ">", ["quot"] = "\"", ["apos"] = "'", ["nbsp"] = " ",
        ["rsquo"] = "\u2019", ["lsquo"] = "\u2018", ["ldquo"] = "\u201C", ["rdquo"] = "\u201D",
        ["ndash"] = "\u2013", ["mdash"] = "\u2014", ["hellip"] = "\u2026",
    };

    private const RegexOptions Opts = RegexOptions.CultureInvariant;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    private static readonly Regex EntityRx = new(@"&(#x[0-9a-f]+|#[0-9]+|[A-Za-z0-9_]+);", Opts | RegexOptions.IgnoreCase, Timeout);
    private static readonly Regex CdataRx = new(@"<!\[CDATA\[([\s\S]*?)\]\]>", Opts, Timeout);
    private static readonly Regex TagStripRx = new(@"<[^>]*>", Opts, Timeout);
    private static readonly Regex WsRx = new(WS + "+", Opts, Timeout);
    private static readonly Regex HrefRx = new(@"<link[^>]*href=""([^""]+)""", Opts, Timeout);
    private static readonly Regex WireRx = new(@"(?<![A-Za-z0-9_])(Reuters|Associated Press|AFP|Agence France-Presse)(?![A-Za-z0-9_])", Opts, Timeout);

    // Tag names are a fixed set, so build the regexes once; the dictionary is never mutated after initialisation.
    private static readonly IReadOnlyDictionary<string, Regex> TagRx = new[]
        { "title", "link", "description", "summary", "pubDate", "dc:date", "published", "updated", "dc:creator" }
        .ToDictionary(t => t, t => new Regex($@"<{t}(?:{WS}[^>]*)?>([\s\S]*?)</{t}>", Opts | RegexOptions.IgnoreCase, Timeout), StringComparer.Ordinal);

    public static string Decode(string s) => EntityRx.Replace(s, m =>
    {
        var e = m.Groups[1].Value;
        if (e[0] == '#')
        {
            var hex = e[1] is 'x' or 'X';
            var digits = hex ? e[2..] : e[1..];
            if (!long.TryParse(digits, hex ? NumberStyles.AllowHexSpecifier : NumberStyles.None, CultureInfo.InvariantCulture, out var cp)
                || cp > 0x10FFFF || cp == 0 || cp is >= 0xD800 and <= 0xDFFF) return m.Value;
            return char.ConvertFromUtf32((int)cp);
        }
        return Ent.TryGetValue(e, out var r) ? r : m.Value;
    });

    public static string Clean(string? s)
    {
        s ??= "";
        var t = CdataRx.Replace(s, "$1");
        t = TagStripRx.Replace(Decode(t), " ");
        t = Decode(t);
        return StripInvalid(WsRx.Replace(t, " ")).Trim(' ');
    }

    /// <summary>Backstop: removes NUL and unpaired surrogates (Postgres text and UTF-8 cannot store them).</summary>
    private static string StripInvalid(string s)
    {
        var ok = true;
        for (var i = 0; i < s.Length && ok; i++)
        {
            var c = s[i];
            if (c == '\0') ok = false;
            else if (char.IsHighSurrogate(c)) { if (i + 1 < s.Length && char.IsLowSurrogate(s[i + 1])) i++; else ok = false; }
            else if (char.IsLowSurrogate(c)) ok = false;
        }
        if (ok) return s;
        var sb = new StringBuilder(s.Length);
        for (var i = 0; i < s.Length; i++)
        {
            var c = s[i];
            if (c == '\0') continue;
            if (char.IsHighSurrogate(c))
            {
                if (i + 1 < s.Length && char.IsLowSurrogate(s[i + 1])) { sb.Append(c).Append(s[i + 1]); i++; }
                continue;
            }
            if (char.IsLowSurrogate(c)) continue;
            sb.Append(c);
        }
        return sb.ToString();
    }

    /// <summary>Inner text of the first &lt;t&gt;...&lt;/t&gt; (case-insensitive), or null. <paramref name="t"/> must be one of the known tag names.</summary>
    public static string? Tag(string x, string t)
    {
        var m = TagRx[t].Match(x);
        return m.Success ? m.Groups[1].Value : null;
    }

    private static bool IsJsWs(char c) =>
        c is '\t' or '\n' or '\v' or '\f' or '\r' or ' ' or '\u00A0' or '\u1680' or (>= '\u2000' and <= '\u200A')
            or '\u2028' or '\u2029' or '\u202F' or '\u205F' or '\u3000' or '\uFEFF';

    private static readonly string[] BlockNames = ["item", "entry"];

    private static int FindBlockStart(string xml, string name, int from)
    {
        var open = "<" + name;
        for (var p = from; p < xml.Length;)
        {
            var i = xml.IndexOf(open, p, StringComparison.Ordinal);
            if (i < 0) return -1;
            var n = i + open.Length;
            if (n < xml.Length && (xml[n] == '>' || IsJsWs(xml[n]))) return i;
            p = i + 1;
        }
        return -1;
    }

    /// <summary>
    /// Linear-time equivalent of the JS /&lt;(item|entry)[\s&gt;][\s\S]*?&lt;\/\1&gt;/g (case-sensitive): each block runs from
    /// its start tag to the first closing tag of the same name; scanning resumes after that close. If a name has no
    /// closing tag after some start, it has none after any later start either, so that name is dropped.
    /// </summary>
    private static List<string> ExtractBlocks(string xml)
    {
        var blocks = new List<string>();
        var next = new[] { -1, -1 };
        var done = new bool[2];
        var pos = 0;
        while (true)
        {
            var best = -1; var bestK = -1;
            for (var k = 0; k < 2; k++)
            {
                if (done[k]) continue;
                if (next[k] < pos)
                {
                    next[k] = FindBlockStart(xml, BlockNames[k], pos);
                    if (next[k] < 0) { done[k] = true; continue; }
                }
                if (best < 0 || next[k] < best) { best = next[k]; bestK = k; }
            }
            if (best < 0) break;
            var name = BlockNames[bestK];
            var close = "</" + name + ">";
            var from = best + 1 + name.Length + 1; // past the whitespace or '>' that follows the name
            var ci = from <= xml.Length ? xml.IndexOf(close, from, StringComparison.Ordinal) : -1;
            if (ci < 0) { done[bestK] = true; continue; }
            var end = ci + close.Length;
            blocks.Add(xml.Substring(best, end - best));
            pos = end;
        }
        return blocks;
    }

    private static string? FirstNonEmpty(params string?[] vals)
    {
        foreach (var v in vals) if (!string.IsNullOrEmpty(v)) return v;
        return null;
    }

    public static IReadOnlyList<ParsedItem> Parse(string xml)
    {
        try
        {
            return ParseCore(xml);
        }
        catch (RegexMatchTimeoutException)
        {
            throw new FeedParseException("feed too complex to parse");
        }
    }

    private static IReadOnlyList<ParsedItem> ParseCore(string xml)
    {
        var blocks = ExtractBlocks(xml);
        if (blocks.Count == 0) throw new FeedParseException("no items in feed");
        var items = new List<ParsedItem>();
        foreach (var b in blocks)
        {
            var title = Clean(Tag(b, "title"));
            var url = Clean(Tag(b, "link"));
            if (url.Length == 0)
            {
                var h = HrefRx.Match(b);
                url = Decode(h.Success ? h.Groups[1].Value : "");
            }
            if (title.Length == 0 || !(url.StartsWith("http://", StringComparison.Ordinal) || url.StartsWith("https://", StringComparison.Ordinal))) continue;
            var summary = Clean(FirstNonEmpty(Tag(b, "description"), Tag(b, "summary")));
            if (summary.Length > 280) summary = summary[..(char.IsHighSurrogate(summary[279]) ? 279 : 280)];
            var date = Clean(FirstNonEmpty(Tag(b, "pubDate"), Tag(b, "dc:date"), Tag(b, "published"), Tag(b, "updated")));
            var published = ParseDate(date);
            var wm = WireRx.Match(Clean($"{summary} {Tag(b, "dc:creator") ?? ""}"));
            items.Add(new ParsedItem(url, title, summary, published, wm.Success ? wm.Groups[1].Value : null));
        }
        return items;
    }

    private static readonly Dictionary<string, int> Zones = new(StringComparer.OrdinalIgnoreCase)
    {
        ["GMT"] = 0, ["UT"] = 0, ["UTC"] = 0, ["Z"] = 0,
        ["EST"] = -5, ["EDT"] = -4, ["CST"] = -6, ["CDT"] = -5,
        ["MST"] = -7, ["MDT"] = -6, ["PST"] = -8, ["PDT"] = -7,
    };

    private static readonly string[] Months = ["jan", "feb", "mar", "apr", "may", "jun", "jul", "aug", "sep", "oct", "nov", "dec"];

    private const string ZonePart = @"(?:" + WS + @"*((?:GMT)?[+-][0-9]{2}:?[0-9]{2}|[A-Za-z]{1,4}))?(?:" + WS + @"*\([^)]*\))?";

    // RFC 822/1123: Tue, 09 Dec 2026 10:00:00 +0100 (comment)
    private static readonly Regex Rfc822Rx = new(
        @"^(?:[A-Za-z]{3,9},?" + WS + @"+)?([0-9]{1,2})(?:" + WS + @"|-)+([A-Za-z]{3,9})(?:" + WS + @"|-)+([0-9]{2,4})" + WS + @"+([0-9]{1,2}):([0-9]{2})(?::([0-9]{2}))?" + ZonePart + "$",
        Opts, Timeout);

    // JS Date.prototype.toString: Sat Dec 13 2026 10:23:45 GMT+0100 (CET)
    private static readonly Regex JsDateRx = new(
        @"^(?:[A-Za-z]{3,9},?" + WS + @"+)?([A-Za-z]{3,9})" + WS + @"+([0-9]{1,2})" + WS + @"+([0-9]{4})" + WS + @"+([0-9]{1,2}):([0-9]{2})(?::([0-9]{2}))?" + ZonePart + "$",
        Opts, Timeout);

    /// <summary>
    /// Tolerant stand-in for JS Date.parse: RFC 822/1123 (named or numeric zones, optional GMT prefix and trailing comment),
    /// the JS Date.toString format, and ISO 8601; null if unparseable or epoch 0. The result is always UTC, truncated to ms.
    /// An ISO string without an offset is treated as UTC (V8 would use local time for date-time forms).
    /// </summary>
    public static DateTimeOffset? ParseDate(string s)
    {
        s = s.Trim();
        if (s.Length == 0) return null;
        var r = ParseRfc822(s) ?? ParseIso(s);
        if (r is null) return null;
        var ms = r.Value.ToUnixTimeMilliseconds();
        return ms == 0 ? null : DateTimeOffset.FromUnixTimeMilliseconds(ms);
    }

    private static DateTimeOffset? ParseRfc822(string s)
    {
        string dayG, monG, yearG;
        var m = Rfc822Rx.Match(s);
        if (m.Success) { dayG = m.Groups[1].Value; monG = m.Groups[2].Value; yearG = m.Groups[3].Value; }
        else
        {
            m = JsDateRx.Match(s);
            if (!m.Success) return null;
            monG = m.Groups[1].Value; dayG = m.Groups[2].Value; yearG = m.Groups[3].Value;
        }
        var mon = Array.IndexOf(Months, monG.ToLowerInvariant()[..3]);
        if (mon < 0) return null;
        var day = int.Parse(dayG, CultureInfo.InvariantCulture);
        var year = int.Parse(yearG, CultureInfo.InvariantCulture);
        if (yearG.Length == 2) year += year < 50 ? 2000 : 1900;
        var hh = int.Parse(m.Groups[4].Value, CultureInfo.InvariantCulture);
        var mm = int.Parse(m.Groups[5].Value, CultureInfo.InvariantCulture);
        var ss = m.Groups[6].Success ? int.Parse(m.Groups[6].Value, CultureInfo.InvariantCulture) : 0;
        var rollDay = false;
        if (hh == 24)
        {
            if (mm != 0 || ss != 0) return null;
            hh = 0; rollDay = true;
        }
        var offset = TimeSpan.Zero;
        if (m.Groups[7].Success)
        {
            var z = m.Groups[7].Value;
            if (z.StartsWith("GMT", StringComparison.OrdinalIgnoreCase) && z.Length > 3) z = z[3..];
            if (z[0] is '+' or '-')
            {
                var d = z[1..].Replace(":", "");
                var off = new TimeSpan(int.Parse(d[..2], CultureInfo.InvariantCulture), int.Parse(d[2..], CultureInfo.InvariantCulture), 0);
                offset = z[0] == '-' ? -off : off;
            }
            else if (Zones.TryGetValue(z, out var h)) offset = TimeSpan.FromHours(h);
            else return null;
        }
        try
        {
            var r = new DateTimeOffset(year, mon + 1, day, hh, mm, ss, offset);
            return rollDay ? r.AddDays(1) : r;
        }
        catch (ArgumentException) { return null; }
    }

    private static DateTimeOffset? ParseIso(string s)
    {
        if (DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AllowWhiteSpaces, out var r))
            return r;
        return null;
    }
}
