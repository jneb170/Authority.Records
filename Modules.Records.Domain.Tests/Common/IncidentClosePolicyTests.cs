using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Policies;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.ValueObjects;

namespace Modules.Records.Domain.Tests.Common;

public sealed class IncidentClosePolicyTests
{
    /// <summary>
    /// Roadmap 3.11, D12: the rule asked for is the incident's own region's and agency's, never the pair the other way
    /// round. What the rule then asks of the arrests is <c>IncidentCanBeClosedInvariant</c>'s, tested there: this policy's
    /// own check of an incident alone always passes.
    /// </summary>
    [Fact]
    public void ValidateCanClose_AsksForTheIncidentsOwnJurisdictionAndAgency()
    {
        var incident = new IncidentFactory().Create(new CreateIncidentRequest
        {
            JurisdictionId = Guid.NewGuid(),
            AgencyId = Guid.NewGuid(),
            Details = new IncidentDetails { IncidentNum = "INC-001", Description = "Test", LocalNum = "" },
        });
        var rules = new RecordingRules();

        new IncidentClosePolicy(rules).ValidateCanClose(incident, isForced: false);

        Assert.Equal((incident.JurisdictionId, incident.AgencyId), Assert.Single(rules.Asked));
    }

    private sealed class RecordingRules : IJurisdictionRulesService
    {
        public List<(Guid Jurisdiction, Guid Agency)> Asked { get; } = [];

        public bool MustCloseAllArrests(Guid jurisdictionId, Guid agencyId)
        {
            Asked.Add((jurisdictionId, agencyId));
            return true;
        }

        public bool MustCloseAllCitations(Guid jurisdictionId, Guid agencyId) =>
            throw new InvalidOperationException("The incident's close asks for the arrest rule only.");
    }
}
