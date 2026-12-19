using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;

namespace Modules.Records.Domain.Tests.Entities;

/// <summary>
/// Post-MVP item 1, PR 2: an arrest's officers of record. One arresting officer, an agency user, replaced but never taken off
/// once named; at most one transporting officer, an agency user or an officer of another agency, who may be the arresting
/// officer; up to twenty assisting officers, none of them also arresting or transporting. The incident's rules stay as
/// they were (IncidentOfficersTests).
/// </summary>
public sealed class ArrestOfficersTests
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

    private readonly Arrest _arrest = NewArrest();
    private OfficerOwner Owner => OfficerOwner.Of(_arrest);

    private static Arrest NewArrest()
    {
        var arrest = new ArrestFactory().Create(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            new DateTime(2026, 11, 20, 14, 30, 0, DateTimeKind.Unspecified), "AR-2026-000001");
        arrest.ClearDomainEvents();
        return arrest;
    }

    private static OfficerChoice Arresting(Guid userId) => new(OfficerOfRecordRoles.Arresting, userId);
    private static OfficerChoice Transporting(Guid userId) => new(OfficerOfRecordRoles.Transporting, userId);
    private static OfficerChoice Assisting(Guid userId) => new(OfficerOfRecordRoles.Assisting, userId);
    private static OfficerChoice Outside(string role, string name, string agency, string? badge = null) => new(role, null, name, agency, badge);

    private OfficerChanges Apply(IReadOnlyCollection<OfficerOfRecord> current, params OfficerChoice[] desired) =>
        RecordOfficers.Apply(Owner, current, desired, People, Clerk, Now);

    private string RefusalCode(params OfficerChoice[] desired) =>
        Assert.Throws<DomainException>(() => Apply([], desired)).Code;

    [Fact]
    public void Naming_the_officers_puts_each_in_its_part_on_the_arrest_and_says_so_in_their_order()
    {
        var changes = Apply([],
            Assisting(Owen), Outside(OfficerOfRecordRoles.Transporting, " Tom  Trooper", "Texas DPS", "t-5"), Arresting(Oscar));

        Assert.Empty(changes.Removed);
        Assert.All(changes.Added, o =>
        {
            Assert.Equal((RestrictableRecordTypes.Arrest, _arrest.Id, _arrest.AgencyId, _arrest.JurisdictionId),
                (o.OwnerType, o.OwnerId, o.AgencyId, o.JurisdictionId));
            Assert.Equal((Clerk, Now, 0), (o.NamedByUserId, o.NamedAtUtc, o.Position));
        });
        Assert.Equal(
            [(OfficerOfRecordRoles.Assisting, (Guid?)Owen, "Owen Officer"), (OfficerOfRecordRoles.Transporting, null, "Tom Trooper"), (OfficerOfRecordRoles.Arresting, Oscar, "Oscar Officer")],
            changes.Added.Select(o => (o.Role, o.UserId, o.Name)));
        Assert.Equal("arresting officer Oscar Officer (#1234) named; transporting officer Tom Trooper (#T-5), Texas DPS named; "
                     + "assisting officer Owen Officer (#B-77) named", changes.Description);
    }

    [Fact]
    public void The_arresting_officer_may_also_drive_but_an_assisting_officer_is_named_in_no_other_part()
    {
        Assert.Equal(2, Apply([], Arresting(Oscar), Transporting(Oscar)).Added.Count);

        Assert.Equal("officers.repeated", RefusalCode(Arresting(Oscar), Assisting(Oscar)));
        Assert.Equal("officers.repeated", RefusalCode(Arresting(Oscar), Transporting(Olga), Assisting(Olga)));
        Assert.Equal("officers.repeated", RefusalCode(Arresting(Oscar),
            Outside(OfficerOfRecordRoles.Transporting, "Tom Trooper", "Texas DPS"), Outside(OfficerOfRecordRoles.Assisting, "TOM trooper", "texas dps")));
        var refusal = Assert.Throws<DomainException>(() => Apply([], Arresting(Oscar), Assisting(Olga), Assisting(Olga)));
        Assert.Equal("Each officer is named once in each part of an arrest, and an assisting officer is not also its arresting or transporting officer.",
            refusal.Message);
    }

    [Fact]
    public void An_arrest_has_one_arresting_officer_from_the_agency_and_one_transporting_officer()
    {
        Assert.Equal("officers.arresting.one", RefusalCode(Arresting(Oscar), Arresting(Olga)));
        Assert.Equal("officers.arresting.user", RefusalCode(Outside(OfficerOfRecordRoles.Arresting, "Tom Trooper", "Texas DPS")));
        Assert.Equal("officers.transporting.one", RefusalCode(Arresting(Oscar), Transporting(Olga), Transporting(Owen)));
        Assert.Equal("officers.other-agency", RefusalCode(Arresting(Oscar), Outside(OfficerOfRecordRoles.Transporting, "Tom Trooper", " ")));
    }

    [Fact]
    public void A_reports_roles_are_not_an_arrests_and_an_arrests_are_not_a_reports()
    {
        var refusal = Assert.Throws<DomainException>(() => Apply([], new OfficerChoice(OfficerOfRecordRoles.Reporting, Oscar)));
        Assert.Equal(("officers.role", "An arrest's officer is its arresting officer, its transporting officer or an assisting officer."),
            (refusal.Code, refusal.Message));
        Assert.Equal("officers.role", Assert.Throws<DomainException>(() => IncidentOfficers.Validated([Arresting(Oscar)])).Code);
        Assert.Equal("officers.role", Assert.Throws<DomainException>(() => IncidentOfficers.Validated([Transporting(Oscar)])).Code);
        // A role is read whatever its case, as the API takes it.
        Assert.Equal(OfficerOfRecordRoles.Transporting,
            Assert.Single(RecordOfficers.Validated(RestrictableRecordTypes.Arrest, [new OfficerChoice(" transporting ", Olga)])).Role);
    }

    [Fact]
    public void The_arresting_officer_is_replaced_never_taken_off_while_the_driver_may_go()
    {
        var current = Apply([], Arresting(Oscar), Transporting(Olga)).Added;

        var refusal = Assert.Throws<DomainException>(() => Apply(current, Transporting(Olga)));
        Assert.Equal(("officers.arresting.required", "An arrest keeps its arresting officer: choose who replaces Oscar Officer instead."),
            (refusal.Code, refusal.Message));

        var replaced = Apply(current, Arresting(Owen), Transporting(Olga));
        Assert.Equal(Oscar, Assert.Single(replaced.Removed).UserId);
        Assert.Equal("arresting officer Owen Officer (#B-77) named; arresting officer Oscar Officer (#1234) taken off", replaced.Description);

        var driverGone = Apply(current, Arresting(Oscar));
        Assert.Empty(driverGone.Added);
        Assert.Equal(Olga, Assert.Single(driverGone.Removed).UserId);
        // An arrest no one named (one made before officers of record) may be saved without one.
        Assert.False(Apply([], Transporting(Olga)).Added.Any(o => o.Role == OfficerOfRecordRoles.Arresting));
    }

    [Fact]
    public void An_officer_moved_from_driving_to_assisting_is_taken_off_one_part_and_named_in_the_other()
    {
        var current = Apply([], Arresting(Oscar), Transporting(Olga)).Added;

        var moved = Apply(current, Arresting(Oscar), Assisting(Olga));

        Assert.Equal(OfficerOfRecordRoles.Transporting, Assert.Single(moved.Removed).Role);
        Assert.Equal(OfficerOfRecordRoles.Assisting, Assert.Single(moved.Added).Role);
    }

    [Fact]
    public void Noting_the_change_on_the_arrest_raises_one_event_for_the_arrest_with_the_wording()
    {
        _arrest.NoteOfficersChanged("transporting officer Olga Officer named");

        var raised = Assert.IsType<OfficersOfRecordChangedDomainEvent>(Assert.Single(_arrest.DomainEvents));
        Assert.Equal((RestrictableRecordTypes.Arrest, _arrest.Id, _arrest.AgencyId, "transporting officer Olga Officer named"),
            (raised.RecordType, raised.RecordId, raised.AgencyId, raised.ChangeNotes));
    }
}
