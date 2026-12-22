using FluentValidation;
using SheetMusic.Api.Configuration;

namespace SheetMusic.Api.Organizations.RequestModels;

public class BandRequest
{
    [DocumentedAsRequired]
    public string Name { get; set; } = null!;

    [DocumentedAsRequired]
    public string ShortName { get; set; } = null!;

    public int SortOrder { get; set; }

    public bool Inactive { get; set; }

    /// <summary>Whether anonymous self-registration may join this band. Defaults to false.</summary>
    public bool AllowSelfRegistration { get; set; }

    public class Validator : AbstractValidator<BandRequest>
    {
        public Validator()
        {
            RuleFor(r => r.Name).NotEmpty().MaximumLength(Database.Entities.Band.NameMaxLength);
            // No length limit: the ShortName column is nvarchar(max).
            RuleFor(r => r.ShortName).NotEmpty();
        }
    }
}
