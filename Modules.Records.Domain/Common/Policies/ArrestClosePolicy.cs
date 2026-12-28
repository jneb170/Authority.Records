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

        // Compared as UTC instants (#134). The agency's zone reads a row the startup backfill has not reached.
        var fallbackZone = _agencyTimeZones.GetTimeZone(aggregate.AgencyId);

        var errors = Requirements(_jurisdictionRules.MustCloseAllArrests(aggregate.JurisdictionId, aggregate.AgencyId), _clock.UtcNow, fallbackZone)
            .Where(r => !r.Specification.IsSatisfiedBy(aggregate))
            .Select(r => new DomainException(r.Specification.ErrorCode, r.Specification.Reason))
            .ToList();

        if (errors.Any())
            throw new AggregateDomainException(errors);
    }

    /// <summary>
    /// What closing an arrest requires, each with the checklist item the arrest page links to its field (roadmap 2.6).
    /// The close policy applies these and the readiness query reports them, so the list the officer sees is the rule that
    /// refuses.
    /// </summary>
    public static IReadOnlyList<(string Item, ISpecification<Arrest> Specification)> Requirements(
        bool mustBeFinalized, DateTime utcNow, TimeZoneInfo fallbackZone)
    {
        var list = new List<(string, ISpecification<Arrest>)>
        {
            (ArrestReadinessItems.Arrestee, new NameProvidedSpecification()),
            (ArrestReadinessItems.ArrestDate, new ArrestDateNotFutureSpecification(utcNow, fallbackZone)),
        };
        if (mustBeFinalized)
            list.Add((ArrestReadinessItems.Finalized, new ArrestFinalizedSpecification()));
        return list;
    }
}

/// <summary>The codes of what an arrest still needs before it is complete (roadmap 2.6), in display order: what closing it and finalizing it require.</summary>
public static class ArrestReadinessItems
{
    public const string Arrestee = "Arrestee";
    public const string ArrestDate = "ArrestDate";
    public const string ArrestType = "ArrestType";
    public const string Finalized = "Finalized";
}
