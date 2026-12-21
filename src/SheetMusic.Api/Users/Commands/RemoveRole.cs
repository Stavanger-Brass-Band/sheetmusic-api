using MediatR;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using SheetMusic.Api.Database;
using SheetMusic.Api.Database.Entities;
using SheetMusic.Api.Errors;
using SheetMusic.Api.Users.Authorization;
using SheetMusic.Api.Users.Errors;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SheetMusic.Api.Users.Commands;

public class RemoveRole(Guid userId, string roleName) : IRequest
{
    public Guid UserId { get; } = userId;
    public string RoleName { get; } = roleName;

    /// <remarks>
    /// Removes the role from both <c>AspNetUserRoles</c> and <c>Memberships</c> (#493) until the role endpoints become
    /// tenant-aware (#507). Both deletions are persisted by the single <c>SaveChanges</c> inside <c>RemoveFromRoleAsync</c>.
    /// </remarks>
    public class Handler(UserManager<ApplicationUser> userManager, SheetMusicContext db) : IRequestHandler<RemoveRole>
    {
        public async Task Handle(RemoveRole request, CancellationToken cancellationToken)
        {
            var user = await userManager.FindByIdAsync(request.UserId.ToString())
                ?? throw new NotFoundError($"users/{request.UserId}", "User not found");

            var isInRole = await userManager.IsInRoleAsync(user, request.RoleName);

            // Removing a role nobody holds stays a no-op, even for names that aren't roles at all.
            if (!RoleMembershipMapping.TryGetScope(request.RoleName, out var scope))
            {
                if (!isInRole)
                    return;
                scope = RoleMembershipMapping.GetScope(request.RoleName);
            }

            var memberships = await db.Memberships.WhereMatches(user.Id, scope).ToListAsync(cancellationToken);
            db.Memberships.RemoveRange(memberships);

            if (!isInRole)
            {
                if (memberships.Count > 0)
                    await db.SaveChangesAsync(cancellationToken);
                return;
            }

            var result = await userManager.RemoveFromRoleAsync(user, request.RoleName);

            if (!result.Succeeded)
                throw new IdentityOperationError(result.Errors.Select(e => e.Description));
        }
    }
}
