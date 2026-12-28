using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Domain.DomainInvariants.IncidentClose;

public sealed class IncidentCanBeClosedInvariant : IDomainInvariant<IncidentCloseContext>
{
    private readonly IJurisdictionRulesService _jurisdictionRules;

    public IncidentCanBeClosedInvariant(IJurisdictionRulesService jurisdictionRules)
    {
        _jurisdictionRules = jurisdictionRules
            ?? throw new ArgumentNullException(nameof(jurisdictionRules));
    }

    public DomainInvariantResult Check(IncidentCloseContext context)
    {
        var invariants = new List<IDomainInvariant<IncidentCloseContext>>
        {
            new ArrestsMustBeFinalizedInvariant(),
            new CitationsMustBeIssuedInvariant()
        };

        if (_jurisdictionRules.MustCloseAllArrests(context.Incident.JurisdictionId, context.Incident.AgencyId))
            invariants.Add(new ArrestsMustBeClosedInvariant());

        var result = new CompositeDomainInvariant<IncidentCloseContext>(invariants).Check(context);

        // Roadmap 1.3: when the closer cannot read one of the linked types, every unfinished linked record is reported
        // with the one withheld refusal, whatever its type. Naming the readable type's records beside it would tell the
        // closer, by elimination, which type the withheld refusal is about.
        var readBy = context.ReadBy;
        if (!result.IsValid && (!readBy.CanReadArrests || !readBy.CanReadCitations))
            return WithheldLinkedRecords.Fail();

        return result;
    }
}
