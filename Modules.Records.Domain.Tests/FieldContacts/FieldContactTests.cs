using System.Text.Json;
using Authority.Records.Testing;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.FieldContacts;

namespace Modules.Records.Domain.Tests.FieldContacts;

/// <summary>
/// The field contact aggregate (roadmap 1.17, PR 2): what a draft must have, its people, vehicles and actions, deleting and
/// restoring, its unit, and what its events leave out.
/// </summary>
public sealed class FieldContactTests
{
    private static readonly Guid Jurisdiction = Guid.NewGuid();
    private static readonly Guid Agency = Guid.NewGuid();
    private static readonly Guid User = Guid.NewGuid();
    private static readonly Guid Reason = Guid.NewGuid();
    private static readonly Guid Place = Guid.NewGuid();
    private static readonly TimeSpan LockTimeout = TimeSpan.FromMinutes(10);
    private static readonly TimeZoneInfo Central = TimeZoneInfo.FindSystemTimeZoneById("America/Chicago");

    /// <summary>22:30 on 14 July 2026 in Texas, on daylight time.</summary>
    private static readonly AgencyLocalTime ContactedAt = AgencyLocalTime.FromLocal(new DateTime(2026, 7, 14, 22, 30, 0), Central);

    private static Name Person(DateTime? dateOfBirth = null, string type = NameTypes.Person) =>
        new(Jurisdiction, Agency, type, "Sample", type == NameTypes.Person ? "Jordan" : null, null,
            null, null, dateOfBirth, "D1234567", null, 70, 180, null, null, null, "Austin", null, null, "123-45-6789", false, null);

    private static ReportPersonSnapshot Copy(Name name) => ReportPersonSnapshot.Of(name, "100 Main St, Austin", User);

    private static FieldContactPersonInput Identified(Name name, FieldContactPersonRole role = FieldContactPersonRole.Contacted) =>
        new() { Role = role, NameId = name.Id, Snapshot = Copy(name) };

    private static FieldContactPersonInput Unidentified(string? description = "Tall, green jacket") =>
        new() { Role = FieldContactPersonRole.Contacted, DescriptionAtTime = description };

    private static Vehicle Accord()
    {
        var vehicle = new Vehicle(Jurisdiction, Agency, new VehicleDetails
        {
            VinState = VehicleVinStates.Known, Vin = "1HGCM82633A004352", ModelYear = 2003, MakeCode = "HOND", Model = "Accord",
            StyleCode = "4D", PrimaryColorCode = "SIL",
        }, DateTime.UtcNow.Date);
        vehicle.RecordPlate(new VehiclePlateDetails { Number = "ABC1234", StateCode = "TX", ExpiryYear = 2027, PlateTypeCode = "PC" },
            new UserModificationContext(User), Agency, new DateTime(2026, 7, 14));
        return vehicle;
    }

    private static FieldContactDetails Details() => new()
    {
        Kind = FieldContactKind.Consensual,
        ReasonId = Reason,
        ContactedAt = ContactedAt,
        LocationId = Place,
        Persons = [Unidentified()],
    };

    private static FieldContact Create(FieldContactDetails? details = null) =>
        new FieldContactFactory().Create(Jurisdiction, Agency, details ?? Details(), User);

    private static void Refused(FieldContactDetails details, string message)
    {
        var refused = Assert.Throws<DomainException>(() => Create(details));
        Assert.Equal("field-contact.invalid", refused.Code);
        Assert.Equal(message, refused.Message);
    }

    // ---- The draft ----

