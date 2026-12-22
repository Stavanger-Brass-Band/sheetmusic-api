using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using SheetMusic.Api.Database.Entities;
using SheetMusic.Api.Parts;
using SheetMusic.Api.Users.Authorization;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SheetMusic.Api.Database;

/// <summary>
/// The application database context.
/// </summary>
/// <remarks>
/// <para>
/// <b>Tenant isolation (#498).</b> Global query filters restrict every archive query to the organizations in the
/// request's <see cref="ITenantContext"/>: <see cref="SheetMusicSet"/>, <see cref="MusicPart"/> and
/// <see cref="Category"/> and <see cref="AuditEvent"/> by <c>OrganizationId</c>, <see cref="Project"/> and
/// <see cref="Musician"/> by their band's organization, and the join/child entities through their parents. An id from another organization is simply not
/// found (404). Membership is the security boundary; band-level narrowing is done by handlers, not by the filter.
/// Identity, roles, memberships, organizations, bands and refresh tokens are not filtered.
/// </para>
/// <para>
/// A context without a tenant (anonymous request, background job, seeding, a context created by hand) reaches
/// <b>no</b> organization: the filter fails closed. Code that legitimately needs data across organizations must
/// call <c>IgnoreQueryFilters()</c>, and is only allowed to on these paths (enforced by
/// <c>IgnoreQueryFiltersGuardTests</c> in SheetMusic.Api.Test):
/// <list type="bullet">
/// <item>Identity/auth (<see cref="AuthResolver"/>, token endpoints): reads only unfiltered entities, no bypass needed today.</item>
/// <item>Platform admin (#505): <c>DeleteOrganization</c> (#589) counts the archive of an organization the admin is
/// not a member of, to refuse deleting one that isn't empty.</item>
/// <item>Platform admin (#637): <c>StoredPartFiles</c> lists every organization's parts to check their files, and
/// removes those whose file is empty or not a PDF.</item>
/// <item>Platform admin (#691, <c>GetPlatformAuditEvents</c>): reads the audit events without an organization,
/// those of platform-admin actions and refusals on platform endpoints, never other organization activity.</item>
/// <item>Last-Admin guard (#602, <c>OrganizationAdmins.EnsureNotLastAdminAsync</c>): checks whether the organization
/// holds anything, possibly outside the caller's tenant (hard delete). No rows are returned; it only decides a
/// generic 409.</item>
/// <item>Hard delete of a user (#634, #651, <c>DeleteUser</c>): deletes that user's musicians and their part
/// assignments in every organization. No rows are returned.</item>
/// <item>Part deletion (#679, <c>DeletePart</c>): after resolving the part within the tenant, checks for set and
/// musician links anywhere, since deleting cascades to them. No rows are returned; it only decides a generic 409.</item>
/// <item>Anonymous organization profile by slug (#518, <c>GetPublicOrganizationProfile</c>): a dedicated read of
/// <see cref="Organization"/>, which is not filtered, returning only the public profile of active organizations; no bypass needed.</item>
/// <item>Seeding/migrations: <see cref="DatabaseSeeder"/>. Migrations run no entity queries.</item>
/// <item>Background jobs: <c>NoteBlobCopyJob</c> (#510), and <c>AuditRetentionPurge</c> (#687), which deletes
/// expired audit events of every organization without returning them.</item>
/// </list>
/// Adding a new path means updating this list and the allowlist in the guard test. Test code may bypass the filters
/// to assert on rows a tenant can't see; the guard only scans SheetMusic.Api.
/// </para>
/// <para>
/// The anonymous download endpoints (<c>GetSinglePartFile</c>, <c>GetPartsForSetAzZip</c>) don't bypass the filters:
/// they load the tenant of the user the download token was issued to, so a token only reaches that user's organizations.
/// </para>
/// </remarks>
public class SheetMusicContext(DbContextOptions<SheetMusicContext> options, ITenantContext? tenantContext = null)
    : IdentityDbContext<ApplicationUser, IdentityRole<Guid>, Guid>(options)
{
    /// <summary>
    /// The organizations the current tenant can reach. Read by the query filters on every query (EF parameterizes
    /// context members), so it reflects the scoped tenant context at query time - including when
    /// <see cref="AuthResolver"/> fills the tenant after this context was created.
    /// </summary>
    private List<Guid> TenantOrganizationIds => tenantContext?.OrganizationIds.ToList() ?? [];

    public DbSet<SheetMusicSet> SheetMusicSets { get; set; } = null!;
    public DbSet<Category> Categories { get; set; } = null!;
    public DbSet<SheetMusicCategory> SheetMusicCategories { get; set; } = null!;
    public DbSet<SheetMusicPart> SheetMusicParts { get; set; } = null!;
    public DbSet<MusicPart> MusicParts { get; set; } = null!;
    public DbSet<MusicPartAlias> MusicPartAliases { get; set; } = null!;
    public DbSet<Musician> Musicians { get; set; } = null!;
    public DbSet<Project> Projects { get; set; } = null!;
    public DbSet<ProjectSheetMusicSet> ProjectSheetMusicSets { get; set; } = null!;
    public DbSet<RefreshToken> RefreshTokens { get; set; } = null!;
    public DbSet<Organization> Organizations { get; set; } = null!;
    public DbSet<Band> Bands { get; set; } = null!;
    public DbSet<Membership> Memberships { get; set; } = null!;
    public DbSet<AuditEvent> AuditEvents { get; set; } = null!;

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        EnsureAuditEventsAreOnlyAdded();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        EnsureAuditEventsAreOnlyAdded();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    // The audit log is append-only (#601). Bulk and raw SQL bypass this; AuditEventAppendOnlyGuardTests guards those,
    // and only allows the retention purge (#687).
    private void EnsureAuditEventsAreOnlyAdded()
    {
        if (ChangeTracker.Entries<AuditEvent>().Any(e => e.State is EntityState.Modified or EntityState.Deleted))
            throw new InvalidOperationException("Audit events cannot be updated or deleted.");
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.Entity<SheetMusicCategory>()
            .HasOne(e => e.SheetMusicSet)
            .WithMany(e => e.Categories)
            .HasForeignKey(e => e.SheetMusicSetId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<SheetMusicPart>().Property(part => part.Source).HasDefaultValue("Human");
        modelBuilder.Entity<SheetMusicCategory>().Property(category => category.Source).HasDefaultValue("Human");

        // One Musician per band (#495): the same user can play different parts in two bands.
        modelBuilder.Entity<ApplicationUser>()
            .HasMany(u => u.Musicians)
            .WithOne(m => m.ApplicationUser)
            .HasForeignKey(m => m.ApplicationUserId);

        modelBuilder.Entity<ApplicationUser>()
            .Property(user => user.ProfilePictureVersion)
            .IsConcurrencyToken();

        modelBuilder.Entity<RefreshToken>()
            .HasIndex(rt => rt.Token)
            .IsUnique();

        // Optimistic concurrency guard used by RefreshAccessToken.Handler: two concurrent requests
        // redeeming the same refresh token both load it with RevokedAt == null, but only the first
        // SaveChangesAsync succeeds - the second sees a stale original value and throws
        // DbUpdateConcurrencyException, so a token can never be revoked/rotated more than once.
        modelBuilder.Entity<RefreshToken>()
            .Property(rt => rt.RevokedAt)
            .IsConcurrencyToken();

        modelBuilder.Entity<Organization>(organization =>
        {
            organization.Property(o => o.Slug).HasMaxLength(100);
            organization.HasIndex(o => o.Slug).IsUnique();
        });

        modelBuilder.Entity<Band>(band =>
        {
            band.Property(b => b.Name).HasMaxLength(Band.NameMaxLength);
            band.HasOne(b => b.Organization)
                .WithMany(o => o.Bands)
                .HasForeignKey(b => b.OrganizationId)
                .OnDelete(DeleteBehavior.Cascade);
            band.HasIndex(b => new { b.OrganizationId, b.Name }).IsUnique();
        });

        modelBuilder.Entity<Membership>(membership =>
        {
            // Matches AspNetRoles.Name so role names can be copied over unchanged.
            membership.Property(m => m.Role).HasMaxLength(256);

            membership.HasOne(m => m.User)
                .WithMany()
                .HasForeignKey(m => m.UserId)
                .OnDelete(DeleteBehavior.Cascade);

            membership.HasOne(m => m.Organization)
                .WithMany(o => o.Memberships)
                .HasForeignKey(m => m.OrganizationId)
                .OnDelete(DeleteBehavior.Cascade);

            // Composite FK (BandId, OrganizationId) -> Band (Id, OrganizationId), backed by the alternate key
            // AK_Bands_Id_OrganizationId: a band membership can only point at a band in the same organization.
            // SQL Server skips the check when BandId is NULL (organization-wide role).
            // Restrict avoids a second cascade path (Organization -> Band -> Membership) that SQL Server rejects.
            membership.HasOne(m => m.Band)
                .WithMany(b => b.Memberships)
                .HasForeignKey(m => new { m.BandId, m.OrganizationId })
                .HasPrincipalKey(b => new { b.Id, b.OrganizationId })
                .OnDelete(DeleteBehavior.Restrict);

            // HasFilter(null) removes EF's default "[BandId] IS NOT NULL" filter, so SQL Server treats NULL
            // BandIds as equal and an organization role (BandId = null) cannot be duplicated.
            membership.HasIndex(m => new { m.UserId, m.OrganizationId, m.BandId, m.Role })
                .IsUnique()
                .HasFilter(null);
        });

        // Tenant ownership columns (#492, required since #495); no navigations so API contracts stay unchanged.
        // Restrict: deleting an organization or band must never cascade into the archive.
        // Name columns get a max length so they can be index keys; the unique indexes on nullable columns
        // (Categories.Name, Musicians.ApplicationUserId) keep EF's automatic IS NOT NULL filter on purpose.
        modelBuilder.Entity<SheetMusicSet>(set =>
        {
            set.HasOne<Organization>()
                .WithMany()
                .HasForeignKey(s => s.OrganizationId)
                .OnDelete(DeleteBehavior.Restrict);
            set.HasIndex(s => new { s.OrganizationId, s.ArchiveNumber }).IsUnique();
        });

        modelBuilder.Entity<MusicPart>(part =>
        {
            part.Property(p => p.Name).HasMaxLength(MusicPart.NameMaxLength);
            part.HasOne<Organization>()
                .WithMany()
                .HasForeignKey(p => p.OrganizationId)
                .OnDelete(DeleteBehavior.Restrict);
            part.HasIndex(p => new { p.OrganizationId, p.Name }).IsUnique();
        });

        modelBuilder.Entity<Category>(category =>
        {
            category.Property(c => c.Name).HasMaxLength(Category.NameMaxLength);
            category.HasOne<Organization>()
                .WithMany()
                .HasForeignKey(c => c.OrganizationId)
                .OnDelete(DeleteBehavior.Restrict);
            category.HasIndex(c => new { c.OrganizationId, c.Name }).IsUnique();
        });

        modelBuilder.Entity<Project>()
            .HasOne<Band>()
            .WithMany()
            .HasForeignKey(p => p.BandId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<Musician>(musician =>
        {
            musician.HasOne<Band>()
                .WithMany()
                .HasForeignKey(m => m.BandId)
                .OnDelete(DeleteBehavior.Restrict);
            musician.HasIndex(m => new { m.BandId, m.ApplicationUserId }).IsUnique();
        });

        // Audit log (#683). No relationships: events must survive the deletion of what they describe and never block it.
        modelBuilder.Entity<AuditEvent>(auditEvent =>
        {
            auditEvent.Property(e => e.ActorKind).HasConversion<string>().HasMaxLength(20);
            auditEvent.Property(e => e.Outcome).HasConversion<string>().HasMaxLength(20);
            auditEvent.Property(e => e.Action).HasMaxLength(AuditEvent.ActionMaxLength);
            auditEvent.Property(e => e.TargetType).HasMaxLength(AuditEvent.TargetTypeMaxLength);
            auditEvent.Property(e => e.ReasonCode).HasMaxLength(AuditEvent.ReasonCodeMaxLength);
            auditEvent.Property(e => e.RoleName).HasMaxLength(AuditEvent.RoleNameMaxLength);
            auditEvent.Property(e => e.RouteIds).HasMaxLength(AuditEvent.RouteIdsMaxLength);
            auditEvent.Property(e => e.TraceId).HasMaxLength(AuditEvent.TraceIdMaxLength);
            auditEvent.HasIndex(e => new { e.OrganizationId, e.OccurredAt });
            auditEvent.HasIndex(e => e.OccurredAt);
        });

        ConfigureTenantQueryFilters(modelBuilder);
    }

    /// <summary>
    /// Tenant query filters (#498), see the class remarks. Children check every required parent so a row is
    /// never returned with a parent that the filter hides (EF warning 10622).
    /// </summary>
    private void ConfigureTenantQueryFilters(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<SheetMusicSet>().HasQueryFilter(s => TenantOrganizationIds.Contains(s.OrganizationId));
        modelBuilder.Entity<MusicPart>().HasQueryFilter(p => TenantOrganizationIds.Contains(p.OrganizationId));
        modelBuilder.Entity<Category>().HasQueryFilter(c => TenantOrganizationIds.Contains(c.OrganizationId));

        // Platform- and account-level events (no organization) are invisible through the filter.
        modelBuilder.Entity<AuditEvent>().HasQueryFilter(e =>
            e.OrganizationId != null && TenantOrganizationIds.Contains(e.OrganizationId.Value));

        // Projects and musicians belong to a band; Band itself is unfiltered.
        modelBuilder.Entity<Project>().HasQueryFilter(p =>
            Bands.Any(b => b.Id == p.BandId && TenantOrganizationIds.Contains(b.OrganizationId)));
        modelBuilder.Entity<Musician>().HasQueryFilter(m =>
            Bands.Any(b => b.Id == m.BandId && TenantOrganizationIds.Contains(b.OrganizationId)));

        modelBuilder.Entity<SheetMusicPart>().HasQueryFilter(sp =>
            TenantOrganizationIds.Contains(sp.Set.OrganizationId) && TenantOrganizationIds.Contains(sp.Part.OrganizationId));
        modelBuilder.Entity<SheetMusicCategory>().HasQueryFilter(sc =>
            TenantOrganizationIds.Contains(sc.SheetMusicSet.OrganizationId) && TenantOrganizationIds.Contains(sc.Category.OrganizationId));
        modelBuilder.Entity<MusicPartAlias>().HasQueryFilter(a => TenantOrganizationIds.Contains(a.MusicPart.OrganizationId));
        modelBuilder.Entity<ProjectSheetMusicSet>().HasQueryFilter(ps =>
            TenantOrganizationIds.Contains(ps.Set.OrganizationId)
            && Bands.Any(b => b.Id == ps.Project.BandId && TenantOrganizationIds.Contains(b.OrganizationId)));
        modelBuilder.Entity<MusicianMusicPart>().HasQueryFilter(mp =>
            TenantOrganizationIds.Contains(mp.MusicPart.OrganizationId)
            && Bands.Any(b => b.Id == mp.Musician.BandId && TenantOrganizationIds.Contains(b.OrganizationId)));
    }
}
