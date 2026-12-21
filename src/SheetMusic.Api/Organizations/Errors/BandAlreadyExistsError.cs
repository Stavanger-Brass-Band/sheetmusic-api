using SheetMusic.Api.Errors;
using System.Net;

namespace SheetMusic.Api.Organizations.Errors;

public class BandAlreadyExistsError(string bandName) : ExceptionBase($"Band '{bandName}' already exists")
{
    public override HttpStatusCode StatusCode => HttpStatusCode.Conflict;
}
