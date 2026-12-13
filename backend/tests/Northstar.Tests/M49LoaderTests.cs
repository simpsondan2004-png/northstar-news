using Northstar.Api.Geo;

namespace Northstar.Tests;

public class M49LoaderTests
{
    private const string Header = "Global Code;Global Name;Region Code;Region Name;Sub-region Code;Sub-region Name;Intermediate Region Code;Intermediate Region Name;Country or Area;M49 Code;ISO-alpha2 Code";

    [Fact]
    public void SniffsSemicolonDelimiter()
    {
        var rows = M49Loader.ParseCsv("a;b,c\n1;2,3\n");
        Assert.Equal(["a", "b,c"], rows[0]);
        Assert.Equal(["1", "2,3"], rows[1]);
    }

    [Fact]
    public void SniffsCommaDelimiterWhenFirstLineHasNoSemicolon()
    {
        // Semicolon on a later line must not change the delimiter.
        var rows = M49Loader.ParseCsv("a,b\n1;x,2\n");
        Assert.Equal(["1;x", "2"], rows[1]);
    }

    [Fact]
    public void HandlesQuotedCellsAndEscapedQuotes()
    {
        var rows = M49Loader.ParseCsv("a,b\n\"x,y\",\"say \"\"hi\"\"\"\n");
        Assert.Equal(["x,y", "say \"hi\""], rows[1]);
    }

    [Fact]
    public void QuotedCellMayContainNewline()
    {
        var rows = M49Loader.ParseCsv("a,b\n\"x\ny\",z\n");
        Assert.Equal(["x\ny", "z"], rows[1]);
    }

    [Fact]
    public void StripsCarriageReturnAtEndOfLine()
    {
        var rows = M49Loader.ParseCsv("a;b\r\n1;2\r\n");
        Assert.Equal(["a", "b"], rows[0]);
        Assert.Equal(["1", "2"], rows[1]);
    }

    [Fact]
    public void KeepsFinalRowWithoutTrailingNewline()
    {
        var rows = M49Loader.ParseCsv("a;b\n1;2");
        Assert.Equal(2, rows.Count);
        Assert.Equal(["1", "2"], rows[1]);
    }

    [Fact]
    public void StripsBom()
    {
        var csv = "﻿" + Header + "\n001;World;002;Africa;015;Northern Africa;;;Algeria;012;DZ\n";
        var entries = M49Loader.Load(csv);
        Assert.Contains(entries, e => e.Code == 12);
    }

    [Fact]
    public void BuildsParentChainForCountry()
    {
        var csv = Header + "\n001;World;002;Africa;015;Northern Africa;;;Algeria;012;DZ\n";
        var entries = M49Loader.Load(csv).ToDictionary(e => e.Code);
        Assert.Equal(3, entries.Count);
        Assert.Equal(new M49Entry(2, "Africa", null, false), entries[2]);
        Assert.Equal(new M49Entry(15, "Northern Africa", 2, false), entries[15]);
        Assert.Equal(new M49Entry(12, "Algeria", 15, true), entries[12]);
    }

    [Fact]
    public void IntermediateRegionSitsBetweenSubRegionAndCountry()
    {
        var csv = Header + "\n001;World;002;Africa;202;Sub-Saharan Africa;014;Eastern Africa;Kenya;404;KE\n";
        var entries = M49Loader.Load(csv).ToDictionary(e => e.Code);
        Assert.Equal(202, entries[14].ParentCode);
        Assert.Equal(14, entries[404].ParentCode);
        Assert.False(entries[14].IsCountry);
        Assert.True(entries[404].IsCountry);
    }

    [Fact]
    public void ParentSkipsMissingLevels()
    {
        // No intermediate region: country's parent is the sub-region.
        var csv = Header + "\n001;World;150;Europe;154;Northern Europe;;;Norway;578;NO\n";
        var entries = M49Loader.Load(csv).ToDictionary(e => e.Code);
        Assert.Equal(154, entries[578].ParentCode);
    }

    [Fact]
    public void SkipsBlankAndZeroCodes()
    {
        var csv = Header + "\n001;World;000;Zero;;;;;Nowhere;;XX\n";
        Assert.Empty(M49Loader.Load(csv));
    }

    [Fact]
    public void FirstSeenWins()
    {
        var csv = Header + "\n"
            + "001;World;002;Africa;015;Northern Africa;;;Algeria;012;DZ\n"
            + "001;World;002;Renamed Africa;015;Renamed;;;Egypt;818;EG\n";
        var entries = M49Loader.Load(csv);
        Assert.Equal(4, entries.Count);
        Assert.Equal("Africa", entries.Single(e => e.Code == 2).Name);
        Assert.Equal("Northern Africa", entries.Single(e => e.Code == 15).Name);
        Assert.Equal(15, entries.Single(e => e.Code == 818).ParentCode);
    }

    [Fact]
    public void LoadsRealSeedFile()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "seed", "m49.csv");
        var entries = M49Loader.Load(File.ReadAllText(path));
        Assert.True(entries.Count > 200);
        Assert.Equal(15, entries.Single(e => e.Code == 12).ParentCode);
        Assert.Equal(2, entries.Single(e => e.Code == 15).ParentCode);
    }
}
