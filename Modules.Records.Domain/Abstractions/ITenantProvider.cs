namespace Modules.Records.Domain.Abstractions;

public interface ITenantProvider
{
    Guid GetJurisdictionId();
    Guid GetAgencyId();
    Guid GetUserId();

    /// <summary>
    /// True where the work is one agency's though no user does it: an outside system's call (roadmap 1G.0, D25), whose agency is
    /// its key's. Work with no user is jurisdiction-wide otherwise (background work), so a caller that is neither says so here.
    /// </summary>
    bool WorksForOneAgency => false;

    //required for mutable tenant provider for non-Http execution. 
    void SetJurisdictionId(Guid jurisdictionId);
}
