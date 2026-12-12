using Modules.Records.Application.Abstractions;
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
/// witness or receiver is an active member of the agency who holds <c>evidence.intake</c> with the module on, may see the item
/// once named (until PR 3c, by the fail-closed rule: <c>evidence.read</c> at agency scope), and is not the person recording; a
/// named custodian holds <c>evidence.custody</c> as well. Otherwise the act is refused, not left waiting for a confirmation that
/// cannot come. Each is kept with the name their account has now; accounts carry no badge or staff number yet.
/// </summary>
internal sealed class EvidencePeople(IUserDirectory directory, IAgencyRolePermissions roles, Guid agencyId)
{
    private IReadOnlyDictionary<Guid, AgencyUserDto>? _users;

    public async Task<EvidencePerson> NamedAsync(Guid userId, EvidenceNamedRole role, Guid actorId, CancellationToken cancellationToken)
    {
        if (userId == Guid.Empty)
            throw new DomainException("evidence.person", $"Name the {Describe(role)}.");
        _users ??= (await directory.GetAgencyUsersAsync(agencyId, cancellationToken)).ToDictionary(u => u.UserId);
        if (!_users.TryGetValue(userId, out var user))
            throw new DomainException("evidence.person.unknown", $"The {Describe(role)} must be a user of the agency.");
        var person = new EvidencePerson(user.UserId, EvidenceItemRules.Shorten(user.DisplayName.Trim()), null);
        if (role == EvidenceNamedRole.History)
            return person;

        if (!user.IsActive)
            throw new DomainException("evidence.person.inactive", $"The {Describe(role)} must be an active user of the agency.");
        if (userId == actorId)
            throw new DomainException("evidence.person.self", $"The {Describe(role)} is a second person, not you.");
        bool IsInRole(string r) => user.Roles.Contains(r, StringComparer.Ordinal);
        var canAct = roles.IsGranted(agencyId, userId, Permissions.EvidenceIntake, IsInRole)
                     && roles.ScopeOf(agencyId, userId, Permissions.EvidenceRead, IsInRole) == PermissionScope.Agency
                     && (role != EvidenceNamedRole.Custodian || roles.IsGranted(agencyId, userId, Permissions.EvidenceCustody, IsInRole));
        if (!canAct)
            throw new DomainException("evidence.person.cannot-act",
                $"{person.Name} cannot {Act(role)}: their roles do not give them what that needs in the evidence module.");
        return person;
    }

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
