using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// A user who changed an arrest report: the arrest itself or what it keeps beside it (charges, the person as arrested,
/// people, property and vehicles on it, its narratives, its photos), roadmap 1.1 PR 7. Written at save time by the
/// persistence layer, one row per arrest and user, with the time of their latest change. With the creator and the
/// submitter, the contributors since the last approval are the report's authors, who may not decide its review unless
/// the agency allows self-approval. Recorded whatever the agency's setting, so turning review on later knows who wrote
/// each arrest.
/// </summary>
public sealed class ArrestContributor : IMultiTenant, IAgencyOwned
{
    public Guid Id { get; private set; }
    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }
    public Guid ArrestId { get; private set; }
    public Guid UserId { get; private set; }
    public DateTime LastChangedAtUtc { get; private set; }

    private ArrestContributor() { } // EF

    public ArrestContributor(Guid jurisdictionId, Guid agencyId, Guid arrestId, Guid userId, DateTime nowUtc)
    {
        Id               = Guid.NewGuid();
        JurisdictionId   = jurisdictionId;
        AgencyId         = agencyId;
        ArrestId         = arrestId;
        UserId           = userId;
        LastChangedAtUtc = nowUtc;
    }

    public void Touch(DateTime nowUtc)
    {
        if (nowUtc > LastChangedAtUtc)
            LastChangedAtUtc = nowUtc;
    }
}
