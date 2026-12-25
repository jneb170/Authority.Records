using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Cases.Queries.GetCaseByIncident;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Printing.Reports;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Common.Audit;

/// <summary>
/// Writes the access rows of roadmap 1.3's D22: <see cref="Opened"/> for every open of a restricted record (by id or
/// number, a print, an export) and <see cref="Refused"/> for every attempt at one its user does not qualify for, who is
/// told "not found" (D17). Called by <c>AuditBehavior</c> for the outermost request only, so a print's or an export's own
/// reads are covered by its row (D4, D28); and by the court order's return package and free-text review (1.20 PRs 4a and 5a,
/// <c>CourtOrderRecordTrail</c>), whose own rows may not name the records they open.
/// </summary>
/// <remarks>
/// <para>
/// These rows sit beside the request's own access row (roadmap 1.4), which names what the request was about whatever
/// it was; they say that what was opened, or refused, is restricted, which categories it carries, and on what basis the
/// user saw it. "Access to restricted records is always audited" is fixed in code (D22), so an open whose row cannot be
/// written fails (<see cref="AuditUnavailableException"/>), as a read whose 1.4 row cannot be written does (D9).
/// </para>
/// <para>
/// Which records are restricted is read past the Visibility filter, in the user's active agency only: the rows decide
/// and are written to the audit trail, never shown to the user. A record of another agency is never named in this
/// agency's trail, and a context with no agency or no user records nothing (it opens no restricted record, D19).
/// </para>
/// <para>
/// A refused attempt's row is decided after the answer (owner decision 7 on #505): the request only queues a
/// <see cref="RestrictedRefusalCheck"/> with its 1.4 row (<see cref="RefusalCheck"/>), and
/// <see cref="RestrictedRefusalProcessor"/> decides it (<see cref="DecideRefusalAsync"/>) and writes the row. Reading the
/// restriction while answering made a hidden restricted record slower to refuse than a number that does not exist, so
/// timing told the two apart.
/// </para>
/// </remarks>
public interface IRestrictedRecordAccessLog
{
    /// <summary>
    /// The request showed these records to its user: writes one <see cref="Opened"/> row naming the restricted ones among
    /// them, if any, and another for those that a court has sealed (3.3 D25). Throws <see cref="AuditUnavailableException"/> when it cannot read the restrictions or write the row,
    /// so the open fails.
    /// </summary>
    Task RecordOpenedAsync(RestrictedAccessAttempt attempt, IReadOnlyList<AuditSubject> opened, CancellationToken cancellationToken);

    /// <summary>
    /// The request answered "not found" about these records: the check that decides, after the answer, whether a
    /// <see cref="Refused"/> row is due (#505). It holds the attempt, the restrictable records it named, and the user's
    /// permissions as this request was checked with them; the 1.4 row saves it in its own transaction. Null when no row can
    /// be due: no agency, user or jurisdiction, no restrictable record named, or a signed-in user who is no longer the
    /// request's actor. Reads nothing about the records, and nothing from the database, so a hidden restricted record and a
    /// number that does not exist cost the request the same. Never throws: the request is refused already, and a failure
    /// is logged for audit staff (CJIS AU-5).
    /// </summary>
    RestrictedRefusalCheck? RefusalCheck(RestrictedAccessAttempt attempt, IReadOnlyList<AuditSubject> asked, DateTime occurredOnUtc);

    /// <summary>
    /// Decides a queued check, off the response path: the <see cref="Refused"/> row naming those of its records that are
    /// restricted in the user's agency for a category the user, with the permissions the check holds, does not qualify for
    /// and took no part in; null when none is. The row takes the check's id and the attempt's time. Throws when the
    /// restrictions cannot be read, so the drain keeps the check and tries again.
    /// </summary>
    Task<AuditAccessEntry?> DecideRefusalAsync(RestrictedRefusalCheck check, CancellationToken cancellationToken);

    /// <summary>The event type of a row recording an open of a restricted record.</summary>
    public const string Opened = "RestrictedRecordOpened";

