using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.ValueObjects;

namespace Modules.Records.Domain.Tests.Entities;

/// <summary>
/// Post-MVP item 1: an incident's officers of record. One reporting officer, an agency user, who can be replaced but not
/// removed once named; up to twenty assisting officers, agency users or officers of another agency typed in; each user once;
/// a kept officer keeps the name and badge they were named with.
/// </summary>
public sealed class IncidentOfficersTests
{
    private static readonly Guid Oscar = Guid.NewGuid();
    private static readonly Guid Olga = Guid.NewGuid();
    private static readonly Guid Owen = Guid.NewGuid();
    private static readonly Guid Clerk = Guid.NewGuid();
    private static readonly DateTime Now = new(2026, 12, 1, 15, 0, 0, DateTimeKind.Utc);

    private static readonly Dictionary<Guid, OfficerIdentity> People = new()
    {
        [Oscar] = new("Oscar Officer", "1234"),
        [Olga] = new("Olga Officer", null),
        [Owen] = new("Owen Officer", "B-77"),
    };

    private readonly Incident _incident = NewIncident();

    private static Incident NewIncident()
    {
        var incident = new IncidentFactory().Create(new CreateIncidentRequest
        {
            JurisdictionId = Guid.NewGuid(),
            AgencyId = Guid.NewGuid(),
            Details = new IncidentDetails { IncidentNum = "26-000001", LocalNum = "", Description = "Burglary", CFSNum = "" },
        });
        incident.ClearDomainEvents();
        return incident;
    }

    private static OfficerChoice Reporting(Guid userId) => new(OfficerOfRecordRoles.Reporting, userId);
    private static OfficerChoice Assisting(Guid userId) => new(OfficerOfRecordRoles.Assisting, userId);
    private static OfficerChoice Outside(string name, string agency, string? badge = null) =>
        new(OfficerOfRecordRoles.Assisting, null, name, agency, badge);

    private OfficerChanges Apply(IReadOnlyCollection<OfficerOfRecord> current, params OfficerChoice[] desired) =>
        IncidentOfficers.Apply(_incident, current, desired, People, Clerk, Now);

    private List<OfficerOfRecord> Named(params OfficerChoice[] desired) => [.. Apply([], desired).Added];

    [Fact]
    public void Naming_officers_copies_each_users_name_and_badge_and_keeps_their_order()
    {
        var changes = Apply([], Reporting(Oscar), Assisting(Owen), Outside("  Tom   Trooper ", "Texas DPS", "t-5"), Assisting(Olga));

        Assert.Empty(changes.Removed);
        Assert.Collection(changes.Added,
            o => Assert.Equal((OfficerOfRecordRoles.Reporting, Oscar, "Oscar Officer", "1234", (string?)null, 0), (o.Role, o.UserId, o.Name, o.BadgeNumber, o.OtherAgency, o.Position)),
            o => Assert.Equal((OfficerOfRecordRoles.Assisting, (Guid?)Owen, "Owen Officer", "B-77", 0), (o.Role, o.UserId, o.Name, o.BadgeNumber, o.Position)),
            o => Assert.Equal((OfficerOfRecordRoles.Assisting, (Guid?)null, "Tom Trooper", "T-5", "Texas DPS", 1), (o.Role, o.UserId, o.Name, o.BadgeNumber, o.OtherAgency, o.Position)),
            o => Assert.Equal((OfficerOfRecordRoles.Assisting, (Guid?)Olga, (string?)null, 2), (o.Role, o.UserId, o.BadgeNumber, o.Position)));
        Assert.All(changes.Added, o =>
        {
            Assert.Equal((RestrictableRecordTypes.Incident, _incident.Id, _incident.AgencyId), (o.OwnerType, o.OwnerId, o.AgencyId));
            Assert.Equal((Clerk, Now), (o.NamedByUserId, o.NamedAtUtc));
        });
        Assert.Equal("reporting officer Oscar Officer (#1234) named; assisting officer Owen Officer (#B-77) named; "
                     + "assisting officer Tom Trooper (#T-5), Texas DPS named; assisting officer Olga Officer named", changes.Description);
    }

