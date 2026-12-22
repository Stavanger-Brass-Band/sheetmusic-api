using FluentValidation;
using SheetMusic.Api.Configuration;
using SheetMusic.Api.Database.Entities;

namespace SheetMusic.Api.Sets.RequestModels;

public class CategoryRequest
{
    [DocumentedAsRequired]
    public string Name { get; set; } = null!;

    public bool? Inactive { get; set; }

    public class Validator : AbstractValidator<CategoryRequest>
    {
        public Validator()
        {
            RuleFor(c => c.Name)
                .NotEmpty().WithMessage("Category name is required")
                .MaximumLength(Category.NameMaxLength).WithMessage($"Category name cannot be longer than {Category.NameMaxLength} characters");
        }
    }
}
