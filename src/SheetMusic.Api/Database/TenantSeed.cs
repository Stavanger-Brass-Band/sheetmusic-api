namespace SheetMusic.Api.Database;

/// <summary>
/// Fixed ids of the organization and bands seeded by the <c>AddOrganizationBandMembership</c> migration.
/// Later migrations (backfilling tenant columns and memberships) reference these values, so they must never change.
/// </summary>
public static class TenantSeed
{
    public static readonly Guid StavangerBrassBandOrganizationId = new("08a9fb01-84fc-4e10-a95c-d352a9ff7a6f");
    public static readonly Guid SbbBandId = new("fab2a057-9d8e-4cd6-9f06-f57e999d8f4b");
    public static readonly Guid SbbUngBandId = new("682fc5b7-dd9c-4c35-8ad7-b2b46d387e77");
}
