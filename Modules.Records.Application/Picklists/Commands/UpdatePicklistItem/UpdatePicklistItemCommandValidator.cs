using FluentValidation;

namespace Modules.Records.Application.Picklists.Commands.UpdatePicklistItem;

/// <summary>The label fits its column and is not blank, as the Picklists page's input keeps it (roadmap 1.25 PR 14).</summary>
public sealed class UpdatePicklistItemCommandValidator : AbstractValidator<UpdatePicklistItemCommand>
{
    public UpdatePicklistItemCommandValidator()
    {
        RuleFor(x => x.ItemId).NotEmpty();
        RuleFor(x => x.Label).NotEmpty().MaximumLength(PicklistItemRules.LabelMaxLength);
    }
}
