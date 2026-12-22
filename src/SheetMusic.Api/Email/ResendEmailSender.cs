using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Resend;
using SheetMusic.Api.Configuration;
using System;
using System.Net;
using System.Threading;
using System.Threading.Tasks;

namespace SheetMusic.Api.Email;

public class ResendEmailSender(IResend resend, IConfiguration configuration, ILogger<ResendEmailSender> logger) : IEmailSender
{
    public Task SendPasswordResetAsync(string toEmail, string displayName, string resetToken, string? organizationName, CancellationToken cancellationToken = default) =>
        SendPasswordLinkAsync("password reset", toEmail, resetToken,
            resetUrl => PasswordResetEmailTemplate.Render(displayName, resetUrl, organizationName), cancellationToken);

    public Task SendAdminInvitationAsync(string toEmail, string displayName, string resetToken, string organizationName, CancellationToken cancellationToken = default) =>
        SendPasswordLinkAsync("Admin invitation", toEmail, resetToken,
            resetUrl => AdminInvitationEmailTemplate.Render(displayName, resetUrl, organizationName), cancellationToken);

    private async Task SendPasswordLinkAsync(string kind, string toEmail, string resetToken, Func<string, RenderedEmail> render, CancellationToken cancellationToken)
    {
        try
        {
            var frontendBaseUrl = configuration[ConfigKeys.EmailFrontendBaseUrl]?.TrimEnd('/');
            var fromAddress = configuration[ConfigKeys.EmailFromAddress];

            if (string.IsNullOrWhiteSpace(frontendBaseUrl))
            {
                logger.LogError("Cannot send {Kind} email: '{Key}' is not configured.", kind, ConfigKeys.EmailFrontendBaseUrl);
                return;
            }

            if (string.IsNullOrWhiteSpace(fromAddress))
            {
                logger.LogError("Cannot send {Kind} email: '{Key}' is not configured.", kind, ConfigKeys.EmailFromAddress);
                return;
            }

            var encodedToken = WebUtility.UrlEncode(resetToken);
            var encodedEmail = WebUtility.UrlEncode(toEmail);
            var resetUrl = $"{frontendBaseUrl}/reset-password?token={encodedToken}&email={encodedEmail}";

            var message = new EmailMessage();
            message.From = fromAddress;
            message.To.Add(toEmail);
            var rendered = render(resetUrl);
            message.Subject = rendered.Subject;
            message.HtmlBody = rendered.HtmlBody;
            message.TextBody = rendered.TextBody;

            await resend.EmailSendAsync(message, cancellationToken);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to send {Kind} email to {Email}", kind, toEmail);
        }
    }
}
