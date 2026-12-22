using Azure;
using FluentAssertions;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SheetMusic.Api.Database;
using SheetMusic.Api.Database.Entities;
using SheetMusic.Api.Errors;
using SheetMusic.Api.Parts;
using SheetMusic.Api.Parts.ViewModels;
using SheetMusic.Api.Test.Infrastructure;
using SheetMusic.Api.Test.Infrastructure.Authentication;
using SheetMusic.Api.Test.Infrastructure.TestCollections;
using SheetMusic.Api.Test.Utility;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using Xunit;

namespace SheetMusic.Api.Test.Parts;

[Collection(Collections.Part)]
public class PartTests(SheetMusicWebAppFactory factory) : IClassFixture<SheetMusicWebAppFactory>
{
    [Fact]
    public async Task CreatePart_ShouldBeForbidden_WhenMusikant()
    {
        var client = factory.CreateClientWithTestToken(TestUser.Testesen);

        var response = await client.PostAsJsonAsync($"parts", new { Name = "Test", SortOrder = 1, Indexable = false });
        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task CreatePart_ShouldReturn401_WhenUnauthenticated()
    {
        var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync($"parts", new { Name = "Test", SortOrder = 1, Indexable = false });
        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task CreatePart_ShouldReturnBadRequest_WhenNameMissing()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);

        var response = await adminClient.PostAsJsonAsync("parts", new { Name = "", SortOrder = 1, Indexable = false });
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task CreatePart_ShouldBeSuccessfull_WhenAdmin()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        await new PartDataBuilder(adminClient).ProvisionSinglePartAsync();
    }

    [Fact]
    public async Task GetPart_ShouldBeSuccessfull_WhenAdmin()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var part = await new PartDataBuilder(adminClient).ProvisionSinglePartAsync();

        var response = await adminClient.GetAsync($"parts/{part.Name}");
        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task GetPart_ShouldReturn401_WhenUnauthenticated()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var part = await new PartDataBuilder(adminClient).ProvisionSinglePartAsync();

        var client = factory.CreateClient();
        var response = await client.GetAsync($"parts/{part.Name}");
        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task GetPart_ShouldReturnPart_WhenFoundByAlias()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var part = await new PartDataBuilder(adminClient).ProvisionSinglePartAsync();

        await adminClient.PostAsJsonAsync($"parts/{part.Id}/aliases?alias=the-alias", new { });

