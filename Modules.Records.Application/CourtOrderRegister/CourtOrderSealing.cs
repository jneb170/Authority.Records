using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.CourtOrderRegister;

/// <summary>Where an order to seal starts one record: from <c>Seal</c>, or from nothing with the reason.</summary>
internal sealed record CourtOrderSealStart(string? Disposition, string? Note)
{
    public static readonly CourtOrderSealStart Seal = new(CourtOrders.Seal, null);

    public static CourtOrderSealStart Nothing(string because) => new(null, because);
}

/// <summary>
/// What a record holds that changes how an order to seal is decided on it (roadmap 1.20; 3.3, amendment B5), read to decide: only these answers are shown. A
/// linked record whose seal is closed to the caller is left out of both, since the answer would tell them that it is there; a custodian of records, who
/// confirms the scope, has the whole answer.
/// </summary>
internal static class CourtOrderSealing
{
    public const string OtherPersonNote = "The person arrested is not one the name index matches to the order's subject.";
    public const string NotJuvenileNote = "The person is not known to have been a juvenile at the time.";
    public const string CitationNote =
        "Whether a citation is a juvenile matter depends on the court that hears it. Ask the agency's legal adviser.";
    public const string ReportNote =
        "The person is not on this report as the one arrested, a suspect or an offender while known to be a juvenile.";
    public const string CaseNote = "A case follows its report, which does not start from sealing.";
    public const string ContactNote =
        "A field contact follows the report or the arrest it is about, and none of those listed here starts from sealing.";
    public const string WithheldNote =
        "A victim on this record's report has a pseudonym. Only a user who may see the victim's name can decide what an order does with it.";

    /// <summary>
    /// Of the incidents and cases among <paramref name="records"/>, those that carry somebody else's criminal matter: another person on the report as a
    /// suspect or an offender (whatever is not a role the pseudonym rules know as somebody else's), an arrest or a citation on it that is not the
    /// person's, or a filing against another person that was not discarded. Any victim makes <see cref="CourtOrderRecordFacts.ConcernsOthersAsync"/>
    /// true, which is too wide for this: a report is sealed with its victims on it.
    /// </summary>
    /// <param name="evenSealed">Leaves nothing out, as <see cref="ClosedSealsAsync"/> says.</param>
    public static async Task<IReadOnlySet<Guid>> CarryOthersMatterAsync(
        IApplicationDbContext db, RecordAccess access, IReadOnlySet<Guid> person, IReadOnlyCollection<(string Type, Guid Id)> records,
        CancellationToken cancellationToken, bool evenSealed = false)
    {
        var caseIds = records.Where(r => r.Type == CourtOrders.CaseRecord).Select(r => r.Id).ToList();
        var reportOf = caseIds.Count == 0
            ? new Dictionary<Guid, Guid>()
            : await db.Cases.AsNoTracking().ReadToDecide(access).Where(c => caseIds.Contains(c.Id))
                .ToDictionaryAsync(c => c.Id, c => c.IncidentId, cancellationToken);
        var reports = records.Where(r => r.Type == CourtOrders.IncidentRecord).Select(r => r.Id).Concat(reportOf.Values).Distinct().ToList();
        if (reports.Count == 0)
            return new HashSet<Guid>();

        var carry = new HashSet<Guid>();
        var involved = await db.NameInvolvements.AsNoTracking().ReadToDecide(access)
            .Where(x => x.OwnerType == InvolvementOwnerTypes.Incident && reports.Contains(x.OwnerId) && x.UnlinkedAtUtc == null && !x.IsDeleted)
            .Select(x => new { x.OwnerId, x.NameId, x.RoleId }).ToListAsync(cancellationToken);
        var offenders = await CourtOrderInvolvements.OffenderRolesAsync(db, involved.Select(x => x.RoleId).Distinct().ToList(), cancellationToken);
        carry.UnionWith(involved.Where(x => !person.Contains(x.NameId) && offenders.Contains(x.RoleId)).Select(x => x.OwnerId));
        carry.UnionWith((await db.Incidents.AsNoTracking().ReadToDecide(access).Where(i => reports.Contains(i.Id))
                .SelectMany(i => i.Offenders, (i, o) => new { i.Id, o.NameId }).Where(o => o.NameId != null).ToListAsync(cancellationToken))
            .Where(o => !person.Contains(o.NameId!.Value)).Select(o => o.Id));

        carry.UnionWith((await LinkedAsync(db, access, reports, cancellationToken, evenSealed))
            .Where(l => l.NameId is not { } name || !person.Contains(name)).Select(l => l.IncidentId));

        var filings = (await db.CaseFilings.AsNoTracking().Where(f => reports.Contains(f.IncidentId) && f.DiscardedAtUtc == null)
                .Select(f => new { f.IncidentId, f.DefendantNameId, f.ArrestId }).ToListAsync(cancellationToken))
            .Where(f => !person.Contains(f.DefendantNameId)).ToList();
        var closed = await ClosedSealsAsync(db, access, filings.Select(f => f.ArrestId).OfType<Guid>().ToList(), cancellationToken, evenSealed);
        carry.UnionWith(filings.Where(f => f.ArrestId is not { } arrest || !closed.Contains(arrest)).Select(f => f.IncidentId));

        foreach (var (caseId, incidentId) in reportOf)
            if (carry.Contains(incidentId))
                carry.Add(caseId);
        return carry;
    }

