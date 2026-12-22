using System.Net;

namespace SheetMusic.Api.Errors;

public class MultipartFileError(string message) : ExceptionBase(message)
{
    public override HttpStatusCode StatusCode => HttpStatusCode.BadRequest;
}
