using SheetMusic.Api.Errors;
using System.Net;

namespace SheetMusic.Api.Sets.Errors;

public class PartFileNotInvalidError(string message) : ExceptionBase(message)
{
    public override HttpStatusCode StatusCode => HttpStatusCode.Conflict;
}
