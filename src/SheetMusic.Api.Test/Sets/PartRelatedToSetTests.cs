using FluentAssertions;
using SheetMusic.Api.Database.Entities;
using SheetMusic.Api.Sets;
using System;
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
}
