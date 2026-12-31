using System.Text.Json;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Application.Configurations.Setup;
using Modules.Records.Application.Roles;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Organization;

namespace Modules.Records.Application.Tests.Configurations;

/// <summary>
/// What setup accepts about a new agency's roles and units (roadmap 1.3R PR 9, R22): default roles renamed under the Roles page's rules
/// (R4) and retired, never Admin (R5), and units under the Units page's rules. Each refusal names the entry it is about.
/// </summary>
public sealed class SetupStructureRulesTests
{
    private static readonly SetUpAgencyCommand Plain = new("North Police", "NPD", "TX", "America/Chicago");

    private static (string Field, string Message)[] Refusals(SetUpAgencyCommand command) =>
        [.. new SetUpAgencyCommandValidator().Validate(command).Errors.Select(e => (e.PropertyName, e.ErrorMessage))];

    private static (string Field, string Message)[] RoleRefusals(params SetupRole[] roles) => Refusals(Plain with { Roles = roles });

    private static (string Field, string Message)[] UnitRefusals(params SetupUnit[] units) => Refusals(Plain with { Units = units });

    [Fact]
    public void Nothing_chosen_renamed_retired_and_listed_units_are_accepted()
    {
        Assert.Empty(Refusals(Plain));
        Assert.Empty(Refusals(Plain with { Roles = [], Units = [] }));
        Assert.Empty(RoleRefusals(
            new(RoleNames.Officer, "Deputy"), new(RoleNames.Admin, "Chief's office"), new(RoleNames.Dispatcher, Retire: true),
            new(RoleNames.Analyst, "  "), new(RoleNames.Supervisor, RoleNames.DisplayName(RoleNames.Supervisor))));
        Assert.Empty(UnitRefusals([.. AgencySetupStructure.DefaultUnits]));
        Assert.Empty(UnitRefusals(new("Patrol"), new("Night Patrol", " "), new("Traffic", "TRF")));
    }

    [Theory]
    [InlineData(RoleNames.Super)]
    [InlineData("officer")]
    [InlineData("Reserve")]
    [InlineData("custom-abcdefghij12")]
    [InlineData(null)]
    public void Only_a_default_role_can_be_named_so_setup_makes_none(string? key)
    {
        var (field, message) = Assert.Single(RoleRefusals(new(RoleNames.Officer, "Deputy"), new SetupRole(key!, "Reserve officer")));
        Assert.Equal("Roles[1].Role", field);
        Assert.Contains(key == RoleNames.Super ? "works across jurisdictions" : "not one of the default roles", message);
    }

    [Fact]
    public void Admin_is_never_retired_and_no_role_is_listed_twice_or_missing()
    {
        Assert.Equal(("Roles[0].Retire", "The Admin role can't be retired: someone in the agency must always be able to manage users and roles."),
            Assert.Single(RoleRefusals(new SetupRole(RoleNames.Admin, Retire: true))));
        Assert.Equal("Roles[1].Role", Assert.Single(RoleRefusals(new(RoleNames.Officer, "Deputy"), new(RoleNames.Officer, Retire: true))).Field);
        Assert.Equal("Roles[0].Role", Assert.Single(RoleRefusals([null!])).Field);
    }

    [Fact]
    public void A_list_longer_than_the_default_roles_gets_one_answer()
    {
        Assert.Empty(RoleRefusals([.. RoleNames.Agency.Select(role => new SetupRole(role))]));
        var (field, message) = Assert.Single(RoleRefusals([.. Enumerable.Repeat(new SetupRole("Reserve", Retire: true), RoleNames.Agency.Count + 1)]));
        Assert.Equal(("Roles", $"Setup names each of the {RoleNames.Agency.Count} default roles at most once."), (field, message));
    }

    [Fact]
    public void The_longest_setup_still_leaves_the_administrators_address_in_its_audit_row()
    {
        // Setup answers whether an address has an account, so a refusal must show which one was asked about.
        var command = Plain with
        {
            Name = new string('é', SetUpAgencyCommand.MaxNameLength),
            Administrator = new("Dana", "Rivera", "dana.rivera@example.gov", [.. RoleNames.Agency]),
            Roles = [.. RoleNames.Agency.Select((role, i) => new SetupRole(role, Longest(AgencyRole.DisplayNameMaxLength, i)))],
            Units = [.. Enumerable.Range(0, AgencySetupStructure.MaxUnits).Select(i =>
                new SetupUnit(Longest(OrgUnit.NameMaxLength, i), Longest(OrgUnit.CodeMaxLength, i)))],
        };
        Assert.Empty(Refusals(command));

        var criteria = JsonDocument.Parse(AuditCriteria.Serialize(command, new AddressTokenizer())).RootElement;

        Assert.Equal("token of dana.rivera@example.gov", criteria.GetProperty("Administrator").GetProperty("Email").GetString());
        Assert.Equal(AuditCriteria.Provided, criteria.GetProperty("Units").GetString());
        Assert.Equal(RoleNames.Agency, criteria.GetProperty("Roles").EnumerateArray().Select(role => role.GetProperty("Role").GetString()!));

        static string Longest(int length, int i) => $"{i:00}".PadRight(length, 'é');
    }

