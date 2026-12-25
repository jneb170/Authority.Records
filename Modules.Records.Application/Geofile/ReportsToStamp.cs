using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Reports.Facts;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Areas;

namespace Modules.Records.Application.Geofile;

/// <summary>
/// What of an agency's incidents, arrests, citations and field contacts says which areas each is in (roadmap 1.12, D19): the location, and the
/// day by the code that the report facts take theirs from (1.21, D3), so a report by beat and a report by month agree on the day.
/// </summary>
/// <remarks>
/// For the save of a report and the job that goes over them all, restricted and deleted ones too: both run in system mode and show none.
/// </remarks>
internal static class ReportsToStamp
{
    /// <summary>One page of an agency's, and the record number the next one follows; null after the last.</summary>
    public sealed record Page(IReadOnlyList<StampedReport> Reports, long? Next);

    private sealed record Row(long RecordNumber, StampedReport Report);

    /// <summary>The agency's of one type in the order of their numbers, from the one after <paramref name="after"/>.</summary>
    public static async Task<Page> PageAsync(
        IApplicationDbContext db, string ownerType, Guid agencyId, long after, int size, TimeZoneInfo agencyZone, CancellationToken cancellationToken)
    {
        var rows = ownerType switch
        {
            RestrictableRecordTypes.Incident => await ReadAsync(
                All(db.Incidents).Where(i => i.AgencyId == agencyId && i.RecordNumber > after).OrderBy(i => i.RecordNumber).Take(size), agencyZone, cancellationToken),
            RestrictableRecordTypes.Arrest => await ReadAsync(
                All(db.Arrests).Where(a => a.AgencyId == agencyId && a.RecordNumber > after).OrderBy(a => a.RecordNumber).Take(size), agencyZone, cancellationToken),
            RestrictableRecordTypes.Citation => await ReadAsync(
                All(db.Citations).Where(c => c.AgencyId == agencyId && c.RecordNumber > after).OrderBy(c => c.RecordNumber).Take(size), agencyZone, cancellationToken),
            RestrictableRecordTypes.FieldContact => await ReadAsync(
                All(db.FieldContacts).Where(c => c.AgencyId == agencyId && c.RecordNumber > after).OrderBy(c => c.RecordNumber).Take(size), agencyZone, cancellationToken),
            _ => throw NoSuchType(ownerType),
        };
        return new(rows.ConvertAll(r => r.Report), rows.Count == size ? rows[^1].RecordNumber : null);
    }

    /// <summary>Those of the reports that are there, as they are now.</summary>
    public static async Task<IReadOnlyList<StampedReport>> ReadAgainAsync(
        IApplicationDbContext db, IReadOnlyCollection<(string OwnerType, Guid OwnerId)> reports, TimeZoneInfo agencyZone, CancellationToken cancellationToken)
    {
        var read = new List<StampedReport>(reports.Count);
        foreach (var type in reports.GroupBy(r => r.OwnerType, r => r.OwnerId))
        {
            var ids = type.Distinct().ToList();
            var rows = type.Key switch
            {
                RestrictableRecordTypes.Incident => await ReadAsync(All(db.Incidents).Where(i => ids.Contains(i.Id)), agencyZone, cancellationToken),
                RestrictableRecordTypes.Arrest => await ReadAsync(All(db.Arrests).Where(a => ids.Contains(a.Id)), agencyZone, cancellationToken),
                RestrictableRecordTypes.Citation => await ReadAsync(All(db.Citations).Where(c => ids.Contains(c.Id)), agencyZone, cancellationToken),
                RestrictableRecordTypes.FieldContact => await ReadAsync(All(db.FieldContacts).Where(c => ids.Contains(c.Id)), agencyZone, cancellationToken),
                _ => throw NoSuchType(type.Key),
            };
            read.AddRange(rows.Select(r => r.Report));
        }
        return read;
    }

