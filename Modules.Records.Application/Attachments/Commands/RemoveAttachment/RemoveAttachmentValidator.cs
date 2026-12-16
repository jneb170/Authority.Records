using FluentValidation;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Attachments.Commands.RemoveAttachment;

/// <summary>The reason's rules, as the aggregate holds them (D8), answered before anything about the attachment is asked.</summary>
public sealed class RemoveAttachmentValidator : AbstractValidator<RemoveAttachmentCommand>
{
    public RemoveAttachmentValidator()
    {
        RuleFor(x => x.AttachmentId).NotEmpty().WithMessage("Choose the attachment to remove.");
        RuleFor(x => x.Reason)
            .Cascade(CascadeMode.Stop)
            .Must(r => (r?.Trim().Length ?? 0) >= Attachment.RemovedReasonMinLength)
            .WithMessage($"Say why the attachment is being removed, in at least {Attachment.RemovedReasonMinLength} characters.")
            .Must(r => r.Trim().Length <= Attachment.RemovedReasonMaxLength)
            .WithMessage($"The reason cannot be longer than {Attachment.RemovedReasonMaxLength} characters.")
            .Must(r => !Attachment.HasControlCharacter(r.Trim(), multiLine: true))
            .WithMessage("The reason cannot hold control characters or text-direction marks.");
    }
}
