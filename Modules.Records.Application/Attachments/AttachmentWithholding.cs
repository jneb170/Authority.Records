using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Common.Scopes;
using Modules.Records.Application.Printing;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Attachments;

/// <summary>
/// The pseudonym rule for files (roadmap 1.8, D12 a with A1; Texas: Code Crim. Proc. arts. 58.103(d)(1), 58.153(c)(1),
/// 58.253(c)(1)): the one helper that decides whether a file is withheld, used by every request that lists, shows, serves or
/// changes one, and later by the prints and the release notice (PR 7a). No code can read a name in a scan or a photo, so where
/// the agency's screens show pseudonyms (<see cref="PseudonymScreens"/>) every file of a report with a victim pseudonym in
/// force is withheld from a user without <c>records.pseudonym</c> at a scope that covers that incident:
/// <list type="bullet">
/// <item>an incident's own files, while it has a pseudonym in force;</item>
/// <item>an arrest's, while any incident it is linked to (its primary incident or a link) has one, as its people are shown;</item>
/// <item>a case's, while its incident has one;</item>
/// <item>a citation's never: a citation's screens keep the true name (the owner's ruling of 6 December 2026);</item>
/// <item>a name's, while the name stands for a victim with a pseudonym in force on one of the agency's incidents (D12 b,
/// PR 4c).</item>
/// </list>
/// A withheld file is listed with its sequence, type and date only, and every other request about it is refused
/// (<see cref="AttachmentWithheldException"/>). Computed at read time, never stamped, so a pseudonym recorded after the upload
/// withholds at once, and a withdrawn one stops. A holder whose grant covers every such incident sees the file, and each
/// pseudonym in force there is named on the request's audit row when it is shown to them (<see cref="RecordShown"/>), as a true
/// name behind a pseudonym is (1.27).
/// </summary>
/// <remarks>
/// <para>
/// A clearance (D13) counts on an incident's or a case's file only, while no pseudonym in force on its incident was recorded
/// after it. An arrest's files are not cleared (PR 4c): an arrest can be linked to another report after a clearance, whose
/// older pseudonym the clearance would never have weighed. A name's files are withheld while the name stands for a victim with
/// a pseudonym in force (D12 b, as <c>ScreenPseudonyms.ProtectedNamesAsync</c> decides for the name searches), and are never
/// cleared. A location's, an item's and a vehicle's are never withheld.
/// </para>
/// <para>
/// What decides is read to decide (pseudonyms in force, an arrest's links, a case's incident), whatever the caller can see:
/// only ids and times, and only the decision goes out.
/// </para>
/// </remarks>
internal sealed class AttachmentWithholding
{
    /// <summary>Nothing withheld: no pseudonym in force on the records' incidents, or the agency's screens show true names.</summary>
    public static readonly AttachmentWithholding None = new(new Dictionary<(string, Guid), Protection>());

    /// <summary>
    /// Withheld whatever it is: the facts could not be read (no active agency), so the rule fails closed, as every read to
    /// decide must.
    /// </summary>
    private static readonly AttachmentWithholding Undecided = new(new Dictionary<(string, Guid), Protection>(), undecided: true);

    /// <summary>An owner whose incidents could not be read: withheld, from every caller, and named on no row.</summary>
    private static readonly Protection Unknown = new([], DateTime.MaxValue, CallerSees: false);

    /// <param name="PseudonymIds">The pseudonyms in force on the owner's incidents.</param>
    /// <param name="LatestRecordedAtUtc">When the last of them was recorded: a clearance before it does not count (D13).</param>
    /// <param name="CallerSees">The caller holds <c>records.pseudonym</c> at a scope covering every incident that has one.</param>
    private sealed record Protection(IReadOnlyList<Guid> PseudonymIds, DateTime LatestRecordedAtUtc, bool CallerSees);

    private readonly IReadOnlyDictionary<(string OwnerType, Guid OwnerId), Protection> _protected;
    private readonly bool _undecided;

    private AttachmentWithholding(IReadOnlyDictionary<(string OwnerType, Guid OwnerId), Protection> protectedOwners, bool undecided = false)
    {
        _protected = protectedOwners;
        _undecided = undecided;
    }

