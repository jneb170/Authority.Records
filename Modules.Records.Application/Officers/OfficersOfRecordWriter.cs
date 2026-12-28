using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Officers;

/// <summary>
/// Names a record's officers of record (post-MVP item 1) in the save that changes it: its creator as the incident's
/// reporting officer or the arrest's arresting officer (PR 2) when the record is created, and the officers a page save
/// lists. Each newly named agency user is checked here and kept with their name and badge as they are now:
/// <list type="bullet">
/// <item>an active user of the agency (one who works in it, as its user directory lists them), or the user saving;</item>
/// <item>the officer who answers for the record (the reporting or arresting officer) holds the record's write permission
/// (<c>incident.write</c>, <c>arrest.write</c>, <c>fieldcontact.write</c>) in the agency, since being named lets them work on it as its writer does (the
/// <see cref="Domain.Common.RecordAccessReason.OfficerOfRecord"/> grant);</item>
/// <item>and, on a restricted record, an answering officer who could not see it already is refused: a grant is never a way
/// to come to see a record (D21), so naming someone does not open a restricted record to them. The refusal reads as the one
/// for a user who cannot write such records, so it does not say the record is restricted.</item>
/// <item>A save that also changes what the juvenile rule reads (when the incident happened; an arrest's date, arrestee, copy
/// of the arrestee, linked reports or primary report) can make the record Juvenile (the restriction stamper decides it after the write), so
/// there no other user is newly named the answering officer.</item>
/// </list>
/// Transporting and assisting officers are named only (no grant), so any active user of the agency may be one, or an officer
/// of another agency by hand. An officer kept from before is not checked again.
/// <para>Each method works in the handler's own database context (its <c>db</c> argument; contexts are transient), so what it
/// adds is saved with the handler's change. The hosts register every service it asks for. They are optional so a test host that never names another user (and
/// so registers no user directory) still creates reports; naming another user there fails loudly.</para>
/// </summary>
public sealed class OfficersOfRecordWriter(
    ITenantProvider tenant,
    IUserDirectory? directory = null,
    IAgencyRolePermissions? roles = null,
    IUserRecordAccess? userAccess = null,
    IUserLookupService? users = null,
    TimeProvider? time = null)
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <summary>Names the user creating <paramref name="incident"/> its reporting officer, in the save that creates it.</summary>
    public Task NameCreatorAsync(IApplicationDbContext db, Incident incident, CancellationToken cancellationToken) =>
        NameCreatorAsync(db, OfficerOwner.Of(incident), cancellationToken);

    /// <summary>Names the user creating <paramref name="arrest"/> its arresting officer, in the save that creates it (PR 2).</summary>
    public Task NameCreatorAsync(IApplicationDbContext db, Arrest arrest, CancellationToken cancellationToken) =>
        NameCreatorAsync(db, OfficerOwner.Of(arrest), cancellationToken);

    /// <summary>
    /// Names a new field contact's officers (roadmap 1.17, A6) in the save that creates it: the user recording it as its
    /// reporting officer, and the <paramref name="officers"/> present, if any were given. Nobody else is named its reporting
    /// officer here: what the contact will be restricted for is decided in the same save, so who qualifies for it is not known
    /// yet (<see cref="EnsureMayAnswerAsync"/>).
    /// </summary>
    public async Task NameFirstAsync(
        IApplicationDbContext db, FieldContact contact, IReadOnlyList<OfficerChoice>? officers, CancellationToken cancellationToken)
    {
        var owner = OfficerOwner.Of(contact);
        if (officers is null)
        {
            await NameCreatorAsync(db, owner, cancellationToken);
            return;
        }
        var me = tenant.GetUserId();
        static bool IsReporting(OfficerChoice o) => OfficerOfRecordRoles.Normalize(RestrictableRecordTypes.FieldContact, o.Role) == OfficerOfRecordRoles.Reporting;
        if (officers.Any(o => IsReporting(o) && o.UserId != me))
            throw new DomainException("officers.reporting.creator",
                "You are the reporting officer of a contact you record. A reviewer can name another once it is saved.");
        // Creating a record is one event, so the first officers are not noted as a change of it.
        await SetAsync(db, owner, _ => { }, officers.Any(IsReporting) ? officers : [new OfficerChoice(OfficerOfRecordRoles.Reporting, me), .. officers],
            mayBecomeJuvenile: false, cancellationToken);
    }

    /// <summary>
    /// Makes <paramref name="contact"/>'s officers <paramref name="desired"/>, in its order (roadmap 1.17, A6). Nothing to do when
    /// they are already those; otherwise <paramref name="noteChanged"/> notes the change on the contact, by the accounts alone:
    /// no event of a contact names a person (D20a).
    /// </summary>
    /// <param name="mayBecomeJuvenile">The same save changes what the juvenile rule reads: when the contact was made, or who is on it.</param>
    public Task SetAsync(IApplicationDbContext db, FieldContact contact, IReadOnlyList<OfficerChoice> desired, Action noteChanged,
        bool mayBecomeJuvenile, CancellationToken cancellationToken) =>
        SetAsync(db, OfficerOwner.Of(contact), _ => noteChanged(), desired, mayBecomeJuvenile, cancellationToken);

    private async Task NameCreatorAsync(IApplicationDbContext db, OfficerOwner owner, CancellationToken cancellationToken)
    {
        var me = tenant.GetUserId();
        if (me == Guid.Empty)
            return;
        var identity = await SelfAsync(db, owner.AgencyId, me, cancellationToken);
        db.OfficersOfRecord.Add(OfficerOfRecord.ForUser(owner, OfficerOfRecordRoles.Answering(owner.Type), me, identity.Name,
            identity.BadgeNumber, position: 0, me, _time.GetUtcNow().UtcDateTime));
    }

    /// <summary>
    /// Makes <paramref name="incident"/>'s officers <paramref name="desired"/>, in its order, and notes the change on the
    /// incident (a new content version and an audit row). Nothing to do when they are already those.
    /// </summary>
    /// <param name="mayBecomeJuvenile">The same save moves when the incident happened.</param>
    public Task SetAsync(IApplicationDbContext db, Incident incident, IReadOnlyList<OfficerChoice> desired, CancellationToken cancellationToken,
        bool mayBecomeJuvenile = false) =>
        SetAsync(db, OfficerOwner.Of(incident), incident.NoteOfficersChanged, desired, mayBecomeJuvenile, cancellationToken);

    /// <summary>
    /// Makes <paramref name="arrest"/>'s officers <paramref name="desired"/>, in its order, and notes the change on the
    /// arrest (a new content version and an audit row). Nothing to do when they are already those (PR 2).
    /// </summary>
    /// <param name="mayBecomeJuvenile">The same save changes what the juvenile rule reads: the arrest's date, its arrestee,
    /// the copy of the arrestee, its linked reports or which of them is primary.</param>
    public Task SetAsync(IApplicationDbContext db, Arrest arrest, IReadOnlyList<OfficerChoice> desired, CancellationToken cancellationToken,
        bool mayBecomeJuvenile = false) =>
        SetAsync(db, OfficerOwner.Of(arrest), arrest.NoteOfficersChanged, desired, mayBecomeJuvenile, cancellationToken);

    private async Task SetAsync(IApplicationDbContext db, OfficerOwner owner, Action<string> noteChanged, IReadOnlyList<OfficerChoice> desired,
        bool mayBecomeJuvenile, CancellationToken cancellationToken)
    {
        var me = tenant.GetUserId();
        var answering = OfficerOfRecordRoles.Answering(owner.Type);
        // The list's own rules first, so a long or malformed list is refused before anyone is looked up.
        desired = RecordOfficers.Validated(owner.Type, desired);
        var current = await db.OfficersOfRecord
            .Where(o => o.OwnerType == owner.Type && o.OwnerId == owner.Id)
            .ToListAsync(cancellationToken);

        var keptUsers = current.Where(o => o.UserId is not null).Select(o => (o.Role, o.UserId!.Value)).ToHashSet();
        var newlyNamed = desired
            .Where(c => c.UserId is { } id && id != Guid.Empty)
            .Select(c => (c.Role, UserId: c.UserId!.Value))
            .Where(c => !keptUsers.Contains(c))
            .ToList();

        var identities = new Dictionary<Guid, OfficerIdentity>();
        if (newlyNamed.Count > 0)
        {
            var agencyId = owner.AgencyId;
            var namesOthers = newlyNamed.Any(n => n.UserId != me);
            if (namesOthers && (directory is null || roles is null || userAccess is null))
                throw new InvalidOperationException("Naming another user an officer of record needs the user directory, roles and record access.");
            // The agency's users of its own jurisdiction, as the access reads list them (AgencyUsers): a member from another
            // jurisdiction, or with none, cannot work in the agency.
            var agencyUsers = namesOthers
                ? (await directory!.GetAgencyUsersAsync(agencyId, cancellationToken))
                    .Where(u => u.JurisdictionId == owner.JurisdictionId).ToDictionary(u => u.UserId)
                : [];
            var badges = await BadgesAsync(db, agencyId, newlyNamed.Select(n => n.UserId), cancellationToken);
            foreach (var (role, userId) in newlyNamed.DistinctBy(n => n.UserId))
            {
                if (userId == me)
                {
                    identities[userId] = await SelfAsync(db, agencyId, me, cancellationToken);
                    continue;
                }
                if (!agencyUsers.TryGetValue(userId, out var user) || !user.IsActive)
                    throw new DomainException("officers.user.unknown", "Officers of record are active users of the agency, or an officer of another agency named by hand.");
                // An account with no first or last name has its email for a display name, which the report would show to
                // every reader and print; the choices leave such users out (GetOfficerChoicesQuery), and so does this.
                if (!user.HasName)
                    throw new DomainException("officers.user.unnamed", "That user's account has no name yet: an administrator adds it before they can be named an officer of record.");
                if (newlyNamed.Any(n => n.UserId == userId && n.Role == answering))
                {
                    // The juvenile restriction is decided after the write, from the people's ages on the new date, so who
                    // qualifies for the record is not known yet: another user is named in a save that keeps what it reads. The
                    // refusal is the same whoever is named, so it tells the writer nothing of a colleague's access.
                    if (mayBecomeJuvenile)
                        throw owner.Type switch
                        {
                            RestrictableRecordTypes.Arrest => new DomainException("officers.arresting.date-changed",
                                "Change the arrest's date, arrestee, linked reports or primary report and who the arresting officer is in separate saves: save those first, then name the arresting officer."),
                            RestrictableRecordTypes.FieldContact => new DomainException("officers.reporting.date-changed",
                                "Change when the contact happened or who was contacted and who the reporting officer is in separate saves: save those first, then name the reporting officer."),
                            _ => new DomainException("officers.reporting.date-changed",
                                "Change when it happened and who the reporting officer is in separate saves: save the time first, then name the reporting officer."),
                        };
                    await EnsureMayAnswerAsync(db, owner, user, cancellationToken);
                }
                identities[userId] = new OfficerIdentity(user.DisplayName, badges.GetValueOrDefault(userId));
            }
        }

        var changes = RecordOfficers.Apply(owner, current, desired, identities, me, _time.GetUtcNow().UtcDateTime);
        if (!changes.Any)
            return;
        db.OfficersOfRecord.RemoveRange(changes.Removed);
        db.OfficersOfRecord.AddRange(changes.Added);
        noteChanged(changes.Description!);
    }

    /// <summary>
    /// The officer who answers for a record works on it as its writer does: they hold its write permission in the agency
    /// (<c>incident.write</c>, <c>arrest.write</c>, <c>fieldcontact.write</c>), and on a restricted record they already qualify for what it carries
    /// (D21). One refusal for both, naming no restriction.
    /// </summary>
    private async Task EnsureMayAnswerAsync(IApplicationDbContext db, OfficerOwner owner, AgencyUserDto user, CancellationToken cancellationToken)
    {
        bool IsInRole(string role) => user.Roles.Contains(role, StringComparer.Ordinal);
        var write = owner.Type switch
        {
            RestrictableRecordTypes.Arrest => Permissions.ArrestWrite,
            RestrictableRecordTypes.FieldContact => Permissions.FieldContactWrite,
            _ => Permissions.IncidentWrite,
        };
        if (!roles!.IsGranted(owner.AgencyId, user.UserId, write, IsInRole)
            || !await SeesRestrictionsAsync(db, owner, user.UserId, cancellationToken))
            throw owner.Type switch
            {
                RestrictableRecordTypes.Arrest => new DomainException("officers.arresting.cannot-act",
                    $"{user.DisplayName} cannot be the arresting officer: they may not work on this arrest."),
                RestrictableRecordTypes.FieldContact => new DomainException("officers.reporting.cannot-act",
                    $"{user.DisplayName} cannot be the reporting officer: they may not work on this field contact."),
                _ => new DomainException("officers.reporting.cannot-act",
                    $"{user.DisplayName} cannot be the reporting officer: they may not work on this report."),
            };
    }

    /// <summary>
    /// True when the record carries no restriction, or <paramref name="userId"/> qualifies for those it does. A report is read from its own
    /// table, past what the saving user may see: one that is being saved whole (roadmap 4.13, E20) is not in the read model before the commit.
    /// </summary>
    private async Task<bool> SeesRestrictionsAsync(IApplicationDbContext db, OfficerOwner owner, Guid userId, CancellationToken cancellationToken)
    {
        if (!await db.RestrictedRecords.AnyAsync(r => r.RecordId == owner.Id && r.Restrictions != 0, cancellationToken))
            return true;
        var access = await AccessOfAsync(db, owner, userId, cancellationToken);
        return owner.Type switch
        {
            RestrictableRecordTypes.Arrest => await db.ArrestReadModels.Where(a => a.Id == owner.Id)
                .WhereRestrictionsAllow(access, a => a.Id, a => a.OwningUnitId)
                .AnyAsync(cancellationToken),
            RestrictableRecordTypes.FieldContact => await db.FieldContactReadModels.Where(c => c.Id == owner.Id)
                .WhereRestrictionsAllow(access, c => c.Id, c => c.OwningUnitId)
                .AnyAsync(cancellationToken),
            _ => await db.Incidents.IgnoreQueryFilters([QueryFilterNames.Visibility]).Where(i => i.Id == owner.Id)
                .WhereRestrictionsAllow(access, i => i.Id, i => i.OwningUnitId)
                .AnyAsync(cancellationToken),
        };
    }

    private async Task<RecordAccess> AccessOfAsync(IApplicationDbContext db, OfficerOwner owner, Guid userId, CancellationToken cancellationToken) =>
        (await userAccess!.ForAsync(owner.AgencyId, userId, cancellationToken))
        .WithRestrictionSources(db.RestrictedRecords, db.RecordAccessGrants, db.RecordAccessListEntries,
            recordUnits: new RecordUnitSources(db.IncidentReadModels, db.ArrestReadModels, db.CitationReadModels, db.FieldContactReadModels));

    /// <summary>
    /// The officer a draft report is started for by the interface engine (roadmap 1G.0, D17), with their name and badge as they are now;
    /// null when they may not write reports in the agency: not an active user of it with a name, or without <c>incident.write</c>.
    /// Whether they could see what the report is made from is the caller's to ask.
    /// </summary>
    public async Task<OfficerIdentity?> MayWriteReportsAsync(
        IApplicationDbContext db, Guid jurisdictionId, Guid agencyId, Guid userId, CancellationToken cancellationToken)
    {
        if (directory is null || roles is null)
            throw new InvalidOperationException("Starting a report for a user needs the user directory and roles.");
        var user = (await directory.GetAgencyUsersAsync(agencyId, cancellationToken))
            .FirstOrDefault(u => u.UserId == userId && u.JurisdictionId == jurisdictionId);
        if (user is not { IsActive: true, HasName: true }
            || !roles.IsGranted(agencyId, userId, Permissions.IncidentWrite, role => user.Roles.Contains(role, StringComparer.Ordinal)))
            return null;
        return new OfficerIdentity(user.DisplayName, (await BadgesAsync(db, agencyId, [userId], cancellationToken)).GetValueOrDefault(userId));
    }

    /// <summary>
    /// Names <paramref name="officerUserId"/> the reporting officer of <paramref name="incident"/>, a draft no person creates, in the save that
    /// creates it (roadmap 1G.0, D17). Nobody named them, and the row says so. Only for who <see cref="MayWriteReportsAsync"/> answered.
    /// </summary>
    public void NameForEngine(IApplicationDbContext db, Incident incident, Guid officerUserId, OfficerIdentity officer) =>
        db.OfficersOfRecord.Add(OfficerOfRecord.ForUser(incident, OfficerOfRecordRoles.Answering(RestrictableRecordTypes.Incident), officerUserId,
            officer.Name, officer.BadgeNumber, position: 0, namedByUserId: Guid.Empty, _time.GetUtcNow().UtcDateTime));

    /// <summary>
    /// The user creating a citation as its issuing officer (post-MVP item 1, PR 2; the Patrol review's P23): their account's
    /// first and last name and their badge in <paramref name="agencyId"/>, or null when the account has no name (the
    /// citation is not given "Unnamed user" to print) or no user is signed in.
    /// </summary>
    public async Task<OfficerIdentity?> IssuingOfficerAsync(IApplicationDbContext db, Guid agencyId, CancellationToken cancellationToken)
    {
        var me = tenant.GetUserId();
        if (me == Guid.Empty || users is null)
            return null;
        var name = (await users.GetNamesInJurisdictionAsync([me], tenant.GetJurisdictionId(), cancellationToken)).GetValueOrDefault(me);
        if (string.IsNullOrWhiteSpace(name))
            return null;
        var badges = await BadgesAsync(db, agencyId, [me], cancellationToken);
        return new OfficerIdentity(name.Trim(), badges.GetValueOrDefault(me));
    }

    /// <summary>
    /// The user saving, by their account's first and last name (a demo visitor's too; never the email an account with no
    /// name shows for one, which the report would print) and their badge in the agency.
    /// </summary>
    private async Task<OfficerIdentity> SelfAsync(IApplicationDbContext db, Guid agencyId, Guid me, CancellationToken cancellationToken)
    {
        var name = users is null ? null
            : (await users.GetNamesInJurisdictionAsync([me], tenant.GetJurisdictionId(), cancellationToken)).GetValueOrDefault(me);
        var badges = await BadgesAsync(db, agencyId, [me], cancellationToken);
        return new OfficerIdentity(string.IsNullOrWhiteSpace(name) ? "Unnamed user" : name, badges.GetValueOrDefault(me));
    }

    private static async Task<Dictionary<Guid, string?>> BadgesAsync(IApplicationDbContext db, Guid agencyId, IEnumerable<Guid> userIds, CancellationToken cancellationToken)
    {
        var ids = userIds.Distinct().ToList();
        return await db.Personnel.AsNoTracking()
            .Where(p => p.AgencyId == agencyId && ids.Contains(p.UserId) && p.BadgeNumber != null)
            .ToDictionaryAsync(p => p.UserId, p => p.BadgeNumber, cancellationToken);
    }
}