    [Fact]
    public void Saving_the_same_officers_changes_nothing_and_a_kept_officer_keeps_how_they_were_named()
    {
        var current = Named(Reporting(Oscar), Outside("Tom Trooper", "Texas DPS", "T-5"));
        var renamed = new Dictionary<Guid, OfficerIdentity> { [Oscar] = new("Oscar Renamed", "9999") };

        var changes = IncidentOfficers.Apply(_incident, current,
            [Reporting(Oscar), Outside("tom trooper", "TEXAS DPS", "t-5")], renamed, Clerk, Now);

        Assert.False(changes.Any);
        Assert.Empty(changes.Added);
        Assert.Empty(changes.Removed);
        Assert.Equal(("Oscar Officer", "1234"), (current[0].Name, current[0].BadgeNumber));
    }

    [Fact]
    public void Replacing_the_reporting_officer_takes_the_old_one_off_and_says_both()
    {
        var current = Named(Reporting(Oscar), Assisting(Owen));

        var changes = Apply(current, Reporting(Olga), Assisting(Owen));

        var added = Assert.Single(changes.Added);
        Assert.Equal((OfficerOfRecordRoles.Reporting, (Guid?)Olga), (added.Role, added.UserId));
        Assert.Equal(Oscar, Assert.Single(changes.Removed).UserId);
        Assert.Equal("reporting officer Olga Officer named; reporting officer Oscar Officer (#1234) taken off", changes.Description);
    }

    [Fact]
    public void Taking_an_assisting_officer_off_moves_the_next_one_up()
    {
        var current = Named(Reporting(Oscar), Assisting(Owen), Assisting(Olga));

        var changes = Apply(current, Reporting(Oscar), Assisting(Olga));

        Assert.Empty(changes.Added);
        Assert.Equal(Owen, Assert.Single(changes.Removed).UserId);
        Assert.Equal(0, current.Single(o => o.UserId == Olga).Position);
        Assert.Equal("assisting officer Owen Officer (#B-77) taken off", changes.Description);
    }

    [Fact]
    public void The_same_assisting_officers_in_a_new_order_is_a_change_the_audit_names()
    {
        var current = Named(Reporting(Oscar), Assisting(Owen), Outside("Tom Trooper", "Texas DPS"));

        var changes = Apply(current, Reporting(Oscar), Outside("Tom Trooper", "Texas DPS"), Assisting(Owen));

        Assert.Empty(changes.Added);
        Assert.Empty(changes.Removed);
        Assert.True(changes.Any);
        Assert.Equal("assisting officers put in a new order", changes.Description);
        Assert.Equal(1, current.Single(o => o.UserId == Owen).Position);
        // Taking one off moves the next up, which is no new order.
        Assert.Equal("assisting officer Owen Officer (#B-77) taken off", Apply(current, Reporting(Oscar), Outside("Tom Trooper", "Texas DPS")).Description);
    }

    [Fact]
    public void An_officer_of_another_agency_is_named_once_however_the_name_is_typed()
    {
        var refused = Assert.Throws<DomainException>(() =>
            Apply([], Reporting(Oscar), Outside("Tom Trooper", "Texas DPS", "t-5"), Outside(" tom  TROOPER ", "texas dps", "T-5")));
        Assert.Equal("officers.repeated", refused.Code);

        // Two officers of the same name from different agencies, or with different badges, are two people.
        Assert.Equal(3, Apply([], Reporting(Oscar), Outside("Tom Trooper", "Texas DPS", "T-5"), Outside("Tom Trooper", "Texas DPS", "T-6")).Added.Count);
    }

    [Fact]
    public void A_list_too_long_is_refused_before_anyone_is_looked_up()
    {
        var desired = Enumerable.Range(0, 500).Select(_ => Assisting(Guid.NewGuid())).ToList();

        Assert.Equal("officers.assisting.max", Assert.Throws<DomainException>(() => IncidentOfficers.Validated(desired)).Code);
        Assert.Equal("officers.role", Assert.Throws<DomainException>(() => IncidentOfficers.Validated([new("Arresting", Guid.NewGuid())])).Code);
    }

