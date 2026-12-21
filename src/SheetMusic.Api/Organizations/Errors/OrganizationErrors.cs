using SheetMusic.Api.Errors;
using System.Net;

namespace SheetMusic.Api.Organizations.Errors;

public class OrganizationSlugInUseError(string slug) : ExceptionBase($"An organization with slug '{slug}' already exists")
{
    public override HttpStatusCode StatusCode => HttpStatusCode.Conflict;
}

public class InvalidOrganizationLogoError(string message) : ExceptionBase(message)
{
    public override HttpStatusCode StatusCode => HttpStatusCode.BadRequest;
}
