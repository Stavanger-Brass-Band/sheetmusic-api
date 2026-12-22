using MediatR;
using Microsoft.AspNetCore.Identity;
using SheetMusic.Api.Database;
using SheetMusic.Api.Database.Entities;
using SheetMusic.Api.Errors;
using SheetMusic.Api.Users.Authorization;
using SheetMusic.Api.Users.Errors;
using System;
using System.Linq;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;

namespace SheetMusic.Api.Users.Commands;

public class DeactivateUser(Guid userId, ClaimsPrincipal authenticatedUser) : IRequest
{
    public Guid UserId { get; } = userId;
    public ClaimsPrincipal AuthenticatedUser { get; } = authenticatedUser;

    public class Handler(UserManager<ApplicationUser> userManager, SheetMusicContext db, UserAdministrationAccess access) : IRequestHandler<DeactivateUser>
    {
        public Task Handle(DeactivateUser request, CancellationToken cancellationToken) =>
            db.ExecuteSerializableAsync(async () =>
            {
                await access.EnsureAccountActionAllowedAsync(request.AuthenticatedUser, request.UserId, cancellationToken);

                var user = await userManager.FindByIdAsync(request.UserId.ToString())
                    ?? throw new NotFoundError($"users/{request.UserId}", "User not found");

                user.Inactive = true;

                var result = await userManager.UpdateAsync(user);

                if (!result.Succeeded)
                    throw new IdentityOperationError(result.Errors.Select(e => e.Description));

                await db.RevokeRefreshTokensAsync(user.Id, cancellationToken);
            }, cancellationToken);
    }
}
