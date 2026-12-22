namespace Modules.Records.Domain.Abstractions;

/// <summary>
/// The close rules as they stand for one agency (roadmap 3.11, D12): its own choice where it may make one, else its
/// region's, else off. Asked with the record's jurisdiction and agency, never the signed-in user's.
/// </summary>
public interface IJurisdictionRulesService
{
    /// <summary>An arrest closes only when it is marked final, and an incident only when its arrests are closed.</summary>
    bool MustCloseAllArrests(Guid jurisdictionId, Guid agencyId);

    bool MustCloseAllCitations(Guid jurisdictionId, Guid agencyId);
}
