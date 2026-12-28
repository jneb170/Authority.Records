using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Policies;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Domain.Tests.Common;

public sealed class CitationClosePolicyTests
{
    // 03:00 UTC on 25 Nov 2026 is 21:00 CST on 24 Nov in a Central agency: UTC is already tomorrow.
    private static readonly DateTime NowUtc = new(2026, 11, 25, 3, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void ValidateCanClose_CentralAgency_IssuedAnHourAheadOfAgencyClock_Throws()
    {
        // 22:00 local is in the agency's future, though five hours before UTC "now" (#134).
        var citation = new Citation(Guid.NewGuid(), Guid.NewGuid(), "Speeding", new DateTime(2026, 11, 24, 22, 0, 0), "CT-1");
        var sut = new CitationClosePolicy(new StubJurisdictionRules(), new CentralTimeZones(), new FixedClock(NowUtc));

        var ex = Assert.Throws<AggregateDomainException>(() => sut.ValidateCanClose(citation, isForced: false));

        Assert.Contains(ex.Errors, e => e.Code == "citation.date.invalid");
    }

    [Fact]
    public void ValidateCanClose_CentralAgency_IssuedEarlierToday_DoesNotThrow()
    {
        var citation = new Citation(Guid.NewGuid(), Guid.NewGuid(), "Speeding", new DateTime(2026, 11, 24, 20, 59, 0), "CT-1");
        var sut = new CitationClosePolicy(new StubJurisdictionRules(), new CentralTimeZones(), new FixedClock(NowUtc));

        Assert.Null(Record.Exception(() => sut.ValidateCanClose(citation, isForced: false)));
    }

    [Fact]
    public void ValidateCanClose_CentralAgency_IssuedOnUtcTomorrow_Throws()
    {
        // The create screen stores a date as midnight. 25 Nov is today in UTC but tomorrow in the agency.
        var citation = new Citation(Guid.NewGuid(), Guid.NewGuid(), "Speeding", new DateTime(2026, 11, 25), "CT-1");
        var sut = new CitationClosePolicy(new StubJurisdictionRules(), new CentralTimeZones(), new FixedClock(NowUtc));

        Assert.Throws<AggregateDomainException>(() => sut.ValidateCanClose(citation, isForced: false));
    }

    [Fact]
    public void ValidateCanClose_AsksForTheCitationsOwnJurisdictionAndAgency()
    {
        var citation = new Citation(Guid.NewGuid(), Guid.NewGuid(), "Speeding", new DateTime(2026, 11, 24, 20, 0, 0), "CT-1");
        var sut = new CitationClosePolicy(new RulesOnFor(citation.JurisdictionId, citation.AgencyId), new CentralTimeZones(), new FixedClock(NowUtc));

        var ex = Assert.Throws<AggregateDomainException>(() => sut.ValidateCanClose(citation, isForced: false));

        // Pinned as it stands (roadmap 3.11 PR 4a): the rule refuses every citation, whatever charges it holds.
        Assert.Equal("citation.close.invalid", Assert.Single(ex.Errors).Code);
        Assert.Null(Record.Exception(() => sut.ValidateCanClose(citation, isForced: true)));
    }

    private sealed class StubJurisdictionRules : IJurisdictionRulesService
    {
        public bool MustCloseAllArrests(Guid jurisdictionId, Guid agencyId) => false;
        public bool MustCloseAllCitations(Guid jurisdictionId, Guid agencyId) => false;
    }
}