    /// <summary>The rule for the files of <paramref name="owners"/>, decided for <paramref name="user"/>.</summary>
    public static async Task<AttachmentWithholding> ForOwnersAsync(
        IApplicationDbContext db, ICurrentUserContext user, IEnumerable<(string OwnerType, Guid OwnerId)> owners,
        CancellationToken cancellationToken)
    {
        if (db.Access.AgencyId == Guid.Empty)
            return Undecided;
        var list = owners.Distinct().ToList();
        var result = new Dictionary<(string OwnerType, Guid OwnerId), Protection>();
        await AddReportsAsync(db, user, list, result, cancellationToken);
        await AddNamesAsync(db, user, list, result, cancellationToken);
        return result.Count == 0 ? None : new AttachmentWithholding(result);
    }

    /// <summary>D12 a: an incident's, an arrest's and a case's files, under the pseudonyms in force on their incidents.</summary>
    private static async Task AddReportsAsync(
        IApplicationDbContext db, ICurrentUserContext user, IReadOnlyList<(string OwnerType, Guid OwnerId)> owners,
        Dictionary<(string OwnerType, Guid OwnerId), Protection> result, CancellationToken cancellationToken)
    {
        var (incidentsOf, unknown) = await IncidentsOfAsync(db, owners, cancellationToken);
        foreach (var owner in unknown)
            result[owner] = Unknown;
        var incidentIds = incidentsOf.Values.SelectMany(ids => ids).Distinct().ToList();
        if (incidentIds.Count == 0)
            return;

        // Most reports have none: one read decides that before the agency's setting is read.
        var pseudonyms = await db.VictimPseudonyms.AsNoTracking().ReadToDecide(db.Access)
            .Where(p => p.OwnerType == InvolvementOwnerTypes.Incident && incidentIds.Contains(p.OwnerId) && p.WithdrawnAtUtc == null)
            .Select(p => new { p.Id, p.OwnerId, p.RecordedAtUtc })
            .ToListAsync(cancellationToken);
        if (pseudonyms.Count == 0 || !await PseudonymScreens.IsOnAsync(db, db.Access.AgencyId, cancellationToken))
            return;

        var seenOn = await SeenOnAsync(db, user, pseudonyms.Select(p => p.OwnerId), cancellationToken);
        foreach (var (owner, incidents) in incidentsOf)
        {
            var onOwner = pseudonyms.Where(p => incidents.Contains(p.OwnerId)).ToList();
            if (onOwner.Count > 0)
                result[owner] = new Protection(
                    onOwner.Select(p => p.Id).Distinct().ToList(),
                    onOwner.Max(p => p.RecordedAtUtc),
                    onOwner.All(p => seenOn.Contains(p.OwnerId)));
        }
    }

    /// <summary>
    /// D12 b: a name's files, while the name stands for a victim with a pseudonym in force on one of the agency's incidents, as
    /// the name searches decide it (<see cref="ScreenPseudonyms.ProtectedNamesAsync"/>, roadmap 1.14, D12): withheld from a user
    /// whose <c>records.pseudonym</c> does not cover each of those incidents, cleared or not (a name's file cannot be cleared,
    /// since the name is the victim).
    /// </summary>
    private static async Task AddNamesAsync(
        IApplicationDbContext db, ICurrentUserContext user, IReadOnlyList<(string OwnerType, Guid OwnerId)> owners,
        Dictionary<(string OwnerType, Guid OwnerId), Protection> result, CancellationToken cancellationToken)
    {
        var nameIds = owners.Where(o => o.OwnerType == AttachmentOwnerTypes.Name).Select(o => o.OwnerId).ToList();
        if (nameIds.Count == 0 || await ScreenPseudonyms.ProtectedNamesAsync(db, cancellationToken) is not { } protectedNames)
            return;
        var protectedIds = protectedNames.Among(nameIds);
        if (protectedIds.Count == 0)
            return;

        var protecting = await ScreenPseudonyms.PseudonymsProtectingAsync(db, protectedIds, cancellationToken);
        var seenOn = await SeenOnAsync(db, user, protecting.Values.SelectMany(p => p).Select(p => p.IncidentId), cancellationToken);
        foreach (var nameId in protectedIds)
            result[(AttachmentOwnerTypes.Name, nameId)] = protecting.TryGetValue(nameId, out var pseudonyms) && pseudonyms.Count > 0
                ? new Protection(
                    pseudonyms.Select(p => p.PseudonymId).Distinct().ToList(),
                    DateTime.MaxValue,
                    pseudonyms.All(p => seenOn.Contains(p.IncidentId)))
                // In the protected set, yet no pseudonym found for it: the two reads disagree (a change between them), so the
                // rule fails closed.
                : Unknown;
    }

