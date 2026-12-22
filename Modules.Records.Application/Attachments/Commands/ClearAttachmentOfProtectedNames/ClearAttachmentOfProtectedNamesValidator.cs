using FluentValidation;

namespace Modules.Records.Application.Attachments.Commands.ClearAttachmentOfProtectedNames;

public sealed class ClearAttachmentOfProtectedNamesValidator : AbstractValidator<ClearAttachmentOfProtectedNamesCommand>
{
    public ClearAttachmentOfProtectedNamesValidator()
    {
        RuleFor(x => x.AttachmentId).NotEmpty().WithMessage("Choose the attachment to clear.");
        RuleFor(x => x.PseudonymsRecordedUpToUtc).NotEmpty()
            .WithMessage("Give the time of the latest pseudonym you weighed, as the file showed it (pseudonymsRecordedUpToUtc).");
        RuleFor(x => x.ExpectedVersion).GreaterThan(0)
            .WithMessage("Send the version of the attachment you looked at; read the attachment for it if you do not have it.");
    }
}
