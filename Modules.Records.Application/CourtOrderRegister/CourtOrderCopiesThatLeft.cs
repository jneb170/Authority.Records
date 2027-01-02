using System.Globalization;
using System.Text.RegularExpressions;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Cases.Filing;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Interfaces;
using Modules.Records.Application.Interfaces.Release;
using Modules.Records.Application.Lookups;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.Application.CourtOrderRegister;

/// <summary>
/// The copies of an order's records that left the agency (roadmap 1.20 PR 4, D30), for the person who carries it out to know
/// whom the agency told: to whom, when, in what format and by whom, never what a copy said. The system lists; people notify.
/// Read before anything is deleted, since carrying an order out deletes the rows the list is read from. Null when the caller
/// may not see the order.
/// </summary>
/// <remarks>
/// A record in the scope the caller cannot open is counted and none of its copies shown, as the order page hides its line
/// (D8). So is a copy of an incident's report that holds an arrest or a citation in the scope, where the incident itself is one
/// the caller cannot open: its filing's number and its requester are the incident's. Which copies of a record they can open left
/// is this permission's to say, whatever other module the copy came from. The audit row names the order alone (D21).
/// </remarks>
[RequiresPermission(Permissions.CourtOrderCarryOut)]
[Audited(AuditKind.View, Subject = AuditSubjects.CourtOrder, SubjectKey = nameof(Id))]
public sealed record GetCourtOrderCopiesThatLeftQuery(Guid Id) : IRequest<CourtOrderCopiesThatLeftDto?>;

/// <param name="ScopeVersion">The scope the list was read for.</param>
/// <param name="Copies">The latest first.</param>
/// <param name="HiddenLineCount">Records on the order the caller cannot open, whose copies are not listed.</param>
/// <param name="HiddenCopyCount">
/// Copies of an incident's report that hold one of the order's arrests or citations, where the caller cannot open the incident:
/// someone who can must read the list too.
/// </param>
/// <param name="NotListed">What the list cannot know, in words for the clerk.</param>
public sealed record CourtOrderCopiesThatLeftDto(
    Guid OrderId,
    string Number,
    Guid ScopeVersion,
    IReadOnlyList<CourtOrderCopyThatLeftDto> Copies,
    int HiddenLineCount,
    int HiddenCopyCount,
    IReadOnlyList<string> NotListed);

/// <summary>One copy that left, once however many of the order's records are in it.</summary>
/// <param name="Kind">One of <see cref="CourtOrders.CopyKinds"/>.</param>
/// <param name="Recipient">Who it was for, as the agency recorded it; null when nobody was named.</param>
/// <param name="On">The day on the agency's calendar.</param>
/// <param name="Format">The file's format, where there was one.</param>
/// <param name="Reference">The copy's own number: the output, the request, the filing or the submission.</param>
/// <param name="LineIds">The scope lines whose record is in it, those the caller can open.</param>
public sealed record CourtOrderCopyThatLeftDto(
    string Kind,
    string KindLabel,
    string? Recipient,
    DateOnly On,
    string? Format,
    string? Reference,
    Guid? ByUserId,
    string? ByName,
    IReadOnlyList<Guid> LineIds);

public sealed class GetCourtOrderCopiesThatLeftValidator : AbstractValidator<GetCourtOrderCopiesThatLeftQuery>
{
    public GetCourtOrderCopiesThatLeftValidator() => RuleFor(x => x.Id).NotEmpty();
}

