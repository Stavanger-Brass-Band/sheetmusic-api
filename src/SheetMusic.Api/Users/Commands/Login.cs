using MediatR;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using SheetMusic.Api.Audit;
using SheetMusic.Api.Database;
using SheetMusic.Api.Database.Entities;
using SheetMusic.Api.Users.Errors;
using SheetMusic.Api.Users.ViewModels;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace SheetMusic.Api.Users.Commands;

/// <summary>
/// Authenticates a user by username/password (the OAuth2 "basic" grant accepted by
/// <c>UsersController.AuthenticateAsync</c>) and issues a fresh access token/refresh token pair.
/// </summary>
public class Login(string username, string password) : IRequest<ApiAccessTokens>
{
    public string Username { get; } = username;
    public string Password { get; } = password;

    public class Handler(UserManager<ApplicationUser> userManager, SignInManager<ApplicationUser> signInManager, SheetMusicContext db, IConfiguration configuration, AuditLog auditLog) : IRequestHandler<Login, ApiAccessTokens>
    {
        public async Task<ApiAccessTokens> Handle(Login request, CancellationToken cancellationToken)
        {
            var user = await userManager.FindByEmailAsync(request.Username);

            if (user == null)
            {
                await auditLog.RecordFailedAsync(AuthenticationAudit.Entry(AuthenticationAudit.SessionStarted, null, AuthenticationAudit.Reasons.UnknownAccount));
                throw new InvalidCredentialsError();
            }

            if (user.Inactive)
            {
                await auditLog.RecordRefusedAsync(AuthenticationAudit.Entry(AuthenticationAudit.SessionStarted, user.Id, AuthenticationAudit.Reasons.Inactive));
                throw new InvalidCredentialsError();
            }

            // Read before the check, to tell the attempt that locks the account from those made while it is locked.
            var wasLockedOut = await userManager.IsLockedOutAsync(user);

            // lockoutOnFailure: true increments the failed access count and locks the account after
            // IdentityOptions.Lockout.MaxFailedAccessAttempts is reached. The response is intentionally
            // identical to the generic invalid-credentials case to avoid leaking account lockout state
            // to an unauthenticated caller.
            var result = await signInManager.CheckPasswordSignInAsync(user, request.Password, lockoutOnFailure: true);

            if (!result.Succeeded)
            {
                await RecordRejectedPasswordAsync(user.Id, result, wasLockedOut);
                throw new InvalidCredentialsError();
            }

            var (refreshToken, rawRefreshToken) = AccessTokenFactory.CreateRefreshToken(user.Id, configuration);
            user.LastLoginAt = DateTimeOffset.UtcNow;
            db.RefreshTokens.Add(refreshToken);
            auditLog.Add(AuthenticationAudit.Entry(AuthenticationAudit.SessionStarted, user.Id, actorUserId: user.Id));
            try
            {
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateConcurrencyException)
            {
                // The account changed after the password was checked, e.g. a password change. No token is saved.
                await auditLog.RecordRefusedAsync(AuthenticationAudit.Entry(AuthenticationAudit.SessionStarted, user.Id, AuthenticationAudit.Reasons.ConcurrentChange));
                throw new InvalidCredentialsError();
            }

            var (accessToken, expiresAt) = AccessTokenFactory.CreateAccessToken(user.Id, configuration);

            return new ApiAccessTokens
            {
                access_token = accessToken,
                refresh_token = rawRefreshToken,
                token_type = "bearer",
                expires_in = (int)(expiresAt - DateTime.UtcNow).TotalSeconds,
                scope = "sheetmusic-api"
            };
        }

        private Task RecordRejectedPasswordAsync(Guid userId, SignInResult result, bool wasLockedOut)
        {
            var reason = result switch
            {
                { IsLockedOut: true } => wasLockedOut ? AuthenticationAudit.Reasons.LockedOut : AuthenticationAudit.Reasons.LockoutTriggered,
                { IsNotAllowed: true } => AuthenticationAudit.Reasons.NotAllowed,
                _ => AuthenticationAudit.Reasons.WrongPassword
            };
            var entry = AuthenticationAudit.Entry(AuthenticationAudit.SessionStarted, userId, reason);

            return reason is AuthenticationAudit.Reasons.LockedOut or AuthenticationAudit.Reasons.NotAllowed
                ? auditLog.RecordRefusedAsync(entry)
                : auditLog.RecordFailedAsync(entry);
        }
    }
}
