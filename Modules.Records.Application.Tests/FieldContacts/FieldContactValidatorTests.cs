using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.FieldContacts;
using Modules.Records.Application.FieldContacts.Commands;
using Modules.Records.Application.FieldContacts.Queries;
using Modules.Records.Application.Names.Matching;
using Modules.Records.Application.Search;
using Modules.Records.Application.Vehicles.Queries;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.FieldContacts;

namespace Modules.Records.Application.Tests.FieldContacts;

/// <summary>
/// What a field contact's requests refuse before any record is read (roadmap 1.17, PR 4a), and what they leave out of the
/// audit trail: nothing that was typed about a person is in a request's audit row, whether it was let through or refused.
/// </summary>
public sealed class FieldContactValidatorTests
{
    private static readonly DateTimeOffset At = new(2026, 7, 14, 22, 30, 0, TimeSpan.FromHours(-5));

    private static FieldContactEntry Entry() => new()
    {
        Kind = FieldContactKind.Consensual, ReasonId = Guid.NewGuid(), ContactedAt = At, LocationId = Guid.NewGuid(),
        Persons = [new() { Role = FieldContactPersonRole.Contacted, DescriptionAtTime = "Tall" }],
    };

    private static string Long(int max) => new('x', max + 1);

    /// <summary>The schedule item of a disposal is a code (D20): every holder of the permission is shown it, so nothing is told about a contact there.</summary>
    [Theory]
    [InlineData("PS4125-05a", true)]
    [InlineData("100.080.A (2)", true)]
    [InlineData("Section 4: item #12/b", true)]
    [InlineData("Field interviews", false)]
    [InlineData("Sam's contact, 14 July", false)]
    [InlineData("Item 4\nSam Young", false)]
    public void The_schedule_item_of_a_disposal_is_a_code(string item, bool taken)
    {
        var result = new ProposeFieldContactDisposalCommandValidator().Validate(new ProposeFieldContactDisposalCommand([Guid.NewGuid()], item, "Past its period"));
        Assert.Equal(taken, result.IsValid);
        Assert.All(result.Errors, e => Assert.Equal("ScheduleItem", e.PropertyName));
    }

    public static TheoryData<string, FieldContactEntry> Refused() => new()
    {
        { "Kind", Entry() with { Kind = default } },
        { "Kind", Entry() with { Kind = (FieldContactKind)99 } },
        { "ReasonId", Entry() with { ReasonId = null } },
        { "ReasonId", Entry() with { ReasonId = Guid.Empty } },
        { "ContactedAt", Entry() with { ContactedAt = default } },
        { "EndedAt", Entry() with { EndedAt = At.AddMinutes(-1) } },
        { "LocationId", Entry() with { LocationId = Guid.Empty } },
        { "LocationDetail", Entry() with { LocationDetail = Long(FieldContact.LocationDetailMaxLength) } },
        { "LegalBasis", Entry() with { LegalBasis = Long(FieldContact.LegalBasisMaxLength) } },
        { "Narrative", Entry() with { Narrative = Long(FieldContact.NarrativeMaxLength) } },
        { "Persons", Entry() with { Persons = null! } },
        { "Persons", Entry() with { Persons = [] } },
        { "Persons", Entry() with { Persons = [null!] } },
        { "Persons", Entry() with { Persons = Enumerable.Repeat(Entry().Persons[0], FieldContact.MaxPersons + 1).ToList() } },
        { "Persons[0].Role", Entry() with { Persons = [new() { DescriptionAtTime = "Tall" }] } },
        { "Persons[0].NameId", Entry() with { Persons = [new() { Role = FieldContactPersonRole.Driver, NameId = Guid.Empty }] } },
        { "Persons[0].DescriptionAtTime", Entry() with { Persons = [Entry().Persons[0] with { DescriptionAtTime = Long(FieldContact.DescriptionMaxLength) }] } },
        { "Vehicles", Entry() with { Vehicles = null! } },
        { "Vehicles", Entry() with { Vehicles = [null!] } },
        { "Vehicles[0].VehicleId", Entry() with { Vehicles = [new() { VehicleId = Guid.Empty }] } },
        { "Vehicles[0].PlateNumber", Entry() with { Vehicles = [new() { PlateNumber = Long(40) }] } },
        { "Actions", Entry() with { Actions = null! } },
        { "Actions", Entry() with { Actions = [null!] } },
        { "Actions[0].Basis", Entry() with { Actions = [new(Guid.NewGuid(), Long(FieldContact.LegalBasisMaxLength))] } },
    };

