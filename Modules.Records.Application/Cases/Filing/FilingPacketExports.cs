using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Cases.Filing;

/// <summary>What the two exports of a filing packet share: the packet alone, and the packet with its files (roadmap 1.8, D26).</summary>
internal static class FilingPacketExports
{
    /// <summary>
    /// The packet stored with a disclosure. It is the record of what was disclosed to the prosecutor, so it is exported as stored to
    /// anyone who may print this case's packets and see its incident, whatever else they can read now (roadmap 1.3, decided in the
    /// spec); but for its files and what it holds of arrests, which <see cref="FilingPacketFiles.ForReaderAsync"/> decides for each reader.
    /// </summary>
    public static async Task<FilingPacket> StoredAsync(
        IApplicationDbContext db, CaseFiling filing, int disclosureNumber, CancellationToken cancellationToken) =>
        FilingPacket.Deserialize(await db.CaseFilingPackets.AsNoTracking()
            .Where(p => p.FilingId == filing.Id && p.DisclosureNumber == disclosureNumber)
            .Select(p => p.Content)
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw NoLongerHeld());

    /// <summary>The refusal of a packet a court order or a retention rule took, or closed to the reader: the two read the same.</summary>
    public static InvalidOperationException NoLongerHeld() => new("The packet for that disclosure is no longer held.");

    /// <summary>
    /// The records the packet sends out, as it holds them: the case, its incident, the defendant and the arrest the filing
    /// names, every other arrest it holds a narrative or a file of or says has some, every other person on the report (victims, witnesses, juveniles), each by the
    /// name record number the packet prints for them, and each narrative (the report's, its supplements and the arrests'). A stored packet holds no other id for its
    /// people. The places in it (the incident's, the arrest's, the people's addresses) are named through those records.
    /// </summary>
    public static IReadOnlyList<AuditSubject> RecordsIn(
        Case caseRecord, CaseFiling filing, FilingPacket packet)
    {
        var defendantNumber = packet.Defendant.NameRecordNumber();
        var records = new List<AuditSubject>
        {
            AuditSubject.ById(AuditSubjects.Case, caseRecord.Id),
            new(AuditSubjects.Incident, caseRecord.IncidentId, packet.IncidentRecordNumber),
            new(AuditSubjects.Name, filing.DefendantNameId, defendantNumber),
        };
        if (filing.ArrestId is { } arrestId)
            records.Add(AuditSubject.ById(AuditSubjects.Arrest, arrestId));
        records.AddRange(FilingPacketArrests.ArrestsIn(packet)
            .Concat((packet.ArrestFiles ?? []).Select(a => a.ArrestId))
            .Where(id => id != filing.ArrestId)
            .Distinct()
            .Select(id => AuditSubject.ById(AuditSubjects.Arrest, id)));
        records.AddRange(packet.Persons
            .Select(p => p.NameRecordNumber())
            .OfType<long>()
            .Where(n => n != defendantNumber)
            .Distinct()
            .Select(n => AuditSubject.ByNumber(AuditSubjects.Name, n)));
        records.AddRange(packet.Narratives
            .Select(n => AuditSubject.ByNumber(AuditSubjects.Narrative, n.RecordNumber))
            .Distinct());
        return records;
    }
}
