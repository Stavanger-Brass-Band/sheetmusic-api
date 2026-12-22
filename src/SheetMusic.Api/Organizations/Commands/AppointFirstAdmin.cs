using MediatR;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SheetMusic.Api.Database;
using SheetMusic.Api.Database.Entities;
using SheetMusic.Api.Errors;
using SheetMusic.Api.Organizations.Errors;
using SheetMusic.Api.Users.Authorization;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace SheetMusic.Api.Organizations.Commands;

/// <summary>
/// Makes an existing, active account, found by <see cref="Email"/> or <see cref="UserId"/>, Admin of an organization
/// that has no active Admin: a new one (#590), or one whose Admins are all inactive (#599). Refused while the
/// organization has an active Admin, so it cannot be used to get into an organization that is being administered.
/// The caller must already be authorized as platform admin.
/// </summary>
public sealed class AppointFirstAdmin(Guid organizationId, string? email, Guid? userId) : IRequest
{
    public Guid OrganizationId { get; } = organizationId;
    public string? Email { get; } = email;
    public Guid? UserId { get; } = userId;

    public sealed class Handler(SheetMusicContext db, UserManager<ApplicationUser> userManager, ITenantContext tenantContext,
        ILogger<Handler> logger) : IRequestHandler<AppointFirstAdmin>
    {
        public async Task Handle(AppointFirstAdmin request, CancellationToken cancellationToken)
        {
            var appointedUserId = Guid.Empty;

            // Serializable so concurrent requests cannot both see an organization without an active Admin.
            await db.ExecuteSerializableAsync(
                async () => appointedUserId = await AppointAsync(request, cancellationToken), cancellationToken);

            // Logged outside the transaction, which may be retried or rolled back.
            logger.LogInformation("Platform admin {ActingUserId} appointed user {TargetUserId} as Admin of organization {OrganizationId}",
                tenantContext.UserId, appointedUserId, request.OrganizationId);
        }

        private async Task<Guid> AppointAsync(AppointFirstAdmin request, CancellationToken cancellationToken)
        {
            if (!await db.Organizations.AnyAsync(o => o.Id == request.OrganizationId, cancellationToken))
                throw new NotFoundError($"organizations/{request.OrganizationId}");

            if (await db.AdminsOf(request.OrganizationId).AnyAsync(u => !u.Inactive, cancellationToken))
                throw new OrganizationAlreadyHasAdminError();

            var user = request.UserId is { } userId
                ? await userManager.FindByIdAsync(userId.ToString())
                    ?? throw new NotFoundError($"users/{userId}", "User not found")
                : await userManager.FindByEmailAsync(request.Email!)
                    ?? throw new NotFoundError("users", "User not found");

            // An inactive Admin cannot log in, so the organization would still be without one.
            if (user.Inactive)
                throw new InactiveFirstAdminError();

            await db.MaterializeLegacyMembershipsAsync(user.Id, cancellationToken);

            db.Memberships.Add(new()
            {
                Id = Guid.NewGuid(),
                UserId = user.Id,
                OrganizationId = request.OrganizationId,
                BandId = null,
                Role = Roles.Admin
            });
            await db.SaveChangesAsync(cancellationToken);
            return user.Id;
        }
    }
}