    private sealed class AddressTokenizer : IAuditIdentifierTokenizer
    {
        public string? Tokenize(AuditIdentifier identifier, string value) => $"token of {value}";
    }

    [Theory]
    [InlineData("A")]
    [InlineData("Super")]
    [InlineData("Admin")]
    [InlineData("None")]
    [InlineData("Deputy \"lead\"")]
    [InlineData("Deputy\u202Eylno")]
    public void A_name_the_Roles_page_refuses_is_refused_here_in_its_words(string name)
    {
        var (field, message) = Assert.Single(RoleRefusals(new SetupRole(RoleNames.Officer, name)));
        Assert.Equal("Roles[0].Name", field);
        Assert.Equal(AgencyRoleNames.NameRefusal(name, RoleNames.Officer, []), message);
    }

    [Fact]
    public void Two_roles_never_share_a_name_and_a_retired_one_keeps_its_own()
    {
        var (field, message) = Assert.Single(RoleRefusals(new(RoleNames.Officer, "Deputy"), new(RoleNames.Dispatcher, " DEPUTY ", Retire: true)));
        Assert.Equal("Roles[1].Name", field);
        Assert.Contains("Another role of the agency is called \"DEPUTY\"", message);
        // The code's name of another default role is that role's, even where this setup renames it (R4).
        Assert.Equal("Roles[1].Name", Assert.Single(RoleRefusals(
            new(RoleNames.Officer, "Deputy"), new(RoleNames.Supervisor, RoleNames.DisplayName(RoleNames.Officer)))).Field);
    }

    [Fact]
    public void A_unit_has_a_name_and_no_other_units_name_or_code()
    {
        Assert.Equal(["Units[0].Name", "Units[1].Name"], UnitRefusals(new(" "), null!).Select(r => r.Field));
        Assert.Equal(["Units[1].Name", "Units[2].Code"],
            UnitRefusals(new("Patrol", "PAT"), new("PATROL "), new("Traffic", "pat")).Select(r => r.Field));
        Assert.Equal(["Units[0].Name", "Units[0].Code"], UnitRefusals(new SetupUnit(
            new string('n', OrgUnit.NameMaxLength + 1), new string('c', OrgUnit.CodeMaxLength + 1))).Select(r => r.Field));
    }

    [Fact]
    public void Setup_adds_a_bounded_number_of_units()
    {
        SetupUnit[] Many(int count) => [.. Enumerable.Range(1, count).Select(n => new SetupUnit($"Unit {n}"))];
        Assert.Empty(UnitRefusals(Many(AgencySetupStructure.MaxUnits)));
        Assert.Equal("Units", Assert.Single(UnitRefusals(Many(AgencySetupStructure.MaxUnits + 1))).Field);
    }

    [Fact]
    public void The_first_administrator_is_not_given_a_role_the_setup_retires()
    {
        var command = Plain with
        {
            Roles = [new(RoleNames.Records, "Front desk", Retire: true), new(RoleNames.Officer, "Deputy")],
            Administrator = new("Dana", "Rivera", "dana.rivera@agency.example", [RoleNames.Admin, RoleNames.Records, RoleNames.Officer]),
        };
        var (field, message) = Assert.Single(Refusals(command));
        Assert.Equal("Administrator.Roles", field);
        Assert.Equal("This setup retires Front desk, so the first administrator can't be given that role.", message);
        Assert.Empty(Refusals(command with { Administrator = command.Administrator with { Roles = [RoleNames.Admin, RoleNames.Officer] } }));
        Assert.Empty(Refusals(command with { Administrator = command.Administrator with { Roles = null } }));
    }

    [Fact]
    public void What_the_request_can_say_of_a_role_is_its_name_and_that_it_is_retired()
    {
        // D37: setup is an exception that must not widen. A property for permissions, a scope or a role to copy would be one.
        Assert.Equal(["Name", "Retire", "Role"], typeof(SetupRole).GetProperties().Select(p => p.Name).Order());
        Assert.Equal(["Code", "Name"], typeof(SetupUnit).GetProperties().Select(p => p.Name).Order());
    }
}
