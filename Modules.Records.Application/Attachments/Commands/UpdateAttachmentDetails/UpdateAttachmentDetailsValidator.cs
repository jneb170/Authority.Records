using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Attachments.Commands.UpdateAttachmentDetails;

/// <summary>
/// The label's rules, as an upload's (<see cref="AttachmentDetailRules"/>), and a version. A type no longer on the agency's
/// list may stay on a file that already has it: only a new type must come from the list. Nothing is written or sent (A11).
/// </summary>
public sealed class UpdateAttachmentDetailsValidator : AbstractValidator<UpdateAttachmentDetailsCommand>
{
    public UpdateAttachmentDetailsValidator(IApplicationDbContextFactory dbFactory, ITenantProvider tenant)
    {
        RuleFor(x => x.AttachmentId).NotEmpty().WithMessage("Choose the attachment to change.");
        RuleFor(x => x.ExpectedVersion).GreaterThan(0)
            .WithMessage("Send the version of the attachment your edit began with; read the attachment for it if you do not have it.");

        AttachmentDetailRules.AddTextRules(this, x => x.Title, x => x.Description, x => x.TakenAtUtc);

        RuleFor(x => x).CustomAsync(async (command, context, cancellationToken) =>
        {
            await using var lease = dbFactory.Create();
            var db = lease.Context;
            var agencyId = tenant.GetAgencyId();
            var settings = await AttachmentSettings.ReadAsync(db, agencyId, cancellationToken);
            // The file's own type, kept as it is, is not asked again. Read through the agency filter, so another agency's id
            // keeps nothing; the handler answers it "not found".
            var current = await db.Attachments.AsNoTracking()
                .Where(a => a.Id == command.AttachmentId).Select(a => a.TypeCode).FirstOrDefaultAsync(cancellationToken);
            var code = string.IsNullOrWhiteSpace(command.TypeCode) ? null : command.TypeCode.Trim();
            if (code is not null && code == current)
                return;

            await AttachmentDetailRules.CheckTypeAsync(
                db, agencyId, settings, command.TypeCode, nameof(UpdateAttachmentDetailsCommand.TypeCode), context, cancellationToken);
        });
    }
}
