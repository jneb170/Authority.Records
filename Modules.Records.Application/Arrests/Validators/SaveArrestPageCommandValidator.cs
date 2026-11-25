using Modules.Records.Domain.Common;
using FluentValidation;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Arrests.Commands.SaveArrestPage;
using Modules.Records.Application.Common;

namespace Modules.Records.Application.Arrests.Validators;

public sealed class SaveArrestPageCommandValidator : AbstractValidator<SaveArrestPageCommand>
{
    public SaveArrestPageCommandValidator(IAgencyWallClock agencyClock, IApplicationDbContextFactory? dbFactory = null)
    {
        RuleFor(x => x.ArrestId)
            .NotEmpty().WithMessage("Arrest is required.");

        RuleFor(x => x.NameId)
            .NotEmpty().WithMessage("Linked name is required.");

        RuleFor(x => x.ArrestedAt)
            .NotEmpty().WithMessage("Arrest date is required.")
            // A time typed in this save is read in the zone the screen showed, under the agency's policy, and compared
            // as an instant (#134). One carried over unchanged keeps its own zone and is not checked again.
            .CustomAsync(async (at, context, cancellationToken) =>
            {
                var cmd = context.InstanceToValidate;
                if (await EntryTimeValidation.IsEnteredAsync(dbFactory, db => db.Arrests.Where(a => a.Id == cmd.ArrestId).Select(a => new StoredRecordTime(a.ArrestedAt, a.ArrestedAtUtc, a.ArrestedAtOffsetMinutes)), at, cmd.ArrestedAtChoice, cancellationToken))
                    EntryTimeValidation.AddFailures(context, agencyClock, at, cmd.EntryTimeZoneId, cmd.ArrestedAtChoice, "Arrest time cannot be in the future.");
            });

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

        When(x => x.AtTimeOfName is not null, () =>
        {
            RuleFor(x => x.AtTimeOfName!.NameType)
                .NotEmpty().WithMessage("At Time Of name type is required.");

            RuleFor(x => x.AtTimeOfName!.LastOrBusinessName)
                .NotEmpty().WithMessage("At Time Of last or business name is required.");
        });

        RuleFor(x => x.EntryTimeZoneId)
            .Must(EntryTimeZone.IsValid)
            .WithMessage(EntryTimeZone.InvalidMessage);
    }
}
