using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using SheetMusic.Api.Database.Entities;
using SheetMusic.Api.Parts;

namespace SheetMusic.Api.Database;

public class SheetMusicContext(DbContextOptions<SheetMusicContext> options) : IdentityDbContext<ApplicationUser, IdentityRole<Guid>, Guid>(options)
{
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

        modelBuilder.Entity<ApplicationUser>()
            .HasOne(u => u.Musician)
            .WithOne(m => m.ApplicationUser)
            .HasForeignKey<Musician>(m => m.ApplicationUserId);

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

        modelBuilder.Entity<Band>()
            .HasOne(b => b.Organization)
            .WithMany(o => o.Bands)
            .HasForeignKey(b => b.OrganizationId)
            .OnDelete(DeleteBehavior.Cascade);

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

        // Tenant ownership columns (#492). Nullable until #495; no navigations so API contracts stay unchanged.
        modelBuilder.Entity<SheetMusicSet>()
            .HasOne<Organization>()
            .WithMany()
            .HasForeignKey(s => s.OrganizationId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<MusicPart>()
            .HasOne<Organization>()
            .WithMany()
            .HasForeignKey(p => p.OrganizationId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<Category>()
            .HasOne<Organization>()
            .WithMany()
            .HasForeignKey(c => c.OrganizationId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<Project>()
            .HasOne<Band>()
            .WithMany()
            .HasForeignKey(p => p.BandId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<Musician>()
            .HasOne<Band>()
            .WithMany()
            .HasForeignKey(m => m.BandId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
