using SheetMusic.Api.Errors;
using System.Net;

namespace SheetMusic.Api.Users.Errors;

public sealed class AccountActionForbiddenError() : ExceptionBase("Requires Admin in every organization the user belongs to")
{
    public override HttpStatusCode StatusCode => HttpStatusCode.Forbidden;
}
