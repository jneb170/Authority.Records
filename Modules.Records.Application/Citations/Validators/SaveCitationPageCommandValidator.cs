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
    /// <summary>The width of <c>Citations.CitationNum</c> (<c>CitationConfiguration</c>).</summary>
    public const int CitationNumMaxLength = 50;

    public SaveCitationPageCommandValidator(IAgencyWallClock agencyClock, IApplicationDbContextFactory? dbFactory = null)
    {
        RuleFor(x => x.CitationId)
            .NotEmpty().WithMessage("Citation is required.");
        RuleFor(x => x.ExpectedVersion).RequiredRecordVersion();

        RuleFor(x => x.Description)
            .MaximumLength(500).WithMessage("Description must not exceed 500 characters.");

        // The citation number's column, which the page's input bounds (1.25 slice C).
        RuleFor(x => x.CitationNum)
            .MaximumLength(CitationNumMaxLength).WithMessage($"Citation number must not exceed {CitationNumMaxLength} characters.")
            // An issued citation's number identifies the charging document the defendant holds: a save cannot blank it
            // (1.25 slice C; a client that leaves the field out would otherwise clear it).
            .MustAsync(async (cmd, number, cancellationToken) =>
                !string.IsNullOrWhiteSpace(number) || dbFactory is null || !await IsIssuedAsync(dbFactory, cmd.CitationId, cancellationToken))
            .WithMessage("An issued citation keeps its citation number.");

        // Where the agency's Court picklist setting requires a court, a pending citation is saved without one and the page
        // warns (the issue check lists it); issuing is refused without one, as the law requires a court whatever the
        // setting (CitationIssueRequirements). Only an issued citation's save is refused without a court (usability
        // item 7, "warn, don't block, on drafts"; 1.25 slice C held the rule here so every client meets it).
        RuleFor(x => x.CourtId)
            .MustAsync(async (cmd, courtId, cancellationToken) =>
                courtId is not null || dbFactory is null || !await IssuedAndCourtRequiredAsync(dbFactory, cmd.CitationId, cancellationToken))
            .WithMessage("Court is required.");

        RuleFor(x => x.IssueDate)
            .NotEmpty().WithMessage("Issue date is required.")
            // A time typed in this save is read in the zone the screen showed, under the agency's policy, and compared
            // as an instant (#134). One carried over unchanged keeps its own zone and is not checked again.
            .CustomAsync(async (at, context, cancellationToken) =>
            {
                var cmd = context.InstanceToValidate;
                // With "time unknown" only the date is stored (midnight), so only the date is checked, as on create and
                // as the arrest's save does (the review of 1.25 PR 11a).
                var dateOnly = cmd.IssueTimeUnknown == true;
                var entered = dateOnly ? at.Date : at;
                var choice = dateOnly ? null : cmd.IssueDateChoice;
                if (await EntryTimeValidation.IsEnteredAsync(dbFactory, db => db.Citations.Where(c => c.Id == cmd.CitationId).Select(c => new StoredRecordTime(c.IssueDate, c.IssuedAtUtc, c.IssuedAtOffsetMinutes)), entered, choice, cancellationToken))
                    EntryTimeValidation.AddFailures(context, agencyClock, entered, cmd.EntryTimeZoneId, choice, "Issue time cannot be in the future.");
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

        RuleFor(x => x.RefreshAtTimeOfName)
            .Must((cmd, refresh) => !refresh || cmd.AtTimeOfName is null)
            .WithMessage("Send the defendant as they were, or copy them afresh from the name, not both.")
            .Must((cmd, refresh) => !refresh || cmd.DefendantNameId is not null)
            .WithMessage("Choose the defendant's name to copy them from.");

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

        // A change to an issued citation says why, unless the agency's setting makes the reason optional.
        CitationCorrectionReasonRule.Apply(this, x => x.CorrectionReason, x => x.CitationId, dbFactory);
    }

    /// <summary>Whether the citation has been issued.</summary>
    private static async Task<bool> IsIssuedAsync(IApplicationDbContextFactory dbFactory, Guid citationId, CancellationToken cancellationToken)
    {
        await using var lease = dbFactory.Create();
        return await lease.Context.Citations.AnyAsync(c => c.Id == citationId && c.IsIssued, cancellationToken);
    }

    /// <summary>
    /// Whether the citation has been issued and the agency it belongs to requires a court (its
    /// <see cref="PicklistTypes.Court"/> setting): only then does a save need one.
    /// </summary>
    private static async Task<bool> IssuedAndCourtRequiredAsync(IApplicationDbContextFactory dbFactory, Guid citationId, CancellationToken cancellationToken)
    {
        await using var lease = dbFactory.Create();
        var db = lease.Context;
        return await (
            from citation in db.Citations
            where citation.Id == citationId && citation.IsIssued
            join setting in db.PicklistSettings on citation.AgencyId equals setting.AgencyId
            where setting.PicklistType == PicklistTypes.Court && setting.IsRequired
            select setting.Id).AnyAsync(cancellationToken);
    }
}
