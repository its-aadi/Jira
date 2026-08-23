using Microsoft.Extensions.Options;
using WorkOps.Options;

namespace WorkOps.Services;

public static class IntegrationStartupLogger
{
    public static void LogIntegrationStatus(ILogger logger, WebPushOptions webPush, EmailOptions email, GitHubOptions github)
    {
        if (webPush.IsConfigured)
        {
            logger.LogInformation("Web Push is enabled (VAPID configured).");
        }
        else if (webPush.Enabled)
        {
            logger.LogWarning(
                "Web Push is enabled but not configured. Set WebPush:PublicKey and WebPush:PrivateKey (or WEBPUSH__PUBLICKEY / WEBPUSH__PRIVATEKEY). Push notifications are bypassed.");
        }
        else
        {
            logger.LogInformation("Web Push is disabled (WebPush:Enabled = false). Browser push is bypassed.");
        }

        if (email.IsConfigured)
        {
            logger.LogInformation("Email notifications are enabled via SMTP ({Host}).", email.Host);
        }
        else if (email.Enabled)
        {
            logger.LogWarning(
                "Email is enabled but SMTP is not fully configured. Set Email:Host and Email:FromAddress. Outbound email is bypassed.");
        }
        else
        {
            logger.LogInformation("Email is disabled (Email:Enabled = false). Outbound email is bypassed.");
        }

        if (github.IsConfigured)
        {
            logger.LogInformation("GitHub integration is enabled (OAuth app configured).");
        }
        else if (github.Enabled)
        {
            logger.LogWarning(
                "GitHub is enabled but OAuth is not configured. Set GitHub:ClientId and GitHub:ClientSecret. GitHub OAuth/webhooks are bypassed.");
        }
        else
        {
            logger.LogInformation("GitHub integration is disabled (GitHub:Enabled = false).");
        }
    }
}
