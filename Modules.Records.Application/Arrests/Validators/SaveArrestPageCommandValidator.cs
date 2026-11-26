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

        // The arrest page marks the arrest type required when the agency's picklist setting says so (1.25 slice B:
        // the page's rule, held here so every client meets it).
        RuleFor(x => x.ArrestTypeId)
            .MustAsync(async (cmd, typeId, cancellationToken) =>
                typeId is not null || dbFactory is null || !await ArrestTypeRequiredAsync(dbFactory, cmd.ArrestId, cancellationToken))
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

        When(x => x.AtTimeOfName is not null, () =>
        {
            RuleFor(x => x.AtTimeOfName!.NameType)
                .NotEmpty().WithMessage("At Time Of name type is required.");

            RuleFor(x => x.AtTimeOfName!.LastOrBusinessName)
                .NotEmpty().WithMessage("At Time Of last or business name is required.");

            // The arrestee as they were holds what a name holds, under the name's rules (1.25 slice B: the page's
            // inputs bounded these; a client is not behind them). The same widths as the snapshot's columns.
            this.AddNameTypeRule(x => x.AtTimeOfName!.NameType);
            this.AddIdentityLengthRules(x => x.AtTimeOfName!.PlaceOfBirth, x => x.AtTimeOfName!.FbiNumber, x => x.AtTimeOfName!.LocalNumber);
            this.AddBirthNotInFutureRule(x => x.AtTimeOfName!.DateOfBirth, agencyClock);
            this.AddDeceasedAfterBirthRule(x => x.AtTimeOfName!.DateOfBirth, x => x.AtTimeOfName!.DeceasedDate);
            RuleFor(x => x.AtTimeOfName!.LastOrBusinessName).MaximumLength(250).WithMessage("Last/Business name must not exceed 250 characters.");
            RuleFor(x => x.AtTimeOfName!.FirstName).MaximumLength(100).WithMessage("First name must not exceed 100 characters.");
            RuleFor(x => x.AtTimeOfName!.MiddleName).MaximumLength(100).WithMessage("Middle name must not exceed 100 characters.");
            RuleFor(x => x.AtTimeOfName!.DriversLicenseNumber).MaximumLength(50).WithMessage("Driver's license number must not exceed 50 characters.");
            RuleFor(x => x.AtTimeOfName!.PrimaryPhone).MaximumLength(25).WithMessage("Primary phone must not exceed 25 characters.");
            RuleFor(x => x.AtTimeOfName!.PrimaryPhoneExtension).MaximumLength(10).WithMessage("Primary phone extension must not exceed 10 characters.");
            RuleFor(x => x.AtTimeOfName!.WorkPhone).MaximumLength(25).WithMessage("Work phone must not exceed 25 characters.");
            RuleFor(x => x.AtTimeOfName!.WorkPhoneExtension).MaximumLength(10).WithMessage("Work phone extension must not exceed 10 characters.");
            RuleFor(x => x.AtTimeOfName!.OtherPhone).MaximumLength(25).WithMessage("Other phone must not exceed 25 characters.");
            RuleFor(x => x.AtTimeOfName!.OtherPhoneExtension).MaximumLength(10).WithMessage("Other phone extension must not exceed 10 characters.");
            RuleFor(x => x.AtTimeOfName!.SocialSecurityNumber).ValidSocialSecurityNumber();
            RuleFor(x => x.AtTimeOfName!.HeightInches).InclusiveBetween(1, 120).WithMessage("Height must be between 1 and 120 inches.");
            RuleFor(x => x.AtTimeOfName!.WeightLbs).InclusiveBetween(1, 1000).WithMessage("Weight must be between 1 and 1000 lbs.");
            RuleFor(x => x.AtTimeOfName!.PrimaryAddress!.Address).MaximumLength(500).WithMessage("The primary address must not exceed 500 characters.")
                .When(x => x.AtTimeOfName!.PrimaryAddress is not null);
            RuleFor(x => x.AtTimeOfName!.SecondaryAddress!.Address).MaximumLength(500).WithMessage("The secondary address must not exceed 500 characters.")
                .When(x => x.AtTimeOfName!.SecondaryAddress is not null);
        });

        RuleFor(x => x.EntryTimeZoneId)
            .Must(EntryTimeZone.IsValid)
            .WithMessage(EntryTimeZone.InvalidMessage);
    }

    /// <summary>Whether the agency the arrest belongs to requires an arrest type (its <see cref="PicklistTypes.ArrestType"/> setting).</summary>
    private static async Task<bool> ArrestTypeRequiredAsync(IApplicationDbContextFactory dbFactory, Guid arrestId, CancellationToken cancellationToken)
    {
        await using var lease = dbFactory.Create();
        var db = lease.Context;
        return await (
            from arrest in db.Arrests
            where arrest.Id == arrestId
            join setting in db.PicklistSettings on arrest.AgencyId equals setting.AgencyId
            where setting.PicklistType == PicklistTypes.ArrestType && setting.IsRequired
            select setting.Id).AnyAsync(cancellationToken);
    }
}
