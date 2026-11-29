using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.ReadModels;

public sealed class IncidentArrestLinkReadModel
{
    public Guid Id { get; private set; }
    public Guid JurisdictionId { get; private set; }
    public Guid IncidentId { get; private set; }
    public long IncidentRecordNumber { get; private set; }
    public string IncidentNum { get; private set; } = string.Empty;
    public Guid ArrestId { get; private set; }
    public DateTime LinkedAtUtc { get; private set; }

    private IncidentArrestLinkReadModel() { } // EF

    public static IncidentArrestLinkReadModel Create(
        Guid id,
        Guid jurisdictionId,
        Guid incidentId,
        long incidentRecordNumber,
        string incidentNum,
        Guid arrestId,
        DateTime linkedAtUtc)
    {
        return new IncidentArrestLinkReadModel
        {
            Id = id,
            JurisdictionId = jurisdictionId,
            IncidentId = incidentId,
            IncidentRecordNumber = incidentRecordNumber,
            IncidentNum = incidentNum,
            ArrestId = arrestId,
            LinkedAtUtc = linkedAtUtc
        };
    }

    /// <summary>
    /// The row for <paramref name="link"/> as it stands now. This and <see cref="Refresh"/> are the one mapping from
    /// a link to its row: the projection (<c>IncidentArrestLinkReadModelSync</c>) and the read-model rebuild both use it, so the two
    /// cannot drift. The incident's numbers are a copy taken when the row was written; the lists that show them
    /// take them from the incident's own row.
    /// </summary>
    public static IncidentArrestLinkReadModel From(IncidentArrestLink link, long incidentRecordNumber, string incidentNum)
    {
        var readModel = new IncidentArrestLinkReadModel { Id = link.Id };
        readModel.Refresh(link, incidentRecordNumber, incidentNum);
        return readModel;
    }

    /// <summary>Copies every column from <paramref name="link"/> as it stands. A removed link has no row; the caller removes it.</summary>
    public void Refresh(IncidentArrestLink link, long incidentRecordNumber, string incidentNum)
    {
        JurisdictionId = link.JurisdictionId;
        IncidentId = link.IncidentId;
        IncidentRecordNumber = incidentRecordNumber;
        IncidentNum = incidentNum;
        ArrestId = link.ArrestId;
        LinkedAtUtc = link.LinkedAtUtc;
    }
}
