namespace Northstar.Api.Data;

/// <summary>Political leaning of a publication, in display order. A publication without a rating has no value (null).</summary>
public enum Lean { Left, CentreLeft, Centre, CentreRight, Right }

/// <summary>The text form used in the feeds table and the seed file.</summary>
public static class LeanText
{
    public static string Format(Lean lean) => lean switch
    {
        Lean.Left => "Left",
        Lean.CentreLeft => "Centre-left",
        Lean.Centre => "Centre",
        Lean.CentreRight => "Centre-right",
        Lean.Right => "Right",
        _ => throw new ArgumentOutOfRangeException(nameof(lean), lean, null),
    };

    /// <summary>Exact match only, so a misspelt leaning fails instead of dropping out of the coverage counts.</summary>
    public static Lean Parse(string text)
    {
        foreach (var lean in Enum.GetValues<Lean>())
            if (Format(lean) == text) return lean;
        throw new FormatException(
            $"Unknown leaning '{text}'. Use {string.Join(", ", Enum.GetValues<Lean>().Select(Format))}, or null when not rated.");
    }
}
