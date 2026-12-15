using FluentValidation;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Charges.Commands.CreateCharge;

public sealed class CreateChargeCommandValidator : AbstractValidator<CreateChargeCommand>
{
    // A context per validation, not one injected: validators are scoped, so a circuit keeps this one, and two commands
    // it sends at once would share the context (roadmap 1.6D, ScopedContextHolderTests).
    public CreateChargeCommandValidator(IApplicationDbContextFactory contexts, ITenantProvider tenantProvider)
    {
        RuleFor(x => x.OffenseName).NotEmpty().MaximumLength(200);
        // NIBRS fields are blank for a charge NIBRS does not collect (traffic offenses other than DUI).
        // Blank, never missing: the columns are required, and an HTTP body can leave a field out (1.25 PR 14).
        RuleFor(x => x.UcrCategory).NotNull().MaximumLength(50);
        RuleFor(x => x.UcrCode).NotNull();
        RuleFor(x => x.NibrsGroup).NotNull();
        RuleFor(x => x.CrimeAgainst).NotNull();
        RuleFor(x => x.UcrCode).NibrsOffenseCode();
        RuleFor(x => x.NibrsGroup).NibrsGroupOf(x => x.UcrCode);
        RuleFor(x => x.CrimeAgainst).CrimeAgainstOf(x => x.UcrCode);
        // Stop at an unknown level: the state check below names the level, which an unknown one cannot be.
        RuleFor(x => x.OffenseLevel).Cascade(CascadeMode.Stop).IsInEnum()
            // The new row follows the law of the agency's state (CreateChargeHandler), which may not use Texas levels.
            .CustomAsync(async (level, context, cancellationToken) =>
            {
                await using var lease = contexts.Create();
                var state = (await AgencyStateSettings.GetAsync(lease.Context, tenantProvider.GetAgencyId(), cancellationToken)).State;
                if (!state.AllowsOffenseLevel(level))
                    context.AddFailure(
                        $"\"{level.Label()}\" is a Texas offense level. A {state.Name} charge records only felony or misdemeanor.");
            });
        RuleFor(x => x.StatuteCode).StatuteCode();
        RuleFor(x => x.StatuteCitation).StatuteCitation();
        RuleFor(x => x.DpsOffenseCode).DpsOffenseCode();
    }
}
