using System;

namespace SheetMusic.Api.Configuration;

/// <summary>What the <c>X-Band-Id</c> header does on an action, following <c>ActiveBandScope</c>.</summary>
public enum ActiveBandHeaderEffect
{
    /// <summary>Narrows a catalog list to the band's organization.</summary>
    NarrowsToOrganization,

    /// <summary>Narrows a list to the band.</summary>
    NarrowsToBand,

    /// <summary>Narrows the user list to the band and its organization-wide roles.</summary>
    NarrowsUsers,

    /// <summary>Picks the organization new catalog items are created in.</summary>
    PicksOrganization,

    /// <summary>Picks the organization whose part index is rebuilt.</summary>
    PicksOrganizationToRebuild,

    /// <summary>Picks the band new band-level items are written to.</summary>
    PicksBand,

    /// <summary>As <see cref="PicksBand"/>, unless the <c>bandId</c> query parameter is given.</summary>
    PicksBandUnlessBandIdQuery
}

/// <summary>Documents the <c>X-Band-Id</c> header in OpenAPI. Put it on every action the header has an effect on.</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class ActiveBandHeaderAttribute(ActiveBandHeaderEffect effect) : Attribute
{
    public ActiveBandHeaderEffect Effect { get; } = effect;
}
