using FluentAssertions;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using SheetMusic.Api.Database;
using SheetMusic.Api.Database.Entities;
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

namespace SheetMusic.Api.Test.Audit;

/// <summary>The audit events of the part register, categories and projects (#684).</summary>
public class CatalogAuditTests(SheetMusicWebAppFactory factory) : IClassFixture<SheetMusicWebAppFactory>
{
    private static readonly Guid Sbb = TenantSeed.StavangerBrassBandOrganizationId;

    [Fact]
    public async Task PartChanges_ShouldRecordOneEventPerChange_AndRefusals()
    {
        var (user, client) = await CreateAdminAsync();

        var id = await CreateAsync(client, "parts", new { Name = NewName(), SortOrder = 1, Indexable = false });
        var other = await CreateAsync(client, "parts", new { Name = NewName(), SortOrder = 2, Indexable = false });
        var name = NewName();
        // The second of each pair changes nothing, so it records nothing.
        await client.PutAsJsonAsync($"parts/{id}", new { Name = name, SortOrder = 3, Indexable = false });
        await client.PutAsJsonAsync($"parts/{id}", new { Name = name, SortOrder = 3, Indexable = false });
        await client.PostAsync($"parts/{id}/aliases?alias=audit-alias", null);
        await client.PostAsync($"parts/{id}/aliases?alias=audit-alias", null);
        (await client.PostAsync($"parts/{other}/aliases?alias=audit-alias", null)).StatusCode.Should().Be(HttpStatusCode.Conflict);
        await client.DeleteAsync($"parts/{id}/aliases/audit-alias");
        var setId = await CreateSetAsync();
        await UsePartAsync(setId, other);
        (await client.DeleteAsync($"parts/{other}")).StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await client.DeleteAsync($"parts/{id}")).StatusCode.Should().Be(HttpStatusCode.NoContent);

