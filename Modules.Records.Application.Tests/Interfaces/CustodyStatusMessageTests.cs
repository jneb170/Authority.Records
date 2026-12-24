using System.Text;
using System.Text.Json;
using Modules.Records.Application.Interfaces;
using Modules.Records.Application.Interfaces.Messages;
using Modules.Records.Application.Interfaces.References;
using Modules.Records.Application.Interfaces.Release;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.Application.Tests.Interfaces;

/// <summary>What a jail sends back (roadmap 1G.0 PR 13b, D24), and the message that an arrest is void (D23, D26): each held to the contract the jail's vendor builds from.</summary>
public sealed class CustodyStatusMessageTests
{
    private static readonly DateTime Now = new(2026, 12, 21, 6, 0, 0, DateTimeKind.Utc);
    private static readonly Guid ArrestId = Guid.Parse("5d2c9a10-77f4-4a0e-9b43-2f1f6b1e0c33");

    private static bool TryRead(out CustodyStatusSaid? said, out CustodyStatusProblem? problem, params (string Key, string? Value)[] changes)
    {
        var fields = new Dictionary<string, string?>
        {
            ["record"] = CustodyStatusMessage.RecordKeyOf(RestrictableRecordTypes.Arrest, ArrestId),
            ["as-of"] = "2026-12-20T23:40:00-06:00",
            ["booking-number"] = "26-008812",
            ["status"] = "in-custody",
        };
        foreach (var (key, value) in changes)
            fields[key] = value;
        return CustodyStatusMessage.TryRead(new InterfaceReadItem(fields), Now, out said, out problem);
    }

    [Fact]
    public void It_says_the_number_and_the_status_of_the_arrest_our_message_named()
    {
        Assert.True(TryRead(out var said, out _));
        Assert.Equal(new CustodyStatusSaid(ArrestId, new DateTime(2026, 12, 21, 5, 40, 0, DateTimeKind.Utc), "26-008812", "in-custody"), said);
        Assert.DoesNotContain("26-008812", said!.ToString());

        Assert.True(TryRead(out said, out _, ("status", null)));
        Assert.Null(said!.Status);
        Assert.True(TryRead(out said, out _, ("booking-number", " "), ("as-of", "2026-12-21T06:10:00Z"), ("record", $"arrest:{ArrestId:N}")));
        Assert.Equal((null, "in-custody"), (said!.BookingNumber, said.Status));
    }

    [Theory]
    [InlineData("record", null, InterfaceHeldCause.RequiredFieldMissing)]
    [InlineData("as-of", "", InterfaceHeldCause.RequiredFieldMissing)]
    [InlineData("record", "SECRET", InterfaceHeldCause.ValueNotRead)]
    [InlineData("record", "Incident:5d2c9a1077f44a0e9b432f1f6b1e0c33", InterfaceHeldCause.ValueNotRead)]
    [InlineData("record", "Arrest:00000000000000000000000000000000", InterfaceHeldCause.ValueNotRead)]
    [InlineData("record", "Arrest:5d2c9a10-77f4-4a0e-9b43-2f1f6b1e0c33", InterfaceHeldCause.ValueNotRead)]
    [InlineData("as-of", "2026-12-20T23:40:00", InterfaceHeldCause.ValueNotRead)]
    [InlineData("as-of", "2026-12-20", InterfaceHeldCause.ValueNotRead)]
    [InlineData("as-of", "SECRET-06:00", InterfaceHeldCause.ValueNotRead)]
    [InlineData("as-of", "2026-12-21T06:10:01Z", InterfaceHeldCause.ValueNotRead)]
    [InlineData("booking-number", "SECRET, MARIA 1", InterfaceHeldCause.ValueNotRead)]
    [InlineData("status", "SECRET", InterfaceHeldCause.ValueNotRead)]
    public void What_cannot_be_used_is_told_by_its_field_and_repeated_nowhere(string field, string? value, InterfaceHeldCause cause)
    {
        Assert.False(TryRead(out var said, out var problem, (field, value)));

        Assert.Null(said);
        Assert.Equal(cause, problem!.Cause);
        Assert.Contains(field, problem.Reason);
        Assert.DoesNotContain("SECRET", problem.Reason);
    }

    [Fact]
    public void A_message_with_neither_a_number_nor_a_status_says_nothing()
    {
        Assert.False(TryRead(out _, out var problem, ("status", null), ("booking-number", null)));
        Assert.Equal(InterfaceHeldCause.RequiredFieldMissing, problem!.Cause);
    }

    /// <summary>It names nobody, and there is no field a person could be put in.</summary>
    [Fact]
    public void Neither_message_has_a_field_for_the_person()
    {
        Assert.Equal(["record", "as-of", "booking-number", "status"], CustodyStatusMessage.Type.Fields.Select(f => f.Key));
        Assert.Equal(["agency", "agency-ori", "arrest-number"], ArrestCancelledMessage.Type.Fields.Select(f => f.Key));
        Assert.True(CustodyStatusMessage.Type.ContentGoesWithOutcome);
        Assert.Empty(ArrestCancelledMessage.Type.Triggers);
        Assert.Equal((RestrictableRecordTypes.Arrest, true), (ArrestCancelledMessage.Type.RecordKind, ArrestCancelledMessage.Type.GoesBeforeApproval));
    }

