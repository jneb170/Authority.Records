using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Common.Specifications;
using Modules.Records.Domain.Common.Specifications.Citation;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Domain.Common.Policies;

public sealed class CitationClosePolicy : IClosePolicy<Citation>
{
    private readonly IJurisdictionRulesService _jurisdictionRules;
    private readonly IAgencyTimeZoneProvider _agencyTimeZones;
    private readonly IClock _clock;

    public CitationClosePolicy(IJurisdictionRulesService jurisdictionRules, IAgencyTimeZoneProvider agencyTimeZones, IClock? clock = null)
    {
        _jurisdictionRules = jurisdictionRules ?? throw new ArgumentNullException(nameof(jurisdictionRules));
        _agencyTimeZones = agencyTimeZones ?? throw new ArgumentNullException(nameof(agencyTimeZones));
        _clock = clock ?? new SystemClock();
    }

    public void ValidateCanClose(Citation aggregate, bool isForced)
    {
        if (isForced) return;

        // Compared as UTC instants (#134). The agency's zone reads a row the startup backfill has not reached.
        var fallbackZone = _agencyTimeZones.GetTimeZone(aggregate.AgencyId);

        var specs = new List<ISpecification<Citation>>
        {
            new IssueDateNotFutureSpecification(_clock.UtcNow, fallbackZone)
        };

        var errors = specs
            .Where(s => !s.IsSatisfiedBy(aggregate))
            .Select(s => new DomainException(s.ErrorCode, s.Reason))
            .ToList();

        if (_jurisdictionRules.MustCloseAllCitations(aggregate.JurisdictionId, aggregate.AgencyId))
            errors.Add(new DomainException(
                "citation.close.invalid",
                "All citations must have charges before closing."));

        if (errors.Any())
            throw new AggregateDomainException(errors);
    }
}
