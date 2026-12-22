using SheetMusic.Api.Errors;
using System.Net;

namespace SheetMusic.Api.Users.Errors;

public sealed class CallerNotAdminError() : ExceptionBase("Requires Admin in the organization")
{
    public override HttpStatusCode StatusCode => HttpStatusCode.Forbidden;
}
