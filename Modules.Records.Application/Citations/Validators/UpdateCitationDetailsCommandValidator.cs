using Modules.Records.Domain.Common;
using FluentValidation;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Citations.Commands.UpdateCitationDetails;
using Modules.Records.Application.Common;
using Modules.Records.Application.Names.Validators;

namespace Modules.Records.Application.Citations.Validators;

/// <summary>The issue time rules (#134) and the field rules of <see cref="SaveCitationPageCommandValidator"/> for the details-only update.</summary>
public sealed class UpdateCitationDetailsCommandValidator : AbstractValidator<UpdateCitationDetailsCommand>
{
    public UpdateCitationDetailsCommandValidator(IAgencyWallClock agencyClock, IApplicationDbContextFactory? dbFactory = null)
    {
        RuleFor(x => x.IssueDate)
            .NotEmpty().WithMessage("Issue date is required.")
            .CustomAsync(async (at, context, cancellationToken) =>
            {
                var cmd = context.InstanceToValidate;
                if (await EntryTimeValidation.IsEnteredAsync(dbFactory, db => db.Citations.Where(c => c.Id == cmd.CitationId).Select(c => new StoredRecordTime(c.IssueDate, c.IssuedAtUtc, c.IssuedAtOffsetMinutes)), at, cmd.IssueDateChoice, cancellationToken))
                    EntryTimeValidation.AddFailures(context, agencyClock, at, cmd.EntryTimeZoneId, cmd.IssueDateChoice, "Issue time cannot be in the future.");
            });

        // 1.25 PR 6: the same widths and rules as the full save, which this update had none of.
        RuleFor(x => x.CitationNum)
            .MaximumLength(SaveCitationPageCommandValidator.CitationNumMaxLength)
            .WithMessage($"Citation number must not exceed {SaveCitationPageCommandValidator.CitationNumMaxLength} characters.");
        RuleFor(x => x.AtTimeOfName!).SetValidator(new NameSnapshotInputValidator(agencyClock)).When(x => x.AtTimeOfName is not null);
        RuleFor(x => x.OfficerProfile!).SetValidator(new CitationOfficerProfileInputValidator()).When(x => x.OfficerProfile is not null);
        RuleFor(x => x.Vehicle!).SetValidator(new CitationVehicleInputValidator()).When(x => x.Vehicle is not null);
        RuleFor(x => x.TexasDetails!).SetValidator(new CitationTexasDetailsInputValidator()).When(x => x.TexasDetails is not null);

        RuleFor(x => x.EntryTimeZoneId)
            .Must(EntryTimeZone.IsValid)
            .WithMessage(EntryTimeZone.InvalidMessage);

        // The column is character varying(50): PostgreSQL refuses a longer value, SQLite never did (roadmap 1.6D).
        RuleFor(x => x.CitationNum)
            .MaximumLength(50).WithMessage("Citation number cannot exceed 50 characters.");
    }
}
