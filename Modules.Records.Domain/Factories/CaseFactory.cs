using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Domain.Factories;

/// <summary>Opens a <see cref="Case"/> on an incident.</summary>
public static class CaseFactory
{
    /// <summary>
    /// Opens an unassigned case. A draft report has not been submitted, so there is nothing to
    /// follow up yet; a deleted incident is not part of the record.
    /// </summary>
    public static Case Open(Incident incident, Guid openedByUserId, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(incident);

        if (incident.IsDeleted)
            throw new DomainException("case.open.incident-deleted", "A case can't be opened on a deleted incident.");

        if (incident.Status == RecordStatus.Draft)
            throw new DomainException(
                "case.open.incident-draft",
                "Open the incident report before opening a case on it.");

        return new Case(incident.JurisdictionId, incident.AgencyId, incident.Id, openedByUserId, nowUtc);
    }
}
