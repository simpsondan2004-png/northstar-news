namespace Northstar.Api.Auth;

public static class PublicLinks
{
    /// <summary>
    /// Re-roots an absolute link generated from the current request onto the configured public origin
    /// (<c>App:PublicBaseUrl</c>), so a forged Host header can never steer confirmation/reset links to another site.
    /// Only scheme and authority are replaced; path, query and fragment are kept verbatim. Returns null when either
    /// URL is unusable. Every mail sender (including a future SMTP one) must pass links through this.
    /// </summary>
    public static string? Rewrite(string link, string? publicBaseUrl)
    {
        if (string.IsNullOrWhiteSpace(publicBaseUrl) ||
            !Uri.TryCreate(publicBaseUrl, UriKind.Absolute, out var baseUri) ||
            baseUri.Scheme is not ("http" or "https") ||
            !Uri.TryCreate(link, UriKind.Absolute, out var original))
            return null;
        return baseUri.GetLeftPart(UriPartial.Authority) + original.PathAndQuery + original.Fragment;
    }
}