        var response = await adminClient.GetAsync("parts/the-alias");
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var result = await response.Content.ReadFromJsonAsync<ApiPart>(JsonDefaults.Options);
        result!.Id.Should().Be(part.Id);
    }

    [Fact]
    public async Task UpdatePart_ShouldBeSuccessfull_WhenAdmin()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var partBuilder = new PartDataBuilder(adminClient);
        var part = await partBuilder.ProvisionSinglePartAsync();

        var input = partBuilder.GetPartInput(part.Name);

        if (input is null)
            throw new Exception("Input model not found for newly created entity");

        input.Name = "changed";

        var response = await adminClient.PutAsJsonAsync($"parts/{part.Id}", input);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Part_ShouldRoundTripInstrumentGroupAndAlwaysDisplay_WhenCreatedAndUpdated()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var createResponse = await adminClient.PostAsJsonAsync("parts", new
        {
            Name = $"instrument-group-{Guid.NewGuid():N}",
            SortOrder = 1,
            Indexable = true,
            AlwaysDisplay = true,
            InstrumentGroup = "Horn og flygelhorn"
        });
        createResponse.StatusCode.Should().Be(HttpStatusCode.OK);

        var responseBody = await createResponse.Content.ReadAsStringAsync();
        responseBody.Should().Contain("\"instrumentGroup\":\"Horn og flygelhorn\"");
        var created = JsonSerializer.Deserialize<ApiPart>(responseBody, JsonDefaults.Options);
        created.Should().NotBeNull();
        created!.InstrumentGroup.Should().Be(InstrumentGroup.HornOgFlygelhorn);
        created.AlwaysDisplay.Should().BeTrue();

        var updateResponse = await adminClient.PutAsJsonAsync($"parts/{created.Id}", new
        {
            created.Name,
            created.SortOrder,
            created.Indexable,
            AlwaysDisplay = false,
            InstrumentGroup = "Euphonium og baryton"
        });
        updateResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var updateResponseBody = await updateResponse.Content.ReadAsStringAsync();
        updateResponseBody.Should().Contain("\"instrumentGroup\":\"Euphonium og baryton\"");

        var getResponse = await adminClient.GetAsync($"parts/{created.Id}");
        var updated = await getResponse.Content.ReadFromJsonAsync<ApiPart>(JsonDefaults.Options);
        updated!.InstrumentGroup.Should().Be(InstrumentGroup.EuphoniumOgBaryton);
        updated.AlwaysDisplay.Should().BeFalse();
    }

    [Fact]
    public async Task Part_ShouldReturnNullInstrumentGroup_WhenNoGroupIsProvided()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var response = await adminClient.PostAsJsonAsync("parts", new
        {
            Name = $"unclassified-part-{Guid.NewGuid():N}",
            SortOrder = 1,
            Indexable = true
        });
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var part = await response.Content.ReadFromJsonAsync<ApiPart>(JsonDefaults.Options);
        part.Should().NotBeNull();
        part!.InstrumentGroup.Should().BeNull();
    }

    [Fact]
    public async Task UpdatePart_ShouldPreserveAlwaysDisplay_WhenFieldIsOmitted()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var createResponse = await adminClient.PostAsJsonAsync("parts", new
        {
            Name = $"always-display-{Guid.NewGuid():N}",
            SortOrder = 1,
            Indexable = true,
            AlwaysDisplay = true
        });
        var created = await createResponse.Content.ReadFromJsonAsync<ApiPart>(JsonDefaults.Options);

        var updateResponse = await adminClient.PutAsJsonAsync($"parts/{created!.Id}", new
        {
            created.Name,
            created.SortOrder,
            created.Indexable,
            created.InstrumentGroup
        });
        updateResponse.StatusCode.Should().Be(HttpStatusCode.OK);

        var updated = await updateResponse.Content.ReadFromJsonAsync<ApiPart>(JsonDefaults.Options);
        updated!.AlwaysDisplay.Should().BeTrue();
    }

    [Fact]
    public async Task Part_ShouldRoundTripIsScore_AndPreserveItWhenOmittedOnUpdate()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var createResponse = await adminClient.PostAsJsonAsync("parts", new
        {
            Name = $"score-{Guid.NewGuid():N}",
            SortOrder = 1,
            Indexable = false,
            IsScore = true
        });
        createResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var createdBody = await createResponse.Content.ReadAsStringAsync();
        createdBody.Should().Contain("\"isScore\":true");
        var created = JsonSerializer.Deserialize<ApiPart>(createdBody, JsonDefaults.Options);

        var renameResponse = await adminClient.PutAsJsonAsync($"parts/{created!.Id}", new
        {
            Name = $"renamed-score-{Guid.NewGuid():N}",
            created.SortOrder,
            created.Indexable
        });
        renameResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        (await renameResponse.Content.ReadFromJsonAsync<ApiPart>(JsonDefaults.Options))!.IsScore.Should().BeTrue();

        var clearResponse = await adminClient.PutAsJsonAsync($"parts/{created.Id}", new
        {
            created.Name,
            created.SortOrder,
            created.Indexable,
            IsScore = false
        });
        clearResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        (await clearResponse.Content.ReadFromJsonAsync<ApiPart>(JsonDefaults.Options))!.IsScore.Should().BeFalse();
    }

    [Fact]
    public async Task UpdatePart_ShouldClearInstrumentGroup_WhenNoGroupIsProvided()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var createResponse = await adminClient.PostAsJsonAsync("parts", new
        {
            Name = $"clear-instrument-group-{Guid.NewGuid():N}",
            SortOrder = 1,
            Indexable = true,
            InstrumentGroup = "Tuba"
        });
        var created = await createResponse.Content.ReadFromJsonAsync<ApiPart>(JsonDefaults.Options);

        var updateResponse = await adminClient.PutAsJsonAsync($"parts/{created!.Id}", new
        {
            created.Name,
            created.SortOrder,
            created.Indexable,
            InstrumentGroup = (string?)null
        });
        updateResponse.StatusCode.Should().Be(HttpStatusCode.OK);

        var updated = await updateResponse.Content.ReadFromJsonAsync<ApiPart>(JsonDefaults.Options);
        updated!.InstrumentGroup.Should().BeNull();
    }

    [Fact]
    public async Task CreatePart_ShouldReturnBadRequest_WhenInstrumentGroupIsUnsupported()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);

        var response = await adminClient.PostAsJsonAsync("parts", new
        {
            Name = $"invalid-instrument-group-{Guid.NewGuid():N}",
            SortOrder = 1,
            Indexable = true,
            InstrumentGroup = "Ukjent"
        });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task UpdatePart_ShouldReturnBadRequest_WhenInstrumentGroupIsUnsupported()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var part = await new PartDataBuilder(adminClient).ProvisionSinglePartAsync();

        var response = await adminClient.PutAsJsonAsync($"parts/{part.Id}", new
        {
            part.Name,
            part.SortOrder,
            part.Indexable,
            InstrumentGroup = "Ukjent"
        });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task CreatePart_ShouldReturnConflict_WhenNameExistsInSameOrganization()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var part = await new PartDataBuilder(adminClient).ProvisionSinglePartAsync();

        var response = await adminClient.PostAsJsonAsync("parts", new { Name = part.Name.ToUpperInvariant(), SortOrder = 1, Indexable = true });

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task CreatePart_ShouldBeSuccessful_WhenNameOnlyExistsInAnotherOrganization()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var otherOrganizationPart = await SeedPartInOtherOrganizationAsync();

        var response = await adminClient.PostAsJsonAsync("parts", new { otherOrganizationPart.Name, SortOrder = 1, Indexable = true });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task CreatePart_ShouldReturnConflict_WhenNameIsAnotherPartsAlias()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var part = await new PartDataBuilder(adminClient).ProvisionSinglePartAsync();
        var alias = $"create-collides-{Guid.NewGuid():N}";
        await adminClient.PostAsJsonAsync($"parts/{part.Id}/aliases?alias={alias}", new { });

        var response = await adminClient.PostAsJsonAsync("parts", new { Name = alias.ToUpperInvariant(), SortOrder = 1, Indexable = true });

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task CreatePart_ShouldReturnBadRequest_WhenNameIsLongerThan200Characters()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);

        var response = await adminClient.PostAsJsonAsync("parts", new { Name = new string('a', 201), SortOrder = 1, Indexable = true });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task UpdatePart_ShouldReturnConflict_WhenRenamedToExistingNameInSameOrganization()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var parts = await new PartDataBuilder(adminClient).WithParts(2).ProvisionAsync();

        var response = await adminClient.PutAsJsonAsync($"parts/{parts[1].Id}", new { parts[0].Name, SortOrder = 1, Indexable = true });

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task UpdatePart_ShouldBeSuccessful_WhenRenamedToNameOnlyUsedInAnotherOrganization()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var part = await new PartDataBuilder(adminClient).ProvisionSinglePartAsync();
        var otherOrganizationPart = await SeedPartInOtherOrganizationAsync();

        var response = await adminClient.PutAsJsonAsync($"parts/{part.Id}", new { otherOrganizationPart.Name, SortOrder = 1, Indexable = true });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task UpdatePart_ShouldReturnConflict_WhenRenamedToAnotherPartsAlias()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var parts = await new PartDataBuilder(adminClient).WithParts(2).ProvisionAsync();
        var alias = $"rename-collides-{Guid.NewGuid():N}";
        await adminClient.PostAsJsonAsync($"parts/{parts[0].Id}/aliases?alias={alias}", new { });

        var response = await adminClient.PutAsJsonAsync($"parts/{parts[1].Id}", new { Name = alias, SortOrder = 1, Indexable = true });

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task UpdatePart_ShouldBeSuccessful_WhenRenamedToItsOwnAlias()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var part = await new PartDataBuilder(adminClient).ProvisionSinglePartAsync();
        var alias = $"own-alias-{Guid.NewGuid():N}";
        await adminClient.PostAsJsonAsync($"parts/{part.Id}/aliases?alias={alias}", new { });

        var response = await adminClient.PutAsJsonAsync($"parts/{part.Id}", new { Name = alias, SortOrder = 1, Indexable = true });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task UpdatePart_ShouldReturnBadRequest_WhenNameIsLongerThan200Characters()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var part = await new PartDataBuilder(adminClient).ProvisionSinglePartAsync();

        var response = await adminClient.PutAsJsonAsync($"parts/{part.Id}", new { Name = new string('a', 201), SortOrder = 1, Indexable = true });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task UpdatePart_ShouldBeForbidden_WhenMusikant()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var part = await new PartDataBuilder(adminClient).ProvisionSinglePartAsync();

        var client = factory.CreateClientWithTestToken(TestUser.Testesen);
        var response = await client.PutAsJsonAsync($"parts/{part.Id}", new { Name = "changed", SortOrder = 1, Indexable = false });
        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task UpdatePart_ShouldReturn401_WhenUnauthenticated()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var part = await new PartDataBuilder(adminClient).ProvisionSinglePartAsync();

        var client = factory.CreateClient();
        var response = await client.PutAsJsonAsync($"parts/{part.Id}", new { Name = "changed", SortOrder = 1, Indexable = false });
        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Theory]
    [InlineData("")]
    [InlineData("?alias=%20%20")]
    public async Task AddAlias_ShouldReturnBadRequest_WhenAliasMissing(string query)
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var part = await new PartDataBuilder(adminClient).ProvisionSinglePartAsync();

        var response = await adminClient.PostAsJsonAsync($"parts/{part.Id}/aliases{query}", new { });

        await response.ShouldBeValidationProblemForAsync("alias");
        using var scope = factory.TestServices.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
        db.Set<MusicPartAlias>().Should().NotContain(a => a.MusicPartId == part.Id);
    }

    [Fact]
    public async Task AddAlias_ShouldAddSuccessfully()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var part = await new PartDataBuilder(adminClient).ProvisionSinglePartAsync();
        var alias = $"add-successfully-{Guid.NewGuid():N}";
        var response = await adminClient.PostAsJsonAsync($"parts/{part.Id}/aliases?alias={alias}", new { });
        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task AddAlias_ShouldBeForbidden_WhenMusikant()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var part = await new PartDataBuilder(adminClient).ProvisionSinglePartAsync();

        var client = factory.CreateClientWithTestToken(TestUser.Testesen);
        var response = await client.PostAsJsonAsync($"parts/{part.Id}/aliases?alias=testing", new { });
        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task AddAlias_ShouldReturn401_WhenUnauthenticated()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var part = await new PartDataBuilder(adminClient).ProvisionSinglePartAsync();

        var client = factory.CreateClient();
        var response = await client.PostAsJsonAsync($"parts/{part.Id}/aliases?alias=testing", new { });
        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task AddAlias_ShouldReturnConflict_WhenAliasIsAnotherPartsName()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var parts = await new PartDataBuilder(adminClient).WithParts(2).ProvisionAsync();

        var response = await adminClient.PostAsJsonAsync($"parts/{parts[1].Id}/aliases?alias={parts[0].Name}", new { });

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task AddAlias_ShouldReturnConflict_WhenAliasIsAnotherPartsAlias()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var parts = await new PartDataBuilder(adminClient).WithParts(2).ProvisionAsync();
        var alias = $"shared-alias-{Guid.NewGuid():N}";
        await adminClient.PostAsJsonAsync($"parts/{parts[0].Id}/aliases?alias={alias}", new { });

        var response = await adminClient.PostAsJsonAsync($"parts/{parts[1].Id}/aliases?alias={alias}", new { });

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task AddAlias_ShouldBeSuccessful_WhenAliasOnlyExistsAsDisabledAliasOfAnotherPart()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var parts = await new PartDataBuilder(adminClient).WithParts(2).ProvisionAsync();
        var alias = $"disabled-alias-{Guid.NewGuid():N}";
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
            db.MusicPartAliases.Add(new MusicPartAlias { Id = Guid.NewGuid(), Alias = alias, Enabled = false, MusicPartId = parts[0].Id });
            await db.SaveChangesAsync();
        }

        var response = await adminClient.PostAsJsonAsync($"parts/{parts[1].Id}/aliases?alias={alias}", new { });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task AddAlias_ShouldBeSuccessful_WhenAliasOnlyExistsInAnotherOrganization()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var part = await new PartDataBuilder(adminClient).ProvisionSinglePartAsync();
        var alias = $"other-org-alias-{Guid.NewGuid():N}";
        await SeedPartInOtherOrganizationAsync(alias);

        var response = await adminClient.PostAsJsonAsync($"parts/{part.Id}/aliases?alias={alias}", new { });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task RemoveAlias_ShouldRemoveSuccessfully()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var partBuilder = new PartDataBuilder(adminClient);
        var part = await partBuilder.ProvisionSinglePartAsync();

        var response = await adminClient.PostAsJsonAsync($"parts/{part.Id}/aliases?alias=testing", new { });
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        response = await adminClient.DeleteAsync($"parts/{part.Id}/aliases/testing");
        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task RemoveAlias_ShouldBeForbidden_WhenMusikant()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var part = await new PartDataBuilder(adminClient).ProvisionSinglePartAsync();
        await adminClient.PostAsJsonAsync($"parts/{part.Id}/aliases?alias=testing", new { });

        var client = factory.CreateClientWithTestToken(TestUser.Testesen);
        var response = await client.DeleteAsync($"parts/{part.Id}/aliases/testing");
        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task DeletePart_ShouldDeleteSuccessfully()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var partBuilder = new PartDataBuilder(adminClient);
        var part = await partBuilder.ProvisionSinglePartAsync();

        var response = await adminClient.DeleteAsync($"parts/{part.Name}");
        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task DeletePart_ShouldBeForbidden_WhenMusikant()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var part = await new PartDataBuilder(adminClient).ProvisionSinglePartAsync();

        var client = factory.CreateClientWithTestToken(TestUser.Testesen);
        var response = await client.DeleteAsync($"parts/{part.Name}");
        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task DeletePart_ShouldReturn401_WhenUnauthenticated()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var part = await new PartDataBuilder(adminClient).ProvisionSinglePartAsync();

        var client = factory.CreateClient();
        var response = await client.DeleteAsync($"parts/{part.Name}");
        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task DeletePart_ShouldReturnConflict_WhenPartIsUsedInSet()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var part = await new PartDataBuilder(adminClient).ProvisionSinglePartAsync();
        var set = await new SetDataBuilder(adminClient).ProvisionSingleSetAsync();

        await FileUploader.UploadOneFile($"{part.Name}.pdf", TestPdf.Create(), adminClient, $"sheetmusic/sets/{set.Id}/parts/{part.Name}/content?api-version=2.0");

        var response = await adminClient.DeleteAsync($"parts/{part.Name}");
        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task DeletePart_ShouldReturnConflict_WhenPartIsAssignedToMusician()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var part = await new PartDataBuilder(adminClient).ProvisionSinglePartAsync();

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
            var musician = new Musician { Id = Guid.NewGuid(), Name = $"Musician-{Guid.NewGuid()}", BandId = TenantSeed.SbbBandId };
            db.Musicians.Add(musician);
            db.Set<MusicianMusicPart>().Add(new MusicianMusicPart { Id = Guid.NewGuid(), MusicianId = musician.Id, MusicPartId = part.Id });
            await db.SaveChangesAsync();
        }

        var response = await adminClient.DeleteAsync($"parts/{part.Name}");
        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task SearchForPart_ShouldReturn404_WhenNoMatch()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);

        var response = await adminClient.GetAsync("parts/index?searchTerm=nonexistent");
        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task SearchForPart_ShouldReturnMatch_WhenPartNameMatches()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var partName = $"searchable-part-{Guid.NewGuid():N}";
        var createResponse = await adminClient.PostAsJsonAsync("parts", new { Name = partName, SortOrder = 1, Indexable = true });
        var part = await createResponse.Content.ReadFromJsonAsync<ApiPart>(JsonDefaults.Options);

        var buildResponse = await adminClient.PostAsync("parts/index", null);
        buildResponse.StatusCode.Should().Be(HttpStatusCode.NoContent);

        var response = await adminClient.GetAsync($"parts/index?searchTerm={partName}");
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var result = await response.Content.ReadFromJsonAsync<ApiPart>(JsonDefaults.Options);
        result!.Id.Should().Be(part!.Id);
        result.Name.Should().Be(partName);
    }

    [Fact]
    public async Task SearchForPart_ShouldReturnMatch_WhenSearchingByAlias()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var partName = $"aliased-part-{Guid.NewGuid():N}";
        var createResponse = await adminClient.PostAsJsonAsync("parts", new { Name = partName, SortOrder = 1, Indexable = true });
        var part = await createResponse.Content.ReadFromJsonAsync<ApiPart>(JsonDefaults.Options);

        await adminClient.PostAsJsonAsync($"parts/{part!.Id}/aliases?alias=the-search-alias", new { });

        var buildResponse = await adminClient.PostAsync("parts/index", null);
        buildResponse.StatusCode.Should().Be(HttpStatusCode.NoContent);

        var response = await adminClient.GetAsync("parts/index?searchTerm=the-search-alias");
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var result = await response.Content.ReadFromJsonAsync<ApiPart>(JsonDefaults.Options);
        result!.Id.Should().Be(part.Id);
    }

    [Fact]
    public async Task SearchForPart_ShouldReturn404_WhenPartExistsButIsNotIndexable()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var partBuilder = new PartDataBuilder(adminClient);
        var part = await partBuilder.ProvisionSinglePartAsync();

        var input = partBuilder.GetPartInput(part.Name);
        if (input is null)
            throw new Exception("Input model not found for newly created entity");

        input.Indexable = false;
        await adminClient.PutAsJsonAsync($"parts/{part.Id}", input); // updates the index

        var response = await adminClient.GetAsync($"parts/index?searchTerm={part.Name}");
        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Theory]
    [InlineData(503)]
    [InlineData(400)]
    public async Task SearchForPart_ShouldReturn500AndLogError_WhenSearchFails(int searchStatus)
    {
        var logger = new RecordingLogger<ErrorHandlerMiddleware>();
        using var isolatedFactory = new SheetMusicWebAppFactory();
        using var loggingFactory = isolatedFactory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.AddSingleton<ILogger<ErrorHandlerMiddleware>>(logger)));
        var client = loggingFactory.CreateClient();
        client.DefaultRequestHeaders.Add("Authorization", AuthTokenUtilities.WrapAuthToken(TestUser.Administrator));
        var failure = new RequestFailedException(searchStatus, "Search failed");
        isolatedFactory.FakeIndexAdmin.SearchFailure = failure;

        var response = await client.GetAsync("parts/index?searchTerm=cornet");

        response.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        logger.Levels.Should().ContainSingle().Which.Should().Be(LogLevel.Error);
        logger.Exceptions.Should().ContainSingle().Which.Should().BeSameAs(failure);
    }

    [Fact]
    public async Task SearchForPart_ShouldSearchForEachWord_WhenTermContainsSlash()
    {
        const string alias = "TUBULAR BELLS / XYLOPHONE";
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var createResponse = await adminClient.PostAsJsonAsync("parts", new { Name = $"klokkespill-{Guid.NewGuid():N}", SortOrder = 1, Indexable = true });
        var part = await createResponse.Content.ReadFromJsonAsync<ApiPart>(JsonDefaults.Options);
        await adminClient.PostAsJsonAsync($"parts/{part!.Id}/aliases?alias={Uri.EscapeDataString(alias)}", new { });
        (await adminClient.PostAsync("parts/index", null)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        // Not the whole alias, so it is not an exact match and goes to the index.
        var response = await adminClient.GetAsync($"parts/index?searchTerm={Uri.EscapeDataString("TUBULAR BELLS / XYLO")}");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadFromJsonAsync<ApiPart>(JsonDefaults.Options))!.Id.Should().Be(part.Id);
        factory.FakeIndexAdmin.LastSearchText.Should().Be("TUBULAR AND BELLS AND XYLO~");
    }

    [Fact]
    public async Task SearchForPart_ShouldPreferExactNameOrEnabledAlias_OverTheIndex()
    {
        (string Name, string[] Aliases)[] parts =
        [
            ("Percussion 1", ["Perc1", "Slagverk"]),
            ("Percussion 2", []),
            ("Percussion 3", []),
            ("Percussion 4", []),
            ("Percussion 5", []),
            ("2. kornett", ["Cornet 2", "Cornet2"]),
            ("Euphonium", []),
            ("Klokkespill", ["TUBULAR BELLS / XYLOPHONE"]),
        ];
        using var isolatedFactory = new SheetMusicWebAppFactory();
        var client = isolatedFactory.CreateClientWithTestToken(TestUser.Administrator);
        var expected = parts.Select(p => NewSearchablePart(p.Name, p.Aliases)).ToList();
        var decoy = NewSearchablePart("Decoy");
        await SeedPartsAsync(isolatedFactory, [.. expected, decoy]);
        // The index ranks the decoy first for every term, as a near match can outrank the exact one (#596).
        isolatedFactory.FakeIndexAdmin.PartIndexItems.Add(new PartIndex
        {
            Id = decoy.Id.ToString(),
            PartName = string.Join(' ', parts.SelectMany(p => p.Aliases.Prepend(p.Name))),
            Aliases = [],
            OrganizationId = decoy.OrganizationId.ToString()
        });

        foreach (var part in expected)
        {
            foreach (var term in part.Aliases.Select(a => a.Alias).Prepend(part.Name))
            {
                (await SearchPartIdAsync(client, term)).Should().Be(part.Id, "'{0}' is exact", term);
                (await SearchPartIdAsync(client, $" {term.ToUpperInvariant()} ")).Should().Be(part.Id, "case and outer spaces are ignored for '{0}'", term);
            }
        }

        isolatedFactory.FakeIndexAdmin.LastSearchText.Should().BeNull();

        // Misspelled: no exact match, so the index decides.
        (await SearchPartIdAsync(client, "Euphoniu")).Should().Be(decoy.Id);
        isolatedFactory.FakeIndexAdmin.LastSearchText.Should().Be("Euphoniu~");
    }

    [Fact]
    public async Task SearchForPart_ShouldNotExactMatch_DisabledAliasOrNonIndexablePart()
    {
        using var isolatedFactory = new SheetMusicWebAppFactory();
        var client = isolatedFactory.CreateClientWithTestToken(TestUser.Administrator);
        var disabled = NewSearchablePart("Flugelhorn", "Old name");
        disabled.Aliases[0].Enabled = false;
        var hidden = NewSearchablePart("Partitur", "Score");
        hidden.Indexable = false;
        await SeedPartsAsync(isolatedFactory, disabled, hidden);

        foreach (var term in new[] { "Old name", "Partitur", "Score" })
        {
            var response = await client.GetAsync($"parts/index?searchTerm={Uri.EscapeDataString(term)}");

            response.StatusCode.Should().Be(HttpStatusCode.NotFound, "'{0}' must not be found", term);
        }
    }

    // Incremental index updates (#653). Each test has its own factory, so every upload and removal is from the change under test.

    [Fact]
    public async Task AddPart_ShouldUploadOnlyTheNewPart_WhenIndexable()
    {
        using var isolatedFactory = new SheetMusicWebAppFactory();
        var client = isolatedFactory.CreateClientWithTestToken(TestUser.Administrator);
        var (_, untouched) = await SeedIndexedPartAsync(isolatedFactory);

        await CreatePartAsync(client, "Hidden", indexable: false);
        var added = await CreatePartAsync(client, "Cornet", indexable: true);

        var index = isolatedFactory.FakeIndexAdmin;
        index.UploadedDocuments.Should().ContainSingle().Which.Id.Should().Be(added.ToString());
        index.RemovedKeys.Should().BeEmpty();
        index.PartIndexItems.Should().HaveCount(2).And.Contain(untouched);
        index.IndexEnsured.Should().BeFalse("only a rebuild may touch the index definition");
    }

    [Fact]
    public async Task UpdatePart_ShouldReplaceRemoveAndRestoreOnlyThatPart()
    {
        using var isolatedFactory = new SheetMusicWebAppFactory();
        var client = isolatedFactory.CreateClientWithTestToken(TestUser.Administrator);
        var (part, _) = await SeedIndexedPartAsync(isolatedFactory, "Old alias");
        var (_, untouched) = await SeedIndexedPartAsync(isolatedFactory);
        var index = isolatedFactory.FakeIndexAdmin;
        var id = part.Id.ToString();

        async Task PutAsync(string name, bool indexable) =>
            (await client.PutAsJsonAsync($"parts/{id}", new { Name = name, SortOrder = 1, Indexable = indexable }))
                .StatusCode.Should().Be(HttpStatusCode.OK);

        await PutAsync("Renamed", indexable: true);

        index.UploadedDocuments.Should().ContainSingle().Which.Id.Should().Be(id);
        index.PartIndexItems.Single(p => p.Id == id).PartName.Should().Be("Renamed");
        index.RemovedKeys.Should().BeEmpty();

        await PutAsync("Renamed", indexable: false);

        index.RemovedKeys.Should().Equal(id);
        index.PartIndexItems.Should().ContainSingle().Which.Should().BeSameAs(untouched);

        await PutAsync("Renamed", indexable: true);

        index.PartIndexItems.Should().HaveCount(2).And.Contain(untouched);
        index.PartIndexItems.Single(p => p.Id == id).Aliases.Should().Equal("Old alias");
        index.UploadedDocuments.Should().OnlyContain(p => p.Id == id);
        index.IndexEnsured.Should().BeFalse();
    }

    [Fact]
    public async Task DeletePart_ShouldRemoveOnlyThatPartFromTheIndex()
    {
        using var isolatedFactory = new SheetMusicWebAppFactory();
        var client = isolatedFactory.CreateClientWithTestToken(TestUser.Administrator);
        var (part, _) = await SeedIndexedPartAsync(isolatedFactory);
        var (_, untouched) = await SeedIndexedPartAsync(isolatedFactory);

        (await client.DeleteAsync($"parts/{part.Id}")).StatusCode.Should().Be(HttpStatusCode.NoContent);

        var index = isolatedFactory.FakeIndexAdmin;
        index.RemovedKeys.Should().Equal(part.Id.ToString());
        index.UploadedDocuments.Should().BeEmpty();
        index.PartIndexItems.Should().ContainSingle().Which.Should().BeSameAs(untouched);
    }

    [Fact]
    public async Task AddAndRemoveAlias_ShouldUpdateOnlyThatPartWithItsEnabledAliases()
    {
        using var isolatedFactory = new SheetMusicWebAppFactory();
        var client = isolatedFactory.CreateClientWithTestToken(TestUser.Administrator);
        var (part, _) = await SeedIndexedPartAsync(isolatedFactory, "Kept");
        var (_, untouched) = await SeedIndexedPartAsync(isolatedFactory);
        using (var scope = isolatedFactory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
            db.MusicPartAliases.Add(new MusicPartAlias { Id = Guid.NewGuid(), Alias = "Disabled", Enabled = false, MusicPartId = part.Id });
            await db.SaveChangesAsync();
        }
        var index = isolatedFactory.FakeIndexAdmin;
        var id = part.Id.ToString();

        (await client.PostAsJsonAsync($"parts/{id}/aliases?alias=Added", new { })).StatusCode.Should().Be(HttpStatusCode.OK);

        index.PartIndexItems.Single(p => p.Id == id).Aliases.Should().BeEquivalentTo("Kept", "Added");

        (await client.DeleteAsync($"parts/{id}/aliases/Added")).StatusCode.Should().Be(HttpStatusCode.OK);

        index.PartIndexItems.Single(p => p.Id == id).Aliases.Should().Equal("Kept");
        index.UploadedDocuments.Select(p => p.Id).Should().Equal(id, id);
        index.RemovedKeys.Should().BeEmpty();
        index.PartIndexItems.Should().HaveCount(2).And.Contain(untouched);
        index.IndexEnsured.Should().BeFalse();
    }

    [Fact]
    public async Task PartChanges_ShouldBeSavedAndLogged_WhenTheIndexUpdateFails()
    {
        var logger = new RecordingLogger<PartIndexUpdater>();
        using var isolatedFactory = new SheetMusicWebAppFactory();
        using var loggingFactory = isolatedFactory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.AddSingleton<ILogger<PartIndexUpdater>>(logger)));
        var client = loggingFactory.CreateClient();
        client.DefaultRequestHeaders.Add("Authorization", AuthTokenUtilities.WrapAuthToken(TestUser.Administrator));
        var failure = new RequestFailedException(503, "Search is down");
        isolatedFactory.FakeIndexAdmin.UpdateFailure = failure;

        var id = await CreatePartAsync(client, "Cornet", indexable: true);
        (await client.PutAsJsonAsync($"parts/{id}", new { Name = "Cornet 1", SortOrder = 1, Indexable = true }))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.PostAsJsonAsync($"parts/{id}/aliases?alias=Kornett", new { })).StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.PostAsJsonAsync($"parts/{id}/aliases?alias=Temp", new { })).StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.DeleteAsync($"parts/{id}/aliases/Temp")).StatusCode.Should().Be(HttpStatusCode.OK);

        using (var scope = loggingFactory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
            var saved = await db.MusicParts.Include(p => p.Aliases).SingleAsync(p => p.Id == id);
            saved.Name.Should().Be("Cornet 1");
            saved.Aliases.Select(a => a.Alias).Should().Equal("Kornett");
        }

        (await client.DeleteAsync($"parts/{id}")).StatusCode.Should().Be(HttpStatusCode.NoContent);

        using (var scope = loggingFactory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
            (await db.MusicParts.AnyAsync(p => p.Id == id)).Should().BeFalse();
        }

        logger.Levels.Should().HaveCount(6).And.OnlyContain(level => level == LogLevel.Error);
        logger.Exceptions.Should().OnlyContain(e => e == failure);
    }

    private static async Task<Guid> CreatePartAsync(HttpClient client, string name, bool indexable)
    {
        var response = await client.PostAsJsonAsync("parts", new { Name = name, SortOrder = 1, Indexable = indexable });
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return (await response.Content.ReadFromJsonAsync<ApiPart>(JsonDefaults.Options))!.Id;
    }

    private static async Task<(MusicPart Part, PartIndex Document)> SeedIndexedPartAsync(SheetMusicWebAppFactory target, params string[] aliases)
    {
        var part = NewSearchablePart($"Indexed {Guid.NewGuid():N}", aliases);
        await SeedPartsAsync(target, part);
        var document = PartIndex.From(part);
        target.FakeIndexAdmin.PartIndexItems.Add(document);
        return (part, document);
    }

    private static MusicPart NewSearchablePart(string name, params string[] aliases) => new()
    {
        Id = Guid.NewGuid(),
        Name = name,
        Indexable = true,
        OrganizationId = TenantSeed.StavangerBrassBandOrganizationId,
        Aliases = aliases.Select(alias => new MusicPartAlias { Id = Guid.NewGuid(), Alias = alias, Enabled = true }).ToList()
    };

    private static async Task SeedPartsAsync(SheetMusicWebAppFactory target, params MusicPart[] parts)
    {
        using var scope = target.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
        db.MusicParts.AddRange(parts);
        await db.SaveChangesAsync();
    }

    private static async Task<Guid> SearchPartIdAsync(HttpClient client, string term)
    {
        var response = await client.GetAsync($"parts/index?searchTerm={Uri.EscapeDataString(term)}");
        response.StatusCode.Should().Be(HttpStatusCode.OK, "'{0}' should be found", term);
        return (await response.Content.ReadFromJsonAsync<ApiPart>(JsonDefaults.Options))!.Id;
    }

    // The fake search client accepts any text, so the Lucene syntax is asserted here.
    [Theory]
    [InlineData("Solo:Cornet (1/2)", @"Solo\:Cornet AND 1 AND 2~")]
    [InlineData("Drums OR Percussion", "Drums AND or AND Percussion~")]
    [InlineData("/ ( : )", null)]
    public void PartSearchQuery_ShouldBuildValidQueryText(string searchTerm, string? expected)
    {
        PartSearchQuery.Build([searchTerm]).Should().Be(expected);
    }

    [Fact]
    public async Task SearchForPart_ShouldReturn404_WhenTermIsOnlyPunctuation()
    {
        using var isolatedFactory = new SheetMusicWebAppFactory();
        var client = isolatedFactory.CreateClientWithTestToken(TestUser.Administrator);

        var response = await client.GetAsync($"parts/index?searchTerm={Uri.EscapeDataString("/ ( : )")}");

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        isolatedFactory.FakeIndexAdmin.LastSearchText.Should().BeNull("nothing searchable was entered");
    }

    [Theory]
    [InlineData("", "1.0")]
    [InlineData("?searchTerm=", "1.0")]
    [InlineData("?searchTerm=%20%09%20", "1.0")]
    [InlineData("", "2.0")]
    [InlineData("?searchTerm=", "2.0")]
    [InlineData("?searchTerm=%20%09%20", "2.0")]
    public async Task SearchForPart_ShouldReturn400_WhenTermIsMissingOrBlank(string query, string apiVersion)
    {
        var client = factory.CreateClientWithTestToken(TestUser.Administrator);
        client.DefaultRequestHeaders.Add("x-api-version", apiVersion);

        var response = await client.GetAsync($"parts/index{query}");

        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, body);
        var problem = JsonSerializer.Deserialize<JsonElement>(body);
        problem.GetProperty("status").GetInt32().Should().Be(400);
        problem.GetProperty("title").GetString().Should().Be(nameof(InvalidQueryParametersError));
        problem.GetProperty("detail").GetString().Should().Contain("searchTerm");
    }

    [Fact]
    public async Task SearchForPart_ShouldBeForbidden_WhenMusikant()
    {
        var client = factory.CreateClientWithTestToken(TestUser.Testesen);

        var response = await client.GetAsync("parts/index?searchTerm=test");
        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task GetPartList_ShouldReturnAllParts_WhenAdmin()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var partBuilder = new PartDataBuilder(adminClient);
        await partBuilder.WithParts(3).ProvisionAsync();

        var response = await adminClient.GetAsync("parts");
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var parts = await response.Content.ReadFromJsonAsync<List<ApiPart>>(JsonDefaults.Options);
        parts.Should().NotBeNull();
        parts!.Count.Should().BeGreaterThanOrEqualTo(3);
    }

    [Fact]
    public async Task GetPartList_ShouldBeForbidden_WhenMusikant()
    {
        var client = factory.CreateClientWithTestToken(TestUser.Testesen);

        var response = await client.GetAsync("parts");
        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task GetPartList_WithExpandAliases_ShouldIncludeAliases()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var part = await new PartDataBuilder(adminClient).ProvisionSinglePartAsync();
        var alias = $"expand-alias-{Guid.NewGuid():N}";

        await adminClient.PostAsJsonAsync($"parts/{part.Id}/aliases?alias={alias}", new { });

        var response = await adminClient.GetAsync($"parts?$filter={Uri.EscapeDataString($"name eq '{part.Name}'")}&$expand=aliases");
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var parts = await response.Content.ReadFromJsonAsync<List<ApiPart>>(JsonDefaults.Options);
        parts.Should().ContainSingle();
        parts![0].Aliases.Should().Contain(alias);
    }

    [Fact]
    public async Task GetPartList_WithoutExpand_ShouldNotIncludeAliases()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var part = await new PartDataBuilder(adminClient).ProvisionSinglePartAsync();
        var alias = $"no-expand-alias-{Guid.NewGuid():N}";

        await adminClient.PostAsJsonAsync($"parts/{part.Id}/aliases?alias={alias}", new { });

        var response = await adminClient.GetAsync($"parts?$filter={Uri.EscapeDataString($"name eq '{part.Name}'")}");
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var parts = await response.Content.ReadFromJsonAsync<List<ApiPart>>(JsonDefaults.Options);
        parts.Should().ContainSingle();
        parts![0].Aliases.Should().BeEmpty();
    }

    [Theory]
    [InlineData("$expand=parts")]
    [InlineData("$expand=aliases,unknown")]
    [InlineData("$expand=aliases,")]
    [InlineData("$expand=")]
    public async Task GetPartList_WithInvalidExpand_ShouldReturnBadRequest(string clause)
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);

        var response = await adminClient.GetAsync($"parts?{clause}");
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task GetPart_ShouldReturn404_WhenPartDoesNotExist()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);

        var response = await adminClient.GetAsync("parts/nonexistent-part-xyz");
        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task GetPart_ShouldReturnPart_WhenFoundById()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var part = await new PartDataBuilder(adminClient).ProvisionSinglePartAsync();

        var response = await adminClient.GetAsync($"parts/{part.Id}");
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var result = await response.Content.ReadFromJsonAsync<ApiPart>(JsonDefaults.Options);
        result!.Id.Should().Be(part.Id);
        result.Name.Should().Be(part.Name);
    }

    [Fact]
    public async Task UpdatePart_ShouldReturn404_WhenPartDoesNotExist()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);

        var response = await adminClient.PutAsJsonAsync("parts/nonexistent-part-xyz", new { Name = "test", SortOrder = 1, Indexable = false });
        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task DeletePart_ShouldReturn404_WhenPartDoesNotExist()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);

        var response = await adminClient.DeleteAsync("parts/nonexistent-part-xyz");
        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task AddAlias_ShouldReturn404_WhenPartDoesNotExist()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);

        var response = await adminClient.PostAsJsonAsync("parts/nonexistent-part-xyz/aliases?alias=test", new { });
        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task AddAlias_ShouldReturnConflict_WhenAliasAlreadyExists()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        var part = await new PartDataBuilder(adminClient).ProvisionSinglePartAsync();

        await adminClient.PostAsJsonAsync($"parts/{part.Id}/aliases?alias=duplicate-alias", new { });
        var response = await adminClient.PostAsJsonAsync($"parts/{part.Id}/aliases?alias=duplicate-alias", new { });
        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task DeleteAlias_ShouldReturn404_WhenPartDoesNotExist()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);

        var response = await adminClient.DeleteAsync("parts/nonexistent-part-xyz/aliases/test");
        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task BuildPartIndex_ShouldBeSuccessful_WhenAdmin()
    {
        var adminClient = factory.CreateClientWithTestToken(TestUser.Administrator);
        await new PartDataBuilder(adminClient).ProvisionSinglePartAsync();

        var response = await adminClient.PostAsync("parts/index", null);
        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task BuildPartIndex_ShouldBeForbidden_WhenMusikant()
    {
        var client = factory.CreateClientWithTestToken(TestUser.Testesen);

        var response = await client.PostAsync("parts/index", null);
        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task BuildPartIndex_ShouldBeForbidden_WhenNoteansvarlig()
    {
        var client = factory.CreateClientWithTestToken(TestUser.Noteansvarlig);

        var response = await client.PostAsync("parts/index", null);
        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task CreatePart_ShouldBeSuccessful_WhenNoteansvarlig()
    {
        var client = factory.CreateClientWithTestToken(TestUser.Noteansvarlig);

        var response = await client.PostAsJsonAsync("parts", new { Name = $"noteansvarlig-part-{Guid.NewGuid():N}", SortOrder = 1, Indexable = false });
        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task GetPartList_ShouldBeSuccessful_WhenNoteansvarlig()
    {
        var client = factory.CreateClientWithTestToken(TestUser.Noteansvarlig);

        var response = await client.GetAsync("parts");
        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task DeletePart_ShouldBeSuccessful_WhenNoteansvarlig()
    {
        var client = factory.CreateClientWithTestToken(TestUser.Noteansvarlig);
        var part = await new PartDataBuilder(client).ProvisionSinglePartAsync();

        var response = await client.DeleteAsync($"parts/{part.Name}");
        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    #region OData $orderby, $skip and $top

    private static async Task SeedPartsAsync(HttpClient client, params string[] names)
    {
        foreach (var name in names)
            await client.PostAsJsonAsync("parts", new { Name = name, SortOrder = 1, Indexable = false });
    }

    [Fact]
    public async Task GetPartList_ShouldRespectOrderBy_WhenOrderByAscendingProvided()
    {
        using var isolatedFactory = new SheetMusicWebAppFactory();
        var client = isolatedFactory.CreateClientWithTestToken(TestUser.Administrator);
        await SeedPartsAsync(client, "Zulu part", "Alfa part", "Mike part");

        var response = await client.GetAsync("parts?$orderby=name asc");
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var parts = await response.Content.ReadFromJsonAsync<List<ApiPart>>(JsonDefaults.Options);
        parts!.Select(p => p.Name).Should().Equal("Alfa part", "Mike part", "Zulu part");
    }

    [Fact]
    public async Task GetPartList_ShouldRespectOrderBy_WhenOrderByDescendingProvided()
    {
        using var isolatedFactory = new SheetMusicWebAppFactory();
        var client = isolatedFactory.CreateClientWithTestToken(TestUser.Administrator);
        await SeedPartsAsync(client, "Zulu part", "Alfa part", "Mike part");

        var response = await client.GetAsync("parts?$orderby=name desc");
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var parts = await response.Content.ReadFromJsonAsync<List<ApiPart>>(JsonDefaults.Options);
        parts!.Select(p => p.Name).Should().Equal("Zulu part", "Mike part", "Alfa part");
    }

    [Fact]
    public async Task GetPartList_ShouldRespectTop_WhenTopProvided()
    {
        using var isolatedFactory = new SheetMusicWebAppFactory();
        var client = isolatedFactory.CreateClientWithTestToken(TestUser.Administrator);
        await SeedPartsAsync(client, "Alfa part", "Bravo part", "Charlie part");

        var response = await client.GetAsync("parts?$orderby=name asc&$top=2");
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var parts = await response.Content.ReadFromJsonAsync<List<ApiPart>>(JsonDefaults.Options);
        parts!.Select(p => p.Name).Should().Equal("Alfa part", "Bravo part");
    }

    [Fact]
    public async Task GetPartList_ShouldRespectSkipAndTop_WhenBothProvided()
    {
        using var isolatedFactory = new SheetMusicWebAppFactory();
        var client = isolatedFactory.CreateClientWithTestToken(TestUser.Administrator);
        await SeedPartsAsync(client, "Alfa part", "Bravo part", "Charlie part", "Delta part");

        var response = await client.GetAsync("parts?$orderby=name asc&$skip=1&$top=2");
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var parts = await response.Content.ReadFromJsonAsync<List<ApiPart>>(JsonDefaults.Options);
        parts!.Select(p => p.Name).Should().Equal("Bravo part", "Charlie part");
    }

    #endregion

    private async Task<MusicPart> SeedPartInOtherOrganizationAsync(string? alias = null)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
        var part = new MusicPart { Id = Guid.NewGuid(), Name = $"Other organization part {Guid.NewGuid():N}", SortOrder = 1, OrganizationId = Guid.NewGuid() };
        db.MusicParts.Add(part);
        if (alias is not null)
            db.MusicPartAliases.Add(new MusicPartAlias { Id = Guid.NewGuid(), Alias = alias, Enabled = true, MusicPartId = part.Id });
        await db.SaveChangesAsync();

        return part;
    }
}
