using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities.Evidence;

namespace Modules.Records.Application.Evidence.Items;

/// <summary>Why an act names an agency user: what they must be able to do.</summary>
internal enum EvidenceNamedRole
{
    /// <summary>A witness of a submission, recount or reseal, who confirms in their own session (D4, D5).</summary>
    Witness,

    /// <summary>The agency user a checkout or hand-over goes to, who records receiving it in their own session (D7).</summary>
    Receiver,

    /// <summary>The custodian an officer hands a submission to, who accepts or rejects it (D5).</summary>
    Custodian,

    /// <summary>The submitter a rejection sends the item back to, who alone submits it again.</summary>
    Submitter,

    /// <summary>A user a correction names as where the item really came from or went to: history, so any member of the agency.</summary>
    History,
}

/// <summary>
/// The agency users an act names (roadmap 1.11 PR 3b, the attack of 9 December 2026: "a named person must be able to act"). A
/// witness or receiver is an active member of the agency who holds <c>evidence.intake</c> and <c>evidence.read</c> with the module
/// on, and is not the person recording; a named custodian holds <c>evidence.custody</c> as well. Being named puts the item within
/// their <c>evidence.read</c> at any scope (D23: own covers what waits on them, and a submitter's own items), so their scope is not
/// asked (PR 3c lifts PR 3b's agency scope); an item taken in from a restricted report needs more (D24), which
/// <see cref="EnsureCanSeeAsync"/> checks item by item. Otherwise the act is refused, not left waiting for a confirmation that
/// cannot come. Each is kept with the name their account has now; accounts carry no badge or staff number yet (owner, 12
/// December 2026).
/// </summary>
internal sealed class EvidencePeople(
    IApplicationDbContext db, IUserDirectory directory, IAgencyRolePermissions roles, IUserRecordAccess userAccess, Guid agencyId)
{
    private IReadOnlyDictionary<Guid, AgencyUserDto>? _users;

    // Each person's answer for each report, once per request: a batch names one person for up to 200 items.
    private readonly Dictionary<(Guid UserId, Guid ReportId), bool> _sees = new();

    public async Task<EvidencePerson> NamedAsync(Guid userId, EvidenceNamedRole role, Guid actorId, CancellationToken cancellationToken)
    {
        var (user, person) = await MemberAsync(userId, Describe(role), active: role != EvidenceNamedRole.History, cancellationToken);
        if (role == EvidenceNamedRole.History)
            return person;

        if (userId == actorId)
            throw new DomainException("evidence.person.self", $"The {Describe(role)} is a second person, not you.");
        bool IsInRole(string r) => user.Roles.Contains(r, StringComparer.Ordinal);
        var canAct = roles.IsGranted(agencyId, userId, Permissions.EvidenceIntake, IsInRole)
                     && roles.IsGranted(agencyId, userId, Permissions.EvidenceRead, IsInRole)
                     && (role != EvidenceNamedRole.Custodian || roles.IsGranted(agencyId, userId, Permissions.EvidenceCustody, IsInRole));
        if (!canAct)
            throw new DomainException("evidence.person.cannot-act", CannotActMessage(person, role));
        return person;
    }

    /// <summary>
    /// The conductor someone else names for a count (roadmap 1.11 PR 6, D19): an active member who may read evidence and run a
    /// count of its kind (<paramref name="permission"/>), or the count would wait on someone who cannot carry it out.
    /// </summary>
    public async Task<EvidencePerson> ConductorAsync(Guid userId, string permission, CancellationToken cancellationToken)
    {
        var (user, person) = await MemberAsync(userId, "conductor", active: true, cancellationToken);
        bool IsInRole(string r) => user.Roles.Contains(r, StringComparer.Ordinal);
        return roles.IsGranted(agencyId, userId, Permissions.EvidenceRead, IsInRole) && roles.IsGranted(agencyId, userId, permission, IsInRole)
            ? person
            : throw new DomainException("evidence.person.cannot-act", $"{person.Name} cannot conduct this count: their roles do not allow it.");
    }

    /// <summary>
    /// The second person present at a count (D19): any active member. They record nothing in the system, so no permission is asked;
    /// an audit's independence rule is the count's own.
    /// </summary>
    public async Task<EvidencePerson> CountWitnessAsync(Guid userId, CancellationToken cancellationToken)
        => (await MemberAsync(userId, "witness", active: true, cancellationToken)).Person;

    private async Task<(AgencyUserDto User, EvidencePerson Person)> MemberAsync(Guid userId, string what, bool active, CancellationToken cancellationToken)
    {
        if (userId == Guid.Empty)
            throw new DomainException("evidence.person", $"Name the {what}.");
        _users ??= (await directory.GetAgencyUsersAsync(agencyId, cancellationToken)).ToDictionary(u => u.UserId);
        if (!_users.TryGetValue(userId, out var user))
            throw new DomainException("evidence.person.unknown", $"The {what} must be a user of the agency.");
        if (active && !user.IsActive)
            throw new DomainException("evidence.person.inactive", $"The {what} must be an active user of the agency.");
        return (user, new EvidencePerson(user.UserId, EvidenceItemRules.Shorten(user.DisplayName.Trim()), null));
    }

    /// <summary>
    /// D24 for a person an act names on an item taken in from <paramref name="reportId"/>: when the report carries a restriction
    /// (juvenile, sensitive or internal), they see the item only if they hold <c>evidence.custody</c> or qualify for the
    /// report (the categories they hold, their part in it, its access list), and when it is sealed only as a custodian of records
    /// (roadmap 1.20), so one who does neither is refused here rather than named to an item they would never see. Read past the actor's own visibility: it decides, and answers only with the rule's
    /// code, in the words of any refusal of a person who cannot act. For the people an act names, and the person a correction
    /// leaves a hand-off waiting on; not for a correction's history or the actor.
    /// </summary>
    public async Task EnsureCanSeeAsync(EvidencePerson person, EvidenceNamedRole role, Guid reportId, CancellationToken cancellationToken)
    {
        if (!_sees.TryGetValue((person.UserId, reportId), out var sees))
            _sees[(person.UserId, reportId)] = sees = await SeesAsync(person.UserId, reportId, cancellationToken);
        if (sees)
            return;
        throw new DomainException("evidence.person.cannot-act", CannotActMessage(person, role));
    }

    private async Task<bool> SeesAsync(Guid userId, Guid reportId, CancellationToken cancellationToken)
    {
        if (!await db.RestrictedRecords.AnyAsync(r => r.RecordId == reportId && r.Restrictions != 0, cancellationToken))
            return true;
        var access = (await userAccess.ForAsync(agencyId, userId, cancellationToken))
            .WithRestrictionSources(db.RestrictedRecords, db.RecordAccessGrants, db.RecordAccessListEntries,
                recordUnits: new RecordUnitSources(db.IncidentReadModels, db.ArrestReadModels, db.CitationReadModels, db.FieldContactReadModels));
        return await db.RestrictedRecords.Where(r => r.RecordId == reportId).WhereEvidenceReportAllows(access, r => r.RecordId)
            .AnyAsync(cancellationToken);
    }

    /// <summary>
    /// One wording for every reason a named person cannot act (their roles, or a restricted report they may not see), so a refusal
    /// does not tell a custodian who may not see the report that it is restricted.
    /// </summary>
    private static string CannotActMessage(EvidencePerson person, EvidenceNamedRole role) =>
        $"{person.Name} cannot {Act(role)}: they may not do that with this item in the evidence module.";

    private static string Describe(EvidenceNamedRole role) => role switch
    {
        EvidenceNamedRole.Witness => "witness",
        EvidenceNamedRole.Receiver => "person it goes to",
        EvidenceNamedRole.Custodian => "custodian",
        EvidenceNamedRole.Submitter => "officer who submitted it",
        _ => "person",
    };

    private static string Act(EvidenceNamedRole role) => role switch
    {
        EvidenceNamedRole.Witness => "confirm as a witness",
        EvidenceNamedRole.Receiver => "receive it",
        EvidenceNamedRole.Submitter => "take it back and submit it again",
        _ => "accept it",
    };
}
