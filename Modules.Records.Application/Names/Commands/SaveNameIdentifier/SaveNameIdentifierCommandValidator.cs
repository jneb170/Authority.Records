using FluentValidation;
using Modules.Records.Application.Names.Commands.CreateName;
using Modules.Records.Application.Names.Profile;

namespace Modules.Records.Application.Names.Commands.SaveNameIdentifier;

public sealed class SaveNameIdentifierCommandValidator : NameProfileCommandValidator<SaveNameIdentifierCommand>
{
    public SaveNameIdentifierCommandValidator()
    {
        RuleFor(x => x.IdentifierTypeId).NotEmpty().WithMessage("Identifier type is required.");
        RuleFor(x => x.Value)
            .NotEmpty().WithMessage("Identifier number is required.")
            .MaximumLength(50).WithMessage("Identifier number must not exceed 50 characters.")
            .Must(v => !NameProfileRules.LooksLikeSocialSecurityNumber(v))
                .WithMessage(NameProfileRules.SocialSecurityNumberMessage);
        RuleFor(x => x.IssuingAuthority).MaximumLength(50).WithMessage("Issuing authority must not exceed 50 characters.");
        RuleFor(x => x.NotDuplicateReason)
            .MaximumLength(CreateNameCommand.MaxNotDuplicateReasonLength)
            .WithMessage($"The reason must not exceed {CreateNameCommand.MaxNotDuplicateReasonLength} characters.")
            .When(x => x.NotDuplicateReason != null);
        RuleFor(x => x.ReviewedMatchNameIds)
            .Must(ids => ids!.Count <= 100).WithMessage("Too many reviewed matches.")
            .When(x => x.ReviewedMatchNameIds != null);
    }
}