    [Fact]
    public void Create_keeps_what_was_entered_as_a_draft_with_the_time_as_the_agency_read_it()
    {
        var name = Person(new DateTime(1990, 5, 20));
        var vehicle = Accord();
        var plate = vehicle.Plates.Single();
        var frisk = Guid.NewGuid();
        var released = Guid.NewGuid();

        var contact = Create(Details() with
        {
            Kind = FieldContactKind.Detention,
            EndedAtUtc = ContactedAt.Utc.AddMinutes(12),
            LocationDetail = "  behind the store ",
            LegalBasis = " Matched the description broadcast at 22:10 ",
            Narrative = "Spoke for ten minutes.",
            Persons =
            [
                Identified(name, FieldContactPersonRole.Driver) with { VehicleNumber = 1, DescriptionAtTime = "Red cap" },
                Unidentified() with { Role = FieldContactPersonRole.Passenger, VehicleNumber = 1, EstimatedAgeLow = 20, EstimatedAgeHigh = 30 },
            ],
            Vehicles = [new() { VehicleId = vehicle.Id, Snapshot = ReportVehicleSnapshot.Of(vehicle, plate, User) }],
            Actions = [new(frisk, " Bulge at the waistband "), new(released)],
        });

        Assert.Equal((Jurisdiction, Agency, FieldContactKind.Detention, FieldContactStatus.Draft, Reason, Place),
            (contact.JurisdictionId, contact.AgencyId, contact.Kind, contact.ContactStatus, contact.ReasonId!.Value, contact.LocationId!.Value));
        Assert.Equal(new DateTime(2026, 7, 15, 3, 30, 0, DateTimeKind.Utc), contact.ContactedAtUtc);
        Assert.Equal(((short)-300, "America/Chicago"), (contact.ContactedAtOffsetMinutes, contact.TimeZoneId));
        Assert.Equal(contact.ContactedAtUtc.AddMinutes(12), contact.EndedAtUtc);
        Assert.Equal(("behind the store", "Matched the description broadcast at 22:10", "Spoke for ten minutes."),
            (contact.LocationDetail, contact.LegalBasis, contact.Narrative));
        Assert.Null(contact.SubmittedAtUtc);
        Assert.Null(contact.ReviewedAtUtc);
        Assert.Empty(contact.Links);

        var line = Assert.Single(contact.Vehicles);
        Assert.Equal((1, vehicle.Id, "ABC1234", "TX"), (line.Sequence, line.VehicleId!.Value, line.PlateNumber, line.PlateStateCode));
        Assert.Equal("Accord", line.Snapshot!.Model);

        Assert.Equal([1, 2], contact.Persons.Select(p => p.Sequence));
        Assert.All(contact.Persons, p => Assert.Equal((contact.Id, line.Id), (p.FieldContactId, p.InVehicleLineId!.Value)));
        Assert.Equal((name.Id, FieldContactPersonRole.Driver, "Sample", "Red cap"),
            (contact.Persons[0].NameId!.Value, contact.Persons[0].Role, contact.Persons[0].Snapshot!.LastOrBusinessName, contact.Persons[0].DescriptionAtTime));
        Assert.Equal((null, null, 20, 30),
            (contact.Persons[1].NameId, contact.Persons[1].Snapshot, contact.Persons[1].EstimatedAgeLow, contact.Persons[1].EstimatedAgeHigh));

        Assert.Equal([(1, frisk, "Bulge at the waistband"), (2, released, null)],
            contact.Actions.Select(a => (a.Sequence, a.ActionId, a.Basis)));
    }

    [Fact]
    public void Every_kind_needs_a_reason_except_a_motor_vehicle_stop()
    {
        foreach (var kind in Enum.GetValues<FieldContactKind>().Where(k => k != FieldContactKind.MotorVehicleStop))
            Refused(Details() with { Kind = kind, ReasonId = null }, "The reason for the contact is required.");

        Assert.Null(Create(Details() with { Kind = FieldContactKind.MotorVehicleStop, ReasonId = null }).ReasonId);
        Assert.Equal(Reason, Create(Details() with { Kind = FieldContactKind.MotorVehicleStop }).ReasonId);
        Refused(Details() with { Kind = FieldContactKind.MotorVehicleStop, ReasonId = Guid.Empty }, "The reason is not one of the agency's choices.");
        Refused(Details() with { Kind = default }, "Choose the kind of contact.");
    }

    [Fact]
    public void A_contact_needs_a_place_a_time_and_a_person_or_a_vehicle()
    {
        Refused(Details() with { LocationId = Guid.Empty }, "The place of the contact is required.");
        Refused(Details() with { ContactedAt = default }, "The date and time of the contact are required.");
        Refused(Details() with { Persons = [] }, "A contact needs at least one person or vehicle.");

        var vehicleOnly = Create(Details() with { Persons = [], Vehicles = [new() { Description = "Dark pickup, no plate" }] });
        Assert.Empty(vehicleOnly.Persons);
        Assert.Single(vehicleOnly.Vehicles);
    }

