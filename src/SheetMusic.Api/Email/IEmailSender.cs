using System.Threading;
using System.Threading.Tasks;

namespace SheetMusic.Api.Email;

public interface IEmailSender
{
    Task SendPasswordResetAsync(string toEmail, string displayName, string resetToken, string? organizationName, CancellationToken cancellationToken = default);

        /// <summary>Invites a person without a password to set one and take up the Admin role (#600).</summary>
        Task SendAdminInvitationAsync(string toEmail, string displayName, string resetToken, string organizationName, CancellationToken cancellationToken = default);
}
