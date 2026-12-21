using SheetMusic.Api.Database.Entities;
using System;

namespace SheetMusic.Api.Organizations.ViewModels;

public class ApiBand
{
    public ApiBand()
    {
    }

    public ApiBand(Band band)
    {
        Id = band.Id;
        OrganizationId = band.OrganizationId;
        Name = band.Name;
        ShortName = band.ShortName;
        SortOrder = band.SortOrder;
        Inactive = band.Inactive;
        AllowSelfRegistration = band.AllowSelfRegistration;
    }

    public Guid Id { get; set; }

    public Guid OrganizationId { get; set; }

    public string Name { get; set; } = null!;

    public string ShortName { get; set; } = null!;

    public int SortOrder { get; set; }

    public bool Inactive { get; set; }

    public bool AllowSelfRegistration { get; set; }
}
