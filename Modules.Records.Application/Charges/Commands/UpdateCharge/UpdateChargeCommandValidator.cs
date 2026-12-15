using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Charges.Commands.UpdateCharge;

/// <summary>
/// The NIBRS rules (a current non-federal code, its group and an allowed crime-against) apply only
/// when the update changes one of those three values. A catalog row saved before the rules existed,
/// such as one carrying the retired code 90A or a free-text group, can still have its statute, level
/// or citation eligibility edited; changing its NIBRS classification has to make it valid.
/// </summary>
public sealed class UpdateChargeCommandValidator : AbstractValidator<UpdateChargeCommand>
{
    // A context per validation, not one injected: validators are scoped, so a circuit keeps this one, and two commands
    // it sends at once would share the context (roadmap 1.6D, ScopedContextHolderTests).
    private readonly IApplicationDbContextFactory _contexts;
    private readonly ITenantProvider _tenantProvider;

    public UpdateChargeCommandValidator(IApplicationDbContextFactory contexts, ITenantProvider tenantProvider)
    {
        _contexts = contexts;
        _tenantProvider = tenantProvider;

        RuleFor(x => x.ChargeId).NotEmpty();
        RuleFor(x => x.OffenseName).NotEmpty().MaximumLength(200);
        // NIBRS fields are blank for a charge NIBRS does not collect (traffic offenses other than DUI).
        // Blank, never missing: the columns are required, and an HTTP body can leave a field out (1.25 PR 14).
        RuleFor(x => x.UcrCategory).NotNull().MaximumLength(50);
        RuleFor(x => x.UcrCode).NotNull();
        RuleFor(x => x.NibrsGroup).NotNull();
        RuleFor(x => x.CrimeAgainst).NotNull();
        WhenAsync(NibrsClassificationChangesAsync, () =>
        {
            RuleFor(x => x.UcrCode).NibrsOffenseCode();
            RuleFor(x => x.NibrsGroup).NibrsGroupOf(x => x.UcrCode);
            RuleFor(x => x.CrimeAgainst).CrimeAgainstOf(x => x.UcrCode);
        });
        RuleFor(x => x.OffenseLevel).IsInEnum();
        RuleFor(x => x.StatuteCode).StatuteCode();
        RuleFor(x => x.StatuteCitation).StatuteCitation();
        RuleFor(x => x.DpsOffenseCode).DpsOffenseCode();
    }

    /// <summary>True when the code, group or crime-against differs from the stored row, or the row is not found.</summary>
    private async Task<bool> NibrsClassificationChangesAsync(UpdateChargeCommand command, CancellationToken cancellationToken)
    {
        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        var agencyId = _tenantProvider.GetAgencyId();

        await using var lease = _contexts.Create();
        var stored = await lease.Context.Charges.AsNoTracking()
            .Where(c => c.Id == command.ChargeId && c.JurisdictionId == jurisdictionId && c.AgencyId == agencyId)
            .Select(c => new { c.UcrCode, c.NibrsGroup, c.CrimeAgainst })
            .FirstOrDefaultAsync(cancellationToken);

        return stored is null
               || !Same(stored.UcrCode, command.UcrCode)
               || !Same(stored.NibrsGroup, command.NibrsGroup)
               || !Same(stored.CrimeAgainst, command.CrimeAgainst);
    }

    private static bool Same(string? stored, string? submitted) =>
        string.Equals((stored ?? string.Empty).Trim(), (submitted ?? string.Empty).Trim(), StringComparison.Ordinal);
}
