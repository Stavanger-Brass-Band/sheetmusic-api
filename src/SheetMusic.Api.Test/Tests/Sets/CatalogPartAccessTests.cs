using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SheetMusic.Api.Database;
using SheetMusic.Api.Database.Entities;
using SheetMusic.Api.Parts;
using SheetMusic.Api.Sets.ViewModels;
using SheetMusic.Api.Test.Infrastructure;
using SheetMusic.Api.Test.Infrastructure.Authentication;
using SheetMusic.Api.Test.Utility;
using SheetMusic.Api.Users.Authorization;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Xunit;

namespace SheetMusic.Api.Test.Tests.Sets;

public class CatalogPartAccessTests
{
    [Fact]
    public async Task GetCatalogue_ShouldListAllSetsAndFilterParts_WhenUserIsMusikantOnly()
    {
        using var factory = new SheetMusicWebAppFactory();
        var corpus = await SeedCatalogueAsync(factory);
        var client = factory.CreateClientWithTestToken(TestUser.Musikant);

        var pagedSets = await client.GetFromJsonAsync<List<ApiSet>>("sheetmusic/sets?$top=2", JsonDefaults.Options);
        pagedSets!.Select(set => set.Id).Should().Equal(corpus.GroupSetId, corpus.HiddenSetId);
        var skippedSets = await client.GetFromJsonAsync<List<ApiSet>>("sheetmusic/sets?$skip=1&$top=1", JsonDefaults.Options);
        skippedSets!.Select(set => set.Id).Should().Equal(corpus.HiddenSetId);

        var expandedSets = await client.GetFromJsonAsync<List<ApiSet>>("sheetmusic/sets?$expand=parts", JsonDefaults.Options);
        expandedSets!.Select(set => set.Id).Should().BeEquivalentTo([
            corpus.GroupSetId,
            corpus.HiddenSetId,
            corpus.SecondGroupSetId,
            corpus.InactiveSetId,
            corpus.DirectSetId,
            corpus.PartiturSetId,
            corpus.AlwaysDisplaySetId
        ]);
        foreach (var restrictedSet in expandedSets!.Where(set => set.Id == corpus.HiddenSetId || set.Id == corpus.InactiveSetId))
        {
            restrictedSet.ZipDownloadUrl.Should().BeEmpty();
            restrictedSet.PartsUrl.Should().BeEmpty();
            restrictedSet.Parts.Should().NotBeNull().And.BeEmpty();
        }
        foreach (var accessibleSet in expandedSets!.Where(set => set.Id != corpus.HiddenSetId && set.Id != corpus.InactiveSetId))
        {
            accessibleSet.ZipDownloadUrl.Should().EndWith($"/sheetmusic/sets/{accessibleSet.Id}/zip");
            accessibleSet.PartsUrl.Should().EndWith($"/sheetmusic/sets/{accessibleSet.Id}/parts");
            accessibleSet.Parts.Should().NotBeNull().And.NotBeEmpty();
        }
        expandedSets!.Single(set => set.Id == corpus.PartiturSetId).Parts!.Select(part => part.MusicPartId)
            .Should().Equal(corpus.PartiturPartId);
        expandedSets!.Single(set => set.Id == corpus.AlwaysDisplaySetId).Parts!.Select(part => part.MusicPartId)
            .Should().Equal(corpus.AlwaysDisplayPartId);
        var expandedGroupSet = expandedSets!.Single(set => set.Id == corpus.GroupSetId);
        expandedGroupSet.Parts!.Select(part => part.MusicPartId).Should().BeEquivalentTo([
            corpus.GroupPartId,
            corpus.SecondGroupPartId,
            corpus.DirectPartId
        ]);

        var setWithParts = await client.GetFromJsonAsync<ApiSet>($"sheetmusic/sets/{corpus.GroupSetId}/parts", JsonDefaults.Options);
        setWithParts!.Parts!.Select(part => part.MusicPartId).Should().BeEquivalentTo([
            corpus.GroupPartId,
            corpus.SecondGroupPartId,
            corpus.DirectPartId
        ]);

        (await client.GetAsync($"sheetmusic/sets/{corpus.HiddenSetId}")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await client.GetAsync($"sheetmusic/sets/{corpus.GroupSetId}/parts/{corpus.OutOfGroupPartId}")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await client.GetAsync($"sheetmusic/sets/{corpus.HiddenSetId}/categories")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await client.PostAsJsonAsync("sheetmusic/agent/chat", new { SetName = corpus.HiddenSetTitle, Question = "Composer?" })).StatusCode
            .Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task GetCatalogue_ShouldReflectPartChangesOnNextRequest_WhenUserIsMusikantOnly()
    {
        using var factory = new SheetMusicWebAppFactory();
        var corpus = await SeedCatalogueAsync(factory);
        var client = factory.CreateClientWithTestToken(TestUser.Musikant);

        var initialSets = await client.GetFromJsonAsync<List<ApiSet>>("sheetmusic/sets?$expand=parts", JsonDefaults.Options);
        initialSets!.Select(set => set.Id).Should().BeEquivalentTo([
            corpus.GroupSetId,
            corpus.HiddenSetId,
            corpus.SecondGroupSetId,
            corpus.InactiveSetId,
            corpus.DirectSetId,
            corpus.PartiturSetId,
            corpus.AlwaysDisplaySetId
        ]);
        var initialDirectSet = initialSets!.Single(set => set.Id == corpus.DirectSetId);
        initialDirectSet.Parts!.Select(part => part.MusicPartId).Should().Equal(corpus.DirectPartId);
        initialDirectSet.ZipDownloadUrl.Should().EndWith($"/sheetmusic/sets/{corpus.DirectSetId}/zip");
        initialDirectSet.PartsUrl.Should().EndWith($"/sheetmusic/sets/{corpus.DirectSetId}/parts");
        var initialHiddenSet = initialSets!.Single(set => set.Id == corpus.HiddenSetId);
        initialHiddenSet.Parts.Should().NotBeNull().And.BeEmpty();
        initialHiddenSet.ZipDownloadUrl.Should().BeEmpty();
        initialHiddenSet.PartsUrl.Should().BeEmpty();

        using (var scope = factory.TestServices.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
            var assignedGroupPart = await db.MusicParts.SingleAsync(part => part.Id == corpus.AssignedGroupPartId);
            assignedGroupPart.InstrumentGroup = InstrumentGroup.Tuba;
            var directPart = await db.MusicParts.SingleAsync(part => part.Id == corpus.DirectPartId);
            directPart.Indexable = false;
            await db.SaveChangesAsync();
        }

        var changedSets = await client.GetFromJsonAsync<List<ApiSet>>("sheetmusic/sets?$expand=parts", JsonDefaults.Options);
        changedSets!.Select(set => set.Id).Should().BeEquivalentTo(initialSets!.Select(set => set.Id));
        var changedHiddenSet = changedSets!.Single(set => set.Id == corpus.HiddenSetId);
        changedHiddenSet.Parts!.Select(part => part.MusicPartId).Should().Equal(corpus.OutOfGroupPartId);
        changedHiddenSet.ZipDownloadUrl.Should().EndWith($"/sheetmusic/sets/{corpus.HiddenSetId}/zip");
        changedHiddenSet.PartsUrl.Should().EndWith($"/sheetmusic/sets/{corpus.HiddenSetId}/parts");
        var changedDirectSet = changedSets!.Single(set => set.Id == corpus.DirectSetId);
        changedDirectSet.Parts.Should().NotBeNull().And.BeEmpty();
        changedDirectSet.ZipDownloadUrl.Should().BeEmpty();
        changedDirectSet.PartsUrl.Should().BeEmpty();

        using (var scope = factory.TestServices.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
            var assignments = await db.Set<MusicianMusicPart>()
                .Where(assignment => assignment.Musician.ApplicationUserId == TestUser.Musikant.Identifier)
                .ToListAsync();
            db.RemoveRange(assignments);
            await db.SaveChangesAsync();
        }

        var setsWithoutAssignments = await client.GetFromJsonAsync<List<ApiSet>>("sheetmusic/sets?$expand=parts", JsonDefaults.Options);
        setsWithoutAssignments!.Select(set => set.Id).Should().BeEquivalentTo(initialSets!.Select(set => set.Id));
        foreach (var restrictedSet in setsWithoutAssignments!.Where(set => set.Id != corpus.PartiturSetId && set.Id != corpus.AlwaysDisplaySetId))
        {
            restrictedSet.ZipDownloadUrl.Should().BeEmpty();
            restrictedSet.PartsUrl.Should().BeEmpty();
            restrictedSet.Parts.Should().NotBeNull().And.BeEmpty();
        }
        setsWithoutAssignments!.Single(set => set.Id == corpus.PartiturSetId).Parts!.Select(part => part.MusicPartId)
            .Should().Equal(corpus.PartiturPartId);
        setsWithoutAssignments!.Single(set => set.Id == corpus.AlwaysDisplaySetId).Parts!.Select(part => part.MusicPartId)
            .Should().Equal(corpus.AlwaysDisplayPartId);
        (await client.GetAsync($"sheetmusic/sets/{corpus.HiddenSetId}")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task GetCatalogue_ShouldListMetadataWithoutRestrictedContent_WhenLinkedMusicianIsMissing()
    {
        using var factory = new SheetMusicWebAppFactory();
        var corpus = await SeedCatalogueAsync(factory);
        var client = factory.CreateClientWithTestToken(TestUser.Musikant);

        var setsWithMusician = await client.GetFromJsonAsync<List<ApiSet>>("sheetmusic/sets?$expand=parts", JsonDefaults.Options);
        setsWithMusician!.Select(set => set.Id).Should().BeEquivalentTo([
            corpus.GroupSetId,
            corpus.HiddenSetId,
            corpus.SecondGroupSetId,
            corpus.InactiveSetId,
            corpus.DirectSetId,
            corpus.PartiturSetId,
            corpus.AlwaysDisplaySetId
        ]);
        setsWithMusician!.Single(set => set.Id == corpus.GroupSetId).Parts.Should().NotBeNull().And.NotBeEmpty();

        using (var scope = factory.TestServices.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
            var musician = await db.Musicians.SingleAsync(item => item.ApplicationUserId == TestUser.Musikant.Identifier);
            db.Musicians.Remove(musician);
            await db.SaveChangesAsync();
            (await db.Musicians.AnyAsync(item => item.ApplicationUserId == TestUser.Musikant.Identifier)).Should().BeFalse();
        }

        var setsWithoutMusician = await client.GetFromJsonAsync<List<ApiSet>>("sheetmusic/sets?$expand=parts", JsonDefaults.Options);
        setsWithoutMusician!.Select(set => set.Id).Should().BeEquivalentTo(setsWithMusician!.Select(set => set.Id));
        foreach (var restrictedSet in setsWithoutMusician!.Where(set => set.Id != corpus.PartiturSetId && set.Id != corpus.AlwaysDisplaySetId))
        {
            restrictedSet.ZipDownloadUrl.Should().BeEmpty();
            restrictedSet.PartsUrl.Should().BeEmpty();
            restrictedSet.Parts.Should().NotBeNull().And.BeEmpty();
        }
        setsWithoutMusician!.Single(set => set.Id == corpus.PartiturSetId).Parts!.Select(part => part.MusicPartId)
            .Should().Equal(corpus.PartiturPartId);
        setsWithoutMusician!.Single(set => set.Id == corpus.AlwaysDisplaySetId).Parts!.Select(part => part.MusicPartId)
            .Should().Equal(corpus.AlwaysDisplayPartId);
        (await client.GetAsync($"sheetmusic/sets/{corpus.GroupSetId}")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task DownloadToken_ShouldRestrictIndividualPdfButAllowCompleteZip_WhenMusikantQualifiesForSet()
    {
        using var factory = new SheetMusicWebAppFactory();
        var corpus = await SeedCatalogueAsync(factory);
        var client = factory.CreateClientWithTestToken(TestUser.Musikant);

        var tokenResponse = await client.GetAsync($"sheetmusic/sets/{corpus.GroupSetId}/zip/token");
        tokenResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var token = (await tokenResponse.Content.ReadAsStringAsync()).Trim('"');
        var anonymousClient = factory.CreateClient();

        (await anonymousClient.GetAsync($"sheetmusic/sets/{corpus.GroupSetId}/parts/{corpus.OutOfGroupPartId}/pdf?downloadToken={token}"))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var zipResponse = await anonymousClient.GetAsync($"sheetmusic/sets/{corpus.GroupSetId}/zip?downloadToken={token}");
        zipResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        await using var zipContent = new MemoryStream(await zipResponse.Content.ReadAsByteArrayAsync());
        using var archive = new ZipArchive(zipContent, ZipArchiveMode.Read);
        archive.Entries.Select(entry => entry.Name).Should().BeEquivalentTo(
            corpus.GroupSetPartNames.Select(name => $"{name}.pdf"));
    }

    [Fact]
    public async Task GetCatalogue_ShouldNotFilter_WhenUserAlsoHasFullAccessRole()
    {
        using var factory = new SheetMusicWebAppFactory();
        var corpus = await SeedCatalogueAsync(factory);
        var client = factory.CreateClientWithTestToken(TestUser.Testesen);

        var sets = await client.GetFromJsonAsync<List<ApiSet>>("sheetmusic/sets?$expand=parts", JsonDefaults.Options);

        sets!.Select(set => set.Id).Should().Contain([corpus.HiddenSetId, corpus.InactiveSetId]);
        sets!.Single(set => set.Id == corpus.GroupSetId).Parts!.Select(part => part.MusicPartId)
            .Should().Contain(corpus.OutOfGroupPartId);
    }

    [Fact]
    public async Task GetCatalogue_ShouldExposeOnlyPartiturToEveryAuthenticatedUser_WhenUserIsNotMusikant()
    {
        using var factory = new SheetMusicWebAppFactory();
        var corpus = await SeedCatalogueAsync(factory);
        var client = factory.CreateClientWithTestToken(TestUser.Prosjektleder);

        var sets = await client.GetFromJsonAsync<List<ApiSet>>("sheetmusic/sets?$expand=parts", JsonDefaults.Options);
        var set = sets!.Single(item => item.Id == corpus.PartiturSetId);
        set.Parts!.Select(part => part.MusicPartId).Should().Equal(corpus.PartiturPartId);
        var alwaysDisplaySet = sets!.Single(item => item.Id == corpus.AlwaysDisplaySetId);
        alwaysDisplaySet.Parts!.Select(part => part.MusicPartId).Should().Equal(corpus.AlwaysDisplayPartId);

        (await client.GetAsync($"sheetmusic/sets/{corpus.PartiturSetId}/parts/{corpus.PartiturPartId}")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.GetAsync($"sheetmusic/sets/{corpus.AlwaysDisplaySetId}/parts/{corpus.AlwaysDisplayPartId}")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.GetAsync($"sheetmusic/sets/{corpus.PartiturSetId}/parts/{corpus.OutOfGroupPartId}")).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var alwaysDisplayTokenResponse = await client.GetAsync($"sheetmusic/sets/{corpus.AlwaysDisplaySetId}/zip/token");
        alwaysDisplayTokenResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var alwaysDisplayToken = (await alwaysDisplayTokenResponse.Content.ReadAsStringAsync()).Trim('"');
        var anonymousClient = factory.CreateClient();
        (await anonymousClient.GetAsync($"sheetmusic/sets/{corpus.AlwaysDisplaySetId}/parts/{corpus.AlwaysDisplayPartId}/pdf?downloadToken={alwaysDisplayToken}"))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        var tokenResponse = await client.GetAsync($"sheetmusic/sets/{corpus.PartiturSetId}/zip/token");
        tokenResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var token = (await tokenResponse.Content.ReadAsStringAsync()).Trim('"');
        var zipResponse = await anonymousClient.GetAsync($"sheetmusic/sets/{corpus.PartiturSetId}/zip?downloadToken={token}");
        zipResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        await using var zipContent = new MemoryStream(await zipResponse.Content.ReadAsByteArrayAsync());
        using var archive = new ZipArchive(zipContent, ZipArchiveMode.Read);
        archive.Entries.Select(entry => entry.Name).Should().BeEquivalentTo("Partitur.pdf", $"{corpus.OutOfGroupPartName}.pdf");

        using (var scope = factory.TestServices.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
            db.RemoveRange(db.Set<MusicianMusicPart>().Where(assignment => assignment.Musician.ApplicationUserId == TestUser.Musikant.Identifier));
            await db.SaveChangesAsync();
        }

        var musikantClient = factory.CreateClientWithTestToken(TestUser.Musikant);
        var musikantParts = await musikantClient.GetFromJsonAsync<ApiSet>($"sheetmusic/sets/{corpus.PartiturSetId}/parts", JsonDefaults.Options);
        musikantParts!.Parts!.Select(part => part.MusicPartId).Should().Equal(corpus.PartiturPartId);
    }

    [Theory]
    [InlineData(TestUserKind.Prosjektleder)]
    [InlineData(TestUserKind.Musikant)]
    public async Task GetCatalogue_ShouldTreatPartAsScoreByIsScoreFlag_NotByName(TestUserKind userKind)
    {
        using var factory = new SheetMusicWebAppFactory();
        _ = factory.CreateClient();

        var renamedScore = new MusicPart { Id = Guid.NewGuid(), Name = $"Dirigent {Guid.NewGuid():N}", SortOrder = 1, IsScore = true };
        var namedPartitur = new MusicPart { Id = Guid.NewGuid(), Name = "Partitur", SortOrder = 1, IsScore = false };
        var scoreSet = Set(1101, "Renamed score set");
        var namedPartiturSet = Set(1102, "Partitur by name only set");

        using (var scope = factory.TestServices.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
            await db.MusicParts.AddRangeAsync(renamedScore, namedPartitur);
            await db.SheetMusicSets.AddRangeAsync(scoreSet, namedPartiturSet);
            await db.SheetMusicParts.AddRangeAsync(SetPart(scoreSet, renamedScore), SetPart(namedPartiturSet, namedPartitur));
            await db.SaveChangesAsync();
        }

        var client = factory.CreateClientWithTestToken(userKind == TestUserKind.Musikant ? TestUser.Musikant : TestUser.Prosjektleder);

        var sets = await client.GetFromJsonAsync<List<ApiSet>>("sheetmusic/sets?$expand=parts", JsonDefaults.Options);
        sets!.Single(set => set.Id == scoreSet.Id).Parts!.Select(part => part.MusicPartId).Should().Equal(renamedScore.Id);
        sets!.Where(set => set.Id == namedPartiturSet.Id).SelectMany(set => set.Parts ?? []).Should().BeEmpty();

        (await client.GetAsync($"sheetmusic/sets/{scoreSet.Id}/parts/{renamedScore.Id}")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.GetAsync($"sheetmusic/sets/{namedPartiturSet.Id}/parts/{namedPartitur.Id}")).StatusCode.Should().NotBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task GetCatalogue_ShouldHideSetsOnlyOnOtherBandsProjects_WhenMusikantBelongsToOneBand()
    {
        using var factory = new SheetMusicWebAppFactory();
        _ = factory.CreateClient();
        var cornet = Part("Cornet", InstrumentGroup.Kornett, indexable: false);
        var sbbSet = Set(1201, "SBB set");
        var ungOnlySet = Set(1202, "SBB Ung only set");

        using (var scope = factory.TestServices.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
            var sbbProject = Project("SBB active", DateTime.UtcNow.AddDays(-1), DateTime.UtcNow.AddDays(1), TenantSeed.SbbBandId);
            var ungProject = Project("Ung active", DateTime.UtcNow.AddDays(-1), DateTime.UtcNow.AddDays(1), TenantSeed.SbbUngBandId);
            db.Memberships.Add(Membership(TestUser.Musikant, TenantSeed.SbbBandId, Roles.Musikant));
            db.MusicParts.Add(cornet);
            db.SheetMusicSets.AddRange(sbbSet, ungOnlySet);
            db.Projects.AddRange(sbbProject, ungProject);
            db.SheetMusicParts.AddRange(SetPart(sbbSet, cornet), SetPart(ungOnlySet, cornet));
            db.ProjectSheetMusicSets.AddRange(Connection(sbbProject, sbbSet), Connection(ungProject, ungOnlySet));
            db.Set<MusicianMusicPart>().Add(Assignment(TestUser.Musikant.Identifier, cornet.Id));
            await db.SaveChangesAsync();
        }

        var client = factory.CreateClientWithTestToken(TestUser.Musikant);

        var sets = await client.GetFromJsonAsync<List<ApiSet>>("sheetmusic/sets?$expand=parts", JsonDefaults.Options);
        sets!.Single(set => set.Id == sbbSet.Id).Parts!.Select(part => part.MusicPartId).Should().Equal(cornet.Id);
        sets!.Single(set => set.Id == ungOnlySet.Id).Parts.Should().NotBeNull().And.BeEmpty();
        (await client.GetAsync($"sheetmusic/sets/{sbbSet.Id}")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.GetAsync($"sheetmusic/sets/{ungOnlySet.Id}")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task GetCatalogue_ShouldResolvePartsPerBand_WhenMusicianPlaysDifferentPartsInTwoBands()
    {
        using var factory = new SheetMusicWebAppFactory();
        _ = factory.CreateClient();
        var cornet = Part("Cornet", InstrumentGroup.Kornett, indexable: false);
        var horn = Part("Horn", InstrumentGroup.HornOgFlygelhorn, indexable: false);
        var tuba = Part("Tuba", InstrumentGroup.Tuba, indexable: false);
        var sbbSet = Set(1301, "SBB only set");
        var ungSet = Set(1302, "SBB Ung only set");
        var sharedSet = Set(1303, "Shared set");

        using (var scope = factory.TestServices.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
            var sbbProject = Project("SBB active", DateTime.UtcNow.AddDays(-1), DateTime.UtcNow.AddDays(1), TenantSeed.SbbBandId);
            var ungProject = Project("Ung active", DateTime.UtcNow.AddDays(-1), DateTime.UtcNow.AddDays(1), TenantSeed.SbbUngBandId);
            var ungMusician = new Musician
            {
                Id = Guid.NewGuid(),
                Name = "Ung musician",
                BandId = TenantSeed.SbbUngBandId,
                ApplicationUserId = TestUser.Musikant.Identifier
            };
            db.Memberships.AddRange(
                Membership(TestUser.Musikant, TenantSeed.SbbBandId, Roles.Musikant),
                Membership(TestUser.Musikant, TenantSeed.SbbUngBandId, Roles.Musikant));
            db.MusicParts.AddRange(cornet, horn, tuba);
            db.SheetMusicSets.AddRange(sbbSet, ungSet, sharedSet);
            db.Projects.AddRange(sbbProject, ungProject);
            db.Musicians.Add(ungMusician);
            foreach (var set in new[] { sbbSet, ungSet, sharedSet })
                db.SheetMusicParts.AddRange(SetPart(set, cornet), SetPart(set, horn), SetPart(set, tuba));
            db.ProjectSheetMusicSets.AddRange(
                Connection(sbbProject, sbbSet),
                Connection(ungProject, ungSet),
                Connection(sbbProject, sharedSet),
                Connection(ungProject, sharedSet));
            db.Set<MusicianMusicPart>().AddRange(
                Assignment(TestUser.Musikant.Identifier, cornet.Id),
                Assignment(ungMusician.Id, horn.Id));
            await db.SaveChangesAsync();
        }

        var client = factory.CreateClientWithTestToken(TestUser.Musikant);

        var sets = await client.GetFromJsonAsync<List<ApiSet>>("sheetmusic/sets?$expand=parts", JsonDefaults.Options);
        PartIds(sets!, sbbSet).Should().BeEquivalentTo([cornet.Id]);
        PartIds(sets!, ungSet).Should().BeEquivalentTo([horn.Id]);
        PartIds(sets!, sharedSet).Should().BeEquivalentTo([cornet.Id, horn.Id]);

        static IEnumerable<Guid> PartIds(IEnumerable<ApiSet> sets, SheetMusicSet set) =>
            sets.Single(item => item.Id == set.Id).Parts!.Select(part => part.MusicPartId);
    }

    [Fact]
    public async Task GetCatalogue_ShouldNotExposeOtherOrganizationsArchive_WhenUserHasOrganizationWideRole()
    {
        using var factory = new SheetMusicWebAppFactory();
        _ = factory.CreateClient();
        var otherOrganization = new Organization
        {
            Id = Guid.NewGuid(),
            Name = "Other band",
            ShortName = "OB",
            Slug = "other-band"
        };
        var ownSet = Set(1401, "Own organization set");
        var otherSet = Set(1402, "Other organization set");
        otherSet.OrganizationId = otherOrganization.Id;
        var otherScore = new MusicPart { Id = Guid.NewGuid(), Name = $"Score {Guid.NewGuid():N}", SortOrder = 1, IsScore = true };
        var ownPart = Part("Cornet", InstrumentGroup.Kornett, indexable: false);

        using (var scope = factory.TestServices.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
            db.Organizations.Add(otherOrganization);
            db.MusicParts.AddRange(otherScore, ownPart);
            db.SheetMusicSets.AddRange(ownSet, otherSet);
            db.SheetMusicParts.AddRange(SetPart(ownSet, ownPart), SetPart(otherSet, otherScore), SetPart(otherSet, ownPart));
            await db.SaveChangesAsync();
        }

        foreach (var user in new[] { TestUser.Arkivleser, TestUser.Noteansvarlig, TestUser.Administrator })
        {
            var client = factory.CreateClientWithTestToken(user);

            var sets = await client.GetFromJsonAsync<List<ApiSet>>("sheetmusic/sets?$expand=parts", JsonDefaults.Options);
            sets!.Single(set => set.Id == ownSet.Id).Parts!.Select(part => part.MusicPartId).Should().Equal(ownPart.Id);
            sets!.Single(set => set.Id == otherSet.Id).Parts.Should().NotBeNull().And.BeEmpty();
            (await client.GetAsync($"sheetmusic/sets/{ownSet.Id}")).StatusCode.Should().Be(HttpStatusCode.OK);
            (await client.GetAsync($"sheetmusic/sets/{otherSet.Id}")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
            (await client.GetAsync($"sheetmusic/sets/{otherSet.Id}/parts/{otherScore.Id}")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        }
    }

    public enum TestUserKind
    {
        Prosjektleder,
        Musikant
    }

    private static async Task<CatalogueCorpus> SeedCatalogueAsync(SheetMusicWebAppFactory factory)
    {
        _ = factory.CreateClient();

        var assignedGroupPart = Part("Assigned cornet", InstrumentGroup.Kornett, indexable: false);
        var groupPart = Part("Other cornet", InstrumentGroup.Kornett, indexable: false);
        var assignedSecondGroupPart = Part("Assigned horn", InstrumentGroup.HornOgFlygelhorn, indexable: false);
        var secondGroupPart = Part("Other horn", InstrumentGroup.HornOgFlygelhorn, indexable: false);
        var outOfGroupPart = Part("Tuba", InstrumentGroup.Tuba, indexable: true);
        var directPart = Part("Direct null group", null, indexable: true);
        var nonIndexableDirectPart = Part("Non-indexable direct", null, indexable: false);
        var unassignedNullPart = Part("Unassigned null group", null, indexable: true);
        var partitur = new MusicPart { Id = Guid.NewGuid(), Name = "Partitur", SortOrder = 1, Indexable = false, IsScore = true };
        var alwaysDisplayPart = new MusicPart { Id = Guid.NewGuid(), Name = "Alle stemmer", SortOrder = 1, Indexable = false, AlwaysDisplay = true };

        var groupSet = Set(1001, "Visible grouped set");
        var hiddenSet = Set(1002, "Hidden set");
        var secondGroupSet = Set(1003, "Second visible grouped set");
        var inactiveSet = Set(1004, "Inactive grouped set");
        var directSet = Set(1005, "Visible direct set");
        var partiturSet = Set(1006, "Always visible Partitur set");
        var alwaysDisplaySet = Set(1007, "Always visible Alle stemmer set");
        var activeProject = Project("Active", DateTime.UtcNow.AddDays(-1), DateTime.UtcNow.AddDays(1));
        var inactiveProject = Project("Inactive", DateTime.UtcNow.AddDays(-3), DateTime.UtcNow.AddDays(-2));

        using var scope = factory.TestServices.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
        await db.MusicParts.AddRangeAsync(
            assignedGroupPart,
            groupPart,
            assignedSecondGroupPart,
            secondGroupPart,
            outOfGroupPart,
            directPart,
            nonIndexableDirectPart,
            unassignedNullPart,
            partitur,
            alwaysDisplayPart);
        await db.SheetMusicSets.AddRangeAsync(groupSet, hiddenSet, secondGroupSet, inactiveSet, directSet, partiturSet, alwaysDisplaySet);
        await db.Projects.AddRangeAsync(activeProject, inactiveProject);
        await db.SheetMusicParts.AddRangeAsync(
            SetPart(groupSet, groupPart),
            SetPart(groupSet, secondGroupPart),
            SetPart(groupSet, outOfGroupPart),
            SetPart(groupSet, directPart),
            SetPart(groupSet, nonIndexableDirectPart),
            SetPart(groupSet, unassignedNullPart),
            SetPart(hiddenSet, outOfGroupPart),
            SetPart(secondGroupSet, groupPart),
            SetPart(inactiveSet, groupPart),
            SetPart(directSet, directPart),
            SetPart(partiturSet, partitur),
            SetPart(partiturSet, outOfGroupPart),
            SetPart(alwaysDisplaySet, alwaysDisplayPart));
        await db.ProjectSheetMusicSets.AddRangeAsync(
            Connection(activeProject, groupSet),
            Connection(activeProject, hiddenSet),
            Connection(activeProject, secondGroupSet),
            Connection(inactiveProject, inactiveSet),
            Connection(activeProject, directSet));
        await db.Set<MusicianMusicPart>().AddRangeAsync(
            Assignment(TestUser.Musikant.Identifier, assignedGroupPart.Id),
            Assignment(TestUser.Musikant.Identifier, assignedSecondGroupPart.Id),
            Assignment(TestUser.Musikant.Identifier, directPart.Id),
            Assignment(TestUser.Musikant.Identifier, nonIndexableDirectPart.Id));
        await db.SaveChangesAsync();

        return new CatalogueCorpus(
            groupSet.Id,
            hiddenSet.Id,
            hiddenSet.Title,
            secondGroupSet.Id,
            inactiveSet.Id,
            directSet.Id,
            assignedGroupPart.Id,
            groupPart.Id,
            secondGroupPart.Id,
            outOfGroupPart.Id,
            directPart.Id,
            partiturSet.Id,
            partitur.Id,
            alwaysDisplaySet.Id,
            alwaysDisplayPart.Id,
            outOfGroupPart.Name,
            [groupPart.Name, secondGroupPart.Name, outOfGroupPart.Name, directPart.Name, nonIndexableDirectPart.Name, unassignedNullPart.Name]);
    }

    private static MusicPart Part(string name, InstrumentGroup? group, bool indexable) => new()
    {
        Id = Guid.NewGuid(),
        Name = $"{name} {Guid.NewGuid():N}",
        InstrumentGroup = group,
        Indexable = indexable
    };

    private static SheetMusicSet Set(int archiveNumber, string title) => new(archiveNumber, $"{title} {Guid.NewGuid():N}")
    {
        OrganizationId = TenantSeed.StavangerBrassBandOrganizationId
    };

    private static Project Project(string name, DateTime startDate, DateTime endDate, Guid? bandId = null) => new()
    {
        Id = Guid.NewGuid(),
        Name = $"{name} {Guid.NewGuid():N}",
        StartDate = startDate,
        EndDate = endDate,
        BandId = bandId ?? TenantSeed.SbbBandId
    };

    private static SheetMusicPart SetPart(SheetMusicSet set, MusicPart part) => new()
    {
        Id = Guid.NewGuid(),
        SetId = set.Id,
        MusicPartId = part.Id
    };

    private static ProjectSheetMusicSet Connection(Project project, SheetMusicSet set) => new()
    {
        Id = Guid.NewGuid(),
        ProjectId = project.Id,
        SheetMusicSetId = set.Id
    };

    private static Membership Membership(TestUser user, Guid bandId, string role) => new()
    {
        Id = Guid.NewGuid(),
        UserId = user.Identifier,
        OrganizationId = TenantSeed.StavangerBrassBandOrganizationId,
        BandId = bandId,
        Role = role
    };

    private static MusicianMusicPart Assignment(Guid musicianId, Guid partId) => new()
    {
        Id = Guid.NewGuid(),
        MusicianId = musicianId,
        MusicPartId = partId
    };

    private sealed record CatalogueCorpus(
        Guid GroupSetId,
        Guid HiddenSetId,
        string HiddenSetTitle,
        Guid SecondGroupSetId,
        Guid InactiveSetId,
        Guid DirectSetId,
        Guid AssignedGroupPartId,
        Guid GroupPartId,
        Guid SecondGroupPartId,
        Guid OutOfGroupPartId,
        Guid DirectPartId,
        Guid PartiturSetId,
        Guid PartiturPartId,
        Guid AlwaysDisplaySetId,
        Guid AlwaysDisplayPartId,
        string OutOfGroupPartName,
        IReadOnlyList<string> GroupSetPartNames);
}
