using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Common.Policies;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Domain.Tests.Common;

public sealed class ArrestClosePolicyTests
{
    // 18:00 UTC on 24 Nov 2026 is 12:00 CST (UTC-6) in a Central agency.
    private static readonly DateTime NowUtc = new(2026, 11, 24, 18, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void ValidateCanClose_WithoutLinkedName_ThrowsAggregateDomainException()
    {
        var arrest = new Arrest(Guid.NewGuid(), Guid.NewGuid(), null, DateTime.UtcNow.AddDays(-1), string.Empty, null);
        var sut = new ArrestClosePolicy(new StubJurisdictionRules(), new CentralTimeZones());

        var ex = Assert.Throws<AggregateDomainException>(() => sut.ValidateCanClose(arrest, isForced: false));

        Assert.Contains(ex.Errors, e => e.Message.Contains("Linked name required"));
    }

    [Fact]
    public void ValidateCanClose_WithLinkedName_DoesNotThrow()
    {
        var arrest = new Arrest(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), DateTime.UtcNow.AddDays(-1), string.Empty, null);
        var sut = new ArrestClosePolicy(new StubJurisdictionRules(), new CentralTimeZones());

        var ex = Record.Exception(() => sut.ValidateCanClose(arrest, isForced: false));

        Assert.Null(ex);
    }

    [Fact]
    public void ValidateCanClose_CentralAgency_ArrestAnHourAheadOfAgencyClock_Throws()
    {
        // 13:00 local is an hour in the agency's future, though still five hours before UTC "now" (#134).
        var arrest = new Arrest(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), new DateTime(2026, 11, 24, 13, 0, 0), string.Empty, null);
        var sut = new ArrestClosePolicy(new StubJurisdictionRules(), new CentralTimeZones(), new FixedClock(NowUtc));

        var ex = Assert.Throws<AggregateDomainException>(() => sut.ValidateCanClose(arrest, isForced: false));

        Assert.Contains(ex.Errors, e => e.Code == "arrest.date.invalid");
    }

    [Fact]
    public void ValidateCanClose_CentralAgency_ArrestJustBeforeAgencyClock_DoesNotThrow()
    {
        var arrest = new Arrest(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), new DateTime(2026, 11, 24, 11, 59, 0), string.Empty, null);
        var sut = new ArrestClosePolicy(new StubJurisdictionRules(), new CentralTimeZones(), new FixedClock(NowUtc));

        Assert.Null(Record.Exception(() => sut.ValidateCanClose(arrest, isForced: false)));
    }

    [Fact]
    public void Requirements_NameAndTimeAlways_FinalityOnlyWhereTheJurisdictionRequiresIt()
    {
        var zone = new CentralTimeZones().GetTimeZone(Guid.NewGuid());

        Assert.Equal(
            [ArrestReadinessItems.Arrestee, ArrestReadinessItems.ArrestDate],
            ArrestClosePolicy.Requirements(mustBeFinalized: false, NowUtc, zone).Select(r => r.Item));
        Assert.Equal(
            [ArrestReadinessItems.Arrestee, ArrestReadinessItems.ArrestDate, ArrestReadinessItems.Finalized],
            ArrestClosePolicy.Requirements(mustBeFinalized: true, NowUtc, zone).Select(r => r.Item));
    }

    [Fact]
    public void Requirements_NameDateAndFinality_EachFailsItsOwnItem()
    {
        var zone = new CentralTimeZones().GetTimeZone(Guid.NewGuid());
        // An hour ahead of the agency clock, unnamed, not final.
        var arrest = new Arrest(Guid.NewGuid(), Guid.NewGuid(), null, new DateTime(2026, 11, 24, 13, 0, 0), string.Empty, null);

        var failing = ArrestClosePolicy.Requirements(mustBeFinalized: true, NowUtc, zone)
            .Where(r => !r.Specification.IsSatisfiedBy(arrest))
            .Select(r => r.Item);

        Assert.Equal([ArrestReadinessItems.Arrestee, ArrestReadinessItems.ArrestDate, ArrestReadinessItems.Finalized], failing);
    }

    [Fact]
    public void ValidateCanClose_CentralAgency_UsesDaylightTimeInSummer()
    {
        // 17:00 UTC on 1 Jul 2026 is 12:00 CDT (UTC-5).
        var nowUtc = new DateTime(2026, 7, 1, 17, 0, 0, DateTimeKind.Utc);
        var sut = new ArrestClosePolicy(new StubJurisdictionRules(), new CentralTimeZones(), new FixedClock(nowUtc));

        var future = new Arrest(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), new DateTime(2026, 7, 1, 12, 1, 0), string.Empty, null);
        var present = new Arrest(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), new DateTime(2026, 7, 1, 12, 0, 0), string.Empty, null);

        Assert.Throws<AggregateDomainException>(() => sut.ValidateCanClose(future, isForced: false));
        Assert.Null(Record.Exception(() => sut.ValidateCanClose(present, isForced: false)));
    }

    [Fact]
    public void ValidateCanClose_AsksForTheArrestsOwnJurisdictionAndAgency()
    {
        // Roadmap 3.11, D12: the rule is the record's region's and agency's, so the two must not be passed the wrong way round.
        var arrest = new Arrest(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), new DateTime(2026, 11, 24, 11, 0, 0), string.Empty, null);
        var rules = new RulesOnFor(arrest.JurisdictionId, arrest.AgencyId);
        var sut = new ArrestClosePolicy(rules, new CentralTimeZones(), new FixedClock(NowUtc));

        Assert.Throws<AggregateDomainException>(() => sut.ValidateCanClose(arrest, isForced: false)); // not final
        Assert.Null(Record.Exception(() => sut.ValidateCanClose(arrest, isForced: true)));
    }

    private sealed class StubJurisdictionRules : IJurisdictionRulesService
    {
        public bool MustCloseAllArrests(Guid jurisdictionId, Guid agencyId) => false;
        public bool MustCloseAllCitations(Guid jurisdictionId, Guid agencyId) => false;
    }
}

/// <summary>Both close rules on for one agency of one jurisdiction, and off for any other pair.</summary>
internal sealed class RulesOnFor(Guid jurisdiction, Guid agency) : IJurisdictionRulesService
{
    public bool MustCloseAllArrests(Guid jurisdictionId, Guid agencyId) => (jurisdictionId, agencyId) == (jurisdiction, agency);
    public bool MustCloseAllCitations(Guid jurisdictionId, Guid agencyId) => (jurisdictionId, agencyId) == (jurisdiction, agency);
}

internal sealed class CentralTimeZones : IAgencyTimeZoneProvider
{
    public TimeZoneInfo GetTimeZone(Guid agencyId) => TimeZoneInfo.FindSystemTimeZoneById("America/Chicago");
}

internal sealed class FixedClock(DateTime utcNow) : IClock
{
    public DateTime UtcNow { get; } = utcNow;
}
