using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Charges.Commands.SeedCharges;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Charges.Commands.CorrectChargeCodes;

public sealed class CorrectChargeCodesHandler : IRequestHandler<CorrectChargeCodesCommand, int>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;

    public CorrectChargeCodesHandler(IApplicationDbContext dbContext, ITenantProvider tenantProvider)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
    }

    public async Task<int> Handle(CorrectChargeCodesCommand request, CancellationToken cancellationToken)
    {
        var document = ChargeSeedDocument.Parse(request.JsonContent);
        // The corrections are to rows that seed wrote, which follow its state's law. Another state's rows of the same
        // name are the agency's own and are left alone.
        var seedState = UsStates.Normalize(document.State)
            ?? throw new InvalidOperationException(
                "The charge seed file does not say which state's law it follows (its \"state\" field).");
        var seed = document.Offenses
            .GroupBy(o => (Name: o.OffenseName.Trim(), Code: o.UcrCode.Trim()))
            .ToDictionary(g => g.Key, g => g.First());

        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        var agencyId = _tenantProvider.GetAgencyId();
        var names = ChargeCodeCorrections.All
            .SelectMany(c => new[] { c.OldOffenseName, c.OffenseName })
            .Distinct()
            .ToList();

        var charges = await _dbContext.Charges
            .Where(c => c.JurisdictionId == jurisdictionId && c.AgencyId == agencyId && c.State == seedState &&
                        c.DpsListVersion == null && names.Contains(c.OffenseName))
            .ToListAsync(cancellationToken);

        var changed = 0;
        foreach (var correction in ChargeCodeCorrections.All)
        {
            if (!seed.TryGetValue((correction.OffenseName, correction.UcrCode), out var item))
                continue;

            var renamed = correction.OldOffenseName != correction.OffenseName || correction.OldUcrCode != correction.UcrCode;
            var stale = charges.Where(c =>
                    c.OffenseName == correction.OldOffenseName &&
                    c.UcrCode == correction.OldUcrCode &&
                    c.UcrCategory == correction.OldUcrCategory &&
                    c.CrimeAgainst == correction.OldCrimeAgainst)
                .ToList();

            foreach (var charge in stale)
            {
                // The corrected entry already exists beside the stale row (for example a re-import
                // inserted it). The unique index forbids a second copy, so retire the stale row.
                if (renamed && charges.Any(c => c.OffenseName == correction.OffenseName && c.UcrCode == correction.UcrCode))
                {
                    if (charge.IsActive)
                    {
                        charge.Deactivate();
                        changed++;
                    }
                    continue;
                }

                charge.CorrectUcrClassification(
                    item.OffenseName.Trim(),
                    item.UcrCategory.Trim(),
                    item.NibrsGroup.Trim(),
                    item.CrimeAgainst.Trim(),
                    item.UcrCode.Trim());
                changed++;
            }
        }

        if (changed > 0)
            await _dbContext.SaveChangesAsync(cancellationToken);
        return changed;
    }
}
