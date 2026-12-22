using MediatR;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using SheetMusic.Api.Audit;
using SheetMusic.Api.Database;
using SheetMusic.Api.Database.Entities;
using SheetMusic.Api.Errors;
using SheetMusic.Api.Organizations;
using SheetMusic.Api.Users.Authorization;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace SheetMusic.Api.Users.Commands;

/// <summary>
/// Adds an existing account, found by <see cref="Email"/> or <see cref="UserId"/> (#581), as <c>Musikant</c> in <see cref="BandId"/> of
/// <see cref="OrganizationId"/> (#562). Idempotent. The caller must already be authorized as Admin in that organization.
/// Only the new membership is written; the account and its memberships elsewhere are left untouched.
/// An unknown <see cref="UserId"/> is a silent no-op, so the response does not reveal whether the id exists (#517).
/// </summary>
public class AddMember(string? email, Guid? userId, Guid organizationId, Guid bandId) : IRequest
{
    public string? Email { get; } = email;
    public Guid? UserId { get; } = userId;
    public Guid OrganizationId { get; } = organizationId;
    public Guid BandId { get; } = bandId;

    public class Handler(SheetMusicContext db, UserManager<ApplicationUser> userManager, ITenantContext tenant, AuditLog auditLog)
        : IRequestHandler<AddMember>
    {
        public async Task Handle(AddMember request, CancellationToken cancellationToken)
        {
            ApplicationUser? user;
            if (request.UserId is { } userId)
            {
                user = await userManager.FindByIdAsync(userId.ToString());
                if (user is null)
                    return;
            }
            else
            {
                user = await userManager.FindByEmailAsync(request.Email!)
                    ?? throw new NotFoundError("users", "User not found");
            }

            // Serializable so a concurrent RemoveRole cannot revoke a legacy role between materializing and saving it.
            await db.ExecuteSerializableAsync(() => AddAsync(request, user.Id, cancellationToken), cancellationToken);
        }

        private async Task AddAsync(AddMember request, Guid memberId, CancellationToken cancellationToken)
        {
            await db.EnsureCallerStillAdminAsync(tenant.UserId, request.OrganizationId, cancellationToken);

            await db.MaterializeLegacyMembershipsAsync(memberId, cancellationToken);

            var exists = await db.Memberships.AnyAsync(m => m.UserId == memberId
                && m.OrganizationId == request.OrganizationId
                && m.BandId == request.BandId
                && m.Role == Roles.Musikant, cancellationToken);

            if (exists)
                return;

            db.Memberships.Add(new()
            {
                Id = Guid.NewGuid(),
                UserId = memberId,
                OrganizationId = request.OrganizationId,
                BandId = request.BandId,
                Role = Roles.Musikant
            });
            auditLog.Add(new AuditEntry(MembershipAuditActions.MemberAdded, "user")
            {
                TargetId = memberId,
                OrganizationId = request.OrganizationId,
                BandId = request.BandId,
                RoleName = Roles.Musikant
            });
            await db.SaveChangesAsync(cancellationToken);
        }
    }
}
