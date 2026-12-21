using SheetMusic.Api.Errors;
using System.Net;

namespace SheetMusic.Api.Parts.Errors;

public class AliasInUseError(string alias) : ExceptionBase($"Alias '{alias}' is already used as the name or an alias of another part")
{
    public override HttpStatusCode StatusCode => HttpStatusCode.Conflict;
}
