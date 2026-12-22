using SheetMusic.Api.Audit;
using SheetMusic.Api.Database.Entities;
using System;

namespace SheetMusic.Api.Organizations;

/// <summary>Audit action names and entries for bands (<c>docs/audit-log.md</c>).</summary>
public static class BandAudit
{
    public const string Created = "organization.band.created";
    public const string Updated = "organization.band.updated";
    public const string Deleted = "organization.band.deleted";
    public const string Activated = "organization.band.activated";
    public const string Deactivated = "organization.band.deactivated";
    public const string SelfRegistrationEnabled = "organization.band.self-registration.enabled";
    public const string SelfRegistrationDisabled = "organization.band.self-registration.disabled";

    public const string AlreadyExistsReason = "band-already-exists";
    public const string NotEmptyReason = "band-not-empty";

    public static AuditEntry Entry(string action, Guid organizationId, Guid? bandId, string? reasonCode = null) =>
        new(action, "band")
        {
            TargetId = bandId,
            OrganizationId = organizationId,
            BandId = bandId,
            ReasonCode = reasonCode
        };

    /// <summary>
    /// Adds an event for each flag that differs from its previous value. Events carry no values, so the direction of
    /// the change is in the action name.
    /// </summary>
    public static void AddFlagChanges(this AuditLog auditLog, Band band, bool wasInactive, bool allowedSelfRegistration)
    {
        if (band.Inactive != wasInactive)
            auditLog.Add(Entry(band.Inactive ? Deactivated : Activated, band.OrganizationId, band.Id));

        if (band.AllowSelfRegistration != allowedSelfRegistration)
            auditLog.Add(Entry(band.AllowSelfRegistration ? SelfRegistrationEnabled : SelfRegistrationDisabled,
                band.OrganizationId, band.Id));
    }
}
