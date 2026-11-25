using FluentValidation;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Charges.Commands.CreateCharge;

public sealed class CreateChargeCommandValidator : AbstractValidator<CreateChargeCommand>
{
    public CreateChargeCommandValidator(IApplicationDbContext dbContext, ITenantProvider tenantProvider)
    {
        RuleFor(x => x.OffenseName).NotEmpty().MaximumLength(200);
        // NIBRS fields are blank for a charge NIBRS does not collect (traffic offenses other than DUI).
        RuleFor(x => x.UcrCategory).MaximumLength(50);
        RuleFor(x => x.UcrCode).NibrsOffenseCode();
        RuleFor(x => x.NibrsGroup).NibrsGroupOf(x => x.UcrCode);
        RuleFor(x => x.CrimeAgainst).CrimeAgainstOf(x => x.UcrCode);
        RuleFor(x => x.OffenseLevel).IsInEnum()
            // The new row follows the law of the agency's state (CreateChargeHandler), which may not use Texas levels.
            .CustomAsync(async (level, context, cancellationToken) =>
            {
                var state = (await AgencyStateSettings.GetAsync(dbContext, tenantProvider.GetAgencyId(), cancellationToken)).State;
                if (!state.AllowsOffenseLevel(level))
                    context.AddFailure(
                        $"\"{level.Label()}\" is a Texas offense level. A {state.Name} charge records only felony or misdemeanor.");
            });
        RuleFor(x => x.StatuteCode).StatuteCode();
        RuleFor(x => x.StatuteCitation).StatuteCitation();
        RuleFor(x => x.DpsOffenseCode).DpsOffenseCode();
    }
}
