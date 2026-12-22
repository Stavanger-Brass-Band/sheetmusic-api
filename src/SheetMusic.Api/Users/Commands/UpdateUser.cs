using MediatR;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using SheetMusic.Api.Database;
using SheetMusic.Api.Database.Entities;
using SheetMusic.Api.Errors;
using SheetMusic.Api.Users.Authorization;
using SheetMusic.Api.Users.Errors;
using SheetMusic.Api.Users.RequestModels;
using SheetMusic.Api.Users.ViewModels;
using System;
using System.Linq;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;

namespace SheetMusic.Api.Users.Commands;

public class UpdateUser(Guid userId, ClaimsPrincipal authenticatedUser, UpdateUserRequest user) : IRequest
{
    public Guid UserId { get; } = userId;
    public ClaimsPrincipal AuthenticatedUser { get; } = authenticatedUser;
    public UpdateUserRequest User { get; } = user;

    public class Handler(UserManager<ApplicationUser> userManager, SheetMusicContext db, UserAdministrationAccess access, IOptions<IdentityOptions> identityOptions, UserAccountAudit audit) : IRequestHandler<UpdateUser>
    {
        public async Task Handle(UpdateUser request, CancellationToken cancellationToken)
        {
            if (!Guid.TryParse(request.AuthenticatedUser.FindFirst(ClaimTypes.Name)?.Value, out var authenticatedUserId))
                throw new UnableToIdentifyUserError();

            try
            {
                await UpdateAsync(request, authenticatedUserId, cancellationToken);
            }
            catch (UserUpdateForbiddenError)
            {
                await audit.RecordRefusedAsync(request.AuthenticatedUser, request.UserId, UserAccountAudit.ForbiddenReason, RequestedActions(request.User));
                throw;
            }
        }

        private static string[] RequestedActions(UpdateUserRequest request)
        {
            (string? Value, string Action)[] fields =
            [
                (request.Name, UserAccountAudit.NameChanged),
                (request.Email, UserAccountAudit.EmailChanged),
                (request.Password, UserAccountAudit.PasswordChanged)
            ];

            return [.. fields.Where(field => !string.IsNullOrWhiteSpace(field.Value)).Select(field => field.Action)];
        }

        private async Task UpdateAsync(UpdateUser request, Guid authenticatedUserId, CancellationToken cancellationToken)
        {
            string? writtenStamp = null;

            // The check is in the writing transaction, so the target cannot join another organization in between (#663).
            await db.ExecuteSerializableAsync(async () =>
            {
                // A retry after a commit that succeeded but was reported as failed.
                if (writtenStamp is not null && (await userManager.FindByIdAsync(request.UserId.ToString()))?.ConcurrencyStamp == writtenStamp)
                    return;

                if (authenticatedUserId != request.UserId)
                    await access.EnsureAllowedAsync(request.AuthenticatedUser, request.UserId, UserAccessLevel.ManageAccount, () => new UserUpdateForbiddenError(), cancellationToken);

                var userToChange = await userManager.FindByIdAsync(request.UserId.ToString())
                    ?? throw new NotFoundError($"users/{request.UserId}", "User not found");

                var profileWasUpdated = false;
                var organizationIds = await audit.GetOrganizationIdsAsync(request.AuthenticatedUser, request.UserId, cancellationToken);

                if (!string.IsNullOrWhiteSpace(request.User.Name))
                {
                    if (userToChange.DisplayName != request.User.Name)
                        audit.Add(UserAccountAudit.NameChanged, userToChange.Id, organizationIds);

                    userToChange.DisplayName = request.User.Name;
                    profileWasUpdated = true;
                }

                if (!string.IsNullOrWhiteSpace(request.User.Email))
                {
                    if (userToChange.Email != request.User.Email)
                        audit.Add(UserAccountAudit.EmailChanged, userToChange.Id, organizationIds);

                    userToChange.Email = request.User.Email;
                    userToChange.UserName = request.User.Email;
                    profileWasUpdated = true;
                }

                if (profileWasUpdated)
                {
                    var result = await userManager.UpdateAsync(userToChange);

                    if (!result.Succeeded)
                        throw new IdentityOperationError(result.Errors.Select(e => e.Description));
                }

                if (!string.IsNullOrWhiteSpace(request.User.Password))
                {
                    var token = await userManager.GeneratePasswordResetTokenAsync(userToChange);
                    audit.Add(UserAccountAudit.PasswordChanged, userToChange.Id, organizationIds);
                    var result = await userManager.ResetPasswordAsync(userToChange, token, request.User.Password);

                    if (!result.Succeeded)
                        throw PasswordRequirementsNotMetError.FromFailedResult(result, ApiPasswordRequirements.FromPasswordOptions(identityOptions.Value.Password));

                    await db.RevokeRefreshTokensAsync(userToChange.Id, cancellationToken);
                }

                writtenStamp = userToChange.ConcurrencyStamp;
            }, cancellationToken);
        }
    }
}