public sealed class GetCourtOrderCopiesThatLeftHandler(
    IApplicationDbContext db, ITenantProvider tenant, IAgencyTimeZoneProvider zones, IUserLookupService users, ICurrentUserContext currentUser)
    : IRequestHandler<GetCourtOrderCopiesThatLeftQuery, CourtOrderCopiesThatLeftDto?>
{
    public async Task<CourtOrderCopiesThatLeftDto?> Handle(GetCourtOrderCopiesThatLeftQuery request, CancellationToken cancellationToken)
    {
        var agencyId = CourtOrderRules.RequireAgency(tenant);
        var order = await db.CourtOrders.AsNoTracking().WhereVisibleTo(db.Access)
            .FirstOrDefaultAsync(o => o.Id == request.Id, cancellationToken);
        if (order is null)
            return null;
        // The list went with the person (D28): an empty one would say that nothing left.
        order.EnsureCopiesListed();
        return await ReadAsync(db, zones, users, currentUser, agencyId, order, cancellationToken);
    }

    /// <summary>The list as the caller may see it, for the order's page and for its certificate (<see cref="PrintCourtOrderCertificateCommand"/>).</summary>
    internal static async Task<CourtOrderCopiesThatLeftDto> ReadAsync(
        IApplicationDbContext db, IAgencyTimeZoneProvider zones, IUserLookupService users, ICurrentUserContext currentUser, Guid agencyId, CourtOrder order,
        CancellationToken cancellationToken)
    {
        var access = db.Access;
        var readable = await CourtOrderRules.ReadableLinesAsync(db, currentUser, access, order, cancellationToken);
        // Once the order is carried out the list is the one stored then: the rows it was read from are gone, or, of an order of nondisclosure, hold
        // what was given out since under its mark as well. Of one whose records are
        // removed again after a restore, some can be: then both. Before that nothing is stored.
        var stored = await db.CourtOrderCopiesLeft.AsNoTracking().Where(c => c.OrderId == order.Id).OrderBy(c => c.Position).ToListAsync(cancellationToken);
        IReadOnlyList<CourtOrderCopy> now = order.CarriedOutAtUtc is not null
            ? []
            : await CourtOrderCopies.ReadAsync(
                db, access, order.ScopeLines.Where(l => readable.Contains(l.Id)).ToList(), zones.GetTimeZone(agencyId), cancellationToken);
        now = CourtOrderCopies.NotStored(now, stored);
        // A print made for an inspection says that the record was sealed, for good: nobody but a custodian of records is told of one (D21), or that one is left out.
        // Nor of a filing that names a sealed arrest, which is not found for them before the order is carried out either (PR 10d).
        if (access.SealedRecordsHidden)
            stored.RemoveAll(c => c.Kind == CourtOrders.InspectionPrintCopy || c.IsOfSealedRecord);
        var found = now.Concat(Readable(stored, readable, await ReportsOfHiddenAsync(db, order, readable, access, cancellationToken))).ToList();
        // One that the order removed can't be opened any more, by anybody.
        var incidents = (await CourtOrderRules.ReadableIdsAsync(
                db, access, CourtOrders.IncidentRecord, found.Select(c => c.OfIncidentId).OfType<Guid>().Distinct().ToList(), cancellationToken))
            .Concat(order.ScopeLines.Where(l => l.RecordType == CourtOrders.IncidentRecord && CourtOrderRules.CouldOpenRemoved(access, l)).Select(l => l.RecordId)).ToHashSet();
        // A copy of an incident on the order is shown with that incident's line, not with the line of an arrest on it alone.
        var ofIncidents = order.ScopeLines.Where(l => l.RecordType is CourtOrders.IncidentRecord or CourtOrders.CaseRecord && readable.Contains(l.Id))
            .Select(l => l.Id).ToHashSet();
        var shown = found.ToLookup(c => !c.IsOfIncident || (c.OfIncidentId is { } of ? incidents.Contains(of) : c.LineIds.Any(ofIncidents.Contains)));
        var (copies, hidden) = (shown[true].ToList(), shown[false].ToList());
        // One of a report that is sealed to the caller, or was when the order removed it, is not counted to them: the count would say that there is one.
        var sealedReports = await SealedToAsync(db, order, readable, access, hidden.Select(c => c.OfIncidentId).OfType<Guid>().ToList(), cancellationToken);

        var userIds = copies.Select(c => c.ByUserId ?? Guid.Empty).Where(id => id != Guid.Empty).Distinct().ToList();
        IReadOnlyDictionary<Guid, string> names = userIds.Count == 0
            ? new Dictionary<Guid, string>()
            : await users.GetDisplayNamesAsync(userIds, cancellationToken);
        return new CourtOrderCopiesThatLeftDto(
            order.Id, order.DisplayNumber, order.ScopeVersion,
            copies.Select(c => new CourtOrderCopyThatLeftDto(
                c.Kind, CourtOrders.CopyKindLabel(c.Kind), c.Recipient, c.On, c.Format, c.Reference, c.ByUserId,
                c.ByUserId is { } by ? names.GetValueOrDefault(by) : null, [.. c.LineIds])).ToList(),
            order.ScopeLines.Count - readable.Count,
            hidden.Count(c => c.OfIncidentId is not { } of || !sealedReports.Contains(of)),
            CourtOrderCopies.NotListed);
    }

    /// <summary>
    /// Those of <paramref name="reports"/> that a court closed to the caller, with the reports and cases of the order's hidden lines whose record was sealed when it went.
    /// </summary>
    private static async Task<IReadOnlySet<Guid>> SealedToAsync(
        IApplicationDbContext db, CourtOrder order, IReadOnlySet<Guid> readable, RecordAccess access, IReadOnlyCollection<Guid> reports, CancellationToken cancellationToken)
    {
        if (reports.Count == 0 || !access.SealedRecordsHidden)
            return new HashSet<Guid>();
        var closed = await db.RestrictedRecords.SealsClosedTo(access).Where(id => reports.Contains(id)).ToHashSetAsync(cancellationToken);
        closed.UnionWith(order.ScopeLines.Where(l => l.WasSealed && !readable.Contains(l.Id)).Select(l => l.RecordId));
        return closed;
    }

    /// <param name="hidden">The report of each line on a report or a case that is hidden from the caller (<see cref="ReportsOfHiddenAsync"/>).</param>
    private static IEnumerable<CourtOrderCopy> Readable(
        IEnumerable<CourtOrderCopyLeft> stored, IReadOnlySet<Guid> readable, IReadOnlyDictionary<Guid, Guid> hidden) =>
        stored.Select(c => new CourtOrderCopy(
                c.Kind, c.Recipient, c.OnDate, c.Format, c.Reference, c.ByUserId, c.Lines().Where(readable.Contains).ToList(), c.IsOfIncident,
                c.OfIncidentId ?? (c.IsOfIncident ? c.Lines().Where(hidden.ContainsKey).Select(l => (Guid?)hidden[l]).FirstOrDefault() : null)))
            .Where(c => c.LineIds.Count > 0);

    /// <summary>
    /// The report of each line on a report or its case that the caller is not shown. What is stored leaves it to such a line to say which report a copy is of. Before the
    /// order is carried out the list is read for the lines the caller sees, and a copy listed for an arrest says its report itself: were it gone afterwards, the
    /// difference would say that the report is on the order.
    /// </summary>
    private static async Task<IReadOnlyDictionary<Guid, Guid>> ReportsOfHiddenAsync(
        IApplicationDbContext db, CourtOrder order, IReadOnlySet<Guid> readable, RecordAccess access, CancellationToken cancellationToken)
    {
        var hidden = order.ScopeLines.Where(l => !readable.Contains(l.Id)).ToList();
        var cases = await CourtOrderInvolvements.IncidentsOfAsync(
            db, access, hidden.Where(l => l.RecordType == CourtOrders.CaseRecord).Select(l => l.RecordId).ToList(), cancellationToken);
        // Of a case that went with its sealed report no record says the report any more: the case's own id then stands for it (SealedToAsync).
        return hidden.Where(l => l.RecordType == CourtOrders.IncidentRecord || cases.ContainsKey(l.RecordId)
                                 || (l is { RecordType: CourtOrders.CaseRecord, WasSealed: true } && access.SealedRecordsHidden))
            .ToDictionary(l => l.Id, l => cases.GetValueOrDefault(l.RecordId, l.RecordId));
    }
}

/// <summary>A copy that left, as the register keeps it: whom, when, how and by whom, and the scope lines whose record is in it.</summary>
/// <param name="IsOfIncident">
/// Whether it is a copy of an incident, or of its case's filing: whoever is shown it must be able to open that incident, also where
/// it is listed for an arrest or a citation on it.
/// </param>
/// <param name="OfIncidentId">That incident, where neither it nor its case is in the scope; its line says so otherwise.</param>
/// <param name="IsOfSealedRecord">It tells of a sealed record of its own: a filing that names a sealed arrest (<see cref="CourtOrderCopyLeft.IsOfSealedRecord"/>).</param>
internal sealed record CourtOrderCopy(
    string Kind, string? Recipient, DateOnly On, string? Format, string? Reference, Guid? ByUserId, IReadOnlyCollection<Guid> LineIds,
    bool IsOfIncident, Guid? OfIncidentId, bool IsOfSealedRecord = false);

/// <summary>
/// Finds the copies of a scope's records that left the agency (D30), from every store that says one did: the output log, the
/// audit trail's exports, the filings and disclosures to the prosecutor with their packets, the issued release copies, the
/// issued blotters, the reports to the state and the interface engine's ledger. Within the caller's agency, deleted records included.
/// </summary>
/// <remarks>
/// It reads for the lines it is given and leaves who may see them to its caller. A copy made of a record the order does not
/// cover is listed only when that copy is known to hold one that it does: an incident report released with the arrest on it,
/// another defendant's filing packet that names the person arrested. A draft of such a packet, taken out before anything was
/// filed, is listed too: nothing kept says whom it named, and it named the people on the report.
/// </remarks>
internal static partial class CourtOrderCopies
{
    /// <summary>Who a state report goes to, in any state.</summary>
    public const string StateProgram = "The state's crime reporting program";

