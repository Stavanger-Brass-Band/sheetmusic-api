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

public class AssignRole(Guid userId, string roleName) : IRequest
{
    public Guid UserId { get; } = userId;
    public string RoleName { get; } = roleName;

    /// <remarks>
    /// Writes the role to both <c>AspNetUserRoles</c> and <c>Memberships</c> (#493) until the role endpoints become
    /// tenant-aware (#507). The membership is tracked on the same scoped <see cref="SheetMusicContext"/> that backs
    /// <see cref="UserManager{TUser}"/>, so <c>AddToRoleAsync</c> persists both in a single <c>SaveChanges</c>.
    /// </remarks>
    public class Handler(UserManager<ApplicationUser> userManager, RoleManager<IdentityRole<Guid>> roleManager, SheetMusicContext db) : IRequestHandler<AssignRole>
    {
        public async Task Handle(AssignRole request, CancellationToken cancellationToken)
        {
            if (!await roleManager.RoleExistsAsync(request.RoleName))
                throw new RoleNotFoundError(request.RoleName);

            var user = await userManager.FindByIdAsync(request.UserId.ToString())
                ?? throw new NotFoundError($"users/{request.UserId}", "User not found");

            if (!RoleMembershipMapping.TryGetScope(request.RoleName, out var scope))
                throw new RoleNotMappedError(request.RoleName);

            var hasMembership = await db.Memberships.WhereMatches(user.Id, scope).AnyAsync(cancellationToken);
            if (!hasMembership)
                db.Memberships.Add(RoleMembershipMapping.CreateMembership(user.Id, scope));

            if (await userManager.IsInRoleAsync(user, request.RoleName))
            {
                if (!hasMembership)
                    await db.SaveChangesAsync(cancellationToken);
                return;
            }

            var result = await userManager.AddToRoleAsync(user, request.RoleName);

            if (!result.Succeeded)
                throw new IdentityOperationError(result.Errors.Select(e => e.Description));
        }
    }
}
