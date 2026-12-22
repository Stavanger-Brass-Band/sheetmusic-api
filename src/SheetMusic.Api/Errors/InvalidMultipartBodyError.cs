using System;
using System.Net;

namespace SheetMusic.Api.Errors;

public class InvalidMultipartBodyError(Exception innerException)
    : ExceptionBase("The multipart body is empty, incomplete or has invalid part headers.", innerException)
{
    public override HttpStatusCode StatusCode => HttpStatusCode.BadRequest;
}
