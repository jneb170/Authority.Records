using Modules.Records.Domain.Common;
using FluentValidation;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Citations.Commands.SaveCitationPage;
using Modules.Records.Application.Common;
using Modules.Records.Application.Names.Validators;
using Microsoft.EntityFrameworkCore;

namespace Modules.Records.Application.Citations.Validators;

public sealed class SaveCitationPageCommandValidator : AbstractValidator<SaveCitationPageCommand>
{
    public SaveCitationPageCommandValidator(IAgencyWallClock agencyClock, IApplicationDbContextFactory? dbFactory = null)
    {
        RuleFor(x => x.CitationId)
            .NotEmpty().WithMessage("Citation is required.");

        RuleFor(x => x.Description)
            .MaximumLength(500).WithMessage("Description must not exceed 500 characters.");

        // The citation number's column, which the page's input bounds (1.25 slice C).
        RuleFor(x => x.CitationNum)
            .MaximumLength(50).WithMessage("Citation number must not exceed 50 characters.")
            // An issued citation's number identifies the charging document the defendant holds: a save cannot blank it
            // (1.25 slice C; a client that leaves the field out would otherwise clear it).
            .MustAsync(async (cmd, number, cancellationToken) =>
                !string.IsNullOrWhiteSpace(number) || dbFactory is null || !await IsIssuedAsync(dbFactory, cmd.CitationId, cancellationToken))
            .WithMessage("An issued citation keeps its citation number.");

        // The citation page marks the court required when the agency's Court picklist setting says so (1.25 slice C:
        // the page's rule, held here so every client meets it, as for the arrest type).
        RuleFor(x => x.CourtId)
            .MustAsync(async (cmd, courtId, cancellationToken) =>
                courtId is not null || dbFactory is null || !await CourtRequiredAsync(dbFactory, cmd.CitationId, cancellationToken))
            .WithMessage("Court is required.");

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

        // The defendant as they were holds what a name holds, under the name's rules (1.25 slice C: the page's inputs
        // bounded these; a client is not behind them).
        RuleFor(x => x.AtTimeOfName!)
            .SetValidator(new NameSnapshotInputValidator(agencyClock))
            .When(x => x.AtTimeOfName is not null);

        When(x => x.OfficerProfile is not null, () =>
        {
            RuleFor(x => x.OfficerProfile!.OfficerName)
                .NotEmpty().WithMessage("Officer name is required when an officer profile is provided.")
                .MaximumLength(250).WithMessage("Officer name must not exceed 250 characters.");

            RuleFor(x => x.OfficerProfile!.Title)
                .MaximumLength(100).WithMessage("Officer title must not exceed 100 characters.");

            RuleFor(x => x.OfficerProfile!.BadgeOrIdentifier)
                .MaximumLength(50).WithMessage("Badge or identifier must not exceed 50 characters.");

            RuleFor(x => x.OfficerProfile!.UnitNumber)
                .MaximumLength(50).WithMessage("Unit number must not exceed 50 characters.");
        });

        When(x => x.Vehicle is not null, () =>
        {
            RuleFor(x => x.Vehicle!.PlateNumber)
                .MaximumLength(20).WithMessage("Plate number must not exceed 20 characters.");

            RuleFor(x => x.Vehicle!.Make)
                .MaximumLength(50).WithMessage("Make must not exceed 50 characters.");

            RuleFor(x => x.Vehicle!.Style)
                .MaximumLength(50).WithMessage("Style must not exceed 50 characters.");

            RuleFor(x => x.Vehicle!.Color)
                .MaximumLength(50).WithMessage("Color must not exceed 50 characters.");
        });

        When(x => x.TexasDetails is not null, () =>
        {
            RuleFor(x => x.TexasDetails!.DocketNumber)
                .MaximumLength(50).WithMessage("Docket number must not exceed 50 characters.");

            RuleFor(x => x.TexasDetails!.PageNumber)
                .MaximumLength(25).WithMessage("Page number must not exceed 25 characters.");
        });

        When(x => x.OffenseDetails is not null, () =>
        {
            RuleFor(x => x.OffenseDetails!.ViolationSection)
                .MaximumLength(50).WithMessage("Violation section must not exceed 50 characters.");

            RuleFor(x => x.OffenseDetails!.PrimaryViolationDescription)
                .MaximumLength(250).WithMessage("Primary violation description must not exceed 250 characters.");

            RuleFor(x => x.OffenseDetails!.NarrativeOtherViolations)
                .MaximumLength(1000).WithMessage("Other violations text must not exceed 1000 characters.");

            RuleFor(x => x.OffenseDetails!.OccurredAtText)
                .MaximumLength(250).WithMessage("Occurred-at text must not exceed 250 characters.");

            RuleFor(x => x.OffenseDetails!.ComplainantSignatureText)
                .MaximumLength(150).WithMessage("Complainant signature text must not exceed 150 characters.");

            RuleFor(x => x.OffenseDetails!.DefendantSignatureText)
                .MaximumLength(150).WithMessage("Defendant signature text must not exceed 150 characters.");

            RuleFor(x => x.OffenseDetails!.AcceptedBondNotes)
                .MaximumLength(500).WithMessage("Bond notes must not exceed 500 characters.");

            RuleFor(x => x.OffenseDetails!.ReceiptNumber)
                .MaximumLength(50).WithMessage("Receipt number must not exceed 50 characters.");

            RuleFor(x => x.OffenseDetails!.SpeedMph)
                .GreaterThanOrEqualTo(0).When(x => x.OffenseDetails!.SpeedMph.HasValue);

            RuleFor(x => x.OffenseDetails!.ZoneMph)
                .GreaterThanOrEqualTo(0).When(x => x.OffenseDetails!.ZoneMph.HasValue);
        });

        RuleFor(x => x.ViolationFlags)
            .Must(flags => flags is null || flags.All(Enum.IsDefined))
            .WithMessage("One or more violation flags are not recognized.");

        RuleFor(x => x.EntryTimeZoneId)
            .Must(EntryTimeZone.IsValid)
            .WithMessage(EntryTimeZone.InvalidMessage);
    }

    /// <summary>Whether the citation has been issued.</summary>
    private static async Task<bool> IsIssuedAsync(IApplicationDbContextFactory dbFactory, Guid citationId, CancellationToken cancellationToken)
    {
        await using var lease = dbFactory.Create();
        return await lease.Context.Citations.AnyAsync(c => c.Id == citationId && c.IsIssued, cancellationToken);
    }

    /// <summary>Whether the agency the citation belongs to requires a court (its <see cref="PicklistTypes.Court"/> setting).</summary>
    private static async Task<bool> CourtRequiredAsync(IApplicationDbContextFactory dbFactory, Guid citationId, CancellationToken cancellationToken)
    {
        await using var lease = dbFactory.Create();
        var db = lease.Context;
        return await (
            from citation in db.Citations
            where citation.Id == citationId
            join setting in db.PicklistSettings on citation.AgencyId equals setting.AgencyId
            where setting.PicklistType == PicklistTypes.Court && setting.IsRequired
            select setting.Id).AnyAsync(cancellationToken);
    }
}
