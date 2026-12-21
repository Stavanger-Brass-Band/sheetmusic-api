using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using SheetMusic.Api.Database.Entities;
using SheetMusic.Api.Users.Authorization;

namespace SheetMusic.Api.Database;

public static class DatabaseSeeder
{
    public static async Task SeedDevelopmentDataAsync(IServiceProvider services)
    {
        var db = services.GetRequiredService<SheetMusicContext>();

        await SeedRolesAsync(services);
        await SeedAdminUserAsync(services);
        await SeedPartsAsync(db);
        await SeedSetsAsync(db);
        await SeedCategoriesAsync(db);
    }

    private static async Task SeedRolesAsync(IServiceProvider services)
    {
        var roleManager = services.GetRequiredService<RoleManager<IdentityRole<Guid>>>();

        foreach (var roleName in Roles.All.Append(Roles.PlatformAdmin))
        {
            if (!await roleManager.RoleExistsAsync(roleName))
            {
                await roleManager.CreateAsync(new IdentityRole<Guid> { Name = roleName });
            }
        }
    }

    private static async Task SeedAdminUserAsync(IServiceProvider services)
    {
        var userManager = services.GetRequiredService<UserManager<ApplicationUser>>();
        var db = services.GetRequiredService<SheetMusicContext>();

        var adminUser = await userManager.FindByEmailAsync("admin@localhost");
        if (adminUser is null)
        {
            adminUser = new ApplicationUser
            {
                UserName = "admin@localhost",
                Email = "admin@localhost",
                DisplayName = "Dev Admin",
                Inactive = false,
                EmailConfirmed = true
            };

            await userManager.CreateAsync(adminUser, "Admin123!");
            db.Memberships.Add(RoleMembershipMapping.CreateMembership(adminUser.Id, RoleMembershipMapping.GetScope(Roles.Admin)));
            await userManager.AddToRoleAsync(adminUser, Roles.Admin);

            db.Musicians.Add(new Musician
            {
                Id = Guid.NewGuid(),
                Name = "Dev Admin",
                ApplicationUserId = adminUser.Id,
                BandId = TenantSeed.SbbBandId
            });
            await db.SaveChangesAsync();
        }
    }

    private static async Task SeedPartsAsync(SheetMusicContext db)
    {
        // Seeding runs without a tenant; IgnoreQueryFilters is allowlisted here (#498, see SheetMusicContext).
        if (await db.MusicParts.IgnoreQueryFilters().AnyAsync())
            return;

        var parts = new[]
        {
            new MusicPart { Id = Guid.NewGuid(), Name = "Soprano Cornet", SortOrder = 1, Indexable = true },
            new MusicPart { Id = Guid.NewGuid(), Name = "Solo Cornet", SortOrder = 2, Indexable = true },
            new MusicPart { Id = Guid.NewGuid(), Name = "Repiano Cornet", SortOrder = 3, Indexable = true },
            new MusicPart { Id = Guid.NewGuid(), Name = "2nd Cornet", SortOrder = 4, Indexable = true },
            new MusicPart { Id = Guid.NewGuid(), Name = "3rd Cornet", SortOrder = 5, Indexable = true },
            new MusicPart { Id = Guid.NewGuid(), Name = "Flugel Horn", SortOrder = 6, Indexable = true },
            new MusicPart { Id = Guid.NewGuid(), Name = "Solo Horn", SortOrder = 7, Indexable = true },
            new MusicPart { Id = Guid.NewGuid(), Name = "1st Horn", SortOrder = 8, Indexable = true },
            new MusicPart { Id = Guid.NewGuid(), Name = "2nd Horn", SortOrder = 9, Indexable = true },
            new MusicPart { Id = Guid.NewGuid(), Name = "1st Baritone", SortOrder = 10, Indexable = true },
            new MusicPart { Id = Guid.NewGuid(), Name = "2nd Baritone", SortOrder = 11, Indexable = true },
            new MusicPart { Id = Guid.NewGuid(), Name = "1st Trombone", SortOrder = 12, Indexable = true },
            new MusicPart { Id = Guid.NewGuid(), Name = "2nd Trombone", SortOrder = 13, Indexable = true },
            new MusicPart { Id = Guid.NewGuid(), Name = "Bass Trombone", SortOrder = 14, Indexable = true },
            new MusicPart { Id = Guid.NewGuid(), Name = "Euphonium", SortOrder = 15, Indexable = true },
            new MusicPart { Id = Guid.NewGuid(), Name = "Eb Bass", SortOrder = 16, Indexable = true },
            new MusicPart { Id = Guid.NewGuid(), Name = "Bb Bass", SortOrder = 17, Indexable = true },
            new MusicPart { Id = Guid.NewGuid(), Name = "Percussion", SortOrder = 18, Indexable = true },
            new MusicPart { Id = Guid.NewGuid(), Name = "Conductor", SortOrder = 19, Indexable = true },
        };

        foreach (var part in parts)
            part.OrganizationId = TenantSeed.StavangerBrassBandOrganizationId;

        db.MusicParts.AddRange(parts);
        await db.SaveChangesAsync();
    }

