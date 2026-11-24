using FluentValidation;

namespace Modules.Records.Application.Charges.Commands.UpdateCharge;

public sealed class UpdateChargeCommandValidator : AbstractValidator<UpdateChargeCommand>
{
    public UpdateChargeCommandValidator()
    {
        RuleFor(x => x.ChargeId).NotEmpty();
        RuleFor(x => x.OffenseName).NotEmpty().MaximumLength(200);
        // NIBRS fields are blank for a charge NIBRS does not collect (traffic offenses other than DUI).
        RuleFor(x => x.UcrCategory).MaximumLength(50);
        RuleFor(x => x.UcrCode).NibrsOffenseCode();
        RuleFor(x => x.NibrsGroup).NibrsGroupOf(x => x.UcrCode);
        RuleFor(x => x.CrimeAgainst).CrimeAgainstOf(x => x.UcrCode);
        RuleFor(x => x.OffenseLevel).IsInEnum();
        RuleFor(x => x.StatuteCode).StatuteCode();
        RuleFor(x => x.StatuteCitation).StatuteCitation();
        RuleFor(x => x.DpsOffenseCode).DpsOffenseCode();
    }
}
