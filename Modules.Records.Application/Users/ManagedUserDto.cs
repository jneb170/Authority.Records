using Modules.Records.Application.Abstractions.Audit;

namespace Modules.Records.Application.Users;

/// <summary>
/// A user account as user administration shows it (classic B1a): the Users page's row and form. <see cref="AgencyIds"/> are
/// the agencies the user is a member of besides <see cref="PrimaryAgencyId"/>, their home agency. No password, key or
/// recovery code is ever part of it.
/// </summary>
public sealed record ManagedUserDto(
    Guid Id,
    string Email,
    string FirstName,
    string LastName,
    string FullName,
    bool IsActive,
    Guid PrimaryAgencyId,
    IReadOnlyList<string> Roles,
    IReadOnlyList<Guid> AgencyIds,
    bool IsLockedOut,
    bool MfaEnabled) : IAuditSubject
{
    public AuditSubject GetAuditSubject() => AuditSubject.ById(AuditSubjects.User, Id);
}

/// <summary>
/// What the user form offers (classic B1a): every role a user can be given (all but Super; one the administrator does not
/// hold is refused at save, D37), and the jurisdiction's agencies, those the administrator may grant marked
/// <see cref="UserAgencyOptionDto.CanGrant"/> (their own agencies, #118). The others are listed so a user's home agency
/// outside them can be named. <paramref name="CustodianNotice"/> is what stops while nobody in the active agency holds the Custodian
/// of records role and it holds a sealed record (3.3, B2); null otherwise. <paramref name="AgencyRoles"/> are the active roles of the active
/// agency, its own included and under its own names, which are given there for dates (roadmap 1.3R, R11).
/// </summary>
public sealed record UserAdministrationOptionsDto(
    IReadOnlyList<UserRoleOptionDto> Roles, IReadOnlyList<UserAgencyOptionDto> Agencies, string? CustodianNotice,
    IReadOnlyList<UserRoleOptionDto> AgencyRoles);

/// <summary>A role's name, as a user's <c>roles</c> carry it, and its name for people.</summary>
public sealed record UserRoleOptionDto(string Name, string DisplayName);

/// <summary>An agency of the jurisdiction; <paramref name="CanGrant"/> when the administrator may make a user a member of it.</summary>
public sealed record UserAgencyOptionDto(Guid Id, string Name, string Code, bool IsActive, bool CanGrant);
