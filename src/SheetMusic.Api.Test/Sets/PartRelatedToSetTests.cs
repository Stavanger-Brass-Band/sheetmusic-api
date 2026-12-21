using FluentAssertions;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Moq;
using SheetMusic.Api.Database;
using SheetMusic.Api.Database.Entities;
using SheetMusic.Api.Parts.Queries;
using SheetMusic.Api.Sets;
using SheetMusic.Api.Sets.Queries;
using SheetMusic.Api.Test.Infrastructure;
using System;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace SheetMusic.Api.Test.Sets;

public class PartRelatedToSetTests
{
    public static TheoryData<string, Func<SheetMusicPart, PartRelatedToSet>> Factories => new()
    {
        { nameof(PartRelatedToSet.For), PartRelatedToSet.For },
        { nameof(PartRelatedToSet.ForSetOf), partOnSet => PartRelatedToSet.ForSetOf(partOnSet, Guid.NewGuid()) },
    };

    [Theory]
    [MemberData(nameof(Factories))]
    public void Throws_WhenSetNavigationIsNotLoaded(string factoryName, Func<SheetMusicPart, PartRelatedToSet> create)
    {
        var partOnSetWithoutSet = new SheetMusicPart { Id = Guid.NewGuid(), SetId = Guid.NewGuid(), MusicPartId = Guid.NewGuid(), Set = null! };

        var resolve = () => create(partOnSetWithoutSet);

        resolve.Should().Throw<InvalidOperationException>(factoryName + " must not fall back to the legacy path for an unloaded set");
    }

    [Fact]
    public async Task GetPartOnSet_LoadsSetNavigation_WithoutRelyingOnTrackedEntities()
    {
        var options = new DbContextOptionsBuilder<SheetMusicContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        var organizationId = Guid.NewGuid();
        var set = new SheetMusicSet(1, "Set") { Id = Guid.NewGuid(), OrganizationId = organizationId };
        var part = new MusicPart { Id = Guid.NewGuid(), Name = "Cornet", OrganizationId = organizationId };
        await using (var seedDb = new SheetMusicContext(options))
        {
            seedDb.SheetMusicSets.Add(set);
            seedDb.MusicParts.Add(part);
            seedDb.SheetMusicParts.Add(new SheetMusicPart { Id = Guid.NewGuid(), SetId = set.Id, MusicPartId = part.Id });
            await seedDb.SaveChangesAsync();
        }

        // Fresh context + mediator returning detached copies: nothing is tracked, so Set can only come from the query's Include.
        await using var db = new SheetMusicContext(options, TestTenant.For(organizationId));
        var mediator = new Mock<IMediator>();
        mediator.Setup(m => m.Send(It.IsAny<GetSet>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SheetMusicSet(1, "Set") { Id = set.Id, OrganizationId = organizationId });
        mediator.Setup(m => m.Send(It.IsAny<GetMusicPart>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MusicPart { Id = part.Id, Name = "Cornet" });

        var partOnSet = await new GetPartOnSet.Handler(mediator.Object, db).Handle(new GetPartOnSet("1", "Cornet"), CancellationToken.None);

        partOnSet.Should().NotBeNull();
        partOnSet!.Set.Should().NotBeNull("PartRelatedToSet.For needs the Set navigation to resolve the org-prefixed blob path");
        partOnSet.Set.OrganizationId.Should().Be(organizationId);
    }
}