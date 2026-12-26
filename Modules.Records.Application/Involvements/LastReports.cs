using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Printing;
using Modules.Records.Application.ReadModels;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Involvements;

/// <summary>
/// When a person, a vehicle or an item was last on a report (roadmap 4.13), told only from reports the caller may open: each is read
/// through its own type's <c>WhereVisibleTo</c>, so a sealed, restricted, held or deleted one, one outside the caller's read scope and
/// one of another agency never count, and the answer is the same as if they were not there.
/// </summary>
/// <remarks>
/// "On a report" is an incident, an arrest or a citation. Field contacts, warrants, protection orders and prosecutor filings name
/// people too, but are records of their own with their own sections. A voided incident counts only when nothing else does.
/// </remarks>
internal static class LastReports
{
    /// <summary>The report types there are, in the order a withheld one is named.</summary>
    public static readonly IReadOnlyList<string> Types =
        [InvolvementOwnerTypes.Incident, InvolvementOwnerTypes.Arrest, InvolvementOwnerTypes.Citation];

    /// <summary>
    /// How many of the newest reports naming a person are read at a time. Nearly always the first of them answers; the next are read
    /// only while every one before hides the person from the caller.
    /// </summary>
    internal const int PageSize = 20;

    /// <param name="On">The report's own time on the clock of the zone it was entered in.</param>
    private sealed record Report(string Type, Guid Id, long RecordNumber, string Number, DateTime On, bool IsVoided);

    /// <summary>
    /// The newest of <paramref name="reports"/>: those a list the caller was given holds, so the header names none the list does not.
    /// </summary>
    public static async Task<LastReportDto?> AmongAsync(
        IApplicationDbContext db, IAgencyWallClock clock, IEnumerable<(string OwnerType, Guid OwnerId)> reports, CancellationToken cancellationToken)
    {
        var ids = reports.Distinct().ToLookup(r => r.OwnerType, r => r.OwnerId);
        var incidents = ids[InvolvementOwnerTypes.Incident].ToList();
        var arrests = ids[InvolvementOwnerTypes.Arrest].ToList();
        var citations = ids[InvolvementOwnerTypes.Citation].ToList();

        var found = new List<Report>();
        if (incidents.Count > 0)
            found.AddRange(await NewestAsync(clock, db.IncidentReadModels.WhereVisibleTo(db.Access).Where(i => incidents.Contains(i.Id)), 0, 1, cancellationToken));
        if (arrests.Count > 0)
            found.AddRange(await NewestAsync(db.ArrestReadModels.WhereVisibleTo(db.Access).Where(a => arrests.Contains(a.Id)), 0, 1, cancellationToken));
        if (citations.Count > 0)
            found.AddRange(await NewestAsync(db.CitationReadModels.WhereVisibleTo(db.Access).Where(c => citations.Contains(c.Id)), 0, 1, cancellationToken));
        return ToDto(InOrder(found, r => r).FirstOrDefault());
    }

