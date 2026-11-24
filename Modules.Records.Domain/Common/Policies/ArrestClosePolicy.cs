using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Common.Specifications;
using Modules.Records.Domain.Common.Specifications.Arrest;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Domain.Common.Policies;

public sealed class ArrestClosePolicy : IClosePolicy<Arrest>
{
    private readonly IJurisdictionRulesService _jurisdictionRules;
    private readonly IAgencyTimeZoneProvider _agencyTimeZones;
    private readonly IClock _clock;

    public ArrestClosePolicy(IJurisdictionRulesService jurisdictionRules, IAgencyTimeZoneProvider agencyTimeZones, IClock? clock = null)
    {
        _jurisdictionRules = jurisdictionRules ?? throw new ArgumentNullException(nameof(jurisdictionRules));
        _agencyTimeZones = agencyTimeZones ?? throw new ArgumentNullException(nameof(agencyTimeZones));
        _clock = clock ?? new SystemClock();
    }

    public void ValidateCanClose(Arrest aggregate, bool isForced)
    {
        if (isForced) return;

        // ArrestedAt is agency wall-clock time, so compare it with the agency's "now", not UTC.
        var agencyNow = AgencyTimeZone.ToAgencyTime(_clock.UtcNow, _agencyTimeZones.GetTimeZone(aggregate.AgencyId));

        var specs = new List<ISpecification<Arrest>>
        {
            new NameProvidedSpecification(),
            new ArrestDateNotFutureSpecification(agencyNow)
        };

        if (_jurisdictionRules.MustCloseAllArrests(aggregate.JurisdictionId))
            specs.Add(new ArrestFinalizedSpecification());

        var errors = specs
            .Where(s => !s.IsSatisfiedBy(aggregate))
            .Select(s => new DomainException(s.ErrorCode, s.Reason))
            .ToList();

        if (errors.Any())
            throw new AggregateDomainException(errors);
    }
}
