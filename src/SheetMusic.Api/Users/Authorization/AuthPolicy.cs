namespace SheetMusic.Api.Users.Authorization;

/// <summary>
/// Names of the authorization policies registered in <c>AddSheetMusicAuthentication</c>. Each policy is backed by a
/// tenant-aware <see cref="TenantRoleRequirement"/> instead of a context-free role check: as an endpoint attribute it
/// only admits users holding a qualifying role in some tenant, and controllers then call
/// <see cref="TenantAuthorizationExtensions.AuthorizeTenantAsync"/> with the loaded resource (or, for creates, the
/// target organization/band) to check the role in the resource's own organization or band.
/// </summary>
public static class AuthPolicy
{
    /// <summary>
    /// <see cref="TenantRoleRequirement.Admin"/>: <see cref="Roles.Admin"/> in the organization. Used for user
    /// administration and rebuilding the part index.
    /// </summary>
    public const string Admin = "AdminOnly";

    /// <summary>
    /// <see cref="TenantRoleRequirement.ManageMusic"/>: <see cref="Roles.Noteansvarlig"/> or <see cref="Roles.Admin"/>
    /// in the resource's organization. Used for every write operation on the music catalogue: sets, parts and categories.
    /// </summary>
    public const string ManageMusic = "ManageMusic";

    /// <summary>
    /// <see cref="TenantRoleRequirement.ManageProjects"/>: <see cref="Roles.Prosjektleder"/> in the project's band, or
    /// <see cref="Roles.Noteansvarlig"/>/<see cref="Roles.Admin"/> in the band's organization. Used for every write
    /// operation on Projects.
    /// </summary>
    public const string ManageProjects = "ManageProjects";

    /// <summary>
    /// Endpoint gate for account-level user administration (activate, deactivate, delete): organization-wide
    /// <see cref="Roles.Admin"/> in some organization, or <see cref="Roles.PlatformAdmin"/> so users without any
    /// membership can still be managed (#580). <see cref="UserAdministrationAccess"/> decides per user.
    /// </summary>
    public const string ManageUserAccounts = "ManageUserAccounts";
}
