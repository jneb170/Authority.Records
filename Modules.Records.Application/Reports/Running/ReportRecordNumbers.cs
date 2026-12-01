using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Extensions;

namespace Modules.Records.Application.Reports.Running;

/// <summary>The agency's numbers of the records a drill-down or a row-level page shows.</summary>
internal static class ReportRecordNumbers
{
    /// <summary>The agency's number for each record on the page, read through the lists' visibility.</summary>
    public static async Task<IReadOnlyDictionary<ReportRecordKey, string>> LoadAsync(
        IApplicationDbContext db, IReadOnlyList<ReportRecordKey> records, CancellationToken cancellationToken)
    {
        var access = db.Access;
        var result = new Dictionary<ReportRecordKey, string>();
        var incidents = records.Where(r => r.Type == AuditSubjects.Incident).Select(r => r.Id).Distinct().ToList();
        if (incidents.Count > 0)
        {
            foreach (var i in await db.Incidents.AsNoTracking().WhereVisibleTo(access).Where(i => incidents.Contains(i.Id))
                         .Select(i => new { i.Id, i.RecordNumber, i.IncidentNum }).ToListAsync(cancellationToken))
                result[new ReportRecordKey(AuditSubjects.Incident, i.Id, i.RecordNumber)] = i.IncidentNum;
        }
        var arrests = records.Where(r => r.Type == AuditSubjects.Arrest).Select(r => r.Id).Distinct().ToList();
        if (arrests.Count > 0)
        {
            foreach (var a in await db.Arrests.AsNoTracking().WhereVisibleTo(access).Where(a => arrests.Contains(a.Id))
                         .Select(a => new { a.Id, a.RecordNumber, a.ArrestNum }).ToListAsync(cancellationToken))
                result[new ReportRecordKey(AuditSubjects.Arrest, a.Id, a.RecordNumber)] = a.ArrestNum;
        }
        var citations = records.Where(r => r.Type == AuditSubjects.Citation).Select(r => r.Id).Distinct().ToList();
        if (citations.Count > 0)
        {
            foreach (var c in await db.Citations.AsNoTracking().WhereVisibleTo(access).Where(c => citations.Contains(c.Id))
                         .Select(c => new { c.Id, c.RecordNumber, c.CitationNum }).ToListAsync(cancellationToken))
                result[new ReportRecordKey(AuditSubjects.Citation, c.Id, c.RecordNumber)] = c.CitationNum;
        }
        var cases = records.Where(r => r.Type == AuditSubjects.Case).ToList();
        if (cases.Count > 0)
        {
            var numbers = cases.Select(c => c.Number).Distinct().ToList();
            // By the incident's number: a file lists up to the agency's export cap of cases, so each is found in one step.
            var byNumber = (await db.Incidents.AsNoTracking().WhereVisibleTo(access).Where(i => numbers.Contains(i.RecordNumber))
                    .Select(i => new { i.RecordNumber, i.IncidentNum }).ToListAsync(cancellationToken))
                .GroupBy(i => i.RecordNumber)
                .ToDictionary(g => g.Key, g => g.First().IncidentNum);
            foreach (var c in cases)
            {
                if (byNumber.TryGetValue(c.Number, out var incidentNum))
                    result[c] = incidentNum;
            }
        }
        return result;
    }
}