    [Fact]
    public void A_contact_is_not_in_the_future_and_does_not_end_before_it_began()
    {
        // A day ahead and a day back: the clock the aggregate reads is the machine's.
        var tomorrow = AgencyLocalTime.FromUtc(DateTime.UtcNow.AddDays(1), Central);
        Refused(Details() with { ContactedAt = tomorrow }, "The contact cannot be in the future.");
        Refused(Details() with { EndedAtUtc = DateTime.UtcNow.AddDays(1) }, "The end of the contact cannot be in the future.");
        Refused(Details() with { EndedAtUtc = ContactedAt.Utc.AddSeconds(-1) }, "The contact cannot end before it began.");

        Assert.Equal(ContactedAt.Utc, Create(Details() with { EndedAtUtc = ContactedAt.Utc }).EndedAtUtc);
        // A device a minute fast is not refused.
        Create(Details() with { ContactedAt = AgencyLocalTime.FromUtc(DateTime.UtcNow.AddMinutes(1), Central) });
    }

    [Fact]
    public void Text_longer_than_its_column_is_refused_and_blank_text_is_none()
    {
        static string Long(int max) => new('x', max + 1);
        Refused(Details() with { LocationDetail = Long(FieldContact.LocationDetailMaxLength) }, "Where exactly is at most 200 characters.");
        Refused(Details() with { LegalBasis = Long(FieldContact.LegalBasisMaxLength) }, "The legal basis is at most 2000 characters.");
        Refused(Details() with { Narrative = Long(FieldContact.NarrativeMaxLength) }, "The narrative is at most 4000 characters.");
        Refused(Details() with { Persons = [Unidentified(Long(FieldContact.DescriptionMaxLength))] },
            "The description at the time is at most 2000 characters.");
        Refused(Details() with { Vehicles = [new() { Description = Long(FieldContact.DescriptionMaxLength) }] },
            "The vehicle's description is at most 2000 characters.");
        Refused(Details() with { Actions = [new(Guid.NewGuid(), Long(FieldContact.LegalBasisMaxLength))] },
            "The basis of an action is at most 2000 characters.");

        var contact = Create(Details() with { LocationDetail = " ", LegalBasis = "", Narrative = "\t" });
        Assert.Equal((null, null, null), (contact.LocationDetail, contact.LegalBasis, contact.Narrative));
    }

    // ---- People ----

    [Fact]
    public void A_person_is_identified_with_a_copy_of_their_record_or_is_described()
    {
        Refused(Details() with { Persons = [Unidentified(null)] }, "Describe a person who is not identified.");
        Refused(Details() with { Persons = [Unidentified("   ")] }, "Describe a person who is not identified.");
        Refused(Details() with { Persons = [new() { Role = FieldContactPersonRole.Contacted, NameId = Guid.NewGuid() }] },
            "A person with a name record is kept with a copy of it.");
        Refused(Details() with { Persons = [Unidentified() with { NameId = Guid.Empty }] }, "The person's name record is not known.");
        Refused(Details() with { Persons = [Unidentified() with { Role = default }] }, "Say what each person was to the contact.");
        Refused(Details() with { Persons = [Identified(Person(type: NameTypes.Business))] }, "A business cannot be a person on a contact.");
    }

    [Fact]
    public void A_copy_from_a_record_with_no_name_record_says_who_the_person_was()
    {
        // A stop recorded from a citation whose defendant has no name record (amendment A5).
        var person = Assert.Single(Create(Details() with { Persons = [Identified(Person()) with { NameId = null }] }).Persons);

        Assert.Null(person.NameId);
        Assert.NotNull(person.Snapshot);
    }

    [Fact]
    public void The_same_name_record_or_vehicle_or_action_is_given_once_and_unidentified_people_are_not_compared()
    {
        var name = Person();
        Refused(Details() with { Persons = [Identified(name), Identified(name, FieldContactPersonRole.Companion)] },
            "The same person is on the contact twice.");
        var vehicle = Accord();
        var copy = ReportVehicleSnapshot.Of(vehicle, null, User);
        Refused(Details() with { Vehicles = [new() { VehicleId = vehicle.Id, Snapshot = copy }, new() { VehicleId = vehicle.Id, Snapshot = copy }] },
            "The same vehicle is on the contact twice.");
        var action = Guid.NewGuid();
        Refused(Details() with { Actions = [new(action), new(action, "again")] }, "Each action may be given once.");
        Refused(Details() with { Actions = [new(Guid.Empty)] }, "An action is not one of the agency's choices.");

        Assert.Equal(2, Create(Details() with { Persons = [Unidentified(), Unidentified()] }).Persons.Count);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(-1)]
    public void A_person_can_only_be_in_a_vehicle_of_the_contact(int vehicleNumber)
        => Refused(
            Details() with
            {
                Persons = [Unidentified() with { VehicleNumber = vehicleNumber }],
                Vehicles = [new() { PlateNumber = "XYZ 987", PlateStateCode = "TX" }],
            },
            "A person is said to be in a vehicle that is not on the contact.");

