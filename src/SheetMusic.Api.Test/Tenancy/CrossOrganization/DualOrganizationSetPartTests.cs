using FluentAssertions;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using SheetMusic.Api.BlobStorage;
using SheetMusic.Api.Database;
using SheetMusic.Api.Database.Entities;
using SheetMusic.Api.Sets;
using SheetMusic.Api.Sets.Services;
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
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace SheetMusic.Api.Test.Tenancy.CrossOrganization;

/// <summary>
/// A user who is Admin in both organizations sees both catalogs, so the query filters don't keep parts apart: a set may
/// only be given parts of its own organization (#677). Each shared name's other part is inserted first and has the lower
/// id, so a lookup that isn't scoped to the set's organization picks it.
/// </summary>
public class DualOrganizationSetPartTests(CrossOrganizationFixture fixture) : IClassFixture<CrossOrganizationFixture>
{
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task AddPartOnSet_ByNameOrAlias_ShouldUseTheSetsOrganization(bool setInOrgA, bool byAlias)
    {
        var (own, other) = Worlds(setInOrgA);
        var client = await CreateDualAdminClientAsync();
        var set = await AddSetAsync(own);
        var identifier = Unique("Cornet");
        var (ownPart, _) = await AddCollidingPartsAsync(own, other, identifier, byAlias);

        var response = await UploadAsync(client, $"sheetmusic/sets/{set}/parts/{identifier}/content", TestPdf.Create());

        response.IsSuccessStatusCode.Should().BeTrue(await response.Content.ReadAsStringAsync());
        (await PartsOnSetAsync(set)).Should().Equal(ownPart);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ZipUpload_ShouldMatchNamesAliasesAndAiCandidatesInTheSetsOrganization(bool setInOrgA)
    {
        var (own, other) = Worlds(setInOrgA);
        var client = await CreateDualAdminClientAsync();
        var set = await AddSetAsync(own);
        var (byName, byAlias, byAi, aiName) = (Unique("Name"), Unique("Alias"), Unique("Ai"), Unique("file"));
        var (namePart, _) = await AddCollidingPartsAsync(own, other, byName, false);
        var (aliasPart, _) = await AddCollidingPartsAsync(own, other, byAlias, true);
        var (aiPart, _) = await AddCollidingPartsAsync(own, other, byAi, false);
        var candidates = SetupAiMatch(aiName, byAi);

        using var zip = new MemoryStream();
        using (var archive = new ZipArchive(zip, ZipArchiveMode.Create, true))
        {
            foreach (var name in new[] { byName, byAlias, aiName })
            {
                using var entry = archive.CreateEntry($"{name}.pdf").Open();
                entry.Write(TestPdf.Create());
            }
        }

        var response = await UploadAsync(client, $"sheetmusic/sets/{set}", zip.ToArray());

        response.IsSuccessStatusCode.Should().BeTrue(await response.Content.ReadAsStringAsync());
        candidates.Should().BeEquivalentTo(await PartNamesAsync(own));
        (await PartsOnSetAsync(set)).Should().BeEquivalentTo([namePart, aliasPart, aiPart]);
        (await PartsWithAliasAsync(aiName)).Should().Equal(aiPart);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PdfImport_ShouldMatchNamesAliasesAndAiCandidatesInTheSetsOrganization(bool setInOrgA)
    {
        var (own, other) = Worlds(setInOrgA);
        var client = await CreateDualAdminClientAsync();
        var set = await AddSetAsync(own);
        // The splitter upper-cases header text.
        var (byName, byAlias, byAi, aiName) = (Unique("NAME"), Unique("ALIAS"), Unique("AI"), Unique("HEADER").ToUpperInvariant());
        var (namePart, _) = await AddCollidingPartsAsync(own, other, byName, false);
        var (aliasPart, _) = await AddCollidingPartsAsync(own, other, byAlias, true);
        var (aiPart, _) = await AddCollidingPartsAsync(own, other, byAi, false);
        var candidates = SetupAiMatch(aiName, byAi);
        fixture.Factory.PageHeaderRecognizerMock.Setup(recognizer => recognizer.RecognizeAsync(It.IsAny<ReadOnlyMemory<byte>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([new PdfPageHeader(1, byName, 1), new PdfPageHeader(2, byAlias, 1), new PdfPageHeader(3, aiName, 1)]);

        var response = await UploadAsync(client, $"sheetmusic/sets/{set}/parts/pdf", TestPdf.Create(pageCount: 3));

        response.StatusCode.Should().Be(HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync());
        candidates.Should().BeEquivalentTo(await PartNamesAsync(own));
        (await PartsOnSetAsync(set)).Should().BeEquivalentTo([namePart, aliasPart, aiPart]);
        (await PartsWithAliasAsync(aiName)).Should().Equal(aiPart);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OtherOrganizationsPartId_ShouldBeNotFoundAndWriteNothing(bool setInOrgA)
    {
        var (own, other) = Worlds(setInOrgA);
        var client = await CreateDualAdminClientAsync();
        var set = await AddSetAsync(own);
        await LinkAsync(set, own.PartId);
        var emptySet = await AddSetAsync(own);
        fixture.Factory.BlobMock.Invocations.Clear();

        var add = await UploadAsync(client, $"sheetmusic/sets/{emptySet}/parts/{other.PartId}/content", TestPdf.Create());
        var change = await client.PutAsJsonAsync($"sheetmusic/sets/{set}/parts/{own.PartId}", new { PartIdentifier = other.PartId.ToString() });

        add.StatusCode.Should().Be(HttpStatusCode.NotFound);
        change.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await PartsOnSetAsync(emptySet)).Should().BeEmpty();
        (await PartsOnSetAsync(set)).Should().Equal(own.PartId);
        fixture.Factory.BlobMock.Invocations.Should().BeEmpty();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ChangePartOnSet_ByReplacementName_ShouldUseTheSetsOrganization(bool setInOrgA)
    {
        var (own, other) = Worlds(setInOrgA);
        var client = await CreateDualAdminClientAsync();
        var set = await AddSetAsync(own);
        await LinkAsync(set, own.PartId);
        var name = Unique("Replacement");
        var (ownPart, _) = await AddCollidingPartsAsync(own, other, name, false);

        var response = await client.PutAsJsonAsync($"sheetmusic/sets/{set}/parts/{own.PartId}", new { PartIdentifier = name });

        response.IsSuccessStatusCode.Should().BeTrue(await response.Content.ReadAsStringAsync());
        (await PartsOnSetAsync(set)).Should().Equal(ownPart);
    }

    [Fact]
    public async Task ExistingCrossOrganizationLink_ShouldStillBeViewableAndRemovableByPartId()
    {
        var client = await CreateDualAdminClientAsync();
        var set = await AddSetAsync(fixture.OrgA);
        await LinkAsync(set, fixture.OrgB.PartId);

        var view = await client.GetAsync($"sheetmusic/sets/{set}/parts/{fixture.OrgB.PartId}");
        var remove = await client.DeleteAsync($"sheetmusic/sets/{set}/parts/{fixture.OrgB.PartId}");

        view.IsSuccessStatusCode.Should().BeTrue(await view.Content.ReadAsStringAsync());
        remove.IsSuccessStatusCode.Should().BeTrue(await remove.Content.ReadAsStringAsync());
        (await PartsOnSetAsync(set)).Should().BeEmpty();
    }

    [Fact]
    public async Task ExistingCrossOrganizationLink_ShouldBeRepairableByChangingToTheSetsOrganizationsPart()
    {
        var client = await CreateDualAdminClientAsync();
        var set = await AddSetAsync(fixture.OrgA);
        var (wrong, replacement) = (fixture.OrgB.PartId, fixture.OrgA.PartId);
        await LinkAsync(set, wrong);
        fixture.Factory.BlobMock.Invocations.Clear();

        var response = await client.PutAsJsonAsync($"sheetmusic/sets/{set}/parts/{wrong}", new { PartIdentifier = replacement.ToString() });

        response.IsSuccessStatusCode.Should().BeTrue(await response.Content.ReadAsStringAsync());
        (await PartsOnSetAsync(set)).Should().Equal(replacement);
        // The file moves within the set's organization, although the wrong part belongs to the other one.
        var org = fixture.OrgA.OrganizationId;
        BlobPaths(nameof(IBlobClient.GetMusicPartContentStreamAsync)).Should().Equal($"{org}/{set}/{wrong}.pdf");
        BlobPaths(nameof(IBlobClient.AddMusicPartContentAsync)).Should().Equal($"{org}/{set}/{replacement}.pdf");
        BlobPaths(nameof(IBlobClient.DeletePartContentAsync)).Should().Equal($"{org}/{set}/{wrong}.pdf");
    }

    private IEnumerable<string> BlobPaths(string method) => fixture.Factory.BlobMock.Invocations
        .Where(invocation => invocation.Method.Name == method)
        .Select(invocation => invocation.Arguments.OfType<PartRelatedToSet>().Single().BlobPath);

    private (OrganizationWorld Own, OrganizationWorld Other) Worlds(bool setInOrgA) =>
        setInOrgA ? (fixture.OrgA, fixture.OrgB) : (fixture.OrgB, fixture.OrgA);

    private static string Unique(string prefix) => $"{prefix}-{Guid.NewGuid().ToString("N")[..8]}";

    private async Task<HttpClient> CreateDualAdminClientAsync()
    {
        var user = new TestUser
        {
            Identifier = Guid.NewGuid(),
            Name = "Admin in both organizations",
            Email = $"dual-{Guid.NewGuid():N}@isolation.test",
            Password = "IntgTest123!"
        };
        using var scope = fixture.Factory.Services.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        (await userManager.CreateAsync(user.AsApplicationUser(), user.Password)).Succeeded.Should().BeTrue();
        var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
        foreach (var world in new[] { fixture.OrgA, fixture.OrgB })
            db.Memberships.Add(new Membership { Id = Guid.NewGuid(), UserId = user.Identifier, OrganizationId = world.OrganizationId, Role = Roles.Admin });
        await db.SaveChangesAsync();

        var client = fixture.CreateClient(user);
        client.DefaultRequestHeaders.Add("x-api-version", "2.0");
        return client;
    }

    private async Task<T> WithDbAsync<T>(Func<SheetMusicContext, Task<T>> action)
    {
        // A tenant in both organizations: rows of either, including links across them, are visible.
        using var scope = fixture.Factory.Services.CreateScope();
        await using var db = new SheetMusicContext(scope.ServiceProvider.GetRequiredService<DbContextOptions<SheetMusicContext>>(),
            TestTenant.For(fixture.OrgA.OrganizationId, fixture.OrgB.OrganizationId));
        return await action(db);
    }

    private Task<Guid> AddSetAsync(OrganizationWorld world) => WithDbAsync(async db =>
    {
        var set = new SheetMusicSet(Random.Shared.Next(500_000, 900_000), Unique("Set")) { Id = Guid.NewGuid(), OrganizationId = world.OrganizationId };
        db.SheetMusicSets.Add(set);
        await db.SaveChangesAsync();
        return set.Id;
    });

    private Task<int> LinkAsync(Guid setId, Guid partId) => WithDbAsync(db =>
    {
        db.SheetMusicParts.Add(new SheetMusicPart { Id = Guid.NewGuid(), SetId = setId, MusicPartId = partId });
        return db.SaveChangesAsync();
    });

    /// <summary>
    /// Both organizations get a part answering to <paramref name="identifier"/>. With <paramref name="ownByAlias"/> it is
    /// only an alias of the own part, while it is the other part's name, which an unscoped lookup prefers.
    /// </summary>
    private Task<(Guid Own, Guid Other)> AddCollidingPartsAsync(OrganizationWorld own, OrganizationWorld other, string identifier, bool ownByAlias) =>
        WithDbAsync(async db =>
        {
            var middle = Guid.NewGuid().ToString()[9..23];
            var otherPart = new MusicPart { Id = Guid.Parse($"10000000-{middle}-100000000000"), Name = identifier, OrganizationId = other.OrganizationId, Aliases = [] };
            db.MusicParts.Add(otherPart);
            await db.SaveChangesAsync();

            var ownPart = new MusicPart
            {
                Id = Guid.Parse($"e0000000-{middle}-e00000000000"),
                Name = ownByAlias ? Unique("Own") : identifier,
                OrganizationId = own.OrganizationId,
                Aliases = ownByAlias ? [new MusicPartAlias { Id = Guid.NewGuid(), Alias = identifier, Enabled = true }] : []
            };
            db.MusicParts.Add(ownPart);
            await db.SaveChangesAsync();
            return (ownPart.Id, otherPart.Id);
        });

    private Task<List<Guid>> PartsOnSetAsync(Guid setId) => WithDbAsync(db =>
        db.SheetMusicParts.Where(part => part.SetId == setId).Select(part => part.MusicPartId).ToListAsync());

    private Task<List<string>> PartNamesAsync(OrganizationWorld world) => WithDbAsync(db =>
        db.MusicParts.Where(part => part.OrganizationId == world.OrganizationId).Select(part => part.Name).ToListAsync());

    private Task<List<Guid>> PartsWithAliasAsync(string alias) => WithDbAsync(db =>
        db.MusicPartAliases.Where(a => a.Alias == alias).Select(a => a.MusicPartId).ToListAsync());

    /// <summary>Makes the model answer <paramref name="match"/> for this file, and returns the candidate names it was sent.</summary>
    private List<string> SetupAiMatch(string fileName, string match)
    {
        var candidates = new List<string>();
        Mock.Get(fixture.Factory.Services.GetRequiredService<IChatClient>())
            .Setup(client => client.GetResponseAsync(
                It.Is<IEnumerable<ChatMessage>>(messages => messages.Any(message => message.Text.Contains(fileName))),
                It.IsAny<ChatOptions?>(),
                It.IsAny<CancellationToken>()))
            .Callback<IEnumerable<ChatMessage>, ChatOptions?, CancellationToken>((messages, _, _) =>
            {
                const string label = "Candidates: ";
                var line = messages.Single().Text.Split('\n').Single(l => l.TrimStart().StartsWith(label, StringComparison.Ordinal));
                candidates.AddRange(JsonSerializer.Deserialize<string[]>(line.Trim()[label.Length..])!);
            })
            .ReturnsAsync(new ChatResponse(new ChatMessage(ChatRole.Assistant, JsonSerializer.Serialize(new { match }))));
        return candidates;
    }

    private static Task<HttpResponseMessage> UploadAsync(HttpClient client, string url, byte[] content) =>
        FileUploader.UploadOneFileAndGetResponseFromStream(new MemoryStream(content), client, url);
}