    /// <summary>Who an issued blotter goes to.</summary>
    public const string Public = "The public";

    /// <summary>
    /// A submission to the state as a copy's reference starts with it: the month it reports and which of the month's it is. The certificate reads the month back
    /// (<see cref="Submission"/>), because nothing else says it once the order is carried out.
    /// </summary>
    public static string SubmissionReference(int month, int year, int sequence) => Text($"{month:00}/{year}, submission {sequence}");

    /// <summary>What <see cref="SubmissionReference"/> wrote: the month and the year.</summary>
    [GeneratedRegex(@"^(\d{2})/(\d{4}), submission \d+")]
    public static partial Regex Submission();

    /// <summary>What no store can say, whoever reads the list: on the certificate too (<see cref="PrintCourtOrderCertificateCommand"/>).</summary>
    public static readonly IReadOnlyList<string> NeverKnown =
    [
        "Exported lists, and printed lists of what was sent to other systems, are found through the audit trail, so one older than the trail is kept for is not listed. "
        + "Nor is a printed list that names a record only as held back for a court order or under an order of nondisclosure.",
        "A print or export names its recipient only when the person who made it typed one. Copies passed on after that, "
        + "screenshots and photocopies are not known to the system.",
        "A print or file of another record that mentions the person, but is not on this order, is not listed. Nor is a copy of a "
        + "report that an arrest or citation on this order was taken off before the list was read.",
        "A return package printed for a court, under this order or another, is not listed.",
    ];

    /// <summary>What no store can say, told to the clerk with the list so that it is not read as complete.</summary>
    public static readonly IReadOnlyList<string> NotListed =
    [
        .. NeverKnown,
        "Labels and hand-off receipts for evidence taken on a report are not listed. Whoever signed for an item is in its custody history, which goes with "
        + "the report when an order removes it: read that history before the order is carried out.",
    ];

    /// <summary>
    /// Those of <paramref name="found"/> that the order does not have stored yet: all of them until a restored backup brought its
    /// records back (<see cref="CourtOrder.IsFinishedBySystem"/>). A copy that names one of the records still there is found a second time then, and is listed once.
    /// </summary>
    public static IReadOnlyList<CourtOrderCopy> NotStored(IReadOnlyList<CourtOrderCopy> found, IReadOnlyList<CourtOrderCopyLeft> stored)
    {
        var known = stored.CountBy(c => (c.Kind, c.Recipient, c.OnDate, c.Format, c.Reference, c.ByUserId)).ToDictionary();
        return found.GroupBy(c => (c.Kind, c.Recipient, c.On, c.Format, c.Reference, c.ByUserId))
            .SelectMany(g => g.Skip(known.GetValueOrDefault(g.Key))).ToList();
    }

    /// <summary>The copies of the records on <paramref name="lines"/>, the latest first.</summary>
    /// <param name="wereSealed">
    /// Of what is stored after a restore: the records the journal says were sealed. The backup can be from before the seal, which is put on again after this.
    /// </param>
    public static async Task<IReadOnlyList<CourtOrderCopy>> ReadAsync(
        IApplicationDbContext db, RecordAccess access, IReadOnlyCollection<CourtOrderScopeLine> lines, TimeZoneInfo zone,
        CancellationToken cancellationToken, IReadOnlySet<Guid>? wereSealed = null)
    {
        if (lines.Count == 0)
            return [];
        var reach = await Reach.OfAsync(db, access, lines, cancellationToken);
        var found = new Found(zone);
        await OutputsAsync(db, access, reach, found, cancellationToken);
        await InspectionPrintsAsync(db, access, reach, found, cancellationToken);
        await ListsAsync(db, access, reach, found, cancellationToken);
        var events = await EventsAsync(db, access, lines, cancellationToken);
        await FilingsAsync(db, access, events, reach, wereSealed, found, cancellationToken);
        await ReleaseCopiesAsync(db, access, lines, events, reach, found, cancellationToken);
        await BlottersAsync(db, access, reach, found, cancellationToken);
        await StateReportsAsync(db, access, events, reach, found, cancellationToken);
        await InterfaceMessagesAsync(db, access, reach, found, cancellationToken);
        return found.Latest();
    }

    /// <summary>
    /// The records whose copies count for each line: the record itself; an incident's case, which its report goes with; for
    /// a name record, every record merged into it; and of a report, the evidence items taken in on it and the requests to dispose of
    /// one, whose chain of custody and disposition record are printed for a court or counsel (roadmap 1.20 PR 4d).
    /// </summary>
    private sealed class Reach
    {
        private readonly Dictionary<Guid, HashSet<Guid>> _lines = [];

        /// <summary>Every record a copy is looked for.</summary>
        public List<Guid> Ids => [.. _lines.Keys];

        public IEnumerable<Guid> LinesOf(Guid? recordId) =>
            recordId is { } id && _lines.TryGetValue(id, out var lines) ? lines : [];

        private void Add(Guid recordId, Guid lineId)
        {
            if (!_lines.TryGetValue(recordId, out var lines))
                _lines[recordId] = lines = [];
            lines.Add(lineId);
        }

        public static async Task<Reach> OfAsync(
            IApplicationDbContext db, RecordAccess access, IReadOnlyCollection<CourtOrderScopeLine> lines, CancellationToken cancellationToken)
        {
            var reach = new Reach();
            foreach (var line in lines)
                reach.Add(line.RecordId, line.Id);

            var incidents = RecordsOf(lines, CourtOrders.IncidentRecord);
            if (incidents.Count > 0)
            {
                var cases = await db.Cases.AsNoTracking().ReadToDecide(access).Where(c => incidents.Contains(c.IncidentId))
                    .Select(c => new { c.Id, c.IncidentId }).ToListAsync(cancellationToken);
                foreach (var c in cases)
                    foreach (var line in reach.LinesOf(c.IncidentId).ToList())
                        reach.Add(c.Id, line);
            }

            var names = RecordsOf(lines, CourtOrders.NameRecord);
            if (names.Count > 0)
            {
                foreach (var (name, standsFor) in await CourtOrderCandidateSearch.NamesStandingForAsync(db, access, names, cancellationToken))
                    foreach (var line in reach.LinesOf(standsFor).ToList())
                        reach.Add(name, line);
            }

            var reports = lines.Where(l => InvolvementOwnerTypes.IsSupported(l.RecordType)).Select(l => l.RecordId).Distinct().ToList();
            var items = (await db.EvidenceItems.AsNoTracking().Where(i => i.AgencyId == access.AgencyId && reports.Contains(i.OwnerId))
                .Select(i => new { i.Id, i.OwnerId }).ToListAsync(cancellationToken)).ToDictionary(i => i.Id, i => i.OwnerId);
            if (items.Count > 0)
            {
                var itemIds = items.Keys.ToList();
                var places = await db.EvidenceDispositionItems.AsNoTracking().Where(p => p.AgencyId == access.AgencyId && itemIds.Contains(p.EvidenceItemId))
                    .Select(p => new { p.EvidenceDispositionRequestId, p.EvidenceItemId }).ToListAsync(cancellationToken);
                foreach (var (id, report) in items.Select(i => (i.Key, i.Value)).Concat(places.Select(p => (p.EvidenceDispositionRequestId, items[p.EvidenceItemId]))))
                    foreach (var line in reach.LinesOf(report).ToList())
                        reach.Add(id, line);
            }
            return reach;
        }
    }