    [Fact]
    public void An_assisting_officer_made_the_reporting_officer_is_a_new_naming()
    {
        var current = Named(Reporting(Oscar), Assisting(Owen));

        var changes = Apply(current, Reporting(Owen));

        Assert.Equal((OfficerOfRecordRoles.Reporting, (Guid?)Owen), (Assert.Single(changes.Added).Role, changes.Added[0].UserId));
        Assert.Equal(2, changes.Removed.Count);
    }

    [Fact]
    public void A_report_with_a_reporting_officer_keeps_one()
    {
        var current = Named(Reporting(Oscar));

        var refused = Assert.Throws<DomainException>(() => Apply(current, Assisting(Olga)));

        Assert.Equal("officers.reporting.required", refused.Code);
        Assert.Contains("Oscar Officer", refused.Message);
    }

    [Fact]
    public void A_report_with_no_officers_yet_may_name_assisting_officers_only()
    {
        // A report from before officers of record has none; naming its helpers first is allowed.
        var changes = Apply([], Assisting(Olga));

        Assert.Equal(OfficerOfRecordRoles.Assisting, Assert.Single(changes.Added).Role);
    }

    [Theory]
    [InlineData("officers.reporting.one")]
    [InlineData("officers.reporting.user")]
    [InlineData("officers.repeated")]
    [InlineData("officers.user.typed")]
    [InlineData("officers.role")]
    [InlineData("officers.user.unknown")]
    public void What_the_rules_refuse(string code)
    {
        OfficerChoice[] desired = code switch
        {
            "officers.reporting.one" => [Reporting(Oscar), Reporting(Olga)],
            "officers.reporting.user" => [new(OfficerOfRecordRoles.Reporting, null, "Tom Trooper", "Texas DPS")],
            "officers.repeated" => [Reporting(Oscar), Assisting(Oscar)],
            "officers.user.typed" => [new(OfficerOfRecordRoles.Reporting, Oscar, "Someone Else")],
            "officers.role" => [new("Arresting", Oscar)],
            _ => [Reporting(Guid.NewGuid())],
        };

        Assert.Equal(code, Assert.Throws<DomainException>(() => Apply([], desired)).Code);
    }

    [Fact]
    public void At_most_twenty_assisting_officers()
    {
        var helpers = Enumerable.Range(1, OfficerOfRecord.MaxAssisting + 1).Select(i => Outside($"Helper {i}", "Sheriff's office")).ToArray();

        Assert.Equal("officers.assisting.max", Assert.Throws<DomainException>(() => Apply([], [Reporting(Oscar), .. helpers])).Code);
        Assert.Equal(OfficerOfRecord.MaxAssisting + 1, Apply([], [Reporting(Oscar), .. helpers[..^1]]).Added.Count);
    }

    [Theory]
    [InlineData("", "Texas DPS", "officers.name")]
    [InlineData("Tom Trooper", "", "officers.other-agency")]
    [InlineData("Tom\u0007Trooper", "Texas DPS", "officers.text")]
    public void An_officer_of_another_agency_needs_a_name_and_an_agency_in_plain_text(string name, string agency, string code)
    {
        Assert.Equal(code, Assert.Throws<DomainException>(() => Apply([], Reporting(Oscar), Outside(name, agency))).Code);
    }

    [Fact]
    public void Noting_the_change_on_the_incident_raises_one_event_with_the_wording()
    {
        _incident.NoteOfficersChanged("assisting officer Olga Officer named");

        var raised = Assert.IsType<OfficersOfRecordChangedDomainEvent>(Assert.Single(_incident.DomainEvents));
        Assert.Equal((RestrictableRecordTypes.Incident, _incident.Id, _incident.AgencyId, "assisting officer Olga Officer named"),
            (raised.RecordType, raised.RecordId, raised.AgencyId, raised.ChangeNotes));
    }
}
