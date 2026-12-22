using MediatR;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using SheetMusic.Api.Audit;
using SheetMusic.Api.Database;
using SheetMusic.Api.Database.Entities;
using SheetMusic.Api.Email;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SheetMusic.Api.Users.Commands;

public class RequestPasswordReset(string email) : IRequest
{
    public string Email { get; } = email;

    public class Handler(UserManager<ApplicationUser> userManager, SheetMusicContext db, IEmailSender emailSender, AuditLog auditLog) : IRequestHandler<RequestPasswordReset>
    {
        public async Task Handle(RequestPasswordReset request, CancellationToken cancellationToken)
        {
            var user = await userManager.FindByEmailAsync(request.Email);

            // Every outcome records one event, so that no outcome stands out by its timing. Repeats are throttled (#709),
            // which only affects the audit log: the e-mail is still sent.
            if (user == null)
            {
                await auditLog.RecordFailedAsync(Requested(null, AuthenticationAudit.Reasons.UnknownAccount));
                return;
            }

            if (user.Inactive)
            {
                await auditLog.RecordRefusedAsync(Requested(user.Id, AuthenticationAudit.Reasons.Inactive));
                return;
            }

            await auditLog.RecordSucceededAsync(Requested(user.Id));

            var token = await userManager.GeneratePasswordResetTokenAsync(user);
            var organizationName = await GetSingleOrganizationNameAsync(user.Id, cancellationToken);
            await emailSender.SendPasswordResetAsync(user.Email!, user.DisplayName ?? user.Email!, token, organizationName, cancellationToken);
        }

        private static AuditEntry Requested(Guid? userId, string? reason = null) =>
            AuthenticationAudit.Entry(AuthenticationAudit.PasswordResetRequested, userId, reason);

        // The e-mail names the organization only when it is unambiguous; several or no organizations get neutral wording.
        private async Task<string?> GetSingleOrganizationNameAsync(Guid userId, CancellationToken cancellationToken)
        {
            var organizationNames = await db.Memberships
                .Where(m => m.UserId == userId)
                .Select(m => new { m.OrganizationId, m.Organization.Name })
                .Distinct()
                .Take(2)
                .ToListAsync(cancellationToken);

            return organizationNames.Count == 1 ? organizationNames[0].Name : null;
        }
    }
}