    [Fact]
    public void An_estimated_age_is_for_a_person_whose_date_of_birth_is_not_known()
    {
        var known = Identified(Person(new DateTime(1990, 5, 20))) with { EstimatedAgeLow = 30 };
        Assert.Equal("report.person.age", Assert.Throws<DomainException>(() => Create(Details() with { Persons = [known] })).Code);
        Assert.Equal("report.person.age",
            Assert.Throws<DomainException>(() => Create(Details() with { Persons = [Unidentified() with { EstimatedAgeLow = 30, EstimatedAgeHigh = 20 }] })).Code);

        var person = Assert.Single(Create(Details() with { Persons = [Identified(Person()) with { EstimatedAgeHigh = 16 }] }).Persons);
        Assert.Equal((16, 16), (person.EstimatedAgeLow, person.EstimatedAgeHigh));
    }

    [Fact]
    public void A_contact_holds_so_many_people_vehicles_and_actions_and_no_more()
    {
        static List<T> Many<T>(int count, Func<T> one) => [.. Enumerable.Range(0, count).Select(_ => one())];
        FieldContactVehicleInput Described() => new() { Description = "Dark pickup" };
        FieldContactActionInput Action() => new(Guid.NewGuid());

        var full = Create(Details() with
        {
            Persons = Many(FieldContact.MaxPersons, () => Unidentified()),
            Vehicles = Many(FieldContact.MaxVehicles, Described),
            Actions = Many(FieldContact.MaxActions, Action),
        });
        Assert.Equal((50, 20, 20), (full.Persons.Count, full.Vehicles.Count, full.Actions.Count));

        Refused(Details() with { Persons = Many(FieldContact.MaxPersons + 1, () => Unidentified()) }, "A contact has at most 50 people.");
        Refused(Details() with { Vehicles = Many(FieldContact.MaxVehicles + 1, Described) }, "A contact has at most 20 vehicles.");
        Refused(Details() with { Actions = Many(FieldContact.MaxActions + 1, Action) }, "A contact has at most 20 actions.");
    }

    // ---- Vehicles ----

    [Fact]
    public void The_plate_seen_is_kept_as_letters_and_digits_and_stands_over_the_records()
    {
        var vehicle = Accord();
        var copy = ReportVehicleSnapshot.Of(vehicle, vehicle.Plates.Single(), User);
        var line = Assert.Single(Create(Details() with
        {
            Vehicles = [new() { VehicleId = vehicle.Id, Snapshot = copy, PlateNumber = "xyz-987", PlateStateCode = "ok" }],
        }).Vehicles);
        Assert.Equal(("XYZ987", "OK", "ABC1234"), (line.PlateNumber, line.PlateStateCode, line.Snapshot!.PlateNumber));

        var noState = Assert.Single(Create(Details() with { Vehicles = [new() { VehicleId = vehicle.Id, Snapshot = copy, PlateNumber = "xyz-987" }] }).Vehicles);
        Assert.Equal(("XYZ987", null), (noState.PlateNumber, noState.PlateStateCode));
    }

    [Fact]
    public void A_vehicle_has_a_record_with_its_copy_a_plate_or_a_description()
    {
        Refused(Details() with { Vehicles = [new()] }, "Give a vehicle's plate or describe it.");
        Refused(Details() with { Vehicles = [new() { PlateStateCode = "TX", Description = "Dark pickup" }] }, "Give the plate number with the plate's state.");
        Refused(Details() with { Vehicles = [new() { PlateNumber = "--" }] }, "A plate number must have at least one letter or digit.");
        Refused(Details() with { Vehicles = [new() { PlateNumber = new string('A', VehicleNumbers.PlateMaxLength + 1) }] },
            $"A plate number cannot have more than {VehicleNumbers.PlateMaxLength} letters and digits.");
        Refused(Details() with { Vehicles = [new() { VehicleId = Guid.NewGuid() }] }, "A vehicle with a record is kept with a copy of it, and no other is.");
        Refused(Details() with { Vehicles = [new() { Snapshot = ReportVehicleSnapshot.Of(Accord(), null, User) }] },
            "A vehicle with a record is kept with a copy of it, and no other is.");
        Refused(Details() with { Vehicles = [new() { VehicleId = Guid.Empty, Description = "Dark pickup" }] }, "The vehicle record is not known.");
    }

