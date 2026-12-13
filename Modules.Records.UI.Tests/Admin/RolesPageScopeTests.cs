using Bunit;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Roles.Commands.ResetAgencyRole;
using Modules.Records.Application.Roles.Commands.SetAgencyRoleGrants;
using Modules.Records.Application.Roles.Commands.SetAgencyRolePermissions;
using Modules.Records.Application.Roles.Queries.GetAgencyRoles;
using Modules.Records.UI.Services;

namespace Modules.Records.UI.Tests.Admin;

/// <summary>
/// The Blazor Roles page and scopes (roadmap 1.3, PR 5): it cannot choose a scope, so a save keeps each scope the role holds,
/// and "Use the Default" puts every one back to agency, whether the editor saves the default as it is or changes it first.
/// </summary>
public sealed class RolesPageScopeTests : IDisposable
{
    private const string Role = "Officer";
    private const long Version = 3;

    private readonly BunitContext _context = new();
    private readonly FakeSender _sender = new();

    public RolesPageScopeTests()
    {
        _context.Services.AddSingleton<ISender>(_sender);
        _context.Services.AddSingleton<IActiveAgencyContext>(new OneAgency());
    }

    public void Dispose() => _context.Dispose();

    [Fact]
    public void A_save_keeps_each_scope_and_shows_it()
    {
        var page = _context.Render<Modules.Records.UI.Pages.Admin.Roles>();
        page.WaitForAssertion(() => Assert.Contains("Own records", page.Markup));

        page.Find("#perm-incident-write").Change(false);
        Click(page, "Save Changes");

        var sent = Assert.IsType<SetAgencyRolePermissionsCommand>(Assert.Single(_sender.Changes));
        Assert.Equal([Permissions.IncidentRead], sent.Permissions);
        Assert.Equal(Version, sent.ExpectedVersion);
    }

    [Fact]
    public void Use_the_Default_saved_as_it_is_resets_the_role()
    {
        var page = _context.Render<Modules.Records.UI.Pages.Admin.Roles>();
        page.WaitForAssertion(() => Assert.Contains("Own records", page.Markup));

        Click(page, "Use the Default");
        Click(page, "Save Changes");

        var sent = Assert.IsType<ResetAgencyRoleCommand>(Assert.Single(_sender.Changes));
        Assert.Equal((Role, Version), (sent.RoleName, sent.ExpectedVersion));
    }

    [Fact]
    public void Use_the_Default_then_a_change_holds_each_chosen_permission_at_its_default_scope()
    {
        // The default role set (roadmap 1.3 PR 6): the Officer's default holds incident.write at own scope, so ticking it
        // back after "Use the Default" does not widen it; a permission the default does not hold is agency-wide.
        var page = _context.Render<Modules.Records.UI.Pages.Admin.Roles>();
        page.WaitForAssertion(() => Assert.Contains("Own records", page.Markup));

        Click(page, "Use the Default");
        page.Find("#perm-name-read").Change(true);
        Click(page, "Save Changes");

        var sent = Assert.IsType<SetAgencyRoleGrantsCommand>(Assert.Single(_sender.Changes));
        Assert.Equal(
            [new RoleGrantInput(Permissions.IncidentRead, "agency"), new RoleGrantInput(Permissions.IncidentWrite, "own"),
             new RoleGrantInput(Permissions.NameRead, "agency")],
            sent.Grants.OrderBy(g => g.Permission, StringComparer.Ordinal));
    }

    [Fact]
    public void Use_the_Default_then_a_change_holds_every_chosen_permission_agency_wide_where_the_default_does()
    {
        var page = _context.Render<Modules.Records.UI.Pages.Admin.Roles>();
        page.WaitForAssertion(() => Assert.Contains("Own records", page.Markup));

        Click(page, "Use the Default");
        page.Find("#perm-incident-write").Change(false);
        Click(page, "Save Changes");

        var sent = Assert.IsType<SetAgencyRoleGrantsCommand>(Assert.Single(_sender.Changes));
        Assert.Equal([new RoleGrantInput(Permissions.IncidentRead, "agency")], sent.Grants);
        Assert.Equal((Role, Version), (sent.RoleName, sent.ExpectedVersion));
    }

    private static void Click(IRenderedComponent<Modules.Records.UI.Pages.Admin.Roles> page, string text)
        => page.FindAll("button").Single(b => b.TextContent.Contains(text, StringComparison.Ordinal)).Click();

    /// <summary>Answers the roles list with one role that reads incidents at own scope, and records every change sent.</summary>
    private sealed class FakeSender : ISender
    {
        public List<object> Changes { get; } = [];

        private static readonly AgencyRoleDto Officer = new(
            Role, "Patrol officers",
            Permissions: [Permissions.IncidentRead, Permissions.IncidentWrite],
            DefaultPermissions: [Permissions.IncidentRead, Permissions.IncidentWrite],
            LockedPermissions: [],
            IsCustomized: true,
            Version: Version,
            Grants: [new RoleGrantDto(Permissions.IncidentRead, "own"), new RoleGrantDto(Permissions.IncidentWrite, "agency")],
            DisplayName: "Patrol officer",
            Basis: null,
            Kind: "Default",
            BasedOn: null,
            IsRetired: false);

        public Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default)
        {
            if (request is GetAgencyRolesQuery)
                return Task.FromResult((TResponse)(object)new List<AgencyRoleDto> { Officer });
            Changes.Add(request);
            return Task.FromResult((TResponse)(object)(Version + 1));
        }

        public Task Send<TRequest>(TRequest request, CancellationToken cancellationToken = default) where TRequest : IRequest
            => throw new NotSupportedException();

        public Task<object?> Send(object request, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public IAsyncEnumerable<TResponse> CreateStream<TResponse>(IStreamRequest<TResponse> request, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public IAsyncEnumerable<object?> CreateStream(object request, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();
    }

    private sealed class OneAgency : IActiveAgencyContext
    {
        public event Action? Changed { add { } remove { } }
        public IReadOnlyList<ActiveAgencyOption> AvailableAgencies { get; } = [];
        public Guid ActiveAgencyId { get; } = Guid.NewGuid();
        public string? ActiveAgencyName => "Test PD";
        public bool HasLoaded => true;
        public bool HasAvailableAgencies => false;
        public bool HasSelectedAgency => true;
        public bool IsSelectionLocked => false;
        public Task EnsureLoadedAsync() => Task.CompletedTask;
        public Task<AgencySelectionResult> SetActiveAgencyAsync(Guid agencyId) => Task.FromResult(AgencySelectionResult.Unchanged);
        public Task<bool> MatchesSessionAsync() => Task.FromResult(true);
        public IDisposable AcquireSelectionLock() => new Nothing();

        private sealed class Nothing : IDisposable
        {
            public void Dispose() { }
        }
    }
}