    /// <summary>
    /// The incidents among <paramref name="incidentIds"/> on which the caller holds <c>records.pseudonym</c> at a scope covering
    /// them, as the screens decide a true name (<c>ScreenPseudonyms.LoadAsync</c>): a grant the agency narrowed shows the files
    /// only on the incidents it covers.
    /// </summary>
    private static async Task<HashSet<Guid>> SeenOnAsync(
        IApplicationDbContext db, ICurrentUserContext user, IEnumerable<Guid> incidentIds, CancellationToken cancellationToken)
    {
        var seenOn = new HashSet<Guid>();
        if (user.HasPermission(Permissions.RecordsPseudonym))
            foreach (var incident in incidentIds.Distinct())
                if (await RecordScopeCheck.HoldsForAsync(db, user, Permissions.RecordsPseudonym, RecordTarget.Incident(incident), cancellationToken))
                    seenOn.Add(incident);
        return seenOn;
    }

    /// <summary>The file is withheld from the caller: listed by its sequence, type and date only, and refused otherwise.</summary>
    /// <param name="attachment">The file.</param>
    /// <param name="clearanceCounts">
    /// False for what the file was called before (a stored filing packet's row, D26): a clearance (D13) was given to the file as it is
    /// called now, so it says nothing of an earlier title.
    /// </param>
    public bool Withholds(Attachment attachment, bool clearanceCounts = true) =>
        _undecided || ProtectionOf(attachment, clearanceCounts) is { CallerSees: false };

    /// <summary>
    /// A file the caller adds to this record now would be withheld from them at once (A1): a pseudonym is in force on its
    /// incidents and the caller's <c>records.pseudonym</c> does not cover them, or the rule cannot decide. What the upload
    /// dialog warns of before the file is sent; nothing about the pseudonym itself goes out.
    /// </summary>
    public bool WithholdsNewFile(string ownerType, Guid ownerId) =>
        // Never on a name: the warning would tell the caller the person is a protected victim (see LeavesOut).
        ownerType != AttachmentOwnerTypes.Name
        && (_undecided || (_protected.TryGetValue((ownerType, ownerId), out var protection) && !protection.CallerSees));

    /// <summary>
    /// The file is withheld from the caller and is on a name: a list leaves it out, not as a withheld row (D12 b, the owner's
    /// ruling of 21 December 2026). A withheld row on a name would answer "is this person a protected victim?", the question
    /// 1.14 D12 keeps every name search from answering; a report's withheld rows say nothing a reader of the report lacks.
    /// </summary>
    public bool LeavesOut(Attachment attachment) => attachment.OwnerType == AttachmentOwnerTypes.Name && Withholds(attachment);

    /// <summary>
    /// The caller may be told the reference a file had on another name record before a merge, or its undoing, moved it (D35):
    /// a holder of <c>records.pseudonym</c> agency-wide, from whom no name's files are left out (<see cref="LeavesOut"/>).
    /// "NAME-A7" on a file an unmerge moved back says that the other record had files numbered up to six; a reader whose list
    /// of that record is empty would learn that they are left out, and so that the person is a protected victim (D12 b). The
    /// file does not say which record it was on, so there is no incident to ask a narrower grant about: its holder is not told.
    /// </summary>
    public static bool MaySeePreviousReferences(IApplicationDbContext db, ICurrentUserContext user) =>
        user.HasPermission(Permissions.RecordsPseudonym)
        && db.Access.ScopeFor(Permissions.RecordsPseudonym) == PermissionScope.Agency;

    /// <summary>Refuses a request about a file withheld from the caller (D12: 404 to the client, a <c>Denied</c> row).</summary>
    public void EnsureNotWithheld(Attachment attachment)
    {
        if (Withholds(attachment))
            throw new AttachmentWithheldException();
    }

    /// <summary>
    /// The file, which would be withheld from a user without <c>records.pseudonym</c>, was shown to this caller, who holds it:
    /// each pseudonym in force on its incidents is named on the request's audit row (1.27). Nothing for any other file.
    /// </summary>
    /// <param name="attachment">The file.</param>
    /// <param name="clearanceCounts">False for what the file was called before, as for <see cref="Withholds"/>.</param>
    public void RecordShown(Attachment attachment, bool clearanceCounts = true)
    {
        if (_undecided || ProtectionOf(attachment, clearanceCounts) is not { CallerSees: true } protection)
            return;
        foreach (var id in protection.PseudonymIds)
            AuditScope.Current?.RecordProtectedShown(AuditSubject.ById(AuditSubjects.VictimPseudonym, id));
    }

