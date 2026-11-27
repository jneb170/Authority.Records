using FluentValidation;
using Modules.Records.Application.Common.Locks;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.ProtectionOrders;

namespace Modules.Records.Application.ProtectionOrders.Commands;

/// <summary>
/// The shape of an order's details (roadmap 1.18): required fields, lengths, counts and known values, so a client is told
/// which field is wrong. The aggregate checks the same rules and the date order; the handler checks picklist ids, the
/// state gate and names.
/// </summary>
public sealed class ProtectionOrderDetailsValidator : AbstractValidator<ProtectionOrderDetails>
{
    public ProtectionOrderDetailsValidator()
    {
        RuleFor(x => x.TypeId).NotEmpty().WithMessage("Choose the order's type.");
        RuleFor(x => x.IssuingCourtName).NotEmpty().WithMessage("The issuing court is required.")
            .MaximumLength(ProtectionOrder.CourtNameMaxLength);
        RuleFor(x => x.IssuingCourtOri).Length(ProtectionOrder.CourtOriLength)
            .Matches("^[A-Za-z0-9]+$").WithMessage("The court's ORI is nine letters and digits.")
            .When(x => !string.IsNullOrWhiteSpace(x.IssuingCourtOri));
        RuleFor(x => x.IssuingState).Length(2).When(x => !string.IsNullOrWhiteSpace(x.IssuingState));
        RuleFor(x => x.JudgeName).MaximumLength(ProtectionOrder.JudgeNameMaxLength);
        RuleFor(x => x.CourtCaseNumber).MaximumLength(ProtectionOrder.CourtCaseNumberMaxLength);
        RuleFor(x => x.IssuedOn).NotEmpty().WithMessage("The issue date is required.");
        RuleFor(x => x.ReceivedOn).NotEmpty().WithMessage("The date received is required.");
        RuleFor(x => x.EffectiveOn).GreaterThanOrEqualTo(x => x.IssuedOn)
            .When(x => x.EffectiveOn is not null).WithMessage("The effective date cannot be before the issue date.");
        RuleFor(x => x.ReceivedFrom).IsInEnum();
        RuleFor(x => x.BradyIndicator).IsInEnum();
        RuleFor(x => x.OtherTerms).MaximumLength(ProtectionOrder.OtherTermsMaxLength);
        RuleFor(x => x.RestrainedAddress!).SetValidator(new PostalAddressValidator()).When(x => x.RestrainedAddress is not null);

        RuleFor(x => x.Parties).Cascade(CascadeMode.Stop).NotNull()
            .Must(p => p.Count(x => x.Role == ProtectionOrderPartyRole.Restrained) == 1)
            .WithMessage("An order restrains exactly one person. An order that restrains both sides is two orders.")
            .Must(p => p.Count(x => x.Role == ProtectionOrderPartyRole.Protected) is >= 1 and <= ProtectionOrder.MaxProtectedParties)
            .WithMessage($"An order protects one to {ProtectionOrder.MaxProtectedParties} people.")
            .Must(p => p.Select(x => x.NameId).Distinct().Count() == p.Count)
            .WithMessage("A person may be named on an order only once.");
        RuleForEach(x => x.Parties).ChildRules(party =>
        {
            party.RuleFor(p => p.NameId).NotEmpty().WithMessage("Each party must be a person in the name index.");
            party.RuleFor(p => p.Role).IsInEnum();
            party.RuleFor(p => p.NameAsOnOrder).MaximumLength(ProtectionOrder.NameAsOnOrderMaxLength);
        });

        RuleFor(x => x.Conditions).Cascade(CascadeMode.Stop).NotNull()
            .Must(c => c.Count <= ProtectionOrder.MaxConditions).WithMessage($"An order holds at most {ProtectionOrder.MaxConditions} conditions.")
            .Must(c => c.Select(x => x.ConditionId).Distinct().Count() == c.Count).WithMessage("A condition may be listed once.");
        RuleForEach(x => x.Conditions).ChildRules(condition =>
        {
            condition.RuleFor(c => c.ConditionId).NotEmpty();
            condition.RuleFor(c => c.AppliesTo).IsInEnum();
            condition.RuleFor(c => c.Details).MaximumLength(ProtectionOrder.ConditionDetailsMaxLength);
        });

        RuleFor(x => x.Places).Cascade(CascadeMode.Stop).NotNull()
            .Must(p => p.Count <= ProtectionOrder.MaxPlaces).WithMessage($"An order holds at most {ProtectionOrder.MaxPlaces} protected places.");
        RuleForEach(x => x.Places).ChildRules(place =>
        {
            place.RuleFor(p => p.Kind).IsInEnum();
            place.RuleFor(p => p.MinimumDistance).GreaterThan(0).LessThanOrEqualTo(ProtectionOrder.MaxDistance)
                .When(p => p.MinimumDistance is not null);
            place.RuleFor(p => p.DistanceUnit).NotNull().When(p => p.MinimumDistance is not null)
                .WithMessage("A minimum distance needs its unit.");
            place.RuleFor(p => p.DistanceUnit).Null().When(p => p.MinimumDistance is null)
                .WithMessage("A unit is given only with a minimum distance.");
        });
    }
}

