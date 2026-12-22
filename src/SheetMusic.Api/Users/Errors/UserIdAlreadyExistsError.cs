using SheetMusic.Api.Errors;
using System.Net;

namespace SheetMusic.Api.Users.Errors;

/// <summary>
/// The message says nothing about the existing user: the caller is anonymous, and the user may belong to another
/// organization.
/// </summary>
public class UserIdAlreadyExistsError() : ExceptionBase("The user id is already in use.")
{
    public override HttpStatusCode StatusCode => HttpStatusCode.Conflict;
}
