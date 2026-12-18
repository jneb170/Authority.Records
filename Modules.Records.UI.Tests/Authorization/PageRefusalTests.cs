using Modules.Records.Application.Abstractions;
using Modules.Records.UI.Authorization;
using Modules.Records.UI.Endpoints;
using Modules.Records.UI.Helpers;

namespace Modules.Records.UI.Tests.Authorization;

/// <summary>
/// Roadmap 1.3: what a signed-in user refused a page is told. A page of a module the agency switched off (or of one
/// that depends on a switched-off module) says the module is switched off, never that their role lacks access; a page
/// of a record type their role cannot read at all reads as not found; anything else keeps the role message.
/// </summary>
public sealed class PageRefusalTests
{
    private static readonly HashSet<string> Supervisor = [.. RolePermissions.For(RoleNames.Supervisor)];

    /// <summary>The agency's own switches; a module it depends on being off disables it too, as IAgencyModules does.</summary>
    private static PageRefusal Decide(IEnumerable<string?> policies, ISet<string> holds, params string[] switchedOff)
    {
        bool SwitchedOn(string key) => !switchedOff.Contains(key);
        bool Enabled(string key) => SwitchedOn(key) && ModuleCatalog.DependenciesOf(key).All(SwitchedOn);
        // A module that is off takes its permissions from everyone, as IAgencyRolePermissions does.
        bool Holds(string permission) => holds.Contains(permission)
            && (ModuleCatalog.ForPermission(permission) is not { } module || Enabled(module.Key));
        return PageRefusal.Decide(policies, Holds, Enabled, SwitchedOn);
    }

    /// <summary>The policies a removed page's address keeps (<see cref="ClassicRedirects"/>).</summary>
    private static IReadOnlyList<string> Redirect(string route) => ClassicRedirects.Rows.Single(r => r.Route == route).Policies;

    [Theory]
    [InlineData(typeof(Pages.Arrests.ArrestDetails), ModuleCatalog.Arrests)]
    public void A_page_of_a_switched_off_module_says_so(Type page, string module)
    {
        var refusal = Decide(PageRefusal.PoliciesOf(page), Supervisor, module);

        Assert.Equal(PageRefusalKind.ModuleSwitchedOff, refusal.Kind);
        Assert.Equal(module, refusal.Module!.Key);
        Assert.Equal(module, refusal.SwitchedOff!.Key);
    }

    /// <summary>The removed pages' addresses keep their policies (classic retirement A1, A2, B17, B4 and B6), so they are refused alike.</summary>
    [Theory]
    [InlineData("/cases", ModuleCatalog.Cases)]
    [InlineData("/incidents/{IncidentRecordNumber:long}/case", ModuleCatalog.Cases)]
    [InlineData("/citations", ModuleCatalog.Citations)]
    [InlineData("/citations/create", ModuleCatalog.Citations)]
    [InlineData("/incidents/{IncidentRecordNumber:long}/citations/create", ModuleCatalog.Citations)]
    [InlineData("/arrests", ModuleCatalog.Arrests)]
    [InlineData("/arrests/create", ModuleCatalog.Arrests)]
    [InlineData("/incidents/{IncidentRecordNumber:long}/arrests/create", ModuleCatalog.Arrests)]
    [InlineData("/incidents", ModuleCatalog.Incidents)]
    [InlineData("/incidents/create", ModuleCatalog.Incidents)]
    [InlineData("/incidents/{IncidentRecordNumber:long}", ModuleCatalog.Incidents)]
    [InlineData("/citations/{CitationRecordNumber:long}", ModuleCatalog.Citations)]
    [InlineData("/incidents/{IncidentRecordNumber:long}/citations/{CitationRecordNumber:long}", ModuleCatalog.Citations)]
    [InlineData("/citations/{CitationRecordNumber:long}/texas-print", ModuleCatalog.Citations)]
    public void A_classic_address_of_a_switched_off_module_says_so(string route, string module)
    {
        var refusal = Decide(Redirect(route), Supervisor, module);

        Assert.Equal(PageRefusalKind.ModuleSwitchedOff, refusal.Kind);
        Assert.Equal(module, refusal.Module!.Key);
    }