    /// <summary>
    /// The newest report naming the person: as its arrestee or its defendant, among its people, as a victim or an offender of its state
    /// report, as the owner of property on it, or as the driver or owner of a vehicle on it (the last two for a caller who reads those).
    /// <para>
    /// Victim pseudonyms (roadmap 1.27): a report on which the person is shown to this caller by a pseudonym is passed over without a word,
    /// in whichever part it names them, since its date and number beside the name would say who the pseudonym stands for. The person is
    /// looked for as the report's own people are: by the record, and by the name and date of birth, both as the record has them now and
    /// as the report copied them, which finds a duplicate of the victim's record too. An arrest
    /// hides whom the incidents it is linked to protect, but not its own arrestee. A citation hides nobody, whoever it names: its screens
    /// keep the true name, as an arrest's do its arrestee's (the owner's rulings of 6 and 7 December 2026), and passing over a report that
    /// shows the person elsewhere would tell that it is tied to a protected victim, on an incident the caller may not even open.
    /// For a caller who may see the name, naming the report is recorded.
    /// </para>
    /// </summary>
    /// <param name="printedName">The name as the record has it now (<see cref="ScreenSubstitution.PrintedName"/>).</param>
    public static async Task<LastReportDto?> OfNameAsync(
        IApplicationDbContext db, ICurrentUserContext user, IAgencyWallClock clock, Guid jurisdictionId,
        Guid nameId, string? printedName, DateTime? dateOfBirth, CancellationToken cancellationToken)
    {
        var access = db.Access;
        var found = new List<Shown>();

        if (access.CanReadIncidents)
        {
            // A two-argument SelectMany keeps the query free of APPLY, which SQLite can't run.
            var ids = ReportsWithEntriesNaming(db, access, jurisdictionId, nameId, InvolvementOwnerTypes.Incident)
                .Union(db.Incidents.SelectMany(i => i.Victims, (i, v) => new { i.Id, v.NameId }).Where(x => x.NameId == nameId).Select(x => x.Id))
                .Union(db.Incidents.SelectMany(i => i.Offenders, (i, o) => new { i.Id, o.NameId }).Where(x => x.NameId == nameId).Select(x => x.Id));
            var incidents = db.IncidentReadModels.WhereVisibleTo(access).Where(i => ids.Contains(i.Id));
            found.AddRange(await NewestShowingAsync((skip, take) => NewestAsync(clock, incidents, skip, take, cancellationToken)));
        }

        if (access.CanReadArrests)
        {
            var ids = ReportsWithEntriesNaming(db, access, jurisdictionId, nameId, InvolvementOwnerTypes.Arrest);
            var arrests = db.ArrestReadModels.WhereVisibleTo(access).Where(a => ids.Contains(a.Id));
            found.AddRange(await NewestShowingAsync((skip, take) => NewestAsync(arrests, skip, take, cancellationToken)));
            var asArrestee = db.ArrestReadModels.WhereVisibleTo(access).Where(a => a.NameId == nameId);
            found.AddRange((await NewestAsync(asArrestee, 0, 1, cancellationToken)).Select(Plain));
        }

        if (access.CanReadCitations)
        {
            var ids = ReportsWithEntriesNaming(db, access, jurisdictionId, nameId, InvolvementOwnerTypes.Citation);
            var citations = db.CitationReadModels.WhereVisibleTo(access).Where(c => c.DefendantNameId == nameId || ids.Contains(c.Id));
            found.AddRange((await NewestAsync(citations, 0, 1, cancellationToken)).Select(Plain));
        }

        if (InOrder(found, s => s.Report).FirstOrDefault() is not { } newest)
            return null;
        foreach (var (name, born) in newest.Copies)
            newest.Screen?.Person(nameId, name, born);
        return ToDto(newest.Report);

        static Shown Plain(Report report) => new(report, null, []);

        // The newest report of one type that does not hide the person from the caller, if there is one.
        async Task<IReadOnlyList<Shown>> NewestShowingAsync(Func<int, int, Task<List<Report>>> readAsync)
        {
            for (var skip = 0; ; skip += PageSize)
            {
                var page = await readAsync(skip, PageSize);
                var incidentsOf = await PrintPseudonyms.IncidentsOfLinksAsync(db, page.Select(r => (r.Type, r.Id)).ToList(), cancellationToken);
                var screens = await ScreenPseudonyms.LoadAsync(db, user, page.SelectMany(r => incidentsOf(r.Type, r.Id)).Cast<Guid?>(), cancellationToken);
                if (screens.IsEmpty)
                    return page.Take(1).Select(Plain).ToList();
                var copies = await CopiesAsync(page.Select(r => r.Id).ToList());
                foreach (var report in page)
                {
                    var screen = screens.For(incidentsOf(report.Type, report.Id).Cast<Guid?>());
                    IReadOnlyList<(string? Name, DateTime? Born)> person = [(printedName, dateOfBirth), .. copies[report.Id]];
                    if (!person.Any(p => screen.PersonWithoutReveal(nameId, p.Name, p.Born) is { Hide: true }))
                        return [new Shown(report, screen, person)];
                }
                if (page.Count < PageSize)
                    return [];
            }
        }

        // The person as the reports copied them.
        async Task<ILookup<Guid, (string? Name, DateTime? Born)>> CopiesAsync(IReadOnlyList<Guid> reportIds) =>
            (await db.NameInvolvements.AsNoTracking()
                .Where(i => i.NameId == nameId && reportIds.Contains(i.OwnerId) && i.Snapshot != null)
                .Select(i => new PersonCopy(i.OwnerId, i.Snapshot!.FirstName, i.Snapshot.MiddleName, i.Snapshot.LastOrBusinessName, i.Snapshot.DateOfBirth))
                .ToListAsync(cancellationToken))
            .ToLookup(c => c.ReportId, c => (ScreenSubstitution.PrintedName(c.First, c.Middle, c.Last), c.Born));
    }

    /// <param name="Screen">What the report shows its victims by; null when no report that was read with it has a pseudonym.</param>
    /// <param name="Copies">The person as their record and the report have them.</param>
    private sealed record Shown(Report Report, ScreenSubstitution? Screen, IReadOnlyList<(string? Name, DateTime? Born)> Copies);

    private sealed record PersonCopy(Guid ReportId, string? First, string? Middle, string? Last, DateTime? Born);

    /// <summary>
    /// The reports of one type, of the caller's agency, with an entry naming the person. Which of them the caller may open is left to the
    /// read of the reports themselves, so it is decided once; only what the entry is part of is asked here (property and vehicles have
    /// a read permission of their own).
    /// </summary>
    private static IQueryable<Guid> ReportsWithEntriesNaming(
        IApplicationDbContext db, RecordAccess access, Guid jurisdictionId, Guid nameId, string reportType)
    {
        var entries = db.InvolvementReadModels.Where(i => i.JurisdictionId == jurisdictionId && i.AgencyId == access.AgencyId && i.OwnerType == reportType);
        var reports = entries.Where(i => i.IndexType == MasterIndexTypes.Name && i.IndexEntryId == nameId).Select(i => i.OwnerId);
        if (access.CanReadProperty)
        {
            var owned = db.PropertyInvolvements.Where(p => p.OwnerNameId == nameId).Select(p => p.Id);
            reports = reports.Union(entries.Where(i => owned.Contains(i.Id)).Select(i => i.OwnerId));
        }
        if (access.CanReadVehicles)
        {
            var theirs = db.VehicleInvolvements.Where(v => v.DriverNameId == nameId || v.OwnerNameId == nameId).Select(v => v.Id);
            reports = reports.Union(entries.Where(i => theirs.Contains(i.Id)).Select(i => i.OwnerId));
        }
        return reports;
    }

