using SheetMusic.Api.Email;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace SheetMusic.Api.Test.Infrastructure;

public class FakeEmailSender : IEmailSender
{
    public List<SentEmail> SentEmails { get; } = new();

    public Task SendPasswordResetAsync(string toEmail, string displayName, string resetToken, string? organizationName, CancellationToken cancellationToken = default)
    {
        // Renders the real template so tests can assert on the e-mail text without going through Resend.
        var rendered = PasswordResetEmailTemplate.Render(displayName, $"https://frontend.test/reset-password?token={resetToken}", organizationName);
        SentEmails.Add(new SentEmail(toEmail, displayName, resetToken, organizationName, rendered.Subject, rendered.HtmlBody, rendered.TextBody));
        return Task.CompletedTask;
    }

    public Task SendAdminInvitationAsync(string toEmail, string displayName, string resetToken, string organizationName, CancellationToken cancellationToken = default)
    {
        var rendered = AdminInvitationEmailTemplate.Render(displayName, $"https://frontend.test/reset-password?token={resetToken}", organizationName);
        SentEmails.Add(new SentEmail(toEmail, displayName, resetToken, organizationName, rendered.Subject, rendered.HtmlBody, rendered.TextBody));
        return Task.CompletedTask;
    }

    public void Clear() => SentEmails.Clear();
}

public record SentEmail(
    string ToEmail,
    string DisplayName,
    string ResetToken,
    string? OrganizationName,
    string Subject,
    string HtmlBody,
    string TextBody);