public sealed class PostalAddressValidator : AbstractValidator<PostalAddress>
{
    public PostalAddressValidator()
    {
        RuleFor(x => x.Street).MaximumLength(PostalAddress.StreetMaxLength);
        RuleFor(x => x.City).MaximumLength(PostalAddress.CityMaxLength);
        RuleFor(x => x.State).Length(2).When(x => !string.IsNullOrWhiteSpace(x.State));
        RuleFor(x => x.Zip).MaximumLength(PostalAddress.ZipMaxLength);
        RuleFor(x => x.County).MaximumLength(PostalAddress.CountyMaxLength);
        RuleFor(x => x.CountyCode).MaximumLength(PostalAddress.CountyCodeMaxLength);
    }
}

public sealed class CreateProtectionOrderCommandValidator : AbstractValidator<CreateProtectionOrderCommand>
{
    public CreateProtectionOrderCommandValidator()
    {
        RuleFor(x => x.Details).NotNull().SetValidator(new ProtectionOrderDetailsValidator());
        RuleFor(x => x.Expiry).NotNull();
        RuleFor(x => x.Expiry.Kind).IsInEnum().When(x => x.Expiry is not null);
        RuleFor(x => x.Expiry.ExpiresOn).NotNull().WithMessage("An expiry date is required when the order states one.")
            .When(x => x.Expiry is { Kind: ProtectionOrderExpiryKind.Date });
        RuleFor(x => x.Expiry.ExpiresOn).Null().WithMessage("An expiry date is recorded only when the order states one.")
            .When(x => x.Expiry is not null && x.Expiry.Kind != ProtectionOrderExpiryKind.Date);
        RuleFor(x => x.Expiry.ExpiresAtTime).Null().WithMessage("An expiry time is recorded only with an expiry date.")
            .When(x => x.Expiry is not null && x.Expiry.Kind != ProtectionOrderExpiryKind.Date);
        RuleFor(x => x.Expiry.ExpiresOn).GreaterThan(x => x.Details.IssuedOn)
            .WithMessage("The expiry date must be after the issue date.")
            .When(x => x.Expiry is { ExpiresOn: not null } && x.Details is not null);
    }
}

public sealed class UpdateProtectionOrderCommandValidator : AbstractValidator<UpdateProtectionOrderCommand>
{
    public UpdateProtectionOrderCommandValidator()
    {
        RuleFor(x => x.ProtectionOrderId).NotEmpty();
        RuleFor(x => x.Details).NotNull().SetValidator(new ProtectionOrderDetailsValidator());
    }
}

public sealed class UpdateProtectionOrderConfidentialDetailsCommandValidator : AbstractValidator<UpdateProtectionOrderConfidentialDetailsCommand>
{
    public UpdateProtectionOrderConfidentialDetailsCommandValidator()
    {
        RuleFor(x => x.ProtectionOrderId).NotEmpty();
        RuleFor(x => x.Contacts).Cascade(CascadeMode.Stop).NotNull()
            .Must(c => c.Select(x => x.PartyId).Distinct().Count() == c.Count).WithMessage("Each protected person's details may be given once.");
        RuleForEach(x => x.Contacts).ChildRules(contact =>
        {
            contact.RuleFor(c => c.PartyId).NotEmpty();
            contact.RuleFor(c => c.Address!).SetValidator(new PostalAddressValidator()).When(c => c.Address is not null);
            contact.RuleFor(c => c.WorkplaceAddress!).SetValidator(new PostalAddressValidator()).When(c => c.WorkplaceAddress is not null);
            contact.RuleFor(c => c.Phone).MaximumLength(ProtectionOrder.PhoneMaxLength);
            contact.RuleFor(c => c.WorkplaceName).MaximumLength(ProtectionOrder.WorkplaceNameMaxLength);
            contact.RuleFor(c => c.ChildCareOrSchool).MaximumLength(ProtectionOrder.ChildCareOrSchoolMaxLength);
        });
        RuleFor(x => x.Places).Cascade(CascadeMode.Stop).NotNull()
            .Must(p => p.Select(x => x.PlaceId).Distinct().Count() == p.Count).WithMessage("Each place's description may be given once.");
        RuleForEach(x => x.Places).ChildRules(place =>
        {
            place.RuleFor(p => p.PlaceId).NotEmpty();
            place.RuleFor(p => p.Description).MaximumLength(ProtectionOrder.PlaceDescriptionMaxLength);
        });
    }
}

public sealed class SoftDeleteProtectionOrderCommandValidator : AbstractValidator<SoftDeleteProtectionOrderCommand>
{
    public SoftDeleteProtectionOrderCommandValidator()
    {
        RuleFor(x => x.ProtectionOrderId).NotEmpty();
        RuleFor(x => x.Reason).NotEmpty().WithMessage("A reason is required to delete an order.")
            .MaximumLength(ProtectionOrder.DeleteReasonMaxLength);
    }
}

public sealed class TakeOverProtectionOrderLockCommandValidator : AbstractValidator<TakeOverProtectionOrderLockCommand>
{
    public TakeOverProtectionOrderLockCommandValidator()
    {
        RuleFor(x => x.ProtectionOrderId).NotEmpty();
        RuleFor(x => x.Reason).LockTakeoverReason();
    }
}