    // ---- Deleting, restoring and the unit ----

    [Fact]
    public void Deleting_needs_a_reason_records_who_and_when_and_restoring_clears_it()
    {
        var contact = Create();
        contact.ClearDomainEvents();
        Assert.Equal("field-contact.invalid", Assert.Throws<DomainException>(() => contact.SoftDelete(User, " ")).Code);
        Assert.Throws<DomainException>(() => contact.SoftDelete(User, new string('x', FieldContact.ReasonMaxLength + 1)));
        Assert.Throws<InvalidOperationException>(() => contact.SoftDelete(User));
        Assert.False(contact.IsDeleted);

        contact.SoftDelete(User, " Entered twice ");
        contact.SoftDelete(Guid.NewGuid(), "Again");

        Assert.True(contact.IsDeleted);
        Assert.Equal((User, "Entered twice"), (contact.DeletedBy!.Value, contact.DeleteReason));
        Assert.NotNull(contact.DeletedAtUtc);
        var deleted = Assert.IsType<FieldContactSoftDeletedDomainEvent>(Assert.Single(contact.DomainEvents));
        Assert.Equal((contact.Id, "Entered twice", User), (deleted.FieldContactId, deleted.DeleteReason, deleted.DeletedByUserId));

        contact.ClearDomainEvents();
        contact.Restore(User);
        contact.Restore(User);

        Assert.False(contact.IsDeleted);
        Assert.Equal((null, null, null), (contact.DeletedBy, contact.DeletedAtUtc, contact.DeleteReason));
        Assert.Equal(contact.Id, Assert.IsType<FieldContactRestoredDomainEvent>(Assert.Single(contact.DomainEvents)).FieldContactId);
    }

    [Fact]
    public void Moving_a_contact_to_another_unit_is_recorded_and_refused_when_deleted_or_open_elsewhere()
    {
        var contact = Create();
        var patrol = Guid.NewGuid();
        var traffic = Guid.NewGuid();
        ((IUnitOwned)contact).StampOwningUnit(patrol);
        ((IUnitOwned)contact).StampOwningUnit(Guid.NewGuid());
        Assert.Equal(patrol, contact.OwningUnitId);
        contact.ClearDomainEvents();
        var user = new UserModificationContext(User);

        contact.ChangeOwningUnit(patrol, "Patrol", user, LockTimeout);
        Assert.Empty(contact.DomainEvents);
        contact.ChangeOwningUnit(traffic, "Traffic", user, LockTimeout, "Patrol");
        var moved = Assert.IsType<RecordOwningUnitChangedDomainEvent>(Assert.Single(contact.DomainEvents));
        Assert.Equal((contact.Id, FieldContact.RecordType, (Guid?)patrol, traffic, "Traffic"),
            (moved.RecordId, moved.RecordType, moved.PreviousUnitId, moved.UnitId, moved.UnitName));

        contact.AcquireLock(new UserModificationContext(Guid.NewGuid()), LockTimeout);
        Assert.Equal("record.locked", Assert.Throws<DomainException>(() => contact.ChangeOwningUnit(patrol, "Patrol", user, LockTimeout)).Code);

        var deleted = Create();
        deleted.SoftDelete(User, "Entered twice");
        Assert.Equal("record.deleted", Assert.Throws<DomainException>(() => deleted.ChangeOwningUnit(patrol, "Patrol", user, LockTimeout)).Code);
        Assert.Equal(traffic, contact.OwningUnitId);
    }

    // ---- What the events leave out (D20a) ----

    [Fact]
    public void The_created_event_names_nobody_and_quotes_nothing()
    {
        var name = Person(new DateTime(1990, 5, 20));
        var vehicle = Accord();
        var contact = Create(Details() with
        {
            Kind = FieldContactKind.Detention,
            LocationDetail = "behind the store",
            LegalBasis = "Matched the description",
            Narrative = "Spoke for ten minutes",
            Persons = [Identified(name) with { DescriptionAtTime = "Red cap" }],
            Vehicles = [new() { VehicleId = vehicle.Id, Snapshot = ReportVehicleSnapshot.Of(vehicle, vehicle.Plates.Single(), User) }],
            Actions = [new(Guid.NewGuid(), "Bulge at the waistband")],
        });

        var created = Assert.IsType<FieldContactCreatedDomainEvent>(Assert.Single(contact.DomainEvents));
        Assert.Equal((contact.Id, Agency, FieldContactKind.Detention, (Guid?)Reason, User),
            (created.FieldContactId, created.AgencyId, created.Kind, created.ReasonId, created.ChangedByUserId));

        // The people, the vehicles and the place are not on it by id either: a disposal could not take them back out.
        var json = JsonSerializer.Serialize(created);
        Assert.All(new[] { name.Id, vehicle.Id, Place }, id => Assert.DoesNotContain(id.ToString(), json));
        IdentifierLeakAssert.NotInJson(json,
            [.. IdentifierLeakAssert.SsnFragments("123-45-6789"), "D1234567", "ABC1234", "Sample", "Jordan", "Red cap", "store", "Matched", "Spoke", "waistband"]);
    }

