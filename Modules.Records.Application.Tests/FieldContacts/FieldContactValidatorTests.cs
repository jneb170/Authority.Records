using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Application.FieldContacts;
using Modules.Records.Application.FieldContacts.Commands;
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
        object[] requests =
        [
            new CreateFieldContactCommand(entry), new UpdateFieldContactCommand(id, entry, secret), new ReturnFieldContactCommand(id, secret),
            new LinkFieldContactCommand(id, "Arrest", Guid.NewGuid(), secret), new UnlinkFieldContactCommand(id, "Arrest", Guid.NewGuid(), secret),
            new SoftDeleteFieldContactCommand(id, secret), new TakeOverFieldContactLockCommand(id, secret),
        ];
        Assert.All(requests, r =>
        {
            var said = AuditCriteria.Serialize(r, new NoAuditIdentifierTokenizer()) + r + entry + entry.Persons[0] + entry.Vehicles[0];
            Assert.DoesNotContain(secret, said, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(name.ToString(), said, StringComparison.OrdinalIgnoreCase);
        });
    }
}