    /// <summary>The event type of a row recording a refused attempt at a restricted record.</summary>
    public const string Refused = "RestrictedRecordRefused";
}

/// <summary>The request an <see cref="IRestrictedRecordAccessLog"/> row is about: who sent it, from where, and what it was.</summary>
public sealed record RestrictedAccessAttempt(
    string RequestName,
    AuditKind Kind,
    Guid? JurisdictionId,
    Guid? AgencyId,
    Guid? UserId,
    string Source,
    string? ClientAddress,
    string? SessionId,
    Guid CorrelationId);

/// <inheritdoc cref="IRestrictedRecordAccessLog"/>
public sealed class RestrictedRecordAccessLog(
    IApplicationDbContextFactory contexts,
    IAuditWriter writer,
    AuditReadCoalescer coalescer,
    ILogger<RestrictedRecordAccessLog>? logger = null,
    ICurrentUserContext? user = null,
    ITenantProvider? tenant = null,
    IUserOrganization? organization = null) : IRestrictedRecordAccessLog
{
    private readonly ILogger _logger = (ILogger?)logger ?? NullLogger.Instance;

    /// <summary>
    /// The record types an open can be of: the restrictable records; the case and its prosecutor filings, which follow its
    /// incident; a release copy (roadmap 1.19), which is drawn from its record; a file kept on a record (roadmap 1.8,
    /// D24), whose content leaving the screen opens that record; and a name record, which can be held for a court order
    /// (roadmap 1.20, D29), as a case can of its own.
    /// </summary>
    internal static readonly IReadOnlySet<string> Candidates = new HashSet<string>(StringComparer.Ordinal)
    {
        AuditSubjects.Incident, AuditSubjects.Arrest, AuditSubjects.Citation, AuditSubjects.FieldContact, AuditSubjects.Case, AuditSubjects.CaseFiling,
        AuditSubjects.ReleaseCopy, AuditSubjects.Attachment, AuditSubjects.Name,
    };

    private static readonly IReadOnlySet<string> OpenACaseByItsIncident = new HashSet<string>(StringComparer.Ordinal)
    {
        nameof(GetCaseByIncidentQuery), nameof(PrintCaseReportCommand),
    };

    public async Task RecordOpenedAsync(RestrictedAccessAttempt attempt, IReadOnlyList<AuditSubject> opened, CancellationToken cancellationToken)
    {
        if (!Applies(attempt, opened))
            return;

        try
        {
            // Not the request's token: a user who navigates away must not leave a shown record unrecorded.
            using var timeout = new CancellationTokenSource(AuditWriteLimits.WriteTimeout);
            // Restrictions read for someone other than the request's actor cannot say what this open showed: fail closed.
            var found = await FindRestrictedAsync(attempt, opened, decidingAccess: null, timeout.Token)
                ?? throw new InvalidOperationException("The signed-in user changed while the record was opened.");
            // The sealed ones on a row of their own: beside others, the row would tell whoever may know of those that a sealed one was there.
            foreach (var records in found.GroupBy(r => r.Restrictions.HasFlag(RecordRestrictions.Sealed)).OrderBy(g => g.Key))
            {
                var entry = Entry(attempt, IRestrictedRecordAccessLog.Opened, AuditOutcomes.Succeeded, [.. records]);

                // A Blazor page opens its record twice (prerender, then the circuit), as 1.4 coalesces a view (D18): one row per
                // look. A print or an export is an act of the user's, each recorded, as its 1.4 row is.
                var key = attempt.Kind == AuditKind.View ? CoalesceKey(entry) : null;
                if (key is not null && coalescer.IsRecent(key))
                    continue;

                await writer.WriteAsync(entry, timeout.Token);
                if (key is not null)
                    coalescer.Remember(key);
            }
        }
        catch (Exception exception)
        {
            _logger.LogCritical(exception,
                "The restricted-record access row for {RequestName} could not be written; correlation {CorrelationId}. The open is refused (1.3 D22, CJIS AU-5).",
                attempt.RequestName, attempt.CorrelationId);
            throw new AuditUnavailableException(exception);
        }
    }

    public RestrictedRefusalCheck? RefusalCheck(RestrictedAccessAttempt attempt, IReadOnlyList<AuditSubject> asked, DateTime occurredOnUtc)
    {
        if (!Applies(attempt, asked) || attempt.JurisdictionId is not { } jurisdictionId || jurisdictionId == Guid.Empty || user is null)
            return null;

        try
        {
            // The permissions the request was checked with are the signed-in user's, who must be the request's actor, as
            // for an open: a principal revalidated away mid-request cannot say what the request was refused.
            if (tenant is not null && (SignedIn(tenant.GetAgencyId) != attempt.AgencyId || SignedIn(tenant.GetUserId) != attempt.UserId))
                return null;

            // Every permission the user holds, at the scope they hold it (as RecordAccess.For reads them): the decision
            // builds the same access from these whenever it runs.
            var grants = Abstractions.Permissions.All
                .Where(user.HasPermission)
                .Select(p => PermissionScopes.Grant(p, user.ScopeOf(p) ?? PermissionScope.Own));
            return RestrictedRefusalCheck.Create(
                occurredOnUtc, jurisdictionId, attempt.AgencyId!.Value, attempt.UserId!.Value, attempt.RequestName, attempt.Kind,
                attempt.Source, attempt.ClientAddress, attempt.SessionId, attempt.CorrelationId,
                asked.Where(IsCandidate).Distinct().ToList(), grants);
        }
        catch (Exception exception)
        {
            _logger.LogCritical(exception,
                "The refused attempt at a record by {RequestName} could not be queued for its restricted-record check; correlation {CorrelationId}. CJIS AU-5 requires audit staff to be alerted.",
                attempt.RequestName, attempt.CorrelationId);
            return null;
        }
    }

    public async Task<AuditAccessEntry?> DecideRefusalAsync(RestrictedRefusalCheck check, CancellationToken cancellationToken)
    {
        var attempt = new RestrictedAccessAttempt(
            check.RequestName, check.ReadKind(), check.JurisdictionId, check.AgencyId, check.UserId,
            check.Source, check.ClientAddress, check.SessionId, check.CorrelationId);
        var asked = check.ReadSubjects();
        if (!Applies(attempt, asked))
            return null;

        var found = await FindRestrictedAsync(attempt, asked, AccessOf(check), cancellationToken) ?? [];
        var refused = found.Where(r => r.Basis.Count == 0).ToList();
        if (refused.Count == 0)
            return null;

        // The check's id, so a drain stopped between the write and the delete never writes the row twice; the attempt's
        // time, so the row sits beside the attempt's 1.4 row.
        return Entry(attempt, IRestrictedRecordAccessLog.Refused, AuditOutcomes.Denied, refused) with
        {
            Id = check.Id,
            OccurredOnUtc = check.OccurredOnUtc,
        };
    }

    /// <summary>
    /// The user's access as the check's request was checked with it: the permissions the check holds, and the agency's
    /// structure today (their units, and whether the agency organises access by unit), as the request reads it.
    /// </summary>
    private RecordAccess AccessOf(RestrictedRefusalCheck check)
    {
        var held = PermissionScopes.Read(check.ReadGrants());
        var (agencyId, userId) = (check.AgencyId, check.UserId);
        return RecordAccess.For(
            agencyId,
            userId,
            held.ContainsKey,
            organization is null ? null : () => organization.For(agencyId, userId).UnitsAndAncestors,
            permission => held.TryGetValue(permission, out var scope) ? scope : null,
            organization is null ? null : () => CurrentRecordAccess.For(organization, agencyId, userId),
            organization is null ? null : () => organization.NondisclosureByPermissionOnly(agencyId),
            organization is null ? null : () => organization.FieldContactCutoffs(agencyId));
    }

    private static Guid SignedIn(Func<Guid> read)
    {
        try
        {
            return read();
        }
        catch (InvalidOperationException)
        {
            return Guid.Empty;
        }
    }

    private static bool Applies(RestrictedAccessAttempt attempt, IReadOnlyList<AuditSubject> subjects) =>
        attempt.AgencyId is { } agency && agency != Guid.Empty
        && attempt.UserId is { } user && user != Guid.Empty
        && subjects.Any(IsCandidate);

    private static bool IsCandidate(AuditSubject subject) =>
        Candidates.Contains(subject.RecordType) && (subject.RecordId is not null || subject.RecordNumber is not null);

    /// <summary>A restricted record a request named, with its restrictions and, when the user saw it, on what basis.</summary>
    private sealed record Found(AuditSubject Subject, RecordRestrictions Restrictions, IReadOnlyList<string> Basis);

    /// <summary>
    /// The restricted records among <paramref name="subjects"/>, in the user's active agency, deleted ones included (a
    /// deleted record keeps its restriction), each with what qualified the user to see it: the permission for each of its
    /// categories, or their part in it (a grant's reason). An empty basis means the user does not qualify. Decided with
    /// <paramref name="decidingAccess"/> when given (a queued refusal's), else with the context's, the signed-in user's;
    /// null when that access's user or agency is not the request's actor (a principal revalidated away mid-request).
    /// </summary>
    private async Task<IReadOnlyList<Found>?> FindRestrictedAsync(
        RestrictedAccessAttempt attempt, IReadOnlyList<AuditSubject> subjects, RecordAccess? decidingAccess, CancellationToken cancellationToken)
    {
        await using var lease = contexts.Create();
        var db = lease.Context;
        var access = decidingAccess ?? db.Access;
        var agencyId = attempt.AgencyId!.Value;
        // The access must be the request's actor's.
        if (access.AgencyId != agencyId || access.UserId != attempt.UserId)
            return null;

        // A file kept on a record (roadmap 1.8, D24) opens the record it is on, which the row names: each attachment is read as
        // its owner, in the user's agency, a removed one included (it keeps its record's restriction). An index record's file
        // (PR 4c) names a record that carries no restriction, so it adds nothing below, but a name record held for a court order.
        var attachmentIds = subjects.Where(s => s.RecordType == AuditSubjects.Attachment && s.RecordId is not null)
            .Select(s => s.RecordId!.Value).Distinct().ToList();
        if (attachmentIds.Count > 0)
        {
            var owners = await db.Attachments.AsNoTracking().IgnoreQueryFilters([QueryFilterNames.SoftDelete])
                .Where(a => a.AgencyId == agencyId && attachmentIds.Contains(a.Id))
                .Select(a => new { a.OwnerType, a.OwnerId })
                .ToListAsync(cancellationToken);
            subjects = [.. subjects, .. owners.Select(o => AuditSubject.ById(AuditSubjects.FromOwnerType(o.OwnerType), o.OwnerId))];
        }

        // Each subject resolved to the restrictable record its restriction is held on (a case's is its incident's), with, for a
        // case or one of its filings, the unit the case is assigned to, which covers it as its incident's unit does (owner, 6
        // December 2026, 15:41 UTC). The case itself can carry one mark of its own, held for a court order (1.20, D29).
        var resolved = new List<(AuditSubject Subject, Guid RecordId, string RecordType, long? RecordNumber, Guid? CaseUnit, Guid? CaseId)>();

        foreach (var type in new[] { AuditSubjects.Incident, AuditSubjects.Arrest, AuditSubjects.Citation, AuditSubjects.FieldContact, AuditSubjects.Name })
        {
            var ids = subjects.Where(s => s.RecordType == type && s.RecordId is not null).Select(s => s.RecordId!.Value).Distinct().ToList();
            var numbers = subjects.Where(s => s.RecordType == type && s.RecordId is null && s.RecordNumber is not null)
                .Select(s => s.RecordNumber!.Value).Distinct().ToList();
            if (ids.Count == 0 && numbers.Count == 0)
                continue;

            var rows = type switch
            {
                AuditSubjects.Incident => await db.Incidents.ReadToDecide(access)
                    .Where(x => ids.Contains(x.Id) || numbers.Contains(x.RecordNumber))
                    .Select(x => new { x.Id, x.RecordNumber }).ToListAsync(cancellationToken),
                AuditSubjects.Arrest => await db.Arrests.ReadToDecide(access)
                    .Where(x => ids.Contains(x.Id) || numbers.Contains(x.RecordNumber))
                    .Select(x => new { x.Id, x.RecordNumber }).ToListAsync(cancellationToken),
                AuditSubjects.FieldContact => await db.FieldContacts.ReadToDecide(access)
                    .Where(x => ids.Contains(x.Id) || numbers.Contains(x.RecordNumber))
                    .Select(x => new { x.Id, x.RecordNumber }).ToListAsync(cancellationToken),
                AuditSubjects.Name => await db.Names.ReadToDecide(access)
                    .Where(x => ids.Contains(x.Id) || numbers.Contains(x.RecordNumber))
                    .Select(x => new { x.Id, x.RecordNumber }).ToListAsync(cancellationToken),
                _ => await db.Citations.ReadToDecide(access)
                    .Where(x => ids.Contains(x.Id) || numbers.Contains(x.RecordNumber))
                    .Select(x => new { x.Id, x.RecordNumber }).ToListAsync(cancellationToken),
            };
            foreach (var row in rows)
                resolved.Add((new AuditSubject(type, row.Id, row.RecordNumber), row.Id, type, row.RecordNumber, null, null));
        }

        var caseIds = subjects.Where(s => s.RecordType == AuditSubjects.Case && s.RecordId is not null)
            .Select(s => s.RecordId!.Value).Distinct().ToList();
        if (caseIds.Count > 0)
        {
            var cases = await db.Cases.ReadToDecide(access)
                .Where(c => caseIds.Contains(c.Id))
                .Select(c => new { c.Id, c.IncidentId, c.AssignedUnitId })
                .ToListAsync(cancellationToken);
            // A case is named by its id, as its 1.4 row names it; the restriction is its incident's. Not by the incident's
            // number under the type Case: the audit viewer withholds a deleted incident's number by the row's record type.
            foreach (var c in cases)
                resolved.Add((AuditSubject.ById(AuditSubjects.Case, c.Id), c.IncidentId, AuditSubjects.Incident, null, c.AssignedUnitId, c.Id));
        }

        // A case asked for by its incident's number is named by the incident: its own mark, if it has one, is the case's.
        if (OpenACaseByItsIncident.Contains(attempt.RequestName))
        {
            var incidentIds = resolved.Where(r => r.RecordType == AuditSubjects.Incident).Select(r => r.RecordId).ToList();
            foreach (var id in await db.Cases.ReadToDecide(access).Where(c => incidentIds.Contains(c.IncidentId)).Select(c => c.Id).ToListAsync(cancellationToken))
                resolved.Add((AuditSubject.ById(AuditSubjects.Case, id), id, AuditSubjects.Case, null, null, null));
        }

        var filingIds = subjects.Where(s => s.RecordType == AuditSubjects.CaseFiling && s.RecordId is not null)
            .Select(s => s.RecordId!.Value).Distinct().ToList();
        if (filingIds.Count > 0)
        {
            // A prosecutor filing is part of its case, so of its incident. Read to decide and to name it in the audit
            // trail only, in the user's agency; it carries no restriction of its own but its case's.
            var filings = await db.CaseFilings.AsNoTracking()
                .Where(f => f.AgencyId == agencyId && filingIds.Contains(f.Id))
                .Select(f => new { f.Id, f.IncidentId, f.CaseId })
                .ToListAsync(cancellationToken);
            // Its case's unit, read to decide in the user's agency; a filing whose case is not found there has its incident's alone.
            var filingCases = filings.Select(f => f.CaseId).Distinct().ToList();
            var caseUnits = await db.Cases.ReadToDecide(access)
                .Where(c => filingCases.Contains(c.Id))
                .Select(c => new { c.Id, c.AssignedUnitId })
                .ToDictionaryAsync(c => c.Id, c => c.AssignedUnitId, cancellationToken);
            foreach (var f in filings)
                resolved.Add((AuditSubject.ById(AuditSubjects.CaseFiling, f.Id), f.IncidentId, AuditSubjects.Incident, null,
                    caseUnits.GetValueOrDefault(f.CaseId), f.CaseId));
        }

        var copyIds = subjects.Where(s => s.RecordType == AuditSubjects.ReleaseCopy && s.RecordId is not null)
            .Select(s => s.RecordId!.Value).Distinct().ToList();
        if (copyIds.Count > 0)
        {
            // A release copy is drawn from its record: preparing, reading, issuing or downloading it opens that record.
            var copies = await db.ReleaseCopies.ReadToDecide(access)
                .Where(c => copyIds.Contains(c.Id))
                .Select(c => new { c.RecordType, c.RecordId, c.RecordNumber })
                .ToListAsync(cancellationToken);
            foreach (var c in copies.Where(c => RestrictableRecordTypes.All.Contains(c.RecordType)))
                resolved.Add((new AuditSubject(c.RecordType, c.RecordId, c.RecordNumber), c.RecordId, c.RecordType, c.RecordNumber, null, null));
        }

        if (resolved.Count == 0)
            return [];

        var recordIds = resolved.Select(r => r.RecordId).Concat(resolved.Select(r => r.CaseId).OfType<Guid>()).Distinct().ToList();
        // A name record is the jurisdiction's, whichever agency entered it. It is a restricted record itself only while it is held for an order: what
        // else it is marked with says which of its records closed it (1.3 D15), as those records did, which are no reason to log a view of the name.
        var restrictedRows = await db.RestrictedRecords
            .Where(r => recordIds.Contains(r.RecordId) && (r.RecordType == CourtOrders.NameRecord
                ? (r.Restrictions & (int)RecordRestrictions.HeldForCourtOrder) != 0
                : r.AgencyId == agencyId && r.Restrictions != 0))
            .Select(r => new { r.RecordId, r.RecordType, r.Restrictions })
            .ToListAsync(cancellationToken);
        if (restrictedRows.Count == 0)
            return [];
        var restrictions = restrictedRows.ToDictionary(r => r.RecordId, r => (RecordRestrictions)r.Restrictions);
        // The categories the user does not qualify for on each by permission, a unit or division grant covering a record their
        // unit or division subtree owns, or no unit owns (roadmap 1.3, PR 5, second part).
        var lackingOn = await RestrictedScopeExtensions.UnqualifiedOnAsync(
            db, access, restrictedRows.Select(r => (r.RecordId, r.RecordType, r.Restrictions)), cancellationToken);

        var restrictedIds = restrictions.Keys.ToList();
        var userId = attempt.UserId!.Value;
        var grants = (await db.RecordAccessGrants
                .Where(g => g.AgencyId == agencyId && g.UserId == userId && restrictedIds.Contains(g.RecordId))
                .Select(g => new { g.RecordId, g.Reason })
                .ToListAsync(cancellationToken))
            .GroupBy(g => g.RecordId)
            .ToDictionary(g => g.Key, g => g.Select(x => x.Reason).Distinct().OrderBy(r => r).ToList());

        // A unit on the record's access list that covers the user qualifies them as a user on it does (PR 4c): each such entry's
        // category limit, null for none.
        var units = access.CoveringUnitIds.ToList();
        var listedOn = Array.Empty<Guid>().ToLookup(id => id, _ => (int?)null);
        if (units.Count > 0)
            listedOn = (await db.RecordAccessListEntries.AsNoTracking()
                    .Where(l => l.AgencyId == agencyId && restrictedIds.Contains(l.RecordId) && l.UnitId != null && units.Contains(l.UnitId.Value))
                    .Select(l => new { l.RecordId, l.LimitedTo })
                    .ToListAsync(cancellationToken))
                .ToLookup(l => l.RecordId, l => l.LimitedTo);

        var found = new List<Found>();
        foreach (var (subject, recordId, _, _, caseUnit, caseId) in resolved.DistinctBy(r => (r.Subject.RecordType, r.Subject.RecordId)))
        {
            var flags = restrictions.GetValueOrDefault(recordId);
            var ofTheCase = caseId is { } id ? restrictions.GetValueOrDefault(id) : RecordRestrictions.None;
            if ((flags | ofTheCase) == RecordRestrictions.None)
                continue;
            // A case, or a filing of one, is covered by the unit it is assigned to as well as by its incident's.
            var lacking = lackingOn.GetValueOrDefault(recordId);
            if (caseUnit is not null)
                lacking = access.UnqualifiedOnCase((int)flags, lacking, caseUnit);
            if (caseId is { } own)
                lacking |= lackingOn.GetValueOrDefault(own);
            flags |= ofTheCase;
            var basis = new List<string>();
            if (lacking == 0)
                basis.AddRange(QualifyingPermissions(flags, access));
            // A record held for a court order, sealed, or kept to the nondisclosure permission's holders, is closed to them whatever
            // part they took in it (1.20, D29; 3.3 D15 and D18).
            var closed = (lacking & access.HiddenWhateverTheirPart) != 0;
            var reasons = !closed && grants.TryGetValue(recordId, out var held) ? held.ToList() : [];
            // A unit's default lists the unit for its own category only (PR 4c, third part).
            if (!closed && listedOn[recordId].Any(only => only is not { } limited || (lacking & ~limited) == 0)
                && !reasons.Contains(RecordAccessReason.AccessList))
                reasons.Add(RecordAccessReason.AccessList);
            basis.AddRange(reasons.Select(r => r.ToString()));
            found.Add(new Found(subject, flags, basis));
        }
        return found;
    }

    /// <summary>
    /// The permissions that qualify a user for every category in <paramref name="flags"/>, each as the grant that did, at the
    /// reach it had (roadmap 1.3, PR 5, second part): the permission alone when it reached agency-wide (held at agency scope, or
    /// at unit or division scope while the agency's <c>OrganizationScope</c> is <c>AgencyWide</c>), <c>permission@unit</c> or
    /// <c>permission@division</c> when that reach qualified the user. For a record under an order of nondisclosure (3.3 D15), the
    /// agency's setting where it is what leaves the record open to every reader (<see cref="OpenToAllReaders"/>).
    /// </summary>
    private static IEnumerable<string> QualifyingPermissions(RecordRestrictions flags, RecordAccess access)
    {
        string Grant(string permission, RecordRestrictions category) =>
            access.Qualifies.HasFlag(category) ? permission
            : access.QualifiesInDivisionSubtree.HasFlag(category) ? PermissionScopes.Grant(permission, PermissionScope.Division)
            : PermissionScopes.Grant(permission, PermissionScope.Unit);
        if (flags.HasFlag(RecordRestrictions.Juvenile)) yield return Grant(Abstractions.Permissions.RestrictedJuvenile, RecordRestrictions.Juvenile);
        if (flags.HasFlag(RecordRestrictions.Sensitive)) yield return Grant(Abstractions.Permissions.RestrictedSensitive, RecordRestrictions.Sensitive);
        if (flags.HasFlag(RecordRestrictions.Internal)) yield return Grant(Abstractions.Permissions.RestrictedInternal, RecordRestrictions.Internal);
        if (flags.HasFlag(RecordRestrictions.Sealed)) yield return Grant(Abstractions.Permissions.RestrictedSealed, RecordRestrictions.Sealed);
        if (flags.HasFlag(RecordRestrictions.HeldForCourtOrder))
            yield return Grant(Abstractions.Permissions.CourtOrderCarryOut, RecordRestrictions.HeldForCourtOrder);
        if (flags.HasFlag(RecordRestrictions.Nondisclosed))
            yield return access.ScopeFor(Abstractions.Permissions.RestrictedNondisclosure) is not null ? Abstractions.Permissions.RestrictedNondisclosure : OpenToAllReaders;
    }

    /// <summary>What qualified a user without <c>restricted.nondisclosure</c> for a record under an order of nondisclosure.</summary>
    internal const string OpenToAllReaders = $"{ConfigurationKeys.NondisclosureAccess}={NondisclosureAccesses.AllReaders}";

    private static readonly RecordRestrictions[] Categories =
    [
        RecordRestrictions.Juvenile, RecordRestrictions.Sealed, RecordRestrictions.Sensitive, RecordRestrictions.Internal,
        RecordRestrictions.HeldForCourtOrder, RecordRestrictions.Nondisclosed,
    ];

    private static IReadOnlyList<string> Names(RecordRestrictions flags) =>
        Categories.Where(c => flags.HasFlag(c)).Select(c => c.ToString()).ToList();

    private static AuditAccessEntry Entry(RestrictedAccessAttempt attempt, string eventType, string outcome, IReadOnlyList<Found> records)
    {
        var subjects = records.Select(r => r.Subject).ToList();
        var first = records[0];
        var categories = Names(records.Aggregate(RecordRestrictions.None, (all, r) => all | r.Restrictions));
        var what = Name(first.Subject) + (records.Count > 1 ? $" and {records.Count - 1} more" : "");
        var message = outcome == AuditOutcomes.Succeeded
            ? $"Opened restricted {what} ({string.Join(", ", categories)}; {Verb(attempt.Kind)})."
            : $"Refused (restricted, answered not found): {what} ({string.Join(", ", categories)}; {Verb(attempt.Kind)}).";

        // Per record, in the order of the row's subjects: its categories, and what qualified the user (none when refused).
        // No identifier: the records are the row's subjects.
        var payload = JsonSerializer.Serialize(new
        {
            Request = attempt.RequestName,
            Records = records.Select(r => new
            {
                r.Subject.RecordType,
                Restrictions = Names(r.Restrictions),
                QualifiedBy = r.Basis,
            }),
        });

        return new AuditAccessEntry
        {
            Category = AuditCategories.Of(attempt.Kind),
            ActionType = eventType,
            EventType = eventType,
            RequestName = attempt.RequestName,
            Outcome = outcome,
            Severity = outcome == AuditOutcomes.Succeeded ? "Information" : "Warning",
            OccurredOnUtc = DateTime.UtcNow,
            JurisdictionId = attempt.JurisdictionId,
            AgencyId = attempt.AgencyId,
            UserId = attempt.UserId,
            Source = attempt.Source,
            ClientAddress = attempt.ClientAddress,
            SessionId = attempt.SessionId,
            CorrelationId = attempt.CorrelationId,
            Subjects = subjects,
            Message = message,
            Payload = payload,
        };
    }

    private static string Verb(AuditKind kind) => kind switch
    {
        AuditKind.Print => "printed",
        AuditKind.Export => "exported",
        _ => "viewed",
    };

    private static string Name(AuditSubject subject) =>
        subject.RecordNumber is { } number ? $"{RestrictableRecordTypes.Noun(subject.RecordType)} {number}" : RestrictableRecordTypes.Noun(subject.RecordType);

    /// <summary>
    /// What two rows of one look share (D28): the event, who asked from where, the request, the agency and the records. A
    /// row carries its attempt's session, user, source, address, request and agency, so the row alone says it.
    /// </summary>
    internal static string CoalesceKey(AuditAccessEntry entry)
    {
        var who = $"{entry.SessionId ?? entry.UserId?.ToString()}@{entry.Source}:{entry.ClientAddress}";
        var what = string.Join('|', entry.Subjects.Select(s => $"{s.RecordType}:{s.RecordId}"));
        return $"{entry.EventType}\n{who}\n{entry.RequestName}\n{entry.AgencyId}\n{what}";
    }
}