    // ---- Officers of record (A6: as an incident's) ----

    [Fact]
    public void A_contact_has_one_reporting_officer_of_the_agency_and_any_who_assisted_and_no_other_part()
    {
        Guid oscar = Guid.NewGuid(), olga = Guid.NewGuid();
        var people = new Dictionary<Guid, OfficerIdentity> { [oscar] = new("Oscar Officer", "1234"), [olga] = new("Olga Officer", null) };
        var owner = OfficerOwner.Of(Create());
        Assert.Equal((RestrictableRecordTypes.FieldContact, Jurisdiction, Agency), (owner.Type, owner.JurisdictionId, owner.AgencyId));
        Assert.Equal([OfficerOfRecordRoles.Reporting, OfficerOfRecordRoles.Assisting], OfficerOfRecordRoles.For(RestrictableRecordTypes.FieldContact));
        OfficerChanges Apply(params OfficerChoice[] desired) => RecordOfficers.Apply(owner, [], desired, people, User, DateTime.UtcNow);
        DomainException Refuse(params OfficerChoice[] desired) => Assert.Throws<DomainException>(() => Apply(desired));

        var named = Apply(new(OfficerOfRecordRoles.Reporting, oscar), new(OfficerOfRecordRoles.Assisting, olga));
        Assert.Equal([(OfficerOfRecordRoles.Reporting, oscar), (OfficerOfRecordRoles.Assisting, olga)],
            named.Added.Select(o => (o.Role, o.UserId!.Value)));

        Refuse(new OfficerChoice(OfficerOfRecordRoles.Arresting, oscar));
        Assert.StartsWith("A field contact", Refuse(new(OfficerOfRecordRoles.Reporting, oscar), new(OfficerOfRecordRoles.Reporting, olga)).Message);
        Refuse(new OfficerChoice(OfficerOfRecordRoles.Reporting, null, "Tom Trooper", "Texas DPS"));
        Assert.Contains("a field contact", Refuse(new(OfficerOfRecordRoles.Reporting, oscar), new(OfficerOfRecordRoles.Assisting, oscar)).Message);
    }

    // ---- The person role picklist ----

    [Fact]
    public void The_four_person_roles_are_the_picklists_seeded_items_and_cannot_be_switched_off()
    {
        Assert.Equal(Enum.GetNames<FieldContactPersonRole>(), PicklistDefaults.For(PicklistTypes.FieldContactPersonRole).Select(d => d.Value));
        foreach (var (value, label) in PicklistDefaults.For(PicklistTypes.FieldContactPersonRole))
        {
            var item = new PicklistItem(Jurisdiction, Agency, PicklistTypes.FieldContactPersonRole, value, label, 0, isSystemDefault: true);
            Assert.True(item.CannotBeSwitchedOff);
            Assert.Contains("a field contact's rules read", Assert.Throws<DomainException>(item.Deactivate).Message);
            item.UpdateLabel("Our label");
            Assert.True(item.IsActive);
        }

        var added = new PicklistItem(Jurisdiction, Agency, PicklistTypes.FieldContactPersonRole, "Witness", "Witness", 4);
        Assert.False(added.CannotBeSwitchedOff);
        // The other two lists are the agency's to shape.
        Assert.False(PicklistItem.IsAlwaysOn(PicklistTypes.FieldContactReason, "Other"));
        Assert.False(PicklistItem.IsAlwaysOn(PicklistTypes.FieldContactAction, FieldContactActions.Frisk));
    }

    [Fact]
    public void Each_action_a_rule_names_is_a_default_of_the_action_list()
        => Assert.All(new[] { FieldContactActions.Frisk, FieldContactActions.SearchPerson, FieldContactActions.SearchVehicle },
            action => Assert.Contains(PicklistDefaults.For(PicklistTypes.FieldContactAction), d => d.Value == action));
}