    /// <summary>
    /// The arrests and citations on the reports <paramref name="incidentIds"/>, deleted ones among them, each with whom it is of, less those whose seal is
    /// closed to the caller.
    /// </summary>
    public static async Task<IReadOnlyList<(string RecordType, Guid RecordId, Guid IncidentId, Guid? NameId)>> LinkedAsync(
        IApplicationDbContext db, RecordAccess access, IReadOnlyList<Guid> incidentIds, CancellationToken cancellationToken, bool evenSealed = false)
    {
        var arrestLinks = await db.IncidentArrestLinks.AsNoTracking().Where(l => incidentIds.Contains(l.IncidentId))
            .Select(l => new { l.ArrestId, l.IncidentId }).ToListAsync(cancellationToken);
        var arrestIds = arrestLinks.Select(l => l.ArrestId).Distinct().ToList();
        var arrests = await db.Arrests.AsNoTracking().ReadToDecide(access)
            .Where(a => arrestIds.Contains(a.Id) || (a.PrimaryIncidentId != null && incidentIds.Contains(a.PrimaryIncidentId.Value)))
            .Select(a => new { a.Id, a.NameId, a.PrimaryIncidentId }).ToListAsync(cancellationToken);
        var citationLinks = await db.IncidentCitationLinks.AsNoTracking().Where(l => incidentIds.Contains(l.IncidentId))
            .Select(l => new { l.CitationId, l.IncidentId }).ToListAsync(cancellationToken);
        var citationIds = citationLinks.Select(l => l.CitationId).Distinct().ToList();
        var citations = citationIds.Count == 0 ? [] : await db.Citations.AsNoTracking().ReadToDecide(access).Where(c => citationIds.Contains(c.Id))
            .Select(c => new { c.Id, c.DefendantNameId }).ToListAsync(cancellationToken);

        var closed = await ClosedSealsAsync(db, access, arrests.Select(a => a.Id).Concat(citationIds).ToList(), cancellationToken, evenSealed);
        return
        [
            .. arrests.Where(a => !closed.Contains(a.Id)).SelectMany(a => arrestLinks.Where(l => l.ArrestId == a.Id).Select(l => l.IncidentId)
                .Concat(a.PrimaryIncidentId is { } primary && incidentIds.Contains(primary) ? [primary] : []).Distinct()
                .Select(incidentId => (CourtOrders.ArrestRecord, a.Id, incidentId, a.NameId))),
            .. citations.Where(c => !closed.Contains(c.Id)).SelectMany(c => citationLinks.Where(l => l.CitationId == c.Id).Select(l => l.IncidentId).Distinct()
                .Select(incidentId => (CourtOrders.CitationRecord, c.Id, incidentId, c.DefendantNameId))),
        ];
    }

    /// <summary>Of the records <paramref name="ids"/>, those whose seal closes them to the caller: what is read to decide must not tell of them.</summary>
    /// <param name="evenSealed">
    /// Answers none: for a question about a record that is itself closed to the caller by its seal and that a custodian put on the order (B10), which is
    /// answered as it would be of any other record closed to them.
    /// </param>
    public static async Task<IReadOnlySet<Guid>> ClosedSealsAsync(
        IApplicationDbContext db, RecordAccess access, IReadOnlyList<Guid> ids, CancellationToken cancellationToken, bool evenSealed = false) =>
        evenSealed || ids.Count == 0
            ? new HashSet<Guid>()
            : (await db.RestrictedRecords.AsNoTracking().SealsClosedTo(access).Where(id => ids.Contains(id)).ToListAsync(cancellationToken)).ToHashSet();

