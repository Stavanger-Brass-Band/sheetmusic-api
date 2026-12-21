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
    public async Task SendPasswordResetAsync(string toEmail, string displayName, string resetToken, string? organizationName, CancellationToken cancellationToken = default)
    {
        try
        {
            var frontendBaseUrl = configuration[ConfigKeys.EmailFrontendBaseUrl]?.TrimEnd('/');
            var fromAddress = configuration[ConfigKeys.EmailFromAddress];

            if (string.IsNullOrWhiteSpace(frontendBaseUrl))
            {
                logger.LogError("Cannot send password reset email: '{Key}' is not configured.", ConfigKeys.EmailFrontendBaseUrl);
                return;
            }

            if (string.IsNullOrWhiteSpace(fromAddress))
            {
                logger.LogError("Cannot send password reset email: '{Key}' is not configured.", ConfigKeys.EmailFromAddress);
                return;
            }

            var encodedToken = WebUtility.UrlEncode(resetToken);
            var encodedEmail = WebUtility.UrlEncode(toEmail);
            var resetUrl = $"{frontendBaseUrl}/reset-password?token={encodedToken}&email={encodedEmail}";

            var message = new EmailMessage();
            message.From = fromAddress;
            message.To.Add(toEmail);
            var rendered = PasswordResetEmailTemplate.Render(displayName, resetUrl, organizationName);
            message.Subject = rendered.Subject;
            message.HtmlBody = rendered.HtmlBody;
            message.TextBody = rendered.TextBody;

            await resend.EmailSendAsync(message, cancellationToken);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to send password reset email to {Email}", toEmail);
        }
    }
}
