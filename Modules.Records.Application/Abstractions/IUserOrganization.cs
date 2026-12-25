using Modules.Records.Domain.FieldContacts;

namespace Modules.Records.Application.Abstractions;

/// <summary>
/// A user's place in one agency's structure on one agency-local date (roadmap 1.3). "Subtree" sets hold each unit and
/// every unit beneath it. All are empty for a user with no assignment on that date.
/// </summary>
/// <param name="PrimaryUnitId">The unit of the user's primary assignment, which new records are stamped with.</param>
/// <param name="Units">Units the user is assigned to, as member or supervisor, primary or temporary.</param>
/// <param name="SupervisedUnits">Units the user supervises.</param>
/// <param name="UnitSubtree">What unit scope covers: the user's units and everything beneath them.</param>
/// <param name="SupervisedSubtree">The supervised units and everything beneath them: a reviewer's queue (1.1).</param>
/// <param name="UnitsAndAncestors">The user's units and every unit above them: what a module limited to units checks.</param>
/// <param name="DivisionSubtree">
/// What division scope covers: for each of the user's units, its nearest division (itself or an ancestor of kind
/// Division, else its top-level ancestor), and everything beneath it.
/// </param>
public sealed record UserOrganization(
    Guid AgencyId,
    Guid UserId,
    DateOnly On,
    Guid? PrimaryUnitId,
    IReadOnlySet<Guid> Units,
    IReadOnlySet<Guid> SupervisedUnits,
    IReadOnlySet<Guid> UnitSubtree,
    IReadOnlySet<Guid> SupervisedSubtree,
    IReadOnlySet<Guid> DivisionSubtree,
    IReadOnlySet<Guid> UnitsAndAncestors)
{
    private static readonly IReadOnlySet<Guid> None = new HashSet<Guid>();

    /// <summary>A user with no assignment.</summary>
    public static UserOrganization Unassigned(Guid agencyId, Guid userId, DateOnly on)
        => new(agencyId, userId, on, null, None, None, None, None, None, None);
}

/// <summary>
/// Resolves <see cref="UserOrganization"/> (roadmap 1.3). Cached per agency: the agency's units and assignments are read
/// once and shared by every user until a unit or assignment command drops them (<see cref="Invalidate"/>), with a
/// short backstop for changes made by another process, and keyed by the agency-local date so an assignment that starts
/// or ends at midnight takes effect without a change.
/// </summary>
public interface IUserOrganization
{
    /// <summary>The user's place in the agency today, in the agency's time zone.</summary>
    UserOrganization For(Guid agencyId, Guid userId);

    /// <summary>The user's place in the agency on <paramref name="on"/>.</summary>
    UserOrganization For(Guid agencyId, Guid userId, DateOnly on);

    /// <summary>Today in the agency's time zone.</summary>
    DateOnly TodayIn(Guid agencyId);

    /// <summary>
    /// True when the agency's <c>OrganizationScope</c> setting is <c>Units</c>, so unit and division scope reach only as far
    /// as the user's units (roadmap 1.3, D8); false at its default, <c>AgencyWide</c>, when they reach as far as agency
    /// scope. Cached with the structure, and dropped when the setting changes. The default answers false, the setting's
    /// default.
    /// </summary>
    bool ScopesByUnit(Guid agencyId) => false;

    /// <summary>
    /// True when the agency's <c>NondisclosureAccess</c> setting is <c>PermissionOnly</c>, so a record under an order of
    /// nondisclosure is for holders of <c>restricted.nondisclosure</c> alone (roadmap 1.20; 3.3 D15); false at its default,
    /// <c>AllReaders</c>. Cached with the structure, and dropped when the setting changes. An implementation that does not
    /// answer closes such a record rather than opening it.
    /// </summary>
    bool NondisclosureByPermissionOnly(Guid agencyId) => true;

    /// <summary>
    /// How long the agency keeps its field contacts, and in which time zone it counts the days (roadmap 1.17, D19). Cached with the
    /// structure, and dropped when a period changes. Null where it is not known: an implementation that does not answer has contacts
    /// past their period rather than kept past it.
    /// </summary>
    FieldContactRetention? FieldContactRetention(Guid agencyId) => null;

    /// <summary>
    /// When the agency's field contacts pass their period, now: worked out on each call, never kept, so a contact expires with its day.
    /// </summary>
    FieldContactCutoffs FieldContactCutoffs(Guid agencyId) => Domain.FieldContacts.FieldContactCutoffs.Unknown;

    /// <summary>Forgets the cached structure of <paramref name="agencyId"/>, after a unit or assignment changed.</summary>
    void Invalidate(Guid agencyId);
}
