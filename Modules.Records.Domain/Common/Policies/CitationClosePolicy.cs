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

        // IssueDate is agency wall-clock time, so compare it with the agency's "now", not UTC.
        var agencyNow = AgencyTimeZone.ToAgencyTime(_clock.UtcNow, _agencyTimeZones.GetTimeZone(aggregate.AgencyId));

        var specs = new List<ISpecification<Citation>>
        {
            new IssueDateNotFutureSpecification(agencyNow)
        };

        var errors = specs
            .Where(s => !s.IsSatisfiedBy(aggregate))
            .Select(s => new DomainException(s.ErrorCode, s.Reason))
            .ToList();

        if (_jurisdictionRules.MustCloseAllCitations(aggregate.JurisdictionId))
            errors.Add(new DomainException(
                "citation.close.invalid",
                "All citations must have charges before closing."));

        if (errors.Any())
            throw new AggregateDomainException(errors);
    }
}
