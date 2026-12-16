using System.Text.RegularExpressions;

namespace Northstar.Api.Stories;

public static partial class StoryId
{
    /// <summary>True if <paramref name="s"/> is a 12-char lowercase hex story id.</summary>
    public static bool IsValid(string? s) => s is not null && Pattern().IsMatch(s);

    [GeneratedRegex(@"\A[0-9a-f]{12}\z")]
    private static partial Regex Pattern();
}
