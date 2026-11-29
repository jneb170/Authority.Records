using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.ReadModels;

public sealed class IncidentCitationLinkReadModel
{
    public Guid Id { get; private set; }
    public Guid JurisdictionId { get; private set; }
    public Guid IncidentId { get; private set; }
    public long IncidentRecordNumber { get; private set; }
    public string IncidentNum { get; private set; } = string.Empty;
    public Guid CitationId { get; private set; }
    public DateTime LinkedAtUtc { get; private set; }

    private IncidentCitationLinkReadModel() { } // EF

    public static IncidentCitationLinkReadModel Create(
        Guid id,
        Guid jurisdictionId,
        Guid incidentId,
        long incidentRecordNumber,
        string incidentNum,
        Guid citationId,
        DateTime linkedAtUtc)
    {
        return new IncidentCitationLinkReadModel
        {
            Id = id,
            JurisdictionId = jurisdictionId,
            IncidentId = incidentId,
            IncidentRecordNumber = incidentRecordNumber,
            IncidentNum = incidentNum,
            CitationId = citationId,
            LinkedAtUtc = linkedAtUtc
        };
    }

    /// <summary>
    /// The row for <paramref name="link"/> as it stands now. This and <see cref="Refresh"/> are the one mapping from
    /// a link to its row: the projection (<c>IncidentCitationLinkReadModelSync</c>) and the read-model rebuild both use it, so the two
    /// cannot drift. The incident's numbers are a copy taken when the row was written; the lists that show them
    /// take them from the incident's own row.
    /// </summary>
    public static IncidentCitationLinkReadModel From(IncidentCitationLink link, long incidentRecordNumber, string incidentNum)
    {
        var readModel = new IncidentCitationLinkReadModel { Id = link.Id };
        readModel.Refresh(link, incidentRecordNumber, incidentNum);
        return readModel;
    }

    /// <summary>Copies every column from <paramref name="link"/> as it stands. A removed link has no row; the caller removes it.</summary>
    public void Refresh(IncidentCitationLink link, long incidentRecordNumber, string incidentNum)
    {
        JurisdictionId = link.JurisdictionId;
        IncidentId = link.IncidentId;
        IncidentRecordNumber = incidentRecordNumber;
        IncidentNum = incidentNum;
        CitationId = link.CitationId;
        LinkedAtUtc = link.LinkedAtUtc;
    }
}
