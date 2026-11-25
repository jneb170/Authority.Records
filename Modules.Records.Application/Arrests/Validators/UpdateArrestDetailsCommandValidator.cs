using Modules.Records.Domain.Common;
using Modules.Records.Application.Common;
using FluentValidation;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Arrests.Commands.UpdateArrestDetails;

namespace Modules.Records.Application.Arrests.Validators;

public sealed class UpdateArrestDetailsCommandValidator : AbstractValidator<UpdateArrestDetailsCommand>
{
    public UpdateArrestDetailsCommandValidator(IAgencyWallClock agencyClock, IApplicationDbContextFactory? dbFactory = null)
    {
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

        RuleFor(x => x.EntryTimeZoneId)
            .Must(EntryTimeZone.IsValid)
            .WithMessage(EntryTimeZone.InvalidMessage);

        When(x => x.AtTimeOfName is not null, () =>
        {
            RuleFor(x => x.AtTimeOfName!.NameType)
                .NotEmpty().WithMessage("At Time Of name type is required.");

            RuleFor(x => x.AtTimeOfName!.LastOrBusinessName)
                .NotEmpty().WithMessage("At Time Of last or business name is required.");
        });
    }
}
