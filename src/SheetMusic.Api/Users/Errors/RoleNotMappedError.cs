using SheetMusic.Api.Errors;
using SheetMusic.Api.Users.Authorization;
using System.Net;

namespace SheetMusic.Api.Users.Errors;

/// <summary>
/// The role exists in Identity but has no <see cref="RoleMembershipMapping"/>, so it can't be kept in sync with
/// <c>Memberships</c> (#493). The request itself is valid; the server's role configuration conflicts with it.
/// </summary>
public class RoleNotMappedError(string roleName) : ExceptionBase($"Role '{roleName}' has no Membership mapping and cannot be assigned or removed")
{
    public override HttpStatusCode StatusCode => HttpStatusCode.Conflict;
}
