using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Common.Audit;

/// <summary>Who an access row is attributed to (roadmap 1.4, D19).</summary>
public static class AuditActor
{
    /// <summary>
    /// The actor's jurisdiction, agency and user. An agency user's row always carries their active agency. A caller with
    /// no agency (Super, background work) gets neither jurisdiction nor agency, so the row is never shown to an agency's
    /// administrators as jurisdiction-wide. A tenant that cannot be read gives nulls rather than losing the row.
    /// </summary>
    public static (Guid? JurisdictionId, Guid? AgencyId, Guid? UserId) Of(ITenantProvider tenant)
    {
        var userId = Try(tenant.GetUserId);
        var agencyId = Try(tenant.GetAgencyId);
        var jurisdictionId = agencyId is null ? null : Try(tenant.GetJurisdictionId);
        return (jurisdictionId, agencyId, userId);
    }

    private static Guid? Try(Func<Guid> read)
    {
        try
        {
            var value = read();
            return value == Guid.Empty ? null : value;
        }
        catch (Exception)
        {
            return null;
        }
    }
}