    [Fact]
    public void The_contract_lists_what_the_jail_sends_back_and_its_sample_is_read()
    {
        var section = Section("## Telling us the booking number and custody status", null);
        Assert.Equal(
            CustodyStatusMessage.Type.Fields.Select(f => $"| `{f.Key}` | {(f.Required ? "yes" : "no")} | {HoldsOf(f)} | {f.Name} |")
                .Concat(JailCustodyStatuses.All.Select(s => $"| `{s.Code}` | {s.Label} |")),
            section.Split('\n').Where(l => l.StartsWith("| `", StringComparison.Ordinal) && !l.StartsWith("| `status` | What", StringComparison.Ordinal)));

        using var sample = JsonDocument.Parse(Sample(section));
        Assert.True(CustodyStatusMessage.TryRead(new InterfaceReadItem(sample.RootElement.EnumerateObject().ToDictionary(p => p.Name, string? (p) => p.Value.GetString())), Now,
            out var said, out _));
        Assert.Equal((ArrestId, "26-008812", "in-custody"), (said.ArrestId, said.BookingNumber, said.Status));

        static string HoldsOf(InterfaceMessageField field) => field.Kind switch
        {
            InterfaceFieldKind.Instant => "date and time",
            InterfaceFieldKind.Code => "code",
            _ => "text",
        };
    }

    [Fact]
    public void The_contract_lists_the_cancel_messages_fields_and_its_sample_is_one_as_it_is_built()
    {
        var section = Section("## The cancel message", "## Knowing that it is ours");
        Assert.Equal(ArrestCancelledMessage.Type.Fields.Select(f => $"| `{f.Key}` | {(f.Required ? "yes" : "no")} | text | {f.Name} |"),
            section.Split('\n').Where(l => l.StartsWith("| `", StringComparison.Ordinal)));

        using var sample = JsonDocument.Parse(Sample(section));
        var values = ArrestCancelledMessage.Type.Fields.ToDictionary(f => f.Key, string? (f) => sample.RootElement.GetProperty(f.Key).GetString());
        var built = ArrestCancelledMessage.Build(Decide(deleted: false), new ArrestCancelledSource(ArrestId, 4, values));
        Assert.Equal(JsonSerializer.Serialize(sample.RootElement), Encoding.UTF8.GetString(built.Content.Span));
        Assert.Equal((4L, 0), (built.RecordVersion, built.PeopleNameIds.Count));
    }

    [Fact]
    public void It_is_built_only_on_a_decision_that_lets_it_go_and_never_without_the_arrests_number()
    {
        var values = new Dictionary<string, string?> { ["agency"] = "Example Police Department", ["arrest-number"] = " " };
        Assert.Contains("arrest-number", Assert.Throws<InvalidOperationException>(
            () => ArrestCancelledMessage.Build(Decide(deleted: false), new ArrestCancelledSource(ArrestId, 4, values))).Message);
        values["arrest-number"] = "AR-26-0007";
        Assert.ThrowsAny<Exception>(() => ArrestCancelledMessage.Build(Decide(deleted: true), new ArrestCancelledSource(ArrestId, 4, values)));
        Assert.ThrowsAny<Exception>(() => ArrestCancelledMessage.Build(Decide(deleted: false), new ArrestCancelledSource(Guid.NewGuid(), 4, values)));
    }

    private static InterfaceRelease Decide(bool deleted) => InterfaceRelease.Decide(
        InterfaceReleaseTable.Texas, new InterfaceDestination(InterfaceDestinationKind.Jail, KeepsChildrensRecordsApart: false, CarriesOrderMark: false),
        new InterfaceMaximum([RestrictableRecordTypes.Arrest], InterfaceMessageTypes.ArrestForBooking.Fields.Select(f => f.Key).ToList(), "An arrest."), ArrestCancelledMessage.Type,
        new InterfaceReleaseFacts
        {
            RecordType = RestrictableRecordTypes.Arrest,
            RecordId = ArrestId,
            Deleted = deleted,
            AboutAChild = false,
            AgeKnown = true,
            BirthDateTellsAChild = false,
            NamesAnotherChild = false,
            RestrictedByAgency = false,
            Sealed = false,
            HeldForCourtOrder = false,
            OrderedAway = false,
            UnderNondisclosure = false,
            MarkedNondisclosed = false,
            NamesVictimWithPseudonym = false,
            NamesChildVictim = false,
            Approved = false,
        });

    private static string Sample(string section)
    {
        var at = section.IndexOf("```json\n", StringComparison.Ordinal) + 8;
        return section[at..section.IndexOf("\n```", at, StringComparison.Ordinal)];
    }

    private static string Section(string from, string? to)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(dir.FullName, "Authority.Records.sln")))
            dir = dir.Parent ?? throw new InvalidOperationException("The repository's root was not found.");
        var contract = File.ReadAllText(Path.Combine(dir.FullName, "Documents", "interface-contracts", "signed-https.md")).ReplaceLineEndings("\n");
        return contract[contract.IndexOf(from, StringComparison.Ordinal)..(to is null ? contract.Length : contract.IndexOf(to, StringComparison.Ordinal))];
    }
}
