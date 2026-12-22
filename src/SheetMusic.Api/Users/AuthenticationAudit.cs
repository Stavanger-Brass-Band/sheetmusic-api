using SheetMusic.Api.Audit;
using System;

namespace SheetMusic.Api.Users;

/// <summary>
/// Audit events for authentication and password reset (#686). They belong to no organization, and carry only the
/// account's id: never what the caller submitted.
/// </summary>
public static class AuthenticationAudit
{
    public const string SessionStarted = "user.session.started";

    /// <summary>Only refused and failed refreshes are recorded.</summary>
    public const string SessionRefreshed = "user.session.refreshed";

    public const string PasswordResetRequested = "user.password-reset.requested";
    public const string PasswordReset = "user.password.reset";

    public static class Reasons
    {
        public const string UnknownAccount = "unknown-account";
        public const string Inactive = "inactive";
        public const string WrongPassword = "wrong-password";
        public const string LockoutTriggered = "lockout-triggered";
        public const string LockedOut = "locked-out";
        public const string NotAllowed = "not-allowed";
        public const string UnknownToken = "unknown-token";
        public const string TokenRevoked = "token-revoked";
        public const string TokenExpired = "token-expired";
        public const string InvalidToken = "invalid-token";
        public const string PasswordRequirements = "password-requirements";
        public const string ConcurrentChange = "concurrent-change";
        public const string Rejected = "rejected";
    }

    /// <param name="action">One of the action names above.</param>
    /// <param name="userId">The account concerned, or <c>null</c> when there is none.</param>
    /// <param name="reason">Why it was refused or failed.</param>
    /// <param name="actorUserId">Only when the caller has proved to be that user.</param>
    /// <param name="inactive">
    /// Whether the account is inactive, as a newly registered one is. Implied by <see cref="Reasons.Inactive"/>.
    /// </param>
    public static AuditEntry Entry(string action, Guid? userId, string? reason = null, Guid? actorUserId = null, bool inactive = false) =>
        new(action, "user")
        {
            TargetId = userId,
            ReasonCode = reason,
            ActorUserId = actorUserId,
            Throttling = userId is null || inactive || reason == Reasons.Inactive
                ? AuditThrottling.Unproven
                : AuditThrottling.Account
        };
}
