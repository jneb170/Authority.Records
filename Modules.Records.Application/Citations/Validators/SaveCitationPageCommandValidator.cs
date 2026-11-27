using Modules.Records.Domain.Common;
using FluentValidation;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Citations.Commands.SaveCitationPage;
using Modules.Records.Application.Common;
using Modules.Records.Application.Names.Validators;

namespace Modules.Records.Application.Citations.Validators;

public sealed class SaveCitationPageCommandValidator : AbstractValidator<SaveCitationPageCommand>
{
    /// <summary>The width of <c>Citations.CitationNum</c> (<c>CitationConfiguration</c>).</summary>
    public const int CitationNumMaxLength = 50;

    public SaveCitationPageCommandValidator(IAgencyWallClock agencyClock, IApplicationDbContextFactory? dbFactory = null)
    {
        RuleFor(x => x.CitationId)
            .NotEmpty().WithMessage("Citation is required.");

        RuleFor(x => x.Description)
            .MaximumLength(500).WithMessage("Description must not exceed 500 characters.");

        RuleFor(x => x.CitationNum)
            .MaximumLength(CitationNumMaxLength).WithMessage($"Citation number must not exceed {CitationNumMaxLength} characters.");

        RuleFor(x => x.IssueDate)
            .NotEmpty().WithMessage("Issue date is required.")
            // A time typed in this save is read in the zone the screen showed, under the agency's policy, and compared
            // as an instant (#134). One carried over unchanged keeps its own zone and is not checked again.
            .CustomAsync(async (at, context, cancellationToken) =>
            {
                var cmd = context.InstanceToValidate;
                if (await EntryTimeValidation.IsEnteredAsync(dbFactory, db => db.Citations.Where(c => c.Id == cmd.CitationId).Select(c => new StoredRecordTime(c.IssueDate, c.IssuedAtUtc, c.IssuedAtOffsetMinutes)), at, cmd.IssueDateChoice, cancellationToken))
                    EntryTimeValidation.AddFailures(context, agencyClock, at, cmd.EntryTimeZoneId, cmd.IssueDateChoice, "Issue time cannot be in the future.");
            });

        RuleFor(x => x.IncidentIdsToAdd)
            .Must(ids => ids is null || ids.All(id => id != Guid.Empty))
            .WithMessage("Incident add operations must reference valid incidents.");

        RuleFor(x => x.IncidentIdsToRemove)
            .Must(ids => ids is null || ids.All(id => id != Guid.Empty))
            .WithMessage("Incident remove operations must reference valid incidents.");

        RuleFor(x => x.ChargeIdsToAdd)
            .Must(ids => ids is null || ids.All(id => id != Guid.Empty))
            .WithMessage("Charge add operations must reference valid charges.");

        RuleFor(x => x.ChargeIdsToRemove)
            .Must(ids => ids is null || ids.All(id => id != Guid.Empty))
            .WithMessage("Charge remove operations must reference valid charges.");

        // The defendant as they were holds what a name holds, under the name's rules (1.25 PR 6, as an arrest's arrestee).
        RuleFor(x => x.AtTimeOfName!).SetValidator(new NameSnapshotInputValidator(agencyClock)).When(x => x.AtTimeOfName is not null);

        RuleFor(x => x.OfficerProfile!).SetValidator(new CitationOfficerProfileInputValidator()).When(x => x.OfficerProfile is not null);

        RuleFor(x => x.Vehicle!).SetValidator(new CitationVehicleInputValidator()).When(x => x.Vehicle is not null);

        RuleFor(x => x.TexasDetails!).SetValidator(new CitationTexasDetailsInputValidator()).When(x => x.TexasDetails is not null);

        RuleFor(x => x.OffenseDetails!).SetValidator(new CitationOffenseDetailsInputValidator()).When(x => x.OffenseDetails is not null);

        RuleFor(x => x.ViolationFlags)
            .Must(flags => flags is null || flags.All(Enum.IsDefined))
            .WithMessage("One or more violation flags are not recognized.");

        RuleFor(x => x.EntryTimeZoneId)
            .Must(EntryTimeZone.IsValid)
            .WithMessage(EntryTimeZone.InvalidMessage);

        // The column is character varying(50): PostgreSQL refuses a longer value, SQLite never did (roadmap 1.6D).
        RuleFor(x => x.CitationNum)
            .MaximumLength(50).WithMessage("Citation number cannot exceed 50 characters.");
    }
}
