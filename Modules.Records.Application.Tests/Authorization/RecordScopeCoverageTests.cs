using System.Reflection;
using System.Runtime.CompilerServices;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Tests.Authorization;

/// <summary>
/// Architecture guard for roadmap 1.3, PR 5, third part: a permission a role may hold at a scope narrower than agency is
/// enforced on every request that needs it. Each such request names the records it acts on (<see cref="ITargetsRecords"/>,
/// checked by <c>RecordScopeBehavior</c>), makes a new one (<see cref="CreatesRecordAttribute"/>), or says how its handler
/// applies the scope (<see cref="ScopeCheckedInHandlerAttribute"/>). The reads of incidents, arrests, citations and cases,
/// and the restricted-access permissions, reach through the visibility rule instead (first and second parts).
/// </summary>
public sealed class RecordScopeCoverageTests
{
    public static TheoryData<Type> ScopedRequests()
    {
        var data = new TheoryData<Type>();
        foreach (var type in Scoped())
            data.Add(type);
        return data;
    }

    [Fact]
    public void Scoped_requests_are_discovered()
    {
        // Guards the discovery below against silently matching nothing after a refactor.
        Assert.True(Scoped().Count() > 150);
    }

    [Theory]
    [MemberData(nameof(ScopedRequests))]
    public void Every_request_whose_permission_takes_a_narrower_scope_enforces_it(Type request)
    {
        var targets = typeof(ITargetsRecords).IsAssignableFrom(request);
        var creates = request.GetCustomAttribute<CreatesRecordAttribute>() is not null;
        var inHandler = request.GetCustomAttribute<ScopeCheckedInHandlerAttribute>();

        Assert.True(targets || creates || inHandler is not null,
            $"{request.FullName} needs {CommandAuthorizationCoverageTests.PermissionOf(request)}, which a role may hold at a narrower " +
            "scope than agency, but names no record it acts on. Implement ITargetsRecords, or mark it [CreatesRecord] or " +
            "[ScopeCheckedInHandler(\"why\")].");
        if (inHandler is not null)
        {
            Assert.False(string.IsNullOrWhiteSpace(inHandler.Why), $"{request.FullName}: say how the handler applies the scope.");
            Assert.False(targets, $"{request.FullName} names its records and says its handler checks them: one is enough.");
        }
    }

    [Theory]
    [MemberData(nameof(ScopedRequests))]
    public void A_request_that_names_its_records_names_at_least_one(Type request)
    {
        // A new record linked to existing ones names those it links, which may be none.
        if (!typeof(ITargetsRecords).IsAssignableFrom(request) || request.GetCustomAttribute<CreatesRecordAttribute>() is not null)
            return;

        // Built with every member empty, as a request no caller filled: the list itself must be there, and name something.
        var instance = (ITargetsRecords)RuntimeHelpers.GetUninitializedObject(request);
        var targets = instance.Targets.ToList();

        Assert.NotEmpty(targets);
        Assert.All(targets, t => Assert.True(Enum.IsDefined(t.Kind)));
    }

    [Fact]
    public void Every_scopable_permission_takes_a_narrower_scope_or_says_why_it_is_held_agency_wide()
    {
        foreach (var permission in Permissions.All.Where(PermissionScopes.IsScopable))
        {
            var narrower = PermissionScopes.TakesNarrowerScope(permission);
            var wholeOnly = PermissionScopes.AgencyWideOnly.ContainsKey(permission);
            Assert.True(narrower != wholeOnly, $"{permission}: either a narrower scope or a reason it is held agency-wide only.");
        }
        Assert.All(PermissionScopes.AgencyWideOnly.Keys, p => Assert.True(PermissionScopes.IsScopable(p)));
    }

    [Fact]
    public void Nothing_outside_the_agencys_own_records_takes_a_narrower_scope()
    {
        foreach (var permission in Permissions.All.Where(p => !PermissionScopes.IsScopable(p)))
            Assert.Equal([PermissionScope.Agency], PermissionScopes.AllowedFor(permission));
    }

    /// <summary>Every request whose permission a role may hold narrower than agency, other than those the visibility rule applies.</summary>
    private static IEnumerable<Type> Scoped() =>
        CommandAuthorizationCoverageTests.RequestTypes()
            .Where(t => CommandAuthorizationCoverageTests.PermissionOf(t) is { } permission
                        && PermissionScopes.TakesNarrowerScope(permission)
                        && !PermissionScopes.AppliedByVisibility.Contains(permission));
}
