using SheetMusic.Api.Errors;
using System;
using System.Net;

namespace SheetMusic.Api.Users.Errors;

/// <summary>The band a new user should join does not exist or is inactive.</summary>
public class BandNotAvailableError(Guid bandId) : ExceptionBase($"Band '{bandId}' does not exist or is inactive")
{
    public override HttpStatusCode StatusCode => HttpStatusCode.BadRequest;
}
