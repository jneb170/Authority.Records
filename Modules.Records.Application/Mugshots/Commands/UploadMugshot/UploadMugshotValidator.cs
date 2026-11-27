using Modules.Records.Application.Mugshots;
using FluentValidation;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Mugshots.Commands.UploadMugshot;

public sealed class UploadMugshotValidator : AbstractValidator<UploadMugshotCommand>
{
    public UploadMugshotValidator()
    {
        RuleFor(x => x.OwnerId).NotEmpty();
        RuleFor(x => x.OwnerType)
            .Must(MugshotOwnerTypes.IsSupported)
            .WithMessage("A supported mugshot owner type is required.");

        RuleFor(x => x.FileName)
            .NotEmpty()
            .MaximumLength(255);

        RuleFor(x => x.ContentType)
            .Must(contentType => MugshotImages.ContentTypes.Contains(contentType, StringComparer.OrdinalIgnoreCase))
            .WithMessage("Only JPEG, PNG, and WebP mugshot uploads are supported.");

        RuleFor(x => x.Content)
            .Cascade(CascadeMode.Stop)
            .NotNull()
            .Must(content => content.Length > 0)
            .WithMessage("Mugshot content is required.")
            .Must(content => content.Length <= MugshotImages.MaxBytes)
            .WithMessage("Mugshot uploads must be 5 MB or smaller.")
            // The declared type is the client's word: the file must begin as that type of image does (1.25 PR 12b), so
            // what is stored and later served as an image is one.
            .Must((command, content) => string.Equals(MugshotImages.DetectContentType(content), command.ContentType, StringComparison.OrdinalIgnoreCase))
            .WithMessage("The file is not a JPEG, PNG or WebP image of the type it says it is.");
    }
}