    /// <summary>
    /// Where an order to seal starts each of <paramref name="shown"/> (B5, B15). From <c>Seal</c>: a record that is sealed already; an arrest of the
    /// person, and a report with the person on it as the one arrested, a suspect or an offender, where the person is known to have been under the
    /// state's adult criminal age at the time; that report's case; and a field contact about such a report or arrest. Everything else starts from nothing,
    /// with the reason: the order is a paper the system cannot read, and what it reaches beyond that is for the agency's legal adviser.
    /// </summary>
    /// <param name="shown">The candidates the caller is shown: a case or a contact follows only a record that is among them.</param>
    /// <param name="withheld">Of those, the ones with a victim whose name is kept from the caller: nothing is said of who is on them.</param>
    public static async Task<IReadOnlyDictionary<(string Type, Guid Id), CourtOrderSealStart>> StartsAsync(
        IApplicationDbContext db, RecordAccess access, StateProfile state, TimeZoneInfo zone, IReadOnlySet<Guid> person,
        IReadOnlyList<CourtOrderCandidate> shown, IReadOnlySet<Guid> withheld, CancellationToken cancellationToken)
    {
        List<Guid> Of(string type) => shown.Where(c => c.RecordType == type).Select(c => c.RecordId).ToList();
        var asked = shown.Where(c => c.RecordType is CourtOrders.ArrestRecord or CourtOrders.IncidentRecord && !withheld.Contains(c.RecordId))
            .Select(c => (c.RecordType, c.RecordId)).ToList();
        var othersArrests = await CourtOrderRecordFacts.ConcernsOthersAsync(
            db, access, person, asked.Where(r => r.RecordType == CourtOrders.ArrestRecord).ToList(), cancellationToken);
        // With no name matched to the subject the person cannot be told from anybody else on a report, so none starts from sealing.
        var juvenile = person.Count == 0
            ? new HashSet<Guid>()
            : await CourtOrderRecordFacts.JuvenileAsync(
                db, access, state.DefaultAdultCriminalAge, zone, person, asked, cancellationToken, byCitations: false);

        var cases = Of(CourtOrders.CaseRecord);
        var reportOf = cases.Count == 0
            ? new Dictionary<Guid, Guid>()
            : await db.Cases.AsNoTracking().ReadToDecide(access).Where(c => cases.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.IncidentId, cancellationToken);
        var contacts = Of(CourtOrders.FieldContactRecord);
        var aboutOf = contacts.Count == 0
            ? []
            : await db.FieldContacts.AsNoTracking().ReadToDecide(access).Where(c => contacts.Contains(c.Id)).SelectMany(c => c.Links)
                .Select(l => new { l.FieldContactId, l.RecordType, l.RecordId }).ToListAsync(cancellationToken);

        var starts = new Dictionary<(string, Guid), CourtOrderSealStart>();
        bool Starts(string type, Guid id) => starts.GetValueOrDefault((type, id))?.Disposition is not null;
        foreach (var c in shown.Where(c => c.RecordType is not (CourtOrders.CaseRecord or CourtOrders.FieldContactRecord)))
            starts[(c.RecordType, c.RecordId)] = c switch
            {
                { IsSealed: true } => CourtOrderSealStart.Seal,
                _ when withheld.Contains(c.RecordId) => CourtOrderSealStart.Nothing(WithheldNote),
                { RecordType: CourtOrders.ArrestRecord } when othersArrests.Contains(c.RecordId) => CourtOrderSealStart.Nothing(OtherPersonNote),
                { RecordType: CourtOrders.CitationRecord } => CourtOrderSealStart.Nothing(CitationNote),
                _ when juvenile.Contains(c.RecordId) => CourtOrderSealStart.Seal,
                { RecordType: CourtOrders.ArrestRecord } => CourtOrderSealStart.Nothing(NotJuvenileNote),
                _ => CourtOrderSealStart.Nothing(ReportNote),
            };
        foreach (var c in shown.Where(c => c.RecordType == CourtOrders.CaseRecord))
            starts[(c.RecordType, c.RecordId)] =
                c.IsSealed || (reportOf.TryGetValue(c.RecordId, out var report) && Starts(CourtOrders.IncidentRecord, report)) ? CourtOrderSealStart.Seal
                : withheld.Contains(c.RecordId) ? CourtOrderSealStart.Nothing(WithheldNote)
                : CourtOrderSealStart.Nothing(CaseNote);
        foreach (var c in shown.Where(c => c.RecordType == CourtOrders.FieldContactRecord))
            starts[(c.RecordType, c.RecordId)] =
                c.IsSealed || aboutOf.Any(l => l.FieldContactId == c.RecordId && l.RecordType != CourtOrders.CitationRecord && Starts(l.RecordType, l.RecordId))
                    ? CourtOrderSealStart.Seal
                    : CourtOrderSealStart.Nothing(ContactNote);
        return starts;
    }
}
