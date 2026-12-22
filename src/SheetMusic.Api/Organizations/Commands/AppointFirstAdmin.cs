using MediatR;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using SheetMusic.Api.Audit;
using SheetMusic.Api.Database;
using SheetMusic.Api.Database.Entities;
using SheetMusic.Api.Email;
using SheetMusic.Api.Errors;
using SheetMusic.Api.Organizations.Errors;
using SheetMusic.Api.Users;
using SheetMusic.Api.Users.Authorization;
using SheetMusic.Api.Users.Errors;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SheetMusic.Api.Organizations.Commands;

/// <summary>
/// Makes an account, found by <see cref="Email"/> or <see cref="UserId"/>, Admin of an organization that has no active
/// Admin: a new one (#590), or one whose Admins are all inactive (#599). An unknown e-mail given with a
/// <see cref="Name"/> creates an account without a password, and an account that has never set one is e-mailed an
/// invitation to do so (#600). Admins that never set a password do not count: they are replaced, losing their Admin
/// role in the organization. Refused while the organization has an active Admin who has, so it cannot be used to get
/// into an organization that is being administered. The caller must already be authorized as platform admin.
/// </summary>
public sealed class AppointFirstAdmin(Guid organizationId, string? email, Guid? userId, string? name = null) : IRequest
{
    public Guid OrganizationId { get; } = organizationId;
    public string? Email { get; } = email;
    public Guid? UserId { get; } = userId;
    public string? Name { get; } = name;

    public sealed class Handler(SheetMusicContext db, UserManager<ApplicationUser> userManager, IEmailSender emailSender,
        AuditLog auditLog, ITenantContext tenant) : IRequestHandler<AppointFirstAdmin>
    {
        private sealed record Appointment(ApplicationUser User, string OrganizationName);

        public async Task Handle(AppointFirstAdmin request, CancellationToken cancellationToken)
        {
            Appointment appointment = null!;
            var organizationFound = false;

            try
            {
                // Serializable so concurrent requests cannot both see an organization without an active Admin.
                await db.ExecuteSerializableAsync(
                    async () => appointment = await AppointAsync(request, () => organizationFound = true, cancellationToken),
                    cancellationToken);
            }
            catch (ExceptionBase error)
            {
                var reason = error is NotFoundError
                    ? organizationFound ? OrganizationAudit.UserNotFound : OrganizationAudit.OrganizationNotFound
                    : OrganizationAudit.ReasonFor(error);

                // Never the e-mail the user was looked up by.
                await auditLog.RecordRefusedAsync(new AuditEntry(OrganizationAudit.AdminAppointed, OrganizationAudit.UserTarget)
                {
                    TargetId = request.UserId,
                    OrganizationId = organizationFound ? request.OrganizationId : null,
                    ReasonCode = reason
                });
                throw;
            }

            var user = appointment.User;
            if (user.NeverActivated)
            {
                var token = await userManager.GeneratePasswordResetTokenAsync(user);
                await emailSender.SendAdminInvitationAsync(user.Email!, user.DisplayName ?? user.Email!, token,
                    appointment.OrganizationName, cancellationToken);
            }
        }

        private async Task<Appointment> AppointAsync(AppointFirstAdmin request, Action organizationFound,
            CancellationToken cancellationToken)
        {
            var organizationName = await db.Organizations.Where(o => o.Id == request.OrganizationId)
                    .Select(o => o.Name).SingleOrDefaultAsync(cancellationToken)
                ?? throw new NotFoundError($"organizations/{request.OrganizationId}");
            organizationFound();

            var admins = await db.AdminsOf(request.OrganizationId).ToListAsync(cancellationToken);
            if (admins.Any(a => !a.Inactive && !a.NeverActivated))
                throw new OrganizationAlreadyHasAdminError();

            var user = request.UserId is { } userId
                ? await userManager.FindByIdAsync(userId.ToString())
                    ?? throw new NotFoundError($"users/{userId}", "User not found")
                : await userManager.FindByEmailAsync(request.Email!)
                    ?? await CreateInvitedUserAsync(request);

            // An inactive Admin cannot log in, so the organization would still be without one.
            if (user.Inactive)
                throw new InactiveFirstAdminError();

            var replacedUserIds = await db.RemoveNeverActivatedAdminsAsync(userManager, admins, user.Id, request.OrganizationId, cancellationToken);

            await db.MaterializeLegacyMembershipsAsync(user.Id, cancellationToken);

            // Already there when an invitation is being sent again.
            if (!await db.Memberships.AnyAsync(m => m.UserId == user.Id && m.OrganizationId == request.OrganizationId
                && m.BandId == null && m.Role == Roles.Admin, cancellationToken))
            {
                db.Memberships.Add(new()
                {
                    Id = Guid.NewGuid(),
                    UserId = user.Id,
                    OrganizationId = request.OrganizationId,
                    BandId = null,
                    Role = Roles.Admin
                });
            }

            auditLog.Add(new AuditEntry(OrganizationAudit.AdminAppointed, OrganizationAudit.UserTarget)
            {
                TargetId = user.Id,
                OrganizationId = request.OrganizationId,
                RoleName = Roles.Admin
            });
            foreach (var replacedUserId in replacedUserIds)
            {
                auditLog.Add(new AuditEntry(OrganizationAudit.AdminReplaced, OrganizationAudit.UserTarget)
                {
                    TargetId = replacedUserId,
                    OrganizationId = request.OrganizationId,
                    RoleName = Roles.Admin
                });
            }

            await db.SaveChangesAsync(cancellationToken);
            return new(user, organizationName);
        }

        private async Task<ApplicationUser> CreateInvitedUserAsync(AppointFirstAdmin request)
        {
            // Without a name there is nothing to invite.
            if (string.IsNullOrWhiteSpace(request.Name))
                throw new NotFoundError("users", "User not found");

            var user = new ApplicationUser
            {
                Id = Guid.NewGuid(),
                UserName = request.Email,
                Email = request.Email,
                DisplayName = request.Name,
                Inactive = false
            };
            // Saved by CreateAsync. As for other account events (#601, decision 6), it belongs to the organization only if the caller is in it.
            auditLog.Add(new AuditEntry(UserAccountAudit.Registered, UserAccountAudit.TargetType)
            {
                TargetId = user.Id,
                OrganizationId = tenant.OrganizationIds.Contains(request.OrganizationId) ? request.OrganizationId : null
            });

            var result = await userManager.CreateAsync(user);
            if (!result.Succeeded)
                throw new IdentityOperationError(result.Errors.Select(e => e.Description));

            return user;
        }
    }
}