    private static async Task SeedSetsAsync(SheetMusicContext db)
    {
        // Seeding runs without a tenant; IgnoreQueryFilters is allowlisted here (#498, see SheetMusicContext).
        if (await db.SheetMusicSets.IgnoreQueryFilters().AnyAsync())
            return;

        var parts = await db.MusicParts.IgnoreQueryFilters().ToListAsync();

        var sets = new[]
        {
            new SheetMusicSet(1, "Doyen March") { Composer = "Thomas Olsen", Arranger = null },
            new SheetMusicSet(2, "Blaze Away") { Composer = "Abe Holzmann", Arranger = "W. Rimmer" },
            new SheetMusicSet(3, "Hymne") { Composer = "Edvard Grieg", Arranger = "J. Hanssen" },
        };

        foreach (var set in sets)
            set.OrganizationId = TenantSeed.StavangerBrassBandOrganizationId;

        db.SheetMusicSets.AddRange(sets);
        await db.SaveChangesAsync();

        // Link a few parts to the first set
        var soloCornet = parts.First(p => p.Name == "Solo Cornet");
        var euphonium = parts.First(p => p.Name == "Euphonium");
        var conductor = parts.First(p => p.Name == "Conductor");

        db.SheetMusicParts.AddRange(
            new SheetMusicPart { Id = Guid.NewGuid(), SetId = sets[0].Id, MusicPartId = soloCornet.Id },
            new SheetMusicPart { Id = Guid.NewGuid(), SetId = sets[0].Id, MusicPartId = euphonium.Id },
            new SheetMusicPart { Id = Guid.NewGuid(), SetId = sets[0].Id, MusicPartId = conductor.Id }
        );

        await db.SaveChangesAsync();
    }

    private static async Task SeedCategoriesAsync(SheetMusicContext db)
    {
        // Seeding runs without a tenant; IgnoreQueryFilters is allowlisted here (#498, see SheetMusicContext).
        if (await db.Categories.IgnoreQueryFilters().AnyAsync())
            return;

        var categories = new[]
        {
            new Category { Id = Guid.NewGuid(), Name = "March" },
            new Category { Id = Guid.NewGuid(), Name = "Hymn" },
            new Category { Id = Guid.NewGuid(), Name = "Concert" },
            new Category { Id = Guid.NewGuid(), Name = "Christmas" },
            new Category { Id = Guid.NewGuid(), Name = "Test Piece" },
        };

        foreach (var category in categories)
            category.OrganizationId = TenantSeed.StavangerBrassBandOrganizationId;

        db.Categories.AddRange(categories);
        await db.SaveChangesAsync();
    }
}