        var events = await EventsByAsync(user);
        events.Select(e => (e.Action, e.TargetId, e.Outcome, e.ReasonCode)).Should().Equal(
            ("part.created", id, AuditOutcome.Succeeded, null),
            ("part.created", other, AuditOutcome.Succeeded, null),
            ("part.updated", id, AuditOutcome.Succeeded, null),
            ("part.alias.added", id, AuditOutcome.Succeeded, null),
            ("part.alias.added", other, AuditOutcome.Refused, "alias-in-use"),
            ("part.alias.removed", id, AuditOutcome.Succeeded, null),
            ("part.deleted", other, AuditOutcome.Refused, "part-in-use"),
            ("part.deleted", id, AuditOutcome.Succeeded, null));
        events.Should().OnlyContain(e => e.TargetType == "part" && e.OrganizationId == Sbb && e.BandId == null);
        await ShouldOnlyBeVisibleToSbbAsync(events);
    }

    [Fact]
    public async Task CategoryChanges_ShouldRecordOneEventPerChange_AndRefusals()
    {
        var (user, client) = await CreateAdminAsync();
        var setId = await CreateSetAsync();

        var id = await CreateAsync(client, "categories", new { Name = NewName() });
        var name = NewName();
        await client.PutAsJsonAsync($"categories/{id}", new { Name = name });
        await client.PutAsJsonAsync($"categories/{id}", new { Name = name });
        await client.PostAsJsonAsync($"sheetmusic/sets/{setId}/categories", new { CategoryIdentifier = id.ToString() });
        (await client.DeleteAsync($"categories/{id}")).StatusCode.Should().Be(HttpStatusCode.Conflict);
        await client.DeleteAsync($"sheetmusic/sets/{setId}/categories/{id}");
        (await client.DeleteAsync($"categories/{id}")).StatusCode.Should().Be(HttpStatusCode.NoContent);

        var events = await EventsByAsync(user);
        events.Select(e => (e.Action, e.TargetType, e.TargetId, e.Outcome, e.ReasonCode)).Should().Equal(
            ("category.created", "category", id, AuditOutcome.Succeeded, null),
            ("category.updated", "category", id, AuditOutcome.Succeeded, null),
            ("set.category.assigned", "set", setId, AuditOutcome.Succeeded, null),
            ("category.deleted", "category", id, AuditOutcome.Refused, "category-in-use"),
            ("set.category.removed", "set", setId, AuditOutcome.Succeeded, null),
            ("category.deleted", "category", id, AuditOutcome.Succeeded, null));
        events.Should().OnlyContain(e => e.OrganizationId == Sbb);
        await ShouldOnlyBeVisibleToSbbAsync(events);
    }

    [Fact]
    public async Task ProjectChanges_ShouldRecordOneEventPerChange_InTheProjectsBand()
    {
        var (user, client) = await CreateAdminAsync();
        client.DefaultRequestHeaders.Add("X-Band-Id", TenantSeed.SbbUngBandId.ToString());
        var setId = await CreateSetAsync();
        var project = new { Name = NewName(), StartDate = DateTimeOffset.UtcNow, EndDate = DateTimeOffset.UtcNow.AddDays(1) };

        var id = await CreateAsync(client, "projects", project);
        var renamed = new { Name = NewName(), project.StartDate, project.EndDate };
        await client.PutAsJsonAsync($"projects/{id}", renamed);
        await client.PutAsJsonAsync($"projects/{id}", renamed);
        var sets = new { SetIdentifiers = new[] { setId.ToString() } };
        await client.PostAsJsonAsync($"projects/{id}/sets", sets);
        await client.PostAsJsonAsync($"projects/{id}/sets", sets);
        await client.SendAsync(new HttpRequestMessage(HttpMethod.Delete, $"projects/{id}/sets/") { Content = JsonContent.Create(sets) });
        (await client.DeleteAsync($"projects/{id}")).StatusCode.Should().Be(HttpStatusCode.NoContent);

        var events = await EventsByAsync(user);
        events.Select(e => e.Action).Should().Equal(
            "project.created", "project.updated", "project.sets.assigned", "project.set.removed", "project.deleted");
        events.Should().OnlyContain(e => e.TargetType == "project" && e.TargetId == id && e.Outcome == AuditOutcome.Succeeded
            && e.OrganizationId == Sbb && e.BandId == TenantSeed.SbbUngBandId);
        await ShouldOnlyBeVisibleToSbbAsync(events);
    }

    [Fact]
    public async Task ZipImport_ShouldRecordTheAliasItCreates()
    {
        var (user, client) = await CreateAdminAsync();
        var partName = NewName();
        var partId = await CreateAsync(client, "parts", new { Name = partName, SortOrder = 1, Indexable = false });
        var setId = await CreateSetAsync();
        factory.ChatClientMock
            .Setup(c => c.GetResponseAsync(It.IsAny<IEnumerable<ChatMessage>>(), It.IsAny<ChatOptions?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ChatResponse(new ChatMessage(ChatRole.Assistant, JsonSerializer.Serialize(new { match = partName }))));
        var zip = new MemoryStream();
        using (var archive = new ZipArchive(zip, ZipArchiveMode.Create, leaveOpen: true))
        {
            await using var entry = archive.CreateEntry("Unknown spelling.pdf").Open();
            await entry.WriteAsync(TestPdf.Create(pageCount: 1));
        }
        zip.Position = 0;

        var response = await FileUploader.UploadOneFileAndGetResponseFromStream(zip, client, $"sheetmusic/sets/{setId}");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await EventsByAsync(user)).Where(e => e.Action == "part.alias.added").Should().ContainSingle()
            .Which.Should().BeEquivalentTo(new { TargetId = (Guid?)partId, OrganizationId = (Guid?)Sbb });
    }

    [Fact]
    public async Task IndexRebuild_ShouldRecordItsOutcome()
    {
        var (user, client) = await CreateAdminAsync();
        await CreateAsync(client, "parts", new { Name = NewName(), SortOrder = 1, Indexable = true });

        (await client.PostAsync("parts/index", null)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        factory.FakeIndexAdmin.UpdateFailure = new InvalidOperationException("Search unavailable");
        try
        {
            (await client.PostAsync("parts/index", null)).StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        }
        finally
        {
            factory.FakeIndexAdmin.UpdateFailure = null;
        }

        var events = (await EventsByAsync(user)).Where(e => e.Action == "part.index.rebuilt").ToList();
        events.Select(e => (e.Outcome, e.ReasonCode)).Should().Equal(
            (AuditOutcome.Succeeded, null),
            (AuditOutcome.Failed, "index-rebuild-failed"));
        events.Should().OnlyContain(e => e.TargetType == "organization" && e.TargetId == Sbb && e.OrganizationId == Sbb);
    }

    private static string NewName() => $"Audit {Guid.NewGuid():N}";

    private static async Task<Guid> CreateAsync(HttpClient client, string url, object body)
    {
        var response = await client.PostAsJsonAsync(url, body);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private async Task<(TestUser User, HttpClient Client)> CreateAdminAsync()
    {
        var testUser = new TestUser
        {
            Identifier = Guid.NewGuid(),
            Name = "Audit user",
            Email = $"audit-{Guid.NewGuid():N}@user.com",
            Password = "IntgTest123!"
        };
        var client = factory.CreateClientWithTestToken(testUser);

        using var scope = factory.Services.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        (await userManager.CreateAsync(testUser.AsApplicationUser(), testUser.Password)).Succeeded.Should().BeTrue();

        var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
        db.Memberships.Add(new Membership { Id = Guid.NewGuid(), UserId = testUser.Identifier, OrganizationId = Sbb, Role = Roles.Admin });
        await db.SaveChangesAsync();

        return (testUser, client);
    }

    private async Task<Guid> CreateSetAsync()
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
        var set = new SheetMusicSet(Random.Shared.Next(1000, int.MaxValue), NewName()) { OrganizationId = Sbb };
        db.SheetMusicSets.Add(set);
        await db.SaveChangesAsync();
        return set.Id;
    }

    private async Task UsePartAsync(Guid setId, Guid partId)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
        db.SheetMusicParts.Add(new SheetMusicPart { Id = Guid.NewGuid(), SetId = setId, MusicPartId = partId });
        await db.SaveChangesAsync();
    }

    private async Task<List<AuditEvent>> EventsByAsync(TestUser user)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
        return await db.AuditEvents.IgnoreQueryFilters()
            .Where(e => e.ActorUserId == user.Identifier)
            .OrderBy(e => e.OccurredAt)
            .ToListAsync();
    }

    private async Task ShouldOnlyBeVisibleToSbbAsync(List<AuditEvent> events)
    {
        using var scope = factory.Services.CreateScope();
        var options = scope.ServiceProvider.GetRequiredService<DbContextOptions<SheetMusicContext>>();
        var ids = events.Select(e => e.Id).ToList();

        await using var own = new SheetMusicContext(options, TestTenant.For(Sbb));
        await using var other = new SheetMusicContext(options, TestTenant.For(Guid.NewGuid()));

        (await own.AuditEvents.CountAsync(e => ids.Contains(e.Id))).Should().Be(events.Count);
        (await other.AuditEvents.CountAsync(e => ids.Contains(e.Id))).Should().Be(0);
    }
}