    [Theory]
    [MemberData(nameof(Refused))]
    public void A_wrong_field_is_named_on_a_new_contact_and_on_a_save(string field, FieldContactEntry entry)
    {
        Assert.Contains(new CreateFieldContactCommandValidator().Validate(new CreateFieldContactCommand(entry)).Errors,
            e => e.PropertyName == $"Details.{field}");
        Assert.Contains(new UpdateFieldContactCommandValidator().Validate(new UpdateFieldContactCommand(Guid.NewGuid(), entry)).Errors,
            e => e.PropertyName == $"Details.{field}");
    }

    [Fact]
    public void A_stop_may_wait_for_its_reason_and_a_save_for_a_place_its_reader_was_not_shown()
    {
        var create = new CreateFieldContactCommandValidator();
        Assert.Empty(create.Validate(new CreateFieldContactCommand(Entry())).Errors);
        Assert.Empty(create.Validate(new CreateFieldContactCommand(Entry() with { Kind = FieldContactKind.MotorVehicleStop, ReasonId = null })).Errors);
        Assert.Contains(create.Validate(new CreateFieldContactCommand(Entry() with { LocationId = null })).Errors, e => e.PropertyName == "Details.LocationId");
        Assert.Contains(create.Validate(new CreateFieldContactCommand(null!)).Errors, e => e.PropertyName == "Details");

        var update = new UpdateFieldContactCommandValidator();
        Assert.Empty(update.Validate(new UpdateFieldContactCommand(Guid.NewGuid(), Entry() with { LocationId = null })).Errors);
        Assert.Contains(update.Validate(new UpdateFieldContactCommand(Guid.NewGuid(), Entry(), Long(FieldContact.ReasonMaxLength))).Errors, e => e.PropertyName == "Reason");
    }

    [Fact]
    public void A_list_over_its_limit_makes_one_message_not_one_for_each_line()
    {
        var entry = Entry() with
        {
            Persons = Enumerable.Repeat(new FieldContactPersonEntry(), 5_000).ToList(),
            Vehicles = Enumerable.Repeat(new FieldContactVehicleEntry { VehicleId = Guid.Empty }, 5_000).ToList(),
            Actions = Enumerable.Repeat(new FieldContactActionInput(Guid.Empty), 5_000).ToList(),
        };
        Assert.Equal(["Details.Actions", "Details.Persons", "Details.Vehicles"],
            new CreateFieldContactCommandValidator().Validate(new CreateFieldContactCommand(entry)).Errors.Select(e => e.PropertyName).Order());
    }

    [Fact]
    public void A_return_a_deletion_and_a_takeover_say_why_and_a_link_names_a_report()
    {
        var id = Guid.NewGuid();
        Assert.False(new ReturnFieldContactCommandValidator().Validate(new ReturnFieldContactCommand(id, " ")).IsValid);
        Assert.False(new SoftDeleteFieldContactCommandValidator().Validate(new SoftDeleteFieldContactCommand(id, "")).IsValid);
        Assert.False(new TakeOverFieldContactLockCommandValidator().Validate(new TakeOverFieldContactLockCommand(id, "")).IsValid);
        var link = new LinkFieldContactCommandValidator();
        Assert.True(link.Validate(new LinkFieldContactCommand(id, "Citation", Guid.NewGuid())).IsValid);
        Assert.False(link.Validate(new LinkFieldContactCommand(id, "Warrant", Guid.NewGuid())).IsValid);
        Assert.False(link.Validate(new LinkFieldContactCommand(id, "Citation", Guid.Empty)).IsValid);
    }

