using FluentValidation;
using FluentValidation.Results;
using Microsoft.Extensions.Options;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Attachments.Commands.AddAttachment;

/// <summary>
/// What an upload must be before anything about its record is asked (roadmap 1.8, "Upload" step 2): one of the eight owner
/// types (D3; the index records since PR 4c), a label (<see cref="AttachmentDetailRules"/>), a file within the agency's size and, for a demo account,
/// the demo's (A6, D29), whose bytes are a kind the agency takes (D9). Nothing here depends on the record, so a record the user
/// may not see is still answered "not found" by the handler, and nothing is written or sent (A11).
/// </summary>
public sealed class AddAttachmentValidator : AbstractValidator<AddAttachmentCommand>
{
    /// <summary>
    /// The error code of a file over the agency's or the demo's limit, which the upload route answers as 413
    /// <c>too-large</c> (A6), the code the route's own host limit answers with.
    /// </summary>
    public const string TooLargeCode = "too-large";

    public AddAttachmentValidator(
        IApplicationDbContextFactory dbFactory,
        ITenantProvider tenant,
        ICurrentUserContext currentUser,
        IOptions<DemoRateLimitOptions> demo)
    {
        RuleFor(x => x.OwnerType)
            .Must(AttachmentOwnerTypes.IsKnown)
            .WithMessage(AttachmentOwnerRules.UnsupportedOwnerMessage);
        RuleFor(x => x.OwnerId).NotEmpty().WithMessage("Choose the record to attach the file to.");

        AttachmentDetailRules.AddTextRules(this, x => x.Title, x => x.Description, x => x.TakenAtUtc);

        RuleFor(x => x.Upload)
            .Cascade(CascadeMode.Stop)
            .NotNull().WithMessage("Choose a file to attach.")
            .Must(u => u.Length > 0).WithMessage(RecordFileTypes.EmptyMessage)
            .Must(u => FileNameError(u.DeclaredFileName) is null)
            .WithMessage(x => FileNameError(x.Upload.DeclaredFileName)!);

        // The agency's settings, read once, for the type and the file. Only once the upload is there and not empty: the file
        // is read only when every cheaper rule on it has passed.
        RuleFor(x => x).CustomAsync(async (command, context, cancellationToken) =>
        {
            await using var lease = dbFactory.Create();
            var db = lease.Context;
            var agencyId = tenant.GetAgencyId();
            var settings = await AttachmentSettings.ReadAsync(db, agencyId, cancellationToken);

            await AttachmentDetailRules.CheckTypeAsync(
                db, agencyId, settings, command.TypeCode, nameof(AddAttachmentCommand.TypeCode), context, cancellationToken);

            if (command.Upload is not { Length: > 0 } upload || FileNameError(upload.DeclaredFileName) is not null)
                return;

            if (upload.Length > settings.MaxFileBytes)
            {
                context.AddFailure(TooLarge($"The file is larger than this agency accepts ({settings.MaxFileMegabytes} MB)."));
                return;
            }
            var demoLimit = demo.Value.MaxAttachmentBytes;
            if (currentUser.IsDemoUser && demoLimit > 0 && upload.Length > demoLimit)
            {
                context.AddFailure(TooLarge($"Demo accounts can attach files of up to {Megabytes(demoLimit)} MB."));
                return;
            }

            var check = await upload.CheckAsync(settings.FileKinds, cancellationToken);
            // A kind the agency does not take is said first, whatever else is wrong with the file (a PDF refused for its
            // content, where PDFs are not taken at all).
            // Both are the kind refusal a client acts on (415 over HTTP): a kind the agency leaves out, and bytes that are no
            // kind of record file. A PDF or a document refused for what it holds stays an ordinary validation failure: its kind is taken.
            if (check.Kind is { } kind && !settings.Allows(kind))
                context.AddFailure(new ValidationFailure(nameof(AddAttachmentCommand.Upload),
                    $"This agency does not take {AttachmentSettingValues.FileKindLabel(kind)} as attachments.")
                { ErrorCode = AttachmentRefusalCodes.KindNotAllowed });
            else if (check.Refusal == RecordFileRefusal.NotARecordFile)
                context.AddFailure(new ValidationFailure(nameof(AddAttachmentCommand.Upload), RecordFileTypes.RefusalMessage(check.Refusal, settings.FileKinds))
                { ErrorCode = AttachmentRefusalCodes.KindNotAllowed });
            else if (!check.IsAccepted)
                context.AddFailure(new ValidationFailure(nameof(AddAttachmentCommand.Upload), RecordFileTypes.RefusalMessage(check.Refusal, settings.FileKinds)));
        });
    }

    private static ValidationFailure TooLarge(string message) =>
        new(nameof(AddAttachmentCommand.Upload), message) { ErrorCode = TooLargeCode };

    private static string Megabytes(long bytes) =>
        (bytes / (1024d * 1024d)).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>
    /// What is wrong with the name the file had, once its folders and control characters are gone (D4), or null: nothing
    /// left, or too long. The cleaned name is what is stored; the name a client sent is never used to serve the file.
    /// </summary>
    private static string? FileNameError(string? declared)
    {
        try
        {
            Attachment.CleanFileName(declared);
            return null;
        }
        catch (DomainException refused)
        {
            return refused.Message;
        }
    }
}