    /// <summary>The copies found, each once: a second line that reaches the same copy is added to it.</summary>
    private sealed class Found(TimeZoneInfo zone)
    {
        private sealed record Copy(
            string? Recipient, DateOnly On, DateTime AtUtc, string? Format, string? Reference, Guid? ByUserId, bool IsOfIncident,
            Guid? OfIncidentId, bool IsOfSealedRecord)
        {
            public HashSet<Guid> Lines { get; } = [];
        }

        private readonly Dictionary<(string Kind, Guid Source, int Part), Copy> _copies = [];

        /// <param name="source">The row that says the copy left; with <paramref name="part"/>, what tells one copy from another.</param>
        /// <param name="on">The day it left where the row holds a calendar day; otherwise <paramref name="atUtc"/>'s.</param>
        /// <param name="ofIncident">Whether it is a copy of an incident (<see cref="CourtOrderCopy.IsOfIncident"/>), and <paramref name="of"/> the incident where it is not in the scope.</param>
        /// <param name="ofSealed">Whether it tells of a sealed record of its own (<see cref="CourtOrderCopy.IsOfSealedRecord"/>).</param>
        public void Add(
            string kind, Guid source, int part, IEnumerable<Guid> lines, string? recipient, DateTime atUtc, string? format,
            string? reference, Guid? byUserId, DateOnly? on = null, bool ofIncident = false, Guid? of = null, bool ofSealed = false)
        {
            var reached = lines.ToList();
            if (reached.Count == 0)
                return;
            if (!_copies.TryGetValue((kind, source, part), out var copy))
            {
                var instant = DateTime.SpecifyKind(atUtc, DateTimeKind.Utc);
                _copies[(kind, source, part)] = copy = new Copy(
                    recipient, on ?? DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(instant, zone)), instant, format, reference,
                    byUserId == Guid.Empty ? null : byUserId, ofIncident, of, ofSealed);
            }
            copy.Lines.UnionWith(reached);
        }

