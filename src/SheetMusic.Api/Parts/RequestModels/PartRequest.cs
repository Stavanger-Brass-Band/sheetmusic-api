using FluentValidation;
using SheetMusic.Api.Configuration;
using SheetMusic.Api.Database.Entities;

namespace SheetMusic.Api.Parts.RequestModels;

public class PartRequest
{
    [DocumentedAsRequired]
    public string Name { get; set; } = null!;

    [DocumentedAsRequired]
    public int SortOrder { get; set; }

    [DocumentedAsRequired]
    public bool? Indexable { get; set; }

    public bool? AlwaysDisplay { get; set; }

    public bool? IsScore { get; set; }

    public InstrumentGroup? InstrumentGroup { get; set; }

    public class Validator : AbstractValidator<PartRequest>
    {
        public Validator()
        {
            RuleFor(p => p.Name)
                .NotEmpty().WithMessage("Part name is required")
                .MaximumLength(MusicPart.NameMaxLength).WithMessage($"Part name cannot be longer than {MusicPart.NameMaxLength} characters");
            RuleFor(p => p.SortOrder)
                .GreaterThanOrEqualTo(1)
                .LessThanOrEqualTo(99)
                .WithMessage("SortOrder must be a value between 1 and 99. 1 appears before 99 and so on");
            RuleFor(p => p.Indexable).NotNull().WithMessage("Indexable flag is required");
            RuleFor(p => p.InstrumentGroup)
                .Must(group => group is null || Enum.IsDefined(group.Value))
                .WithMessage("InstrumentGroup must be one of the supported instrument groups");
        }
    }
}
