using FluentValidation;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Attachments.Queries.GetAttachmentsByOwner;

/// <summary>A record of a kind that can hold files (D1); any other is refused before anything is looked up.</summary>
public sealed class GetAttachmentsByOwnerValidator : AbstractValidator<GetAttachmentsByOwnerQuery>
{
    public GetAttachmentsByOwnerValidator()
    {
        RuleFor(x => x.OwnerType).Must(AttachmentOwnerTypes.IsKnown).WithMessage("Files are not kept on this kind of record.");
        RuleFor(x => x.OwnerId).NotEmpty().WithMessage("Choose the record whose files to list.");
    }
}
