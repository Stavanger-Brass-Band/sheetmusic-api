using MediatR;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using SheetMusic.Api.Audit;
using SheetMusic.Api.Database;
using SheetMusic.Api.Database.Entities;
using SheetMusic.Api.Users.Errors;
using SheetMusic.Api.Users.ViewModels;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SheetMusic.Api.Users.Commands;

public class ResetPassword(string email, string token, string newPassword) : IRequest
{
    public string Email { get; } = email;
    public string Token { get; } = token;
    public string NewPassword { get; } = newPassword;

    public class Handler(UserManager<ApplicationUser> userManager, SheetMusicContext db, IOptions<IdentityOptions> identityOptions, AuditLog auditLog) : IRequestHandler<ResetPassword>
    {
        public async Task Handle(ResetPassword request, CancellationToken cancellationToken)
        {
            Guid? userId = null;
            var failureReason = AuthenticationAudit.Reasons.UnknownAccount;
            var inactive = false;

            try
            {
                await db.ExecuteSerializableAsync(async () =>
                {
                    // Never distinguish an unknown email from any other failure here - doing so would let a
                    // caller enumerate registered accounts.
                    var user = await userManager.FindByEmailAsync(request.Email);

                    if (user == null)
                        throw new InvalidPasswordResetTokenError();

                    userId = user.Id;
                    inactive = user.Inactive;

                    // UserManager.ResetPasswordAsync verifies the token via VerifyUserTokenAsync first and
                    // returns an InvalidToken error immediately on failure, so password validators only run
                    // once the token has been accepted. A password error below is therefore unreachable without
                    // a valid, unexpired token.
                    var result = await userManager.ResetPasswordAsync(user, request.Token, request.NewPassword);

                    if (!result.Succeeded)
                    {
                        var passwordErrors = result.Errors.Where(PasswordRequirementsNotMetError.IsPasswordError).ToList();

                        if (passwordErrors.Count > 0)
                            throw new PasswordRequirementsNotMetError(passwordErrors, ApiPasswordRequirements.FromPasswordOptions(identityOptions.Value.Password));

                        failureReason = result.Errors.Any(e => e.Code == nameof(IdentityErrorDescriber.InvalidToken))
                            ? AuthenticationAudit.Reasons.InvalidToken
                            : AuthenticationAudit.Reasons.Rejected;
                        throw new InvalidPasswordResetTokenError();
                    }

                    auditLog.Add(AuthenticationAudit.Entry(AuthenticationAudit.PasswordReset, user.Id, actorUserId: user.Id));
                    await db.RevokeRefreshTokensAsync(user.Id, cancellationToken);
                }, cancellationToken);
            }
            catch (InvalidPasswordResetTokenError)
            {
                await auditLog.RecordFailedAsync(AuthenticationAudit.Entry(AuthenticationAudit.PasswordReset, userId, failureReason, inactive: inactive));
                throw;
            }
            catch (PasswordRequirementsNotMetError)
            {
                // The token was accepted, so the caller is the account's owner.
                await auditLog.RecordRefusedAsync(AuthenticationAudit.Entry(
                    AuthenticationAudit.PasswordReset, userId, AuthenticationAudit.Reasons.PasswordRequirements, actorUserId: userId, inactive: inactive));
                throw;
            }
        }
    }
}
