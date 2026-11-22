using FluentValidation;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Names.Commands.RemoveNameProfileItem;

public sealed class RemoveNameProfileItemCommandValidator : AbstractValidator<RemoveNameProfileItemCommand>
{
    public RemoveNameProfileItemCommandValidator()
    {
        RuleFor(x => x.NameId).NotEmpty().WithMessage("Name is required.");
        RuleFor(x => x.ItemId).NotEmpty().WithMessage("The detail to remove is required.");
        RuleFor(x => x.Kind)
            .Must(NameProfileItemKinds.IsSupported).WithMessage("Unknown kind of name detail.");
    }
}