    /// <summary>
    /// The file is shown to the caller but would be withheld from a user without <c>records.pseudonym</c>: a pseudonym is in
    /// force on its report (or its name stands for a protected victim) and no clearance stands. What a screen marks, and where
    /// it offers a holder the clearing (D13).
    /// </summary>
    public bool MayNameProtectedVictim(Attachment attachment) => !_undecided && ProtectionOf(attachment) is { CallerSees: true };

    /// <summary>
    /// The time the latest pseudonym in force on the file's report was recorded, for a caller shown a clearable file that would
    /// otherwise be withheld (<see cref="MayNameProtectedVictim"/>): what a clearance weighs, sent back with it (D13). Null
    /// otherwise.
    /// </summary>
    public DateTime? PseudonymsRecordedUpToUtc(Attachment attachment) =>
        MayNameProtectedVictim(attachment) && AttachmentOwnerTypes.Clearable.Contains(attachment.OwnerType)
            ? ProtectionOf(attachment)!.LatestRecordedAtUtc
            : null;

    /// <summary>A pseudonym is in force on the file's report, cleared or not: there is something a clearance weighs (D13).</summary>
    public bool IsUnderPseudonym(Attachment attachment) =>
        _undecided || _protected.ContainsKey((attachment.OwnerType, attachment.OwnerId));

    /// <summary>The protection a file is under: its owner's, unless a holder cleared it after the last pseudonym (D13).</summary>
    private Protection? ProtectionOf(Attachment attachment, bool clearanceCounts = true)
    {
        if (!_protected.TryGetValue((attachment.OwnerType, attachment.OwnerId), out var protection))
            return null;
        // Only an incident's and a case's files are cleared (an arrest can gain a report after its clearance, and a name is the
        // victim): a clearance on any other, which nothing writes, is not read.
        return clearanceCounts && AttachmentOwnerTypes.Clearable.Contains(attachment.OwnerType)
               && attachment.ClearedOfProtectedNamesAtUtc is { } cleared && protection.LatestRecordedAtUtc <= cleared
            ? null
            : protection;
    }

    /// <summary>
    /// The incidents whose pseudonyms each owner's files are withheld under, read to decide: an incident itself, an arrest's
    /// primary and linked incidents, a case's incident. A citation, and any other owner, has none. A case that cannot be
    /// read is returned as unknown, to be withheld.
    /// </summary>
    private static async Task<(Dictionary<(string OwnerType, Guid OwnerId), IReadOnlySet<Guid>> IncidentsOf,
        List<(string OwnerType, Guid OwnerId)> Unknown)> IncidentsOfAsync(
        IApplicationDbContext db, IReadOnlyList<(string OwnerType, Guid OwnerId)> owners, CancellationToken cancellationToken)
    {
        var result = new Dictionary<(string, Guid), IReadOnlySet<Guid>>();
        foreach (var owner in owners.Where(o => o.OwnerType == AttachmentOwnerTypes.Incident))
            result[owner] = new HashSet<Guid> { owner.OwnerId };

        var arrestIds = owners.Where(o => o.OwnerType == AttachmentOwnerTypes.Arrest).Select(o => o.OwnerId).ToList();
        if (arrestIds.Count > 0)
            foreach (var (arrestId, incidents) in await PrintPseudonyms.IncidentsOfArrestsAsync(db, arrestIds, cancellationToken))
                result[(AttachmentOwnerTypes.Arrest, arrestId)] = incidents.ToHashSet();

        var caseIds = owners.Where(o => o.OwnerType == AttachmentOwnerTypes.Case).Select(o => o.OwnerId).ToList();
        if (caseIds.Count > 0)
            foreach (var c in await db.Cases.AsNoTracking().ReadToDecide(db.Access)
                         .Where(c => caseIds.Contains(c.Id))
                         .Select(c => new { c.Id, c.IncidentId })
                         .ToListAsync(cancellationToken))
                result[(AttachmentOwnerTypes.Case, c.Id)] = new HashSet<Guid> { c.IncidentId };
        var unknown = caseIds.Where(id => !result.ContainsKey((AttachmentOwnerTypes.Case, id)))
            .Select(id => (AttachmentOwnerTypes.Case, id)).ToList();

        return (result, unknown);
    }
}
