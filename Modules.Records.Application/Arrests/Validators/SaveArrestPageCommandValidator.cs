using Modules.Records.Domain.Common;
using FluentValidation;
using Modules.Records.Application.Names.Validators;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Arrests.Commands.SaveArrestPage;
using Modules.Records.Application.Common;
using Microsoft.EntityFrameworkCore;

namespace Modules.Records.Application.Arrests.Validators;

public sealed class SaveArrestPageCommandValidator : AbstractValidator<SaveArrestPageCommand>
{
    /// <summary>The width of <c>Arrests.ArrestNum</c> (<c>ArrestConfiguration</c>).</summary>
    public const int ArrestNumMaxLength = 50;

    public SaveArrestPageCommandValidator(IAgencyWallClock agencyClock, IApplicationDbContextFactory? dbFactory = null)
    {
        RuleFor(x => x.ArrestId)
            .NotEmpty().WithMessage("Arrest is required.");
        RuleFor(x => x.ExpectedVersion).RequiredRecordVersion();

        RuleFor(x => x.NameId)
            .NotEmpty().WithMessage("Linked name is required.");

        RuleFor(x => x.ArrestedAt)
            .NotEmpty().WithMessage("Arrest date is required.")
            // A time typed in this save is read in the zone the screen showed, under the agency's policy, and compared
            // as an instant (#134). One carried over unchanged keeps its own zone and is not checked again.
            .CustomAsync(async (at, context, cancellationToken) =>
            {
                var cmd = context.InstanceToValidate;
                // With "time unknown" only the date is stored (midnight), so only the date is checked, as on create.
                var dateOnly = cmd.ArrestedAtTimeUnknown == true;
                var entered = dateOnly ? at.Date : at;
                var choice = dateOnly ? null : cmd.ArrestedAtChoice;
                if (await EntryTimeValidation.IsEnteredAsync(dbFactory, db => db.Arrests.Where(a => a.Id == cmd.ArrestId).Select(a => new StoredRecordTime(a.ArrestedAt, a.ArrestedAtUtc, a.ArrestedAtOffsetMinutes)), entered, choice, cancellationToken))
                    EntryTimeValidation.AddFailures(context, agencyClock, entered, cmd.EntryTimeZoneId, choice, "Arrest time cannot be in the future.");
            });

        // Where the agency's ArrestType picklist setting requires a type, an arrest that is not yet final is saved without
        // one and the page warns (the readiness checklist lists it); finalizing is refused without one
        // (FinalizeArrestHandler). Only a final arrest's save is refused without a type, so finality is never left
        // holding an arrest the rule would refuse (usability item 7, "warn, don't block, on drafts"; 1.25 slice B held
        // the rule here so every client meets it).
        RuleFor(x => x.ArrestTypeId)
            .MustAsync(async (cmd, typeId, cancellationToken) =>
                typeId is not null || dbFactory is null || !await FinalAndArrestTypeRequiredAsync(dbFactory, cmd.ArrestId, cancellationToken))
            .WithMessage("Arrest type is required.");

        RuleFor(x => x.IncidentIdsToAdd)
            .Must(ids => ids is null || ids.All(id => id != Guid.Empty))
            .WithMessage("Incident add operations must reference valid incidents.");

        RuleFor(x => x.IncidentIdsToRemove)
            .Must(ids => ids is null || ids.All(id => id != Guid.Empty))
            .WithMessage("Incident remove operations must reference valid incidents.");

        RuleFor(x => x.IncidentIdsToRemove)
            .Must((cmd, ids) => ids is null || !cmd.PrimaryIncidentId.HasValue || !ids.Contains(cmd.PrimaryIncidentId.Value))
            .WithMessage("The primary incident cannot be removed from the arrest's linked incidents.");

        RuleFor(x => x.ChargeIdsToAdd)
            .Must(ids => ids is null || ids.All(id => id != Guid.Empty))
            .WithMessage("Charge add operations must reference valid charges.");

        RuleFor(x => x.ChargeIdsToRemove)
            .Must(ids => ids is null || ids.All(id => id != Guid.Empty))
            .WithMessage("Charge remove operations must reference valid charges.");

        this.ArrestCharges(x => x.Charges, x => x.ArrestedAt);
        RuleFor(x => x.Charges)
            .Must((cmd, charges) => charges is null || cmd.ChargeIdsToAdd is not { Count: > 0 } && cmd.ChargeIdsToRemove is not { Count: > 0 })
            .WithMessage("Send the whole list of charges, or the charges to add and remove, not both.");

        // The arrestee as they were holds what a name holds, under the name's rules (1.25 slice B: the page's inputs
        // bounded these; a client is not behind them). The same widths as the snapshot's columns.
        RuleFor(x => x.AtTimeOfName!).SetValidator(new NameSnapshotInputValidator(agencyClock)).When(x => x.AtTimeOfName is not null);

        RuleFor(x => x.RefreshAtTimeOfName)
            .Must((cmd, refresh) => !refresh || cmd.AtTimeOfName is null)
            .WithMessage("Send the arrestee as they were, or copy them afresh from the name, not both.");

        RuleFor(x => x.ArrestNum)
            .MaximumLength(ArrestNumMaxLength).WithMessage($"Arrest number must not exceed {ArrestNumMaxLength} characters.");

        RuleFor(x => x.EntryTimeZoneId)
            .Must(EntryTimeZone.IsValid)
            .WithMessage(EntryTimeZone.InvalidMessage);
    }

    /// <summary>
    /// Whether the arrest is final and the agency it belongs to requires an arrest type (its
    /// <see cref="PicklistTypes.ArrestType"/> setting): only then does a save need one.
    /// </summary>
    private static async Task<bool> FinalAndArrestTypeRequiredAsync(IApplicationDbContextFactory dbFactory, Guid arrestId, CancellationToken cancellationToken)
    {
        await using var lease = dbFactory.Create();
        var db = lease.Context;
        return await (
            from arrest in db.Arrests
            where arrest.Id == arrestId && arrest.IsFinalized
            join setting in db.PicklistSettings on arrest.AgencyId equals setting.AgencyId
            where setting.PicklistType == PicklistTypes.ArrestType && setting.IsRequired
            select setting.Id).AnyAsync(cancellationToken);
    }
}
