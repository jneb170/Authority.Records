using FluentValidation;

namespace Modules.Records.Application.Picklists.Commands.CreatePicklistItem;

/// <summary>
/// What the Picklists page's controls limit, checked on the server (roadmap 1.25 PR 14): the page offers only the known
/// types and its inputs fit the columns, an HTTP client is behind neither.
/// </summary>
public sealed class CreatePicklistItemCommandValidator : AbstractValidator<CreatePicklistItemCommand>
{
    public CreatePicklistItemCommandValidator()
    {
        RuleFor(x => x.PicklistType).PicklistType();
        RuleFor(x => x.Value).NotEmpty().MaximumLength(PicklistItemRules.ValueMaxLength)
            .Must(v => v is null || v == v.Trim()).WithMessage("The code cannot begin or end with a space.");
        RuleFor(x => x.Label).NotEmpty().MaximumLength(PicklistItemRules.LabelMaxLength);
    }
}
