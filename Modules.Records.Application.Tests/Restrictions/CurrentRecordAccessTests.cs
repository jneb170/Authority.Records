using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Tests.Restrictions;

/// <summary>
/// Roadmap 1.3, PR 4c: a unit on a record's access list covers its members and the units beneath it, so the units that
/// let a user see a listed record are their own and every unit above them (<c>UnitsAndAncestors</c>), never the units
/// beneath theirs (<c>UnitSubtree</c>), which would let a division's member see what was listed for one squad of it.
/// </summary>
public sealed class CurrentRecordAccessTests
{
    private static readonly Guid Agency = Guid.NewGuid();
    private static readonly Guid User = Guid.NewGuid();
    private static readonly Guid Own = Guid.NewGuid();
    private static readonly Guid Above = Guid.NewGuid();
    private static readonly Guid Beneath = Guid.NewGuid();

    [Fact]
    public void The_units_covering_a_user_are_their_own_and_those_above_not_those_beneath()
    {
        var services = new ServiceCollection()
            .AddSingleton<ICurrentUserContext>(new Reader())
            .AddSingleton<ITenantProvider>(new Tenant())
            .AddSingleton<IUserOrganization>(new Organization())
            .BuildServiceProvider();

        var access = new CurrentRecordAccess(services).Current;

        Assert.Equal(new HashSet<Guid> { Own, Above }, access.CoveringUnitIds.ToHashSet());
    }

    private sealed class Organization : IUserOrganization
    {
        public UserOrganization For(Guid agencyId, Guid userId) => For(agencyId, userId, TodayIn(agencyId));

        public UserOrganization For(Guid agencyId, Guid userId, DateOnly on) => new(
            agencyId, userId, on, Own,
            Units: new HashSet<Guid> { Own },
            SupervisedUnits: new HashSet<Guid>(),
            UnitSubtree: new HashSet<Guid> { Own, Beneath },
            SupervisedSubtree: new HashSet<Guid>(),
            DivisionSubtree: new HashSet<Guid> { Above, Own, Beneath },
            UnitsAndAncestors: new HashSet<Guid> { Own, Above });

        public DateOnly TodayIn(Guid agencyId) => new(2026, 12, 5);

        public void Invalidate(Guid agencyId) { }
    }

    private sealed class Reader : ICurrentUserContext
    {
        public bool IsInRole(string roleName) => false;
        public bool HasPermission(string permission) => permission == Permissions.IncidentRead;
        public bool IsDemoUser => false;
    }

    private sealed class Tenant : ITenantProvider
    {
        public Guid GetJurisdictionId() => Guid.NewGuid();
        public Guid GetAgencyId() => Agency;
        public Guid GetUserId() => User;
        public void SetJurisdictionId(Guid jurisdictionId) => throw new NotSupportedException();
    }
}