    [Fact]
    public void The_classic_case_page_address_says_cases_is_off_and_names_incidents_when_incidents_are_switched_off() =>
        AssertCasesOffForIncidents(Redirect("/incidents/{IncidentRecordNumber:long}/case"));

    [Fact]
    public void The_classic_case_list_address_says_cases_is_off_and_names_incidents_when_incidents_are_switched_off() =>
        AssertCasesOffForIncidents(Redirect("/cases"));

    private static void AssertCasesOffForIncidents(IEnumerable<string?> policies)
    {
        var refusal = Decide(policies, Supervisor, ModuleCatalog.Incidents);

        Assert.Equal(PageRefusalKind.ModuleSwitchedOff, refusal.Kind);
        Assert.Equal(ModuleCatalog.Cases, refusal.Module!.Key);
        Assert.Equal(ModuleCatalog.Incidents, refusal.SwitchedOff!.Key);
        var text = new ModuleSwitchedOffText(refusal.Module, refusal.SwitchedOff);
        Assert.Equal("Cases is switched off for this agency", text.Title);
        Assert.Contains("Incidents", text.Message);
    }

    [Fact]
    public void The_switched_off_text_names_the_module_and_never_the_role()
    {
        var citations = ModuleCatalog.Find(ModuleCatalog.Citations)!;
        var text = new ModuleSwitchedOffText(citations, citations);

        Assert.Equal("Citations is switched off for this agency", text.Title);
        Assert.DoesNotContain("role", text.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(typeof(Pages.Arrests.ArrestDetails), Permissions.ArrestRead)]
    public void A_page_of_a_record_type_the_role_cannot_read_is_not_found(Type page, string read)
    {
        var refusal = Decide(PageRefusal.PoliciesOf(page), Supervisor.Where(p => p != read).ToHashSet());

        Assert.Equal(PageRefusalKind.NotFound, refusal.Kind);
    }

    [Theory]
    [InlineData("/citations", Permissions.CitationRead)]
    [InlineData("/arrests", Permissions.ArrestRead)]
    [InlineData("/incidents", Permissions.IncidentRead)]
    [InlineData("/cases", Permissions.CaseRead)]
    [InlineData("/incidents/{IncidentRecordNumber:long}/case", Permissions.CaseRead)]
    [InlineData("/incidents/{IncidentRecordNumber:long}", Permissions.IncidentRead)]
    [InlineData("/citations/{CitationRecordNumber:long}", Permissions.CitationRead)]
    [InlineData("/incidents/{IncidentRecordNumber:long}/citations/{CitationRecordNumber:long}", Permissions.CitationRead)]
    [InlineData("/citations/{CitationRecordNumber:long}/texas-print", Permissions.CitationRead)]
    public void A_classic_address_of_a_record_type_the_role_cannot_read_is_not_found(string route, string read)
    {
        Assert.Equal(PageRefusalKind.NotFound, Decide(Redirect(route), Supervisor.Where(p => p != read).ToHashSet()).Kind);
    }

    [Fact]
    public void A_role_that_reads_the_record_type_but_may_not_write_it_keeps_the_role_message()
    {
        var reader = new HashSet<string>([Permissions.CitationRead]);

        Assert.Equal(PageRefusalKind.Role, Decide(Redirect("/citations/create"), reader).Kind);
    }

    [Fact]
    public void A_role_with_no_permission_in_the_module_finds_its_create_page_not_found()
    {
        Assert.Equal(PageRefusalKind.NotFound, Decide(Redirect("/citations/create"), new HashSet<string>()).Kind);
    }

    [Fact]
    public void A_page_of_a_core_module_keeps_the_role_message()
    {
        // Core modules cannot be switched off: whatever an agency switched off, the cause is the role. The name print page's
        // policies (name.read and records.print) are its address's since classic retirement B10.
        foreach (var policies in new[] { PageRefusal.PoliciesOf(typeof(Pages.Admin.Roles)), Redirect("/names/{NameRecordNumber:long}/print") })
            Assert.Equal(PageRefusalKind.Role,
                Decide(policies, new HashSet<string>(), ModuleCatalog.Incidents, ModuleCatalog.Citations).Kind);
    }

    [Fact]
    public void A_policy_the_user_meets_is_not_the_cause()
    {
        // Name print needs name.read and records.print; the user holds name.read only.
        var refusal = Decide(Redirect("/names/{NameRecordNumber:long}/print"), new HashSet<string>([Permissions.NameRead]));

        Assert.Equal(PageRefusalKind.Role, refusal.Kind);
    }

    [Fact]
    public void A_policy_of_several_permissions_is_switched_off_only_when_every_module_it_names_is()
    {
        var anyOf = PermissionPolicyProvider.AnyOf(Permissions.ArrestRead, Permissions.CitationRead);

        Assert.Equal(PageRefusalKind.ModuleSwitchedOff,
            Decide([anyOf], Supervisor, ModuleCatalog.Arrests, ModuleCatalog.Citations).Kind);
        // One of them is on: the user's role is what refuses them.
        Assert.NotEqual(PageRefusalKind.ModuleSwitchedOff,
            Decide([anyOf], Supervisor.Where(p => p != Permissions.CitationRead).ToHashSet(), ModuleCatalog.Arrests).Kind);
    }

    [Fact]
    public void The_classic_case_page_address_is_not_found_for_a_role_that_reads_cases_but_not_incidents() =>
        AssertNotFoundWithoutIncidents([.. Redirect("/incidents/{IncidentRecordNumber:long}/case")]);

    [Fact]
    public void The_classic_case_list_address_is_not_found_for_a_role_that_reads_cases_but_not_incidents() =>
        AssertNotFoundWithoutIncidents([.. Redirect("/cases")]);

    private static void AssertNotFoundWithoutIncidents(IReadOnlyList<string?> policies)
    {
        // A case shows its incident, so the server reads it only with both (RecordAccess.CanReadCases): the removed case
        // page's and case list's addresses (classic retirement A2 and B17) ask both too, and a role an agency left without incident.read
        // finds it not found, not an empty list or "Case not found" (access review, roadmap 1.3).
        Assert.Contains(Permissions.IncidentRead, policies);

        var refusal = Decide(policies, Supervisor.Where(p => p != Permissions.IncidentRead).ToHashSet());

        Assert.Equal(PageRefusalKind.NotFound, refusal.Kind);
    }

    [Fact]
    public void A_page_guarded_by_a_module_and_one_it_depends_on_names_the_dependant_whatever_the_policy_order()
    {
        // Attribute order is not guaranteed by reflection: cases (which needs incidents) is named either way.
        foreach (var policies in new[] { new[] { Permissions.CaseRead, Permissions.IncidentRead }, [Permissions.IncidentRead, Permissions.CaseRead] })
        {
            var refusal = Decide(policies, Supervisor, ModuleCatalog.Incidents);

            Assert.Equal(PageRefusalKind.ModuleSwitchedOff, refusal.Kind);
            Assert.Equal((ModuleCatalog.Cases, ModuleCatalog.Incidents), (refusal.Module!.Key, refusal.SwitchedOff!.Key));
        }
    }

    [Fact]
    public void The_record_pages_name_their_read_permission_as_their_policy()
    {
        // Pinned so the refusal above has something to decide from: without the policy the page rendered its heading
        // and filters, then "You don't have permission to do this." from the request guard (QA, roadmap 1.3).
        Assert.Contains(Permissions.IncidentRead, Redirect("/incidents"));
        Assert.Contains(Permissions.IncidentRead, Redirect("/incidents/{IncidentRecordNumber:long}/relationships"));
        Assert.Contains(Permissions.ArrestRead, Redirect("/arrests/{ArrestRecordNumber:long}/relationships"));
        Assert.Contains(Permissions.CitationRead, Redirect("/citations"));
        Assert.Contains(Permissions.CitationRead, Redirect("/citations/{CitationRecordNumber:long}"));
        Assert.Contains(Permissions.CitationRead, Redirect("/citations/{CitationRecordNumber:long}/relationships"));
    }
}
