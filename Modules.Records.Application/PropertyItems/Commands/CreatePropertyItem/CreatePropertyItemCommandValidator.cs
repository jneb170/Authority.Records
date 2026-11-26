using FluentValidation;

namespace Modules.Records.Application.PropertyItems.Commands.CreatePropertyItem;

public sealed class CreatePropertyItemCommandValidator : AbstractValidator<CreatePropertyItemCommand>
{
    public const int ReasonMaxLength = 500;

    public CreatePropertyItemCommandValidator()
    {
        RuleFor(x => x.Details).NotNull().SetValidator(new PropertyItemDetailsValidator());
        RuleFor(x => x.NotDuplicateReason).MaximumLength(ReasonMaxLength);
        RuleFor(x => x.ReviewedMatchItemIds!.Count)
            .LessThanOrEqualTo(PropertyMatchFinder.MaxCandidatesReturned)
            .When(x => x.ReviewedMatchItemIds is not null)
            .WithName(nameof(CreatePropertyItemCommand.ReviewedMatchItemIds));
    }
}
