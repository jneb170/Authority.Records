using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Common.Audit;

/// <summary>
/// Writes the access rows of roadmap 1.3's D22: <see cref="Opened"/> for every open of a restricted record (by id or
/// number, a print, an export) and <see cref="Refused"/> for every attempt at one its user does not qualify for, who is
/// told "not found" (D17). Called by <c>AuditBehavior</c> for the outermost request only, so a print's or an export's own
/// reads are covered by its row (D4, D28).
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
/// </remarks>
public interface IRestrictedRecordAccessLog
{
    /// <summary>
    /// The request showed these records to its user: writes one <see cref="Opened"/> row naming the restricted ones among
    /// them, if any. Throws <see cref="AuditUnavailableException"/> when it cannot read the restrictions or write the row,
    /// so the open fails.
    /// </summary>
    Task RecordOpenedAsync(RestrictedAccessAttempt attempt, IReadOnlyList<AuditSubject> opened, CancellationToken cancellationToken);

    /// <summary>
    /// The request answered "not found" about these records: writes one <see cref="Refused"/> row naming those that are
    /// restricted in the user's agency for a category the user does not qualify for and took no part in. Never throws:
    /// the request is refused already, and a failure is logged for audit staff (CJIS AU-5).
    /// </summary>
    Task RecordRefusedAsync(RestrictedAccessAttempt attempt, IReadOnlyList<AuditSubject> asked, CancellationToken cancellationToken);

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
    ILogger<RestrictedRecordAccessLog>? logger = null) : IRestrictedRecordAccessLog
{
    private readonly ILogger _logger = (ILogger?)logger ?? NullLogger.Instance;

    /// <summary>
    /// The record types an open can be of: the restrictable records; the case and its prosecutor filings, which follow its
    /// incident; and a release copy (roadmap 1.19), which is drawn from its record.
    /// </summary>
    internal static readonly IReadOnlySet<string> Candidates = new HashSet<string>(StringComparer.Ordinal)
    {
        AuditSubjects.Incident, AuditSubjects.Arrest, AuditSubjects.Citation, AuditSubjects.Case, AuditSubjects.CaseFiling,
        AuditSubjects.ReleaseCopy,
    };

    public async Task RecordOpenedAsync(RestrictedAccessAttempt attempt, IReadOnlyList<AuditSubject> opened, CancellationToken cancellationToken)
    {
        if (!Applies(attempt, opened))
            return;

        AuditAccessEntry? entry;
        try
        {
            // Not the request's token: a user who navigates away must not leave a shown record unrecorded.
            using var timeout = new CancellationTokenSource(AuditWriteLimits.WriteTimeout);
            // Restrictions read for someone other than the request's actor cannot say what this open showed: fail closed.
            var found = await FindRestrictedAsync(attempt, opened, timeout.Token)
                ?? throw new InvalidOperationException("The signed-in user changed while the record was opened.");
            entry = found.Count == 0 ? null : Entry(attempt, IRestrictedRecordAccessLog.Opened, AuditOutcomes.Succeeded, found);
            if (entry is null)
                return;

            // A Blazor page opens its record twice (prerender, then the circuit), as 1.4 coalesces a view (D18): one row per
            // look. A print or an export is an act of the user's, each recorded, as its 1.4 row is.
            var key = attempt.Kind == AuditKind.View ? CoalesceKey(attempt, entry) : null;
            if (key is not null && coalescer.IsRecent(key))
                return;

            await writer.WriteAsync(entry, timeout.Token);
            if (key is not null)
                coalescer.Remember(key);
        }
        catch (Exception exception)
        {
            _logger.LogCritical(exception,
                "The restricted-record access row for {RequestName} could not be written; correlation {CorrelationId}. The open is refused (1.3 D22, CJIS AU-5).",
                attempt.RequestName, attempt.CorrelationId);
            throw new AuditUnavailableException(exception);
        }
    }

    public async Task RecordRefusedAsync(RestrictedAccessAttempt attempt, IReadOnlyList<AuditSubject> asked, CancellationToken cancellationToken)
    {
        if (!Applies(attempt, asked))
            return;

        try
        {
            using var timeout = new CancellationTokenSource(AuditWriteLimits.WriteTimeout);
            var found = await FindRestrictedAsync(attempt, asked, timeout.Token);
            var refused = (found ?? []).Where(r => r.Basis.Count == 0).ToList();
            if (refused.Count == 0)
                return;

            // One row per look (D28): a Blazor page asks twice (prerender, then the circuit), as the 1.4 "not found" row
            // is coalesced (D18). A print or an export asked for is an act of its own, each recorded.
            var entry = Entry(attempt, IRestrictedRecordAccessLog.Refused, AuditOutcomes.Denied, refused);
            var key = attempt.Kind == AuditKind.View ? CoalesceKey(attempt, entry) : null;
            if (key is not null && coalescer.IsRecent(key))
                return;
            await writer.WriteAsync(entry, timeout.Token);
            if (key is not null)
                coalescer.Remember(key);
        }
        catch (Exception exception)
        {
            _logger.LogCritical(exception,
                "The refused attempt at a restricted record by {RequestName} could not be recorded; correlation {CorrelationId}. CJIS AU-5 requires audit staff to be alerted.",
                attempt.RequestName, attempt.CorrelationId);
        }
    }

    private static bool Applies(RestrictedAccessAttempt attempt, IReadOnlyList<AuditSubject> subjects) =>
        attempt.AgencyId is { } agency && agency != Guid.Empty
        && attempt.UserId is { } user && user != Guid.Empty
        && subjects.Any(s => Candidates.Contains(s.RecordType) && (s.RecordId is not null || s.RecordNumber is not null));

    /// <summary>A restricted record a request named, with its restrictions and, when the user saw it, on what basis.</summary>
    private sealed record Found(AuditSubject Subject, RecordRestrictions Restrictions, IReadOnlyList<string> Basis);

    /// <summary>
    /// The restricted records among <paramref name="subjects"/>, in the user's active agency, deleted ones included (a
    /// deleted record keeps its restriction), each with what qualified the user to see it: the permission for each of its
    /// categories, or their part in it (a grant's reason). An empty basis means the user does not qualify. Null when the
    /// context's user or agency is not the request's actor (a principal revalidated away mid-request).
    /// </summary>
    private async Task<IReadOnlyList<Found>?> FindRestrictedAsync(
        RestrictedAccessAttempt attempt, IReadOnlyList<AuditSubject> subjects, CancellationToken cancellationToken)
    {
        await using var lease = contexts.Create();
        var db = lease.Context;
        var access = db.Access;
        var agencyId = attempt.AgencyId!.Value;
        // The access the context computed is the signed-in user's, which must be the request's actor.
        if (access.AgencyId != agencyId || access.UserId != attempt.UserId)
            return null;

        // Each subject resolved to the restrictable record its restriction is held on (a case's is its incident's), with, for a
        // case or one of its filings, the unit the case is assigned to, which covers it as its incident's unit does (owner, 6
        // December 2026, 15:41 UTC).
        var resolved = new List<(AuditSubject Subject, Guid RecordId, string RecordType, long? RecordNumber, Guid? CaseUnit)>();

        foreach (var type in new[] { AuditSubjects.Incident, AuditSubjects.Arrest, AuditSubjects.Citation })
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
                _ => await db.Citations.ReadToDecide(access)
                    .Where(x => ids.Contains(x.Id) || numbers.Contains(x.RecordNumber))
                    .Select(x => new { x.Id, x.RecordNumber }).ToListAsync(cancellationToken),
            };
            foreach (var row in rows)
                resolved.Add((new AuditSubject(type, row.Id, row.RecordNumber), row.Id, type, row.RecordNumber, null));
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
                resolved.Add((AuditSubject.ById(AuditSubjects.Case, c.Id), c.IncidentId, AuditSubjects.Incident, null, c.AssignedUnitId));
        }

        var filingIds = subjects.Where(s => s.RecordType == AuditSubjects.CaseFiling && s.RecordId is not null)
            .Select(s => s.RecordId!.Value).Distinct().ToList();
        if (filingIds.Count > 0)
        {
            // A prosecutor filing is part of its case, so of its incident. Read to decide and to name it in the audit
            // trail only, in the user's agency; it carries no restriction of its own.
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
                    caseUnits.GetValueOrDefault(f.CaseId)));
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
                resolved.Add((new AuditSubject(c.RecordType, c.RecordId, c.RecordNumber), c.RecordId, c.RecordType, c.RecordNumber, null));
        }

        if (resolved.Count == 0)
            return [];

        var recordIds = resolved.Select(r => r.RecordId).Distinct().ToList();
        var restrictedRows = await db.RestrictedRecords
            .Where(r => r.AgencyId == agencyId && recordIds.Contains(r.RecordId) && r.Restrictions != 0)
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
        foreach (var (subject, recordId, _, _, caseUnit) in resolved.DistinctBy(r => (r.Subject.RecordType, r.Subject.RecordId)))
        {
            if (!restrictions.TryGetValue(recordId, out var flags))
                continue;
            // A case, or a filing of one, is covered by the unit it is assigned to as well as by its incident's.
            var lacking = caseUnit is null ? lackingOn[recordId] : access.UnqualifiedOnCase((int)flags, lackingOn[recordId], caseUnit);
            var basis = new List<string>();
            if (lacking == 0)
                basis.AddRange(QualifyingPermissions(flags, access));
            var reasons = grants.TryGetValue(recordId, out var held) ? held.ToList() : [];
            // A unit's default lists the unit for its own category only (PR 4c, third part).
            if (listedOn[recordId].Any(only => only is not { } limited || (lacking & ~limited) == 0)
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
    /// <c>permission@division</c> when that reach qualified the user.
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
    }

    private static readonly RecordRestrictions[] Categories =
        [RecordRestrictions.Juvenile, RecordRestrictions.Sealed, RecordRestrictions.Sensitive, RecordRestrictions.Internal];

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
        subject.RecordNumber is { } number ? $"{subject.RecordType.ToLowerInvariant()} {number}" : subject.RecordType.ToLowerInvariant();

    private static string CoalesceKey(RestrictedAccessAttempt attempt, AuditAccessEntry entry)
    {
        var who = $"{attempt.SessionId ?? attempt.UserId?.ToString()}@{attempt.Source}:{attempt.ClientAddress}";
        var what = string.Join('|', entry.Subjects.Select(s => $"{s.RecordType}:{s.RecordId}"));
        return $"{entry.EventType}\n{who}\n{attempt.RequestName}\n{attempt.AgencyId}\n{what}";
    }
}
