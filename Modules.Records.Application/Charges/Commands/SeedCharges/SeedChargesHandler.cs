using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Charges.Commands.SeedCharges;

public sealed class SeedChargesHandler : IRequestHandler<SeedChargesCommand, ChargeSeedResult>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;

    public SeedChargesHandler(IApplicationDbContext dbContext, ITenantProvider tenantProvider)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
    }

    public async Task<ChargeSeedResult> Handle(SeedChargesCommand request, CancellationToken cancellationToken)
    {
        var document = ChargeSeedDocument.Parse(request.JsonContent);

        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        var agencyId = _tenantProvider.GetAgencyId();

        // A seed's levels and citation rules are one state's law, so only that state's agencies get it.
        var seedState = UsStates.Normalize(document.State)
            ?? throw new InvalidOperationException(
                "The charge seed file does not say which state's law it follows (its \"state\" field).");
        var agencyState = (await AgencyStateSettings.GetAsync(_dbContext, agencyId, cancellationToken)).State;
        if (agencyState.Code != seedState)
            throw new InvalidOperationException(
                $"This charge seed follows {UsStates.NameOf(seedState)} law and applies only to {UsStates.NameOf(seedState)} agencies. " +
                $"This agency's state is {agencyState.Name} (setting {ConfigurationKeys.AgencyState}).");
        var offenseNames = document.Offenses.Select(x => x.OffenseName.Trim())
            .Concat(ChargeCodeCorrections.All.Select(c => c.OldOffenseName))
            .Distinct().ToList();
        var codes = document.Offenses.Select(x => x.UcrCode.Trim())
            .Concat(ChargeCodeCorrections.All.Select(c => c.OldUcrCode))
            .Distinct().ToList();

        var existing = await _dbContext.Charges
            .Where(c => c.JurisdictionId == jurisdictionId &&
                        c.AgencyId == agencyId &&
                        c.State == seedState &&
                        c.DpsListVersion == null &&
                        offenseNames.Contains(c.OffenseName) &&
                        codes.Contains(c.UcrCode))
            .ToListAsync(cancellationToken);

        var inserted = 0;
        var updated = 0;

        foreach (var offense in document.Offenses)
        {
            var offenseName = offense.OffenseName.Trim();
            var ucrCategory = offense.UcrCategory.Trim();
            var nibrsGroup = offense.NibrsGroup.Trim();
            var crimeAgainst = offense.CrimeAgainst.Trim();
            var ucrCode = offense.UcrCode.Trim();
            var level = offense.ResolveLevel(agencyState.HasTexasOffenseLevels);

            var existingCharge = existing.FirstOrDefault(c =>
                c.OffenseName == offenseName &&
                c.UcrCode == ucrCode);

            // A row seeded before this entry was corrected: update it in place rather than
            // inserting the corrected entry beside it, so linked records follow the fix.
            existingCharge ??= ChargeCodeCorrections.All
                .Where(c => c.OffenseName == offenseName && c.UcrCode == ucrCode)
                .Select(c => existing.FirstOrDefault(e => e.OffenseName == c.OldOffenseName && e.UcrCode == c.OldUcrCode))
                .FirstOrDefault(e => e is not null);

            if (existingCharge is null)
            {
                var charge = new Charge(
                    jurisdictionId,
                    agencyId,
                    seedState,
                    offenseName,
                    ucrCategory,
                    nibrsGroup,
                    crimeAgainst,
                    ucrCode,
                    level,
                    offense.IsCitationEligible,
                    offense.StatuteCode,
                    offense.StatuteCitation,
                    offense.DpsOffenseCode);
                // A retired entry is still written, inactive, so the catalog is the same however it was seeded.
                if (!offense.IsActive)
                    charge.Deactivate();
                charge.SetEffectivePeriod(offense.EffectiveFrom, offense.EffectiveTo);

                _dbContext.Charges.Add(charge);
                inserted++;
                continue;
            }

            existingCharge.Update(
                offenseName,
                ucrCategory,
                nibrsGroup,
                crimeAgainst,
                ucrCode,
                level,
                offense.IsCitationEligible,
                offense.StatuteCode,
                offense.StatuteCitation,
                offense.DpsOffenseCode);
            if (offense.IsActive)
                existingCharge.Activate();
            else if (existingCharge.IsActive)
                existingCharge.Deactivate();
            // A re-seed gives rows seeded before the file carried a period their period (section 2A).
            existingCharge.SetEffectivePeriod(offense.EffectiveFrom, offense.EffectiveTo);
            updated++;
        }

        await _dbContext.SaveChangesAsync(cancellationToken);
        return new ChargeSeedResult(inserted, updated);
    }
}
