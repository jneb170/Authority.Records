using FluentValidation;

namespace Modules.Records.Application.Attachments.Commands.ClearAttachmentOfProtectedNames;

public sealed class ClearAttachmentOfProtectedNamesValidator : AbstractValidator<ClearAttachmentOfProtectedNamesCommand>
{
    public ClearAttachmentOfProtectedNamesValidator()
    {
        RuleFor(x => x.AttachmentId).NotEmpty().WithMessage("Choose the attachment to clear.");
    }
}
