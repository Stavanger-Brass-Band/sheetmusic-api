using SheetMusic.Api.Errors;
using System.Linq;
using System.Net;

namespace SheetMusic.Api.Organizations.Errors;

public class OrganizationSlugInUseError(string slug) : ExceptionBase($"An organization with slug '{slug}' already exists")
{
    public override HttpStatusCode StatusCode => HttpStatusCode.Conflict;
}

public class OrganizationAlreadyHasAdminError() : ExceptionBase("The organization already has an active Admin, who manages its roles")
{
    public override HttpStatusCode StatusCode => HttpStatusCode.Conflict;
}

public class LastOrganizationAdminError() : ExceptionBase(
    "The user is the only Admin of an organization that still has content or members. Make another user Admin first")
{
    public override HttpStatusCode StatusCode => HttpStatusCode.Conflict;
}

public class InactiveFirstAdminError() : ExceptionBase("The user is inactive and cannot be appointed Admin")
{
    public override HttpStatusCode StatusCode => HttpStatusCode.Conflict;
}

public class OrganizationNotEmptyError(int bands, int sets, int parts, int categories, int members) : ExceptionBase(
    "The organization can't be deleted because it still has " + RemainingContent.Describe(
        (bands, "band", "bands"),
        (sets, "set", "sets"),
        (parts, "part", "parts"),
        (categories, "category", "categories"),
        (members, "member", "members")))
{
    public override HttpStatusCode StatusCode => HttpStatusCode.Conflict;
}

public class BandNotEmptyError(int projects, int members) : ExceptionBase(
    "The band can't be deleted because it still has " + RemainingContent.Describe(
        (projects, "project", "projects"),
        (members, "member", "members")))
{
    public override HttpStatusCode StatusCode => HttpStatusCode.Conflict;
}

internal static class RemainingContent
{
    /// <summary>For example "2 projects, 5 members"; kinds with a zero count are left out.</summary>
    public static string Describe(params (int Count, string Singular, string Plural)[] content) =>
        string.Join(", ", content.Where(c => c.Count > 0).Select(c => $"{c.Count} {(c.Count == 1 ? c.Singular : c.Plural)}"));
}

public class InvalidOrganizationLogoError(string message) : ExceptionBase(message)
{
    public override HttpStatusCode StatusCode => HttpStatusCode.BadRequest;
}
