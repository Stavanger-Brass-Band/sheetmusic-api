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

public class ActivateUser(Guid userId, ClaimsPrincipal authenticatedUser) : IRequest
{
    public Guid UserId { get; } = userId;
    public ClaimsPrincipal AuthenticatedUser { get; } = authenticatedUser;

    public class Handler(UserManager<ApplicationUser> userManager, SheetMusicContext db, UserAdministrationAccess access, UserAccountAudit audit) : IRequestHandler<ActivateUser>
    {
        public async Task Handle(ActivateUser request, CancellationToken cancellationToken)
        {
            try
            {
                await ActivateAsync(request, cancellationToken);
            }
            catch (AccountActionForbiddenError)
            {
                await audit.RecordRefusedAsync(request.AuthenticatedUser, request.UserId, UserAccountAudit.ForbiddenReason, UserAccountAudit.Activated);
                throw;
            }
        }

        private Task ActivateAsync(ActivateUser request, CancellationToken cancellationToken) =>
            db.ExecuteSerializableAsync(async () =>
            {
                await access.EnsureAccountActionAllowedAsync(request.AuthenticatedUser, request.UserId, cancellationToken);

                var user = await userManager.FindByIdAsync(request.UserId.ToString())
                    ?? throw new NotFoundError($"users/{request.UserId}", "User not found");

                var reactivating = user.Inactive;
                user.Inactive = false;

                if (reactivating)
                    audit.Add(UserAccountAudit.Activated, user.Id, await audit.GetOrganizationIdsAsync(request.AuthenticatedUser, user.Id, cancellationToken));

                var result = await userManager.UpdateAsync(user);

                if (!result.Succeeded)
                    throw new IdentityOperationError(result.Errors.Select(e => e.Description));

                // Accounts deactivated before #672 can still hold unrevoked tokens.
                if (reactivating)
                    await db.RevokeRefreshTokensAsync(user.Id, cancellationToken);
            }, cancellationToken);
    }
}
