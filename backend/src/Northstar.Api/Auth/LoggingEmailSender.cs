using Microsoft.AspNetCore.Identity;
using Northstar.Api.Data;

namespace Northstar.Api.Auth;

/// <summary>
/// Placeholder <see cref="IEmailSender{TUser}"/>. In Development it logs confirmation/reset links (with scheme+host
/// forced to <c>App:PublicBaseUrl</c>, never the request host) so they can be clicked from the console. Elsewhere it
/// logs only the kind of mail and a masked address: links, codes and full addresses must never reach log storage.
/// TODO: replace with a real SMTP / transactional-mail sender before enabling Auth:RequireConfirmedEmail in production;
/// it must also build links via <see cref="PublicLinks.Rewrite"/>.
/// </summary>
public sealed class LoggingEmailSender(ILogger<LoggingEmailSender> logger, IHostEnvironment env, IConfiguration config)
    : IEmailSender<ApplicationUser>
{
    public Task SendConfirmationLinkAsync(ApplicationUser user, string email, string confirmationLink) =>
        Log("confirmation", email, confirmationLink, isLink: true);

    public Task SendPasswordResetLinkAsync(ApplicationUser user, string email, string resetLink) =>
        Log("password reset", email, resetLink, isLink: true);

    public Task SendPasswordResetCodeAsync(ApplicationUser user, string email, string resetCode) =>
        Log("password reset code", email, resetCode, isLink: false);

    public static string Mask(string email)
    {
        var at = email.LastIndexOf('@');
        return at <= 0 ? "***" : email[0] + "***" + email[at..];
    }

    private Task Log(string kind, string email, string secret, bool isLink)
    {
        if (env.IsDevelopment())
        {
            if (isLink)
            {
                var link = PublicLinks.Rewrite(secret, config["App:PublicBaseUrl"]);
                if (link is null)
                    logger.LogWarning("DEV email ({Kind}) to {Email}: link withheld because App:PublicBaseUrl is not a valid absolute URL", kind, email);
                else
                    logger.LogInformation("DEV email ({Kind}) to {Email}: {Secret}", kind, email, link);
            }
            else
                logger.LogInformation("DEV email ({Kind}) to {Email}: {Secret}", kind, email, secret);
        }
        else
            logger.LogInformation("Email ({Kind}) would be sent to {Email} (no mail transport configured)", kind, Mask(email));
        return Task.CompletedTask;
    }
}
