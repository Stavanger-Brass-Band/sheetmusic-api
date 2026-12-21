using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations.Schema;
using SheetMusic.Api.Parts;

namespace SheetMusic.Api.Database.Entities;

public class MusicPart
{
    public const int NameMaxLength = 200;

    public Guid Id { get; set; }
    public string Name { get; set; } = null!;
    public int SortOrder { get; set; }
    public bool Indexable { get; set; }
    public bool AlwaysDisplay { get; set; }
    public bool IsScore { get; set; }
    [Column(TypeName = "varchar(50)")]
    public InstrumentGroup? InstrumentGroup { get; set; }
    public Guid OrganizationId { get; set; }

    public List<SheetMusicPart> Parts { get; set; } = null!;
    public List<MusicianMusicPart> MusicianMusicParts { get; set; } = null!;
    public List<MusicPartAlias> Aliases { get; set; } = null!;
}