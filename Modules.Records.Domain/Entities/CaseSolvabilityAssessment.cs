using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// One answer to the solvability checklist on a case: which factors are present, who said so and
/// when. Every factor in <see cref="SolvabilityFactors.All"/> not listed was answered "no".
/// <para>
/// Recorded through <see cref="Case.AssessSolvability"/> and stored as its own row, like
/// <see cref="CaseActivity"/>, so recording factors never touches the case row. Assessments are
/// never changed: the reporting officer confirms the factors, the screener or investigator can
/// change them later, and the latest assessment is the current one while the earlier ones show
/// who answered what.
/// </para>
/// </summary>
public sealed class CaseSolvabilityAssessment : AggregateRoot, IMultiTenant, IAgencyOwned
{
    /// <summary>Room for every factor code, comma-separated.</summary>
    public const int MaxFactorsLength = 400;

    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }
    public Guid CaseId { get; private set; }
    public Guid IncidentId { get; private set; }

    /// <summary>Codes of the factors present, in form order, comma-separated; empty for none.</summary>
    public string Factors { get; private set; } = string.Empty;

    public DateTime AssessedOnUtc { get; private set; }
    public Guid AssessedByUserId { get; private set; }

    public IReadOnlyList<string> FactorCodes => SolvabilityFactors.Split(Factors);

    private CaseSolvabilityAssessment() { } // EF Core materialization: must not raise events.

    internal CaseSolvabilityAssessment(Case caseRecord, IReadOnlyList<string> factorCodes, Guid byUserId, DateTime nowUtc)
    {
        Id               = Guid.NewGuid();
        JurisdictionId   = caseRecord.JurisdictionId;
        AgencyId         = caseRecord.AgencyId;
        CaseId           = caseRecord.Id;
        IncidentId       = caseRecord.IncidentId;
        Factors          = SolvabilityFactors.Join(factorCodes);
        AssessedOnUtc    = nowUtc;
        AssessedByUserId = byUserId;

        AddDomainEvent(new CaseSolvabilityAssessedDomainEvent(CaseId, IncidentId, Id, Factors, factorCodes.Count, byUserId));
    }
}