    /// <summary>
    /// The newest of these incidents, a voided one after the rest. A deleted one is on no list of reports, also for a caller who may
    /// see deleted incidents.
    /// </summary>
    private static async Task<List<Report>> NewestAsync(
        IAgencyWallClock clock, IQueryable<IncidentReadModel> incidents, int skip, int take, CancellationToken cancellationToken)
    {
        const string voided = nameof(RecordStatus.Voided);
        var rows = await incidents.AsNoTracking().Where(i => !i.IsDeleted)
            .OrderBy(i => i.Status == voided).ThenByDescending(i => i.OccurredOn ?? i.ReportedOnUtc ?? i.CreatedAtUtc).ThenByDescending(i => i.RecordNumber)
            .Skip(skip).Take(take)
            .Select(i => new
            {
                i.Id, i.RecordNumber, i.IncidentNum, i.Status, i.OccurredOn, i.OccurredOnOffsetMinutes, i.ReportedOnUtc, i.ReportedOnOffsetMinutes,
                i.CreatedAtUtc, i.TimeZoneId,
            })
            .ToListAsync(cancellationToken);
        return rows.Select(i =>
        {
            var (at, offset) = i.OccurredOn is { } occurred ? (occurred, i.OccurredOnOffsetMinutes)
                : i.ReportedOnUtc is { } reported ? (reported, i.ReportedOnOffsetMinutes)
                : (i.CreatedAtUtc, null);
            var on = RecordTimes.Incident(at, offset, i.TimeZoneId, clock.EntryZone(null)).Local;
            return new Report(InvolvementOwnerTypes.Incident, i.Id, i.RecordNumber, i.IncidentNum, on, i.Status == voided);
        }).ToList();
    }

    /// <summary>
    /// The newest of these arrests by the date and time they are shown with. The arrest list sorts by the instant, which can differ only
    /// between two within an hour or so of each other, entered on either side of a clock change or in two zones.
    /// </summary>
    private static async Task<List<Report>> NewestAsync(
        IQueryable<ArrestReadModel> arrests, int skip, int take, CancellationToken cancellationToken) =>
        (await arrests.AsNoTracking()
            .OrderByDescending(a => a.ArrestedAt).ThenByDescending(a => a.RecordNumber)
            .Skip(skip).Take(take)
            .Select(a => new { a.Id, a.RecordNumber, a.ArrestNum, a.ArrestedAt, a.ArrestedAtUtc, a.ArrestedAtOffsetMinutes })
            .ToListAsync(cancellationToken))
        .Select(a => new Report(InvolvementOwnerTypes.Arrest, a.Id, a.RecordNumber, a.ArrestNum,
            RecordTimeZone.StoredWallClock(a.ArrestedAt, a.ArrestedAtUtc, a.ArrestedAtOffsetMinutes), IsVoided: false))
        .ToList();

    /// <summary>The newest of these citations by the date and time they are shown with, as for arrests.</summary>
    private static async Task<List<Report>> NewestAsync(
        IQueryable<CitationReadModel> citations, int skip, int take, CancellationToken cancellationToken) =>
        (await citations.AsNoTracking()
            .OrderByDescending(c => c.IssueDate).ThenByDescending(c => c.RecordNumber)
            .Skip(skip).Take(take)
            .Select(c => new { c.Id, c.RecordNumber, c.CitationNum, c.IssueDate, c.IssuedAtUtc, c.IssuedAtOffsetMinutes })
            .ToListAsync(cancellationToken))
        .Select(c => new Report(InvolvementOwnerTypes.Citation, c.Id, c.RecordNumber, c.CitationNum,
            RecordTimeZone.StoredWallClock(c.IssueDate, c.IssuedAtUtc, c.IssuedAtOffsetMinutes), IsVoided: false))
        .ToList();

    /// <summary>Newest first, a voided one after the rest.</summary>
    private static IEnumerable<T> InOrder<T>(IEnumerable<T> found, Func<T, Report> report) =>
        found.OrderBy(x => report(x).IsVoided).ThenByDescending(x => report(x).On);

    private static LastReportDto? ToDto(Report? report) => report is null
        ? null
        : new(report.Type, report.Id, report.RecordNumber, string.IsNullOrEmpty(report.Number) ? null : report.Number,
            DateOnly.FromDateTime(report.On), report.IsVoided);
}
