using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Roles;

/// <summary>
/// The days a role is given for, or somebody must hold what they give for (roadmap 1.3R PR 5b, R13): the agency's own days, for
/// good when <paramref name="To"/> is null.
/// </summary>
public readonly record struct RoleDays(DateOnly From, DateOnly? To)
{
    /// <summary>From today on, for good: a standing role given, a permission put into a role.</summary>
    public static Func<Guid, RoleDays> ForGood(IUserOrganization organization) => agencyId => new(organization.TodayIn(agencyId), null);

    /// <summary>Today alone: what somebody must hold to act on another's account now.</summary>
    public static Func<Guid, RoleDays> Today(IUserOrganization organization) => agencyId =>
    {
        var today = organization.TodayIn(agencyId);
        return new(today, today);
    };
}
