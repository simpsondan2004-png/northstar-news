using Microsoft.AspNetCore.Identity;
using Northstar.Api.Data;

namespace Northstar.Api.Auth;

/// <summary>Fail-fast startup validation for non-Development environments. Each check can only be bypassed by explicit config.</summary>
public static class ProductionChecks
{
    public static void RequireConfig(IConfiguration config)
    {
        if (!config.GetValue("Startup:AllowAnyHost", false))
        {
            var hosts = config["AllowedHosts"];
            var bad = string.IsNullOrWhiteSpace(hosts) ||
                hosts.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Any(h => h is "*" or "localhost");
            if (bad)
                throw new InvalidOperationException(
                    $"AllowedHosts is '{hosts}'. Set AllowedHosts to the public host names (e.g. AllowedHosts=news.example.org). " +
                    "Set Startup__AllowAnyHost=true only to deliberately accept any Host header.");
        }

        if (!config.GetValue("Startup:SkipPublicBaseUrlCheck", false))
        {
            var url = config["App:PublicBaseUrl"];
            if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || (u.Scheme != Uri.UriSchemeHttp && u.Scheme != Uri.UriSchemeHttps))
                throw new InvalidOperationException(
                    "App:PublicBaseUrl must be an absolute http(s) URL such as https://news.example.org " +
                    "(set App__PublicBaseUrl; Startup__SkipPublicBaseUrlCheck=true bypasses this knowingly).");
        }
    }

    public static void RequireEmailSender(bool requireConfirmedEmail, IEmailSender<ApplicationUser> sender)
    {
        if (requireConfirmedEmail && sender is LoggingEmailSender)
            throw new InvalidOperationException(
                "Auth:RequireConfirmedEmail is on but the only mail sender is LoggingEmailSender, which sends nothing, so new users " +
                "could never confirm their address or sign in. Configure a real IEmailSender, or set Auth__RequireConfirmedEmail=false knowingly.");
    }
}
