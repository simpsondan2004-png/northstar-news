using System.Text;

namespace Northstar.Api.Geo;

/// <summary>A node of the UN M49 hierarchy as read from the CSV.</summary>
public sealed record M49Entry(int Code, string Name, int? ParentCode, bool IsCountry);

/// <summary>Port of the csv() parser and M49 hierarchy walk from northstar.mjs (lines 28-60).</summary>
public static class M49Loader
{
    /// <summary>Extra names matched in headlines, keyed by M49 code (the JS ALIASES map).</summary>
    public static readonly IReadOnlyDictionary<int, string[]> Aliases = new Dictionary<int, string[]>
    {
        [826] = ["UK", "Britain"],
        [840] = ["United States", "US", "U.S."],
        [643] = ["Russia"],
        [410] = ["South Korea"],
        [408] = ["North Korea"],
        [704] = ["Vietnam"],
        [760] = ["Syria"],
        [792] = ["Turkey"],
        [275] = ["Gaza", "Palestinian"],
    };

    private static readonly (string Code, string Label)[] Levels =
    [
        ("Region Code", "Region Name"),
        ("Sub-region Code", "Sub-region Name"),
        ("Intermediate Region Code", "Intermediate Region Name"),
        ("M49 Code", "Country or Area"),
    ];

    /// <summary>Parses M49 CSV text into hierarchy entries (first-seen wins, parent = previous non-empty level).</summary>
    public static List<M49Entry> Load(string text)
    {
        var rows = ParseCsv(text.TrimStart('\uFEFF'));
        var result = new List<M49Entry>();
        if (rows.Count == 0) return result;

        var head = rows[0];
        var seen = new HashSet<int>();
        foreach (var r in rows.Skip(1))
        {
            int? parent = null;
            foreach (var (codeName, labelName) in Levels)
            {
                var code = ParseCode(Cell(r, head.IndexOf(codeName)));
                var name = Cell(r, head.IndexOf(labelName));
                if (code == 0 || string.IsNullOrEmpty(name)) continue;
                if (seen.Add(code))
                    result.Add(new M49Entry(code, name, parent, codeName == "M49 Code"));
                parent = code;
            }
        }
        return result;
    }

    /// <summary>Port of csv(): delimiter sniffing, quoted cells with "" escapes, CR stripped at end of line.</summary>
    public static List<List<string>> ParseCsv(string text)
    {
        var firstNl = text.IndexOf('\n');
        var firstLine = firstNl < 0 ? text : text[..firstNl];
        var d = firstLine.Contains(';') ? ';' : ',';

        var rows = new List<List<string>>();
        var row = new List<string>();
        var cell = new StringBuilder();
        var q = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (q)
            {
                if (c == '"' && i + 1 < text.Length && text[i + 1] == '"') { cell.Append('"'); i++; }
                else if (c == '"') q = false;
                else cell.Append(c);
            }
            else if (c == '"') q = true;
            else if (c == d) { row.Add(cell.ToString()); cell.Clear(); }
            else if (c == '\n')
            {
                var s = cell.ToString();
                if (s.EndsWith('\r')) s = s[..^1];
                row.Add(s);
                rows.Add(row);
                row = [];
                cell.Clear();
            }
            else cell.Append(c);
        }
        if (cell.Length > 0) { row.Add(cell.ToString()); rows.Add(row); }
        return rows;
    }

    private static string Cell(List<string> row, int index) =>
        index >= 0 && index < row.Count ? row[index] : "";

    // JS Number(): trims whitespace, "" -> 0, non-numeric -> NaN (skipped like 0).
    private static int ParseCode(string s) =>
        int.TryParse(s.Trim(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n) ? n : 0;
}
