using SheetMusic.Api.Organizations.Errors;
using SheetMusic.Api.Users.Errors;
using System;

namespace SheetMusic.Api.Organizations;

/// <summary>Audit action names, target types and reason codes of organization administration (see docs/audit-log.md).</summary>
internal static class OrganizationAudit
{
    public const string Created = "organization.created";
    public const string Updated = "organization.updated";
    public const string Deleted = "organization.deleted";
    public const string Deactivated = "organization.deactivated";
    public const string Activated = "organization.activated";
    public const string LogoUploaded = "organization.logo.uploaded";
    public const string LogoRemoved = "organization.logo.removed";
    public const string AdminAppointed = "organization.admin.appointed";
    public const string AdminActivated = "organization.admin.activated";

    /// <summary>A never-activated Admin lost the role to the one appointed or reactivated instead.</summary>
    public const string AdminReplaced = "organization.admin.replaced";

    public const string OrganizationTarget = "organization";
    public const string UserTarget = "user";

    public const string OrganizationNotFound = "organization-not-found";
    public const string UserNotFound = "user-not-found";
    public const string AdminNotFound = "admin-not-found";

    /// <summary>The reason code of a refusal that has its own error type, or <c>null</c> for other errors.</summary>
    public static string? ReasonFor(Exception error) => error switch
    {
        OrganizationAlreadyHasAdminError => "organization-has-admin",
        InactiveFirstAdminError => "user-inactive",
        OrganizationNotEmptyError => "organization-not-empty",
        OrganizationSlugInUseError => "slug-in-use",
        IdentityOperationError => "identity-error",
        _ => null
    };
}
