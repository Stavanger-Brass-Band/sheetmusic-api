using System;
using System.Net;

namespace SheetMusic.Api.Errors;

public class RequestBodyTooLargeError(Exception innerException)
    : ExceptionBase("The request body is too large.", innerException)
{
    public override HttpStatusCode StatusCode => HttpStatusCode.RequestEntityTooLarge;
}