    [Fact]
    public void No_requests_audit_row_or_text_quotes_what_was_typed()
    {
        const string secret = "Zyzzyva";
        var (id, name) = (Guid.NewGuid(), Guid.NewGuid());
        var entry = Entry() with
        {
            LegalBasis = secret, Narrative = secret, LocationDetail = secret,
            Persons = [new() { Role = FieldContactPersonRole.Contacted, NameId = name, DescriptionAtTime = secret }],
            Vehicles = [new() { PlateNumber = secret, Description = secret }], Actions = [new(Guid.NewGuid(), secret)],
            Officers = [new OfficerChoice("Assisting", null, secret, "Texas DPS", secret)],
        };
        var answers = new FieldContactStopData { RaceOrEthnicity = secret, Gender = secret, Result = secret, OffenseText = secret, ContrabandDescription = secret };
        var stop = new StopContactEntry
        {
            StopData = answers, LegalBasis = secret, Narrative = secret, LocationDetail = secret, Vehicle = new() { PlateNumber = secret, Description = secret },
        };
        object[] requests =
        [
            new CreateFieldContactCommand(entry), new UpdateFieldContactCommand(id, entry, secret), new ReturnFieldContactCommand(id, secret),
            new LinkFieldContactCommand(id, "Arrest", Guid.NewGuid(), secret), new UnlinkFieldContactCommand(id, "Arrest", Guid.NewGuid(), secret),
            new SoftDeleteFieldContactCommand(id, secret), new TakeOverFieldContactLockCommand(id, secret),
            new RecordStopDataCommand(id, answers, secret), new RecordStopContactCommand("Arrest", id, stop), new LinkStopContactCommand("Arrest", id, 1, secret),
        ];
        Assert.All(requests, r =>
        {
            var said = AuditCriteria.Serialize(r, new NoAuditIdentifierTokenizer()) + r + entry + entry.Persons[0] + entry.Vehicles[0] + answers + stop;
            Assert.DoesNotContain(secret, said, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(name.ToString(), said, StringComparison.OrdinalIgnoreCase);
        });
    }

    // ---- Stop data (PR 5) ----

    private static readonly FieldContactStopData Answers = new()
    {
        RaceOrEthnicity = "Black", Gender = "Male", Result = "Arrest", OffenseText = "Failure to appear", ContrabandDescription = "Pistol",
    };

    public static TheoryData<string, StopContactEntry> RefusedStops() => new()
    {
        { "StopData", new() { StopData = null! } },
        { "StopData.Result", new() { StopData = Answers with { Result = Long(FieldContactStopData.CodeMaxLength) } } },
        { "StopData.OffenseText", new() { StopData = Answers with { OffenseText = Long(FieldContactStopData.DescriptionMaxLength) } } },
        { "StopData.OffenseChargeId", new() { StopData = Answers with { OffenseChargeId = Guid.Empty } } },
        { "ContactedAt", new() { ContactedAt = default(DateTimeOffset) } },
        { "EndedAt", new() { ContactedAt = At, EndedAt = At.AddMinutes(-1) } },
        { "LocationId", new() { LocationId = Guid.Empty } },
        { "LocationDetail", new() { LocationDetail = Long(FieldContact.LocationDetailMaxLength) } },
        { "LegalBasis", new() { LegalBasis = Long(FieldContact.LegalBasisMaxLength) } },
        { "Narrative", new() { Narrative = Long(FieldContact.NarrativeMaxLength) } },
        { "Vehicle.VehicleId", new() { Vehicle = new() { VehicleId = Guid.Empty } } },
        { "Vehicle.PlateNumber", new() { Vehicle = new() { PlateNumber = Long(40) } } },
    };

    /// <summary>The fields are named as the API's body has them, whose answers and details stand beside each other.</summary>
    [Theory]
    [MemberData(nameof(RefusedStops))]
    public void A_wrong_field_is_named_on_a_stop_recorded_from_a_record(string field, StopContactEntry entry)
    {
        var validator = new RecordStopContactCommandValidator();
        Assert.Equal(field, Assert.Single(validator.Validate(new RecordStopContactCommand("Citation", Guid.NewGuid(), entry)).Errors).PropertyName);
        Assert.Empty(validator.Validate(new RecordStopContactCommand("Citation", Guid.NewGuid(), new() { StopData = Answers, ContactedAt = At, EndedAt = At })).Errors);
    }

    [Fact]
    public void Only_a_citation_or_an_arrest_has_a_stop_recorded_or_linked()
    {
        foreach (var type in new[] { "Incident", "citation", "", null! })
        {
            Assert.Contains(new RecordStopContactCommandValidator().Validate(new RecordStopContactCommand(type, Guid.NewGuid(), new())).Errors, e => e.PropertyName == "RecordType");
            Assert.Contains(new LinkStopContactCommandValidator().Validate(new LinkStopContactCommand(type, Guid.NewGuid(), 1)).Errors, e => e.PropertyName == "RecordType");
        }
        Assert.Equal(["RecordId", "StopNumber", "Reason"], new LinkStopContactCommandValidator()
            .Validate(new LinkStopContactCommand("Arrest", Guid.Empty, 0, Long(FieldContact.ReasonMaxLength))).Errors.Select(e => e.PropertyName));
        Assert.Equal(["FieldContactId", "StopData", "Reason"], new RecordStopDataCommandValidator()
            .Validate(new RecordStopDataCommand(Guid.Empty, null!, Long(FieldContact.ReasonMaxLength))).Errors.Select(e => e.PropertyName));
    }

    // ---- Search and the sections (PR 4c) ----

    public static TheoryData<string, SearchFieldContactsQuery> RefusedSearches() => new()
    {
        // Nothing to search by: days, a purpose and blanks name nobody and nothing.
        { "Name", new() },
        { "Name", new(From: new DateOnly(2026, 7, 1), To: new DateOnly(2026, 7, 31), Purpose: "Burglary follow-up") },
        { "Name", new(Name: "  ", PlatePattern: " ", AddressContains: "") },
        // A letter would list everyone.
        { "Name", new(Name: "S") },
        { "Name", new(Name: "S J") },
        { "Name", new(Name: "- ,") },
        { "Name", new(Name: new string('x', SearchTermReader.MaxLength + 1)) },
        { "Name", new(Name: string.Join(' ', Enumerable.Repeat("ann", NameSearchTerm.MaxWords + 1))) },
        { "PlatePattern", new(PlatePattern: "A*") },
        { "PlatePattern", new(PlatePattern: "???") },
        { "PlatePattern", new(PlatePattern: new string('A', VehiclePlateSearch.PatternMaxLength + 1)) },
        { "PlateStateCode", new(PlatePattern: "ABC1234", PlateStateCode: new string('T', VehiclePlate.CodeMaxLength + 1)) },
        { "PlateStateCode", new(Name: "Sample", PlateStateCode: "TX") },
        { "AddressContains", new(AddressContains: "a") },
        { "AddressContains", new(AddressContains: ", . -") },
        { "AddressContains", new(AddressContains: string.Join(' ', Enumerable.Repeat("main", SearchTermReader.MaxWords + 1))) },
        { "To", new(Name: "Sample", From: new DateOnly(2026, 7, 2), To: new DateOnly(2026, 7, 1)) },
        { "Purpose", new(Name: "Sample", Purpose: new string('x', SearchFieldContactsQuery.PurposeMaxLength + 1)) },
        { "PageNumber", new(Name: "Sample", PageNumber: 0) },
        { "PageSize", new(Name: "Sample", PageSize: ListPaging.MaxPageSize + 1) },
    };

    [Theory]
    [MemberData(nameof(RefusedSearches))]
    public void A_search_that_names_nothing_or_would_list_everyone_is_refused_on_its_field(string field, SearchFieldContactsQuery query) =>
        Assert.Contains(new SearchFieldContactsQueryValidator().Validate(query).Errors, e => e.PropertyName == field);

    [Fact]
    public void A_search_by_any_one_of_a_person_a_plate_a_vehicle_or_a_place_is_let_through()
    {
        // A number alone is a record number, not a year of birth.
        SearchFieldContactsQuery[] searches =
        [
            new(Name: "Li"), new(Name: "5/20/1990"), new(Name: "1990"), new(NameId: Guid.NewGuid()), new(DateOfBirth: new DateOnly(1990, 5, 20)),
            new(PlatePattern: "ABC?23*", PlateStateCode: "TX"), new(VehicleId: Guid.NewGuid()), new(LocationId: Guid.NewGuid()),
            new(AddressContains: "120 Main, Austin", From: new DateOnly(2026, 7, 1), To: new DateOnly(2026, 7, 1), Purpose: "Burglary follow-up"),
        ];
        Assert.All(searches, s => Assert.Empty(new SearchFieldContactsQueryValidator().Validate(s).Errors));
    }

    [Fact]
    public void A_section_pages_as_a_list_does()
    {
        var id = Guid.NewGuid();
        Assert.True(new GetFieldContactsForNameQueryValidator().Validate(new GetFieldContactsForNameQuery(id)).IsValid);
        Assert.False(new GetFieldContactsForNameQueryValidator().Validate(new GetFieldContactsForNameQuery(id, PageNumber: 0)).IsValid);
        Assert.False(new GetFieldContactsForVehicleQueryValidator().Validate(new GetFieldContactsForVehicleQuery(id, PageSize: 0)).IsValid);
        Assert.False(new GetFieldContactsForLocationQueryValidator().Validate(new GetFieldContactsForLocationQuery(id, PageSize: ListPaging.MaxPageSize + 1)).IsValid);
    }

    [Fact]
    public void A_search_written_to_a_log_says_nothing_of_what_was_searched_for()
    {
        const string secret = "Zyzzyva";
        var search = new SearchFieldContactsQuery(Guid.NewGuid(), secret, new DateOnly(1990, 5, 20), secret, "TX", AddressContains: secret, Purpose: secret);
        foreach (var told in new[] { secret, "1990", search.NameId!.Value.ToString() })
            Assert.DoesNotContain(told, search.ToString(), StringComparison.OrdinalIgnoreCase);

        // The audit log keeps the words, as it does of every search, and no plate or date of birth.
        var kept = AuditCriteria.Serialize(new SearchFieldContactsQuery(PlatePattern: "ABC1234", DateOfBirth: new DateOnly(1990, 5, 20)), new NoAuditIdentifierTokenizer());
        Assert.DoesNotContain("ABC1234", kept);
        Assert.DoesNotContain("1990", kept);
    }
}
