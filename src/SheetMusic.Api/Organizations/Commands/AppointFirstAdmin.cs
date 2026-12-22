using MediatR;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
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
/// Makes an existing, active account, found by <see cref="Email"/> or <see cref="UserId"/>, the first Admin of an
/// organization (#590). Refused once the organization has an Admin, so it cannot be used to get into an established
/// organization. The caller must already be authorized as platform admin.
/// </summary>
public sealed class AppointFirstAdmin(Guid organizationId, string? email, Guid? userId) : IRequest
{
    public Guid OrganizationId { get; } = organizationId;
    public string? Email { get; } = email;
    public Guid? UserId { get; } = userId;

    public sealed class Handler(SheetMusicContext db, UserManager<ApplicationUser> userManager) : IRequestHandler<AppointFirstAdmin>
    {
        // Serializable so concurrent requests cannot both see an organization without an Admin.
        public Task Handle(AppointFirstAdmin request, CancellationToken cancellationToken) =>
            db.ExecuteSerializableAsync(() => AppointAsync(request, cancellationToken), cancellationToken);

        private async Task AppointAsync(AppointFirstAdmin request, CancellationToken cancellationToken)
        {
            if (!await db.Organizations.AnyAsync(o => o.Id == request.OrganizationId, cancellationToken))
                throw new NotFoundError($"organizations/{request.OrganizationId}");

            if (await db.OrganizationAdminIds(request.OrganizationId).AnyAsync(cancellationToken))
                throw new OrganizationAlreadyHasAdminError();

            var user = request.UserId is { } userId
                ? await userManager.FindByIdAsync(userId.ToString())
                    ?? throw new NotFoundError($"users/{userId}", "User not found")
                : await userManager.FindByEmailAsync(request.Email!)
                    ?? throw new NotFoundError("users", "User not found");

            // An inactive Admin cannot log in, and would still block appointing another one.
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
        }
    }
}