        public IReadOnlyList<CourtOrderCopy> Latest() =>
            _copies.OrderByDescending(c => c.Value.On).ThenByDescending(c => c.Value.AtUtc)
                .ThenBy(c => c.Key.Kind, StringComparer.Ordinal).ThenBy(c => c.Value.Reference, StringComparer.Ordinal)
                .Select(c => new CourtOrderCopy(
                    c.Key.Kind, c.Value.Recipient, c.Value.On, c.Value.Format, c.Value.Reference, c.Value.ByUserId, c.Value.Lines,
                    c.Value.IsOfIncident, c.Value.OfIncidentId, c.Value.IsOfSealedRecord))
                .ToList();
    }

    private static List<Guid> RecordsOf(IEnumerable<CourtOrderScopeLine> lines, string recordType) =>
        lines.Where(l => l.RecordType == recordType).Select(l => l.RecordId).Distinct().ToList();

    /// <summary>
    /// The output log's prints and downloads of a record. Handed out only: one prepared and never confirmed, or refused, did
    /// not leave. A release copy is in the log too, and is taken from its request, which names the requester. A label or a receipt of an item
    /// is not one (<see cref="NotListed"/>).
    /// </summary>
    private static async Task OutputsAsync(
        IApplicationDbContext db, RecordAccess access, Reach reach, Found found, CancellationToken cancellationToken)
    {
        var ids = reach.Ids;
        var outputs = await db.RecordOutputs.AsNoTracking()
            .Where(o => o.AgencyId == access.AgencyId && o.Outcome == RecordOutputs.Completed && o.Kind != RecordOutputs.Release
                        && o.OutputType != RecordOutputs.EvidenceLabels && o.OutputType != RecordOutputs.EvidenceReceipt && o.SubjectId != null && ids.Contains(o.SubjectId.Value))
            .Select(o => new { o.Id, o.SubjectId, o.OutputType, o.Format, o.Recipient, o.Year, o.Number, o.ByUserId, o.AtUtc })
            .ToListAsync(cancellationToken);
        foreach (var o in outputs)
            found.Add(o.OutputType == RecordOutputs.Attachment ? CourtOrders.DownloadedFileCopy : CourtOrders.PrintedCopy,
                o.Id, 0, reach.LinesOf(o.SubjectId), o.Recipient, o.AtUtc, RecordOutputs.FormatLabel(o.Format),
                RecordOutputs.FormatNumber(o.Year, o.Number), o.ByUserId);
    }

    /// <summary>
    /// The prints made of a record while it was sealed, for the person an inspection order names (D19). The output log names the inspection order alone,
    /// and that order says which record it was, and for whom. Read for a custodian of records, and for what an order stores, which is read in system mode.
    /// </summary>
    private static async Task InspectionPrintsAsync(
        IApplicationDbContext db, RecordAccess access, Reach reach, Found found, CancellationToken cancellationToken)
    {
        if (access.SealedRecordsHidden)
            return;
        var ids = reach.Ids;
        var orders = await db.CourtOrders.AsNoTracking()
            .Where(o => o.AgencyId == access.AgencyId && o.Effect == CourtOrders.Inspect && o.InspectionPrints.Any() && o.ScopeLines.Any(l => ids.Contains(l.RecordId)))
            .ToListAsync(cancellationToken);
        var prints = orders.SelectMany(o => o.InspectionPrints, (o, p) => (Print: p, o.ScopeLines.First(l => l.Id == p.LineId).RecordId))
            .Where(p => ids.Contains(p.RecordId)).ToDictionary(p => p.Print.Id);
        var logged = prints.Keys.ToList();
        var outputs = await db.RecordOutputs.AsNoTracking()
            .Where(o => o.AgencyId == access.AgencyId && o.Outcome == RecordOutputs.Completed && logged.Contains(o.Id))
            .Select(o => new { o.Id, o.Format, o.Year, o.Number, o.ByUserId, o.AtUtc })
            .ToListAsync(cancellationToken);
        foreach (var o in outputs)
            found.Add(CourtOrders.InspectionPrintCopy, o.Id, 0, reach.LinesOf(prints[o.Id].RecordId), prints[o.Id].Print.ReleasedTo ?? prints[o.Id].Print.InspectorName,
                o.AtUtc, RecordOutputs.FormatLabel(o.Format), RecordOutputs.FormatNumber(o.Year, o.Number), o.ByUserId);
    }

    /// <summary>
    /// The lists exported with a record in them, and the prints of the interface engine's ledger (roadmap 1G.0 PR 14b) and of the lookup log (1G.1). The output log's row says
    /// a list was handed out, not what was in it; the audit trail's access row names the records in the file, and the two were written by one request.
    /// </summary>
    private static async Task ListsAsync(
        IApplicationDbContext db, RecordAccess access, Reach reach, Found found, CancellationToken cancellationToken)
    {
        var ids = reach.Ids;
        var exports = db.AuditLogReadModels.AsNoTracking()
            .Where(a => a.AgencyId == access.AgencyId
                        && (a.Category == nameof(AuditKind.Export) || a.RequestName == nameof(PrintInterfaceLedgerCommand)
                            || a.RequestName == nameof(PrintLookupLogCommand))
                        && a.Outcome == AuditOutcomes.Succeeded && a.CorrelationId != null);
        var listed = await exports
            // What was in the file, and not that a part of it was sealed then: the file held no more of the record for that.
            .SelectMany(a => a.Subjects.Where(s => s.RecordType != AuditSubjects.SealedRecord && s.RecordId != null && ids.Contains(s.RecordId.Value)),
                (a, s) => new { Request = a.CorrelationId!.Value, RecordId = s.RecordId!.Value })
            .Distinct().ToListAsync(cancellationToken);
        // The row itself holds its first record, and the only one of a list of one, which has no list of subjects.
        listed.AddRange(await exports.Where(a => ids.Contains(a.AggregateId))
            .Select(a => new { Request = a.CorrelationId!.Value, RecordId = a.AggregateId })
            .Distinct().ToListAsync(cancellationToken));
        if (listed.Count == 0)
            return;

        var requests = listed.Select(l => l.Request).Distinct().ToList();
        var outputs = await db.AuditLogReadModels.AsNoTracking()
            .Where(a => a.CorrelationId != null && requests.Contains(a.CorrelationId.Value))
            .Join(db.RecordOutputs.AsNoTracking(), a => a.AggregateId, o => o.Id, (a, o) => new { Request = a.CorrelationId!.Value, Output = o })
            // A file download is an export too, found by its record above.
            .Where(x => x.Output.AgencyId == access.AgencyId && x.Output.Outcome == RecordOutputs.Completed
                        && ((x.Output.Kind == RecordOutputs.Export && x.Output.SubjectId == null) || x.Output.OutputType == RecordOutputs.InterfaceLedger
                            || x.Output.OutputType == RecordOutputs.LookupLog))
            .Select(x => new { x.Request, x.Output.Id, x.Output.Kind, x.Output.Recipient, x.Output.Format, x.Output.Year, x.Output.Number, x.Output.ByUserId, x.Output.AtUtc })
            .Distinct().ToListAsync(cancellationToken);
        var records = listed.ToLookup(l => l.Request, l => l.RecordId);
        foreach (var o in outputs)
            found.Add(o.Kind == RecordOutputs.Export ? CourtOrders.ExportedCopy : CourtOrders.PrintedListCopy,
                o.Id, 0, records[o.Request].SelectMany(id => reach.LinesOf(id)), o.Recipient, o.AtUtc,
                RecordOutputs.FormatLabel(o.Format), RecordOutputs.FormatNumber(o.Year, o.Number), o.ByUserId);
    }

    /// <summary>
    /// The filings and disclosures to the prosecutor, and the packets taken out of the system. Every one on an incident or a
    /// case in the scope. For an arrest or a citation: one that names the arrest or whose defendant is the person, and another
    /// defendant's on the same report when the packet that went with it names the person or the arrest, or when it was a draft.
    /// </summary>
    private static async Task FilingsAsync(
        IApplicationDbContext db, RecordAccess access, IReadOnlyList<ScopeEvent> events, Reach reach, IReadOnlySet<Guid>? wereSealed, Found found,
        CancellationToken cancellationToken)
    {
        var ids = reach.Ids;
        var reports = events.SelectMany(e => e.Incidents).Distinct().ToList();
        // A filing sends what was on every arrest and citation that was on the report then, on it still or not.
        var sentOf = await FilingsSentOfAsync(db, access, events.Select(e => e.RecordId).ToList(), cancellationToken);
        // One that went with its sealed arrest is told of to no reader the seal is closed to; what an order stores is read in system mode, and is all of them,
        // each saying whether it is one.
        var filings = await db.CaseFilings.AsNoTracking().WhereArrestOpenTo(access)
            .Where(f => f.AgencyId == access.AgencyId
                        && (ids.Contains(f.CaseId) || ids.Contains(f.IncidentId) || reports.Contains(f.IncidentId)
                            || (f.ArrestId != null && ids.Contains(f.ArrestId.Value)) || sentOf.Contains(f.Id)))
            .Select(f => new
            {
                f.Id, f.Number, f.CaseId, f.IncidentId, f.ArrestId, f.DefendantNameId, f.ProsecutorOfficeId,
                Disclosures = f.Disclosures.Select(d => new { d.Number, d.DisclosedAtUtc, d.CertifiedByUserId }).ToList(),
            })
            .ToListAsync(cancellationToken);
        if (filings.Count == 0)
            return;

        var filingIds = filings.Select(f => f.Id).ToList();
        var arrestIds = filings.Select(f => f.ArrestId).OfType<Guid>().Distinct().ToList();
        var sealedArrests = await SealedRecords.Ids(db).Where(id => arrestIds.Contains(id)).ToHashSetAsync(cancellationToken);
        sealedArrests.UnionWith(arrestIds.Where(id => wereSealed?.Contains(id) == true));
        var officeIds = filings.Select(f => f.ProsecutorOfficeId).Distinct().ToList();
        var offices = await db.PicklistItems.AsNoTracking()
            .Where(p => p.AgencyId == access.AgencyId && officeIds.Contains(p.Id))
            .ToDictionaryAsync(p => p.Id, p => p.Label, cancellationToken);
        var handedOut = (await db.CaseFilingExports.AsNoTracking()
                .Where(x => x.AgencyId == access.AgencyId && filingIds.Contains(x.FilingId))
                .Select(x => new { x.Id, x.FilingId, x.DisclosureNumber, x.ExportedByUserId, x.ExportedAtUtc }).ToListAsync(cancellationToken))
            .ToLookup(x => x.FilingId);

        // Another defendant's filing holds the person only where the packet that went with it says so.
        var whole = filings.ToDictionary(f => f.Id, f => reach.LinesOf(f.CaseId).Concat(reach.LinesOf(f.IncidentId)).Concat(reach.LinesOf(f.ArrestId))
            .Concat(events.Where(e => e.Incidents.Contains(f.IncidentId) && e.PersonNames.Contains(f.DefendantNameId)).SelectMany(e => reach.LinesOf(e.RecordId)))
            .ToHashSet());
        var unsure = filings.Where(f => sentOf.Contains(f.Id) || events.Any(e => e.Incidents.Contains(f.IncidentId))).Select(f => f.Id).ToList();
        var named = await NamedInPacketsAsync(db, access, unsure, events, reach, cancellationToken);

        foreach (var f in filings)
        {
            var office = offices.GetValueOrDefault(f.ProsecutorOfficeId) ?? "Prosecutor";
            Guid? of = reach.LinesOf(f.CaseId).Concat(reach.LinesOf(f.IncidentId)).Any() ? null : f.IncidentId;
            var ofSealed = f.ArrestId is { } arrestId && sealedArrests.Contains(arrestId);
            foreach (var d in f.Disclosures)
                found.Add(d.Number == 1 ? CourtOrders.ProsecutorFilingCopy : CourtOrders.ProsecutorDisclosureCopy, f.Id, d.Number,
                    whole[f.Id].Concat(named[(f.Id, d.Number)]), office, d.DisclosedAtUtc, null,
                    d.Number == 1 ? Text($"Filing {f.Number}") : Text($"Filing {f.Number}, disclosure {d.Number}"), d.CertifiedByUserId, ofIncident: true, of: of,
                    ofSealed: ofSealed);
            foreach (var x in handedOut[f.Id])
                // A draft's preview keeps no copy of what it held. It held the people on the report, so it counts for every arrest and
                // citation on that report: a copy too many on the list costs a call, one missing is a copy nobody asks for.
                found.Add(CourtOrders.FilingPacketCopy, x.Id, 0,
                    whole[f.Id].Concat(x.DisclosureNumber is { } number
                        ? named[(f.Id, number)]
                        : events.Where(e => e.Incidents.Contains(f.IncidentId)).SelectMany(e => reach.LinesOf(e.RecordId))),
                    null, x.ExportedAtUtc, null,
                    x.DisclosureNumber is { } nth ? Text($"Filing {f.Number}, disclosure {nth}") : Text($"Filing {f.Number}, draft"), x.ExportedByUserId,
                    ofIncident: true, of: of, ofSealed: ofSealed);
        }
    }

    /// <summary>
    /// The filings that disclosed a narrative, a file or a booking photo of one of the arrests and citations, and those with a packet that names one: it can say that files
    /// of the record are not in it.
    /// </summary>
    private static async Task<List<Guid>> FilingsSentOfAsync(
        IApplicationDbContext db, RecordAccess access, IReadOnlyCollection<Guid> recordIds, CancellationToken cancellationToken)
    {
        if (recordIds.Count == 0)
            return [];
        var items = await db.NarrativeLinks.AsNoTracking().IgnoreQueryFilters([QueryFilterNames.SoftDelete])
            .Where(l => (l.OwnerType == NarrativeOwnerTypes.Arrest || l.OwnerType == NarrativeOwnerTypes.Citation) && recordIds.Contains(l.OwnerId)).Select(l => l.NarrativeId).ToListAsync(cancellationToken);
        items.AddRange(await db.Attachments.AsNoTracking().IgnoreQueryFilters([QueryFilterNames.SoftDelete])
            .Where(f => (f.OwnerType == AttachmentOwnerTypes.Arrest || f.OwnerType == AttachmentOwnerTypes.Citation) && recordIds.Contains(f.OwnerId)).Select(f => f.Id).ToListAsync(cancellationToken));
        items.AddRange(await db.MugshotLinks.AsNoTracking()
            .Where(l => l.OwnerType == MugshotOwnerTypes.Arrest && recordIds.Contains(l.OwnerId)).Select(l => l.MugshotId).ToListAsync(cancellationToken));
        var filings = items.Count == 0 ? [] : await db.CaseFilings.AsNoTracking()
            .Where(f => f.AgencyId == access.AgencyId && f.DisclosedItems.Any(i => items.Contains(i.ItemId))).Select(f => f.Id).ToListAsync(cancellationToken);
        var records = recordIds.Select(id => id.ToString()).ToList();
        filings.AddRange(await db.CaseFilingPackets.AsNoTracking()
            .Where(p => p.AgencyId == access.AgencyId && records.Any(id => p.Content.Contains(id))).Select(p => p.FilingId).ToListAsync(cancellationToken));
        return filings.Distinct().ToList();
    }

    /// <summary>An arrest or a citation in the scope: its person, under every name record that stands for them, and its reports.</summary>
    private sealed record ScopeEvent(
        Guid RecordId, string? ArrestNumber, IReadOnlySet<Guid> PersonNames, IReadOnlySet<long> PersonNumbers, IReadOnlySet<Guid> Incidents);

    private static async Task<IReadOnlyList<ScopeEvent>> EventsAsync(
        IApplicationDbContext db, RecordAccess access, IReadOnlyCollection<CourtOrderScopeLine> lines, CancellationToken cancellationToken)
    {
        var arrestIds = RecordsOf(lines, CourtOrders.ArrestRecord);
        var citationIds = RecordsOf(lines, CourtOrders.CitationRecord);
        if (arrestIds.Count + citationIds.Count == 0)
            return [];
        var rows = await db.Arrests.AsNoTracking().ReadToDecide(access).Where(a => arrestIds.Contains(a.Id))
            .Select(a => new { a.Id, a.NameId, Number = (string?)a.ArrestNum }).ToListAsync(cancellationToken);
        rows.AddRange(await db.Citations.AsNoTracking().ReadToDecide(access).Where(c => citationIds.Contains(c.Id))
            .Select(c => new { c.Id, NameId = c.DefendantNameId, Number = (string?)null }).ToListAsync(cancellationToken));
        var links = (await db.IncidentArrestLinks.AsNoTracking().Where(l => arrestIds.Contains(l.ArrestId))
                .Select(l => new { l.IncidentId, RecordId = l.ArrestId }).ToListAsync(cancellationToken))
            .Concat(await db.IncidentCitationLinks.AsNoTracking().Where(l => citationIds.Contains(l.CitationId))
                .Select(l => new { l.IncidentId, RecordId = l.CitationId }).ToListAsync(cancellationToken))
            .ToLookup(l => l.RecordId, l => l.IncidentId);

        var people = rows.Select(r => r.NameId).OfType<Guid>().Distinct().ToList();
        var standing = people.Count == 0
            ? new Dictionary<Guid, Guid>()
            : await CourtOrderCandidateSearch.NamesStandingForAsync(db, access, people, cancellationToken);
        var nameIds = standing.Keys.ToList();
        var numbers = await db.Names.AsNoTracking().ReadToDecide(access).Where(n => nameIds.Contains(n.Id))
            .Select(n => new { n.Id, n.RecordNumber }).ToDictionaryAsync(n => n.Id, n => n.RecordNumber, cancellationToken);
        var names = standing.ToLookup(s => s.Value, s => s.Key);
        return rows.Select(r =>
        {
            var person = r.NameId is { } id ? names[id].ToHashSet() : [];
            return new ScopeEvent(r.Id, r.Number, person, person.Where(numbers.ContainsKey).Select(n => numbers[n]).ToHashSet(), links[r.Id].ToHashSet());
        }).ToList();
    }

    /// <summary>The lines each stored packet names, by its filing and disclosure: the person's record number, the arrest's number, or something of the arrest or the citation.</summary>
    private static async Task<ILookup<(Guid FilingId, int Disclosure), Guid>> NamedInPacketsAsync(
        IApplicationDbContext db, RecordAccess access, IReadOnlyList<Guid> filingIds, IReadOnlyList<ScopeEvent> events, Reach reach,
        CancellationToken cancellationToken)
    {
        var named = new List<((Guid, int) Packet, Guid Line)>();
        if (filingIds.Count > 0)
        {
            var packets = await db.CaseFilingPackets.AsNoTracking()
                .Where(p => p.AgencyId == access.AgencyId && filingIds.Contains(p.FilingId))
                .Select(p => new { p.FilingId, p.DisclosureNumber, p.Content }).ToListAsync(cancellationToken);
            foreach (var p in packets)
            {
                var packet = FilingPacket.Deserialize(p.Content);
                var numbers = packet.NameRecordNumbers();
                var records = FilingPacketRecords.RecordsIn(packet);
                foreach (var e in events.Where(e => e.PersonNumbers.Overlaps(numbers) || records.ContainsKey(e.RecordId)
                                                    || (e.ArrestNumber is { Length: > 0 } arrest && packet.Arrest?.ArrestNumber == arrest)))
                    named.AddRange(reach.LinesOf(e.RecordId).Select(line => ((p.FilingId, p.DisclosureNumber), line)));
            }
        }
        return named.ToLookup(n => (n.Packet.Item1, n.Packet.Item2), n => n.Line);
    }

    /// <summary>
    /// The copies issued under public information requests: of an incident in the scope, and of any incident's report issued with
    /// an arrest in the scope left in it, or with the person of an arrest or a citation in the scope left in among its people. The
    /// requester and the date come from the request.
    /// </summary>
    private static async Task ReleaseCopiesAsync(
        IApplicationDbContext db, RecordAccess access, IReadOnlyCollection<CourtOrderScopeLine> lines, IReadOnlyList<ScopeEvent> events,
        Reach reach, Found found, CancellationToken cancellationToken)
    {
        // An element's key begins with what it is about: "arrest.{id}.charge.{id}", "person.{involvement id}.name"
        // (IncidentReleaseBuilder). A copy never has an element of a linked citation: only the confirmation of the cited person's age names one.
        var about = RecordsOf(lines, CourtOrders.ArrestRecord).Select(id => (Key: $"arrest.{id}", RecordId: id)).ToList();
        var reports = events.SelectMany(e => e.Incidents).Distinct().ToList();
        var names = events.SelectMany(e => e.PersonNames).Distinct().ToList();
        var people = reports.Count == 0 || names.Count == 0
            ? []
            // One taken off the report since, or whose role changed (which ends one row and starts another), is in the copies
            // issued before that.
            : await db.NameInvolvements.AsNoTracking().ReadToDecide(access)
                .Where(x => x.OwnerType == InvolvementOwnerTypes.Incident && reports.Contains(x.OwnerId) && names.Contains(x.NameId))
                .Select(x => new { x.Id, x.OwnerId, x.NameId }).ToListAsync(cancellationToken);
        about.AddRange(people.SelectMany(x => events.Where(e => e.Incidents.Contains(x.OwnerId) && e.PersonNames.Contains(x.NameId))
            .Select(e => (Key: $"person.{x.Id}", e.RecordId))));
        var recordsOf = about.ToLookup(x => x.Key, x => x.RecordId);
        var keys = recordsOf.Select(x => x.Key).ToList();
        // "arrest." and "person." are as long as each other, and so is every id.
        const int keyLength = 43;
        var included = keys.Count == 0
            ? []
            : await db.ReleaseCopies.AsNoTracking().ReadToDecide(access).Where(c => c.Status == ReleaseCopies.Issued)
                .SelectMany(c => c.Decisions, (c, d) => new { CopyId = c.Id, d.Decision, d.ElementKey })
                .Where(x => x.Decision == ReleaseCopies.Included && keys.Contains(x.ElementKey.Substring(0, keyLength)))
                .Select(x => new { x.CopyId, Key = x.ElementKey.Substring(0, keyLength) }).Distinct()
                .ToListAsync(cancellationToken);
        var linesOf = included.ToLookup(x => x.CopyId, x => x.Key);

        var ids = reach.Ids;
        var copyIds = linesOf.Select(x => x.Key).ToList();
        var copies = await db.ReleaseCopies.AsNoTracking().ReadToDecide(access)
            .Where(c => c.Status == ReleaseCopies.Issued && c.IssuedAtUtc != null && (ids.Contains(c.RecordId) || copyIds.Contains(c.Id)))
            .Select(c => new { c.Id, c.RecordId, c.RequestId, c.Sequence, IssuedAtUtc = c.IssuedAtUtc!.Value, c.IssuedByUserId })
            .ToListAsync(cancellationToken);
        if (copies.Count == 0)
            return;
        var requestIds = copies.Select(c => c.RequestId).Distinct().ToList();
        var requests = await db.ReleaseRequests.AsNoTracking().Where(r => r.AgencyId == access.AgencyId && requestIds.Contains(r.Id))
            .Select(r => new { r.Id, r.Year, r.Number, r.RequesterName, r.RequesterOrganization })
            .ToDictionaryAsync(r => r.Id, cancellationToken);
        foreach (var c in copies)
        {
            var request = requests.GetValueOrDefault(c.RequestId);
            found.Add(CourtOrders.ReleasedCopy, c.Id, 0,
                reach.LinesOf(c.RecordId).Concat(linesOf[c.Id].SelectMany(key => recordsOf[key]).SelectMany(id => reach.LinesOf(id))),
                string.IsNullOrWhiteSpace(request?.RequesterOrganization) ? request?.RequesterName : $"{request.RequesterName}, {request.RequesterOrganization}",
                c.IssuedAtUtc, RecordOutputs.FormatLabel(RecordOutputs.Pdf),
                request is null ? null : Text($"{ReleaseRequests.FormatNumber(request.Year, request.Number)}, copy {c.Sequence}"), c.IssuedByUserId,
                ofIncident: true, of: reach.LinesOf(c.RecordId).Any() ? null : c.RecordId);
        }
    }

    /// <summary>The media blotters issued with a record on them.</summary>
    private static async Task BlottersAsync(
        IApplicationDbContext db, RecordAccess access, Reach reach, Found found, CancellationToken cancellationToken)
    {
        var ids = reach.Ids;
        var blotters = await db.IssuedPublicOutputs.AsNoTracking().Where(o => o.AgencyId == access.AgencyId)
            .SelectMany(o => o.Records.Where(r => ids.Contains(r.RecordId)),
                (o, r) => new { o.Id, r.RecordId, o.OutputNumber, o.IssuedAtUtc, o.IssuedByUserId })
            .ToListAsync(cancellationToken);
        foreach (var b in blotters)
            found.Add(CourtOrders.MediaBlotterCopy, b.Id, 0, reach.LinesOf(b.RecordId), Public, b.IssuedAtUtc,
                RecordOutputs.FormatLabel(RecordOutputs.Pdf), b.OutputNumber, b.IssuedByUserId);
    }

    /// <summary>
    /// The reports to the state with a record in them: each submission sent, or whose file was taken out to send; and a report
    /// the state accepted that no submission here holds, as one entered by hand is. A held item was never in the file.
    /// </summary>
    private static async Task StateReportsAsync(
        IApplicationDbContext db, RecordAccess access, IReadOnlyList<ScopeEvent> events, Reach reach, Found found,
        CancellationToken cancellationToken)
    {
        var ids = reach.Ids;
        // An incident's report carries its arrestees, named in the item by the records they came from ("Arrest:{id}").
        var arrestees = events.Select(e => e.RecordId.ToString("D")).ToList();
        var reports = events.SelectMany(e => e.Incidents).Distinct().ToList();
        var items = await db.NibrsSubmissions.AsNoTracking()
            .Where(s => s.AgencyId == access.AgencyId && (s.SentOn != null || s.FileDownloadedAtUtc != null))
            .SelectMany(s => s.Items.Where(i => !i.Held
                    && ((i.SourceId != null && (ids.Contains(i.SourceId.Value) || reports.Contains(i.SourceId.Value)))
                        || (i.ContributingRecords != null && arrestees.Any(a => i.ContributingRecords.Contains(a))))),
                (s, i) => new
                {
                    s.Id, s.ReportingYear, s.ReportingMonth, s.Sequence, s.SentOn, s.SentAtUtc, s.SentByUserId, s.FileDownloadedAtUtc,
                    s.StateReference, i.SourceId, i.ContributingRecords, i.ReportStateUpdatedAtUtc,
                })
            .ToListAsync(cancellationToken);
        foreach (var i in items)
        {
            var records = NibrsContributingRecord.Split(i.ContributingRecords).Select(r => (Guid?)r.Id).Append(i.SourceId);
            var number = SubmissionReference(i.ReportingMonth, i.ReportingYear, i.Sequence);
            // One submission is one copy, however many of its reports hold the order's records: it says nothing of the incident
            // but the month it was reported in.
            found.Add(CourtOrders.StateReportCopy, i.Id, 0, records.SelectMany(reach.LinesOf),
                i.SentOn is null ? null : StateProgram, i.SentAtUtc ?? i.FileDownloadedAtUtc ?? DateTime.UnixEpoch, null,
                i.StateReference is { Length: > 0 } reference ? $"{number}, {reference}" : i.SentOn is null ? $"{number}, not recorded as sent" : number,
                i.SentByUserId, i.SentOn);
        }

        // A report accepted by hand keeps no list of who was on it, so an incident's counts for every arrest and citation on the
        // incident: as with a draft packet, one too many costs a call.
        var accepted = await db.NibrsReportStates.AsNoTracking()
            .Where(s => s.AgencyId == access.AgencyId
                        && (ids.Contains(s.SourceId) || (s.SourceKind == NibrsReportSourceKind.Incident && reports.Contains(s.SourceId))))
            .Select(s => new { s.Id, s.SourceId, s.SourceKind, s.AcceptedOn, s.AcceptedAtUtc, s.AcceptedByUserId, s.AcceptedReference })
            .ToListAsync(cancellationToken);
        // One accepted from a submission is that submission's, listed above when it holds the record: the acceptance is recorded
        // on the submission's item at the same instant. Any other is a report, or a correction, keyed into the state's own system.
        var fromSubmission = items.Select(i => (i.SourceId, i.ReportStateUpdatedAtUtc)).ToHashSet();
        foreach (var s in accepted.Where(s => !fromSubmission.Contains((s.SourceId, s.AcceptedAtUtc))))
            found.Add(CourtOrders.StateReportCopy, s.Id, 0,
                reach.LinesOf(s.SourceId).Concat(events.Where(e => e.Incidents.Contains(s.SourceId)).SelectMany(e => reach.LinesOf(e.RecordId))),
                StateProgram, s.AcceptedAtUtc, null, s.AcceptedReference, s.AcceptedByUserId, s.AcceptedOn,
                ofIncident: s.SourceKind == NibrsReportSourceKind.Incident, of: reach.LinesOf(s.SourceId).Any() ? null : s.SourceId);
    }

    /// <summary>
    /// The messages the interface engine sent to another system about a record, or that named a person whose name record is on the
    /// order (roadmap 1G.0, D32, D38), whether or not that system said that it has it: it may. What was held back never left, so it is not a copy.
    /// </summary>
    private static async Task InterfaceMessagesAsync(
        IApplicationDbContext db, RecordAccess access, Reach reach, Found found, CancellationToken cancellationToken)
    {
        var ids = reach.Ids;
        var sent = await db.InterfaceLedgerEntries.AsNoTracking()
            .Where(e => e.AgencyId == access.AgencyId && e.Outcome != InterfaceLedgerOutcome.Withheld
                        && (ids.Contains(e.RecordId) || e.People.Any(p => ids.Contains(p.NameId))))
            .Select(e => new
            {
                e.Id, e.RecordId, e.Party, e.MessageTypeKey, e.MessageTypeVersion, e.MessageId, e.AtUtc,
                People = e.People.Select(p => p.NameId).ToList(),
            })
            .ToListAsync(cancellationToken);
        foreach (var e in sent)
            found.Add(CourtOrders.InterfaceMessageCopy, e.Id, 0, reach.LinesOf(e.RecordId).Concat(e.People.SelectMany(p => reach.LinesOf(p))),
                e.Party, e.AtUtc, InterfaceMessageTypes.Find(e.MessageTypeKey, e.MessageTypeVersion)?.Name ?? e.MessageTypeKey,
                // Our id of it, which the other system was given with the message.
                e.MessageId is { } message ? Text($"Message {message:D}") : null, null);
    }

    private static string Text(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
}