    /// <summary>Every agency's, the deleted ones too, so that one restored has its areas.</summary>
    private static IQueryable<TReport> All<TReport>(IQueryable<TReport> reports) where TReport : class =>
        reports.IgnoreQueryFilters([QueryFilterNames.SoftDelete, QueryFilterNames.Agency]).AsNoTracking();

    // The columns alone: a report is read with its offenses, its persons and its texts otherwise.
    private static async Task<List<Row>> ReadAsync(IQueryable<Incident> incidents, TimeZoneInfo agencyZone, CancellationToken cancellationToken) =>
        (await incidents.Select(i => new
        {
            i.RecordNumber, i.Id, i.JurisdictionId, i.AgencyId, i.LocationId, i.OccurredOn, i.OccurredOnOffsetMinutes, i.ReportedOnUtc,
            i.ReportedOnOffsetMinutes, i.TimeZoneId, i.CreatedAt,
        }).ToListAsync(cancellationToken))
        .ConvertAll(i => new Row(i.RecordNumber, new(RestrictableRecordTypes.Incident, i.Id, i.JurisdictionId, i.AgencyId, i.LocationId,
            ReportFactBuilder.OccurredDateOf(
                i.OccurredOn, i.OccurredOnOffsetMinutes, i.ReportedOnUtc, i.ReportedOnOffsetMinutes, i.TimeZoneId, i.CreatedAt, agencyZone))));

    private static async Task<List<Row>> ReadAsync(IQueryable<Arrest> arrests, TimeZoneInfo agencyZone, CancellationToken cancellationToken) =>
        (await arrests.Select(a => new
        {
            a.RecordNumber, a.Id, a.JurisdictionId, a.AgencyId, a.LocationId, a.ArrestedAt, a.ArrestedAtUtc, a.ArrestedAtOffsetMinutes, a.TimeZoneId,
        }).ToListAsync(cancellationToken))
        .ConvertAll(a => new Row(a.RecordNumber, new(RestrictableRecordTypes.Arrest, a.Id, a.JurisdictionId, a.AgencyId, a.LocationId,
            ReportFactBuilder.ArrestDateOf(a.ArrestedAt, a.ArrestedAtUtc, a.ArrestedAtOffsetMinutes, a.TimeZoneId, agencyZone))));

    private static async Task<List<Row>> ReadAsync(IQueryable<Citation> citations, TimeZoneInfo agencyZone, CancellationToken cancellationToken) =>
        (await citations.Select(c => new
        {
            c.RecordNumber, c.Id, c.JurisdictionId, c.AgencyId, c.LocationId, c.IssueDate, c.IssuedAtUtc, c.IssuedAtOffsetMinutes, c.TimeZoneId,
        }).ToListAsync(cancellationToken))
        .ConvertAll(c => new Row(c.RecordNumber, new(RestrictableRecordTypes.Citation, c.Id, c.JurisdictionId, c.AgencyId, c.LocationId,
            ReportFactBuilder.IssueDateOf(c.IssueDate, c.IssuedAtUtc, c.IssuedAtOffsetMinutes, c.TimeZoneId, agencyZone))));

    private static async Task<List<Row>> ReadAsync(IQueryable<FieldContact> contacts, TimeZoneInfo agencyZone, CancellationToken cancellationToken) =>
        (await contacts.Select(c => new
        {
            c.RecordNumber, c.Id, c.JurisdictionId, c.AgencyId, c.LocationId, c.ContactedAtUtc, c.ContactedAtOffsetMinutes, c.TimeZoneId,
        }).ToListAsync(cancellationToken))
        .ConvertAll(c => new Row(c.RecordNumber, new(RestrictableRecordTypes.FieldContact, c.Id, c.JurisdictionId, c.AgencyId, c.LocationId,
            DateOnly.FromDateTime(
                (AgencyLocalTime.FromStored(c.ContactedAtUtc, c.ContactedAtOffsetMinutes, c.TimeZoneId) ?? AgencyLocalTime.FromUtc(c.ContactedAtUtc, agencyZone)).Local))));

    private static InvalidOperationException NoSuchType(string ownerType) => new($"There is no report of the kind {ownerType}.");
}
