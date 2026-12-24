using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Tests.Roles;

/// <summary>
/// <see cref="IUserOrganization"/> for a test of roles given for dates without the agencies' settings: one today for every agency
/// unless a test gives one its own, which a test may move on, and nobody in any unit.
/// </summary>
public sealed class AgencyDays : IUserOrganization
{
    /// <summary>Today in an agency with none of its own in <see cref="In"/>.</summary>
    public DateOnly Today { get; set; } = new(2026, 12, 14);

    public Dictionary<Guid, DateOnly> In { get; } = [];

    public DateOnly TodayIn(Guid agencyId) => In.TryGetValue(agencyId, out var today) ? today : Today;

    public UserOrganization For(Guid agencyId, Guid userId) => For(agencyId, userId, TodayIn(agencyId));

    public UserOrganization For(Guid agencyId, Guid userId, DateOnly on) => UserOrganization.Unassigned(agencyId, userId, on);

    public void Invalidate(Guid agencyId) { }
}
