using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Calls;
using Modules.Records.Application.Interfaces;
using Modules.Records.Application.Interfaces.Mapping;
using Modules.Records.Application.Interfaces.Messages;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.Application.Tests.Calls;

/// <summary>
/// The <c>call-for-service</c> message type (roadmap 1G.0 PR 5a, D10, D11): its fields are well formed, the codes that decide who
/// sees a call are made by a crosswalk a person answered and by nothing else, and a break in dispatch's numbering is found.
/// </summary>
public sealed class CallForServiceMessageTests
{
    private static readonly InterfaceMessageType Type = InterfaceMessageTypes.CallForService;
    private static readonly TimeZoneInfo Chicago = AgencyTimeZone.FromConfigValue("America/Chicago");

    private static readonly InterfaceMappingLine[] Smallest =
    [
        new(CallForServiceMessage.CallNumber, new InterfaceCopyChange("no")),
        new(CallForServiceMessage.ReceivedAt, new InterfaceDateTimeChange("received", InterfaceDatePattern.Iso8601, null)),
        new(CallForServiceMessage.TypeReceived, new InterfaceCopyChange("type")),
        new(CallForServiceMessage.TypeReceivedCode, new InterfaceCrosswalkChange("type")),
    ];

    private static readonly InterfaceMappingLine[] WithClosedType =
    [
        .. Smallest,
        new(CallForServiceMessage.TypeClosed, new InterfaceCopyChange("final")),
        new(CallForServiceMessage.TypeClosedCode, new InterfaceCrosswalkChange("final")),
    ];

    private static InterfaceReadItem Item(params (string Name, string? Value)[] fields) =>
        new(fields.ToDictionary(f => f.Name, f => f.Value, StringComparer.Ordinal));

    private static InterfaceCrosswalkBook Answers(params (string Theirs, string Ours)[] answers) => new(answers.Select(a =>
        InterfaceCrosswalkEntry.Answered(Guid.NewGuid(), Guid.NewGuid(), InterfaceCrosswalkOwnerKind.Connection, Guid.NewGuid(),
            CallForServiceMessage.TypeListKey, a.Theirs, InterfaceCrosswalkDisposition.MapTo, a.Ours, Guid.NewGuid(),
            new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc))).ToList());

    [Fact]
    public void The_type_is_well_formed_and_what_it_carries_takes_the_remarks_permission()
    {
        Assert.Empty(Type.FieldProblems());
        Assert.Equal((InterfaceDirection.Inbound, Permissions.CallRemarks), (Type.Direction, Type.ContentPermission));
        Assert.Equal(InterfaceCodeSource.AgencyUsers, Type.Field(CallForServiceMessage.Officer)!.CodeList!.Source);
        Assert.Equal(InterfaceCodeSource.AgencyUnits, Type.Field(CallForServiceMessage.Unit)!.CodeList!.Source);
    }

    [Theory]
    [InlineData(CallForServiceMessage.TypeReceivedCode)]
    [InlineData(CallForServiceMessage.TypeClosedCode)]
    [InlineData(CallForServiceMessage.DispositionCode)]
    [InlineData(CallForServiceMessage.Officer)]
    [InlineData(CallForServiceMessage.Unit)]
    public void A_code_that_says_what_a_value_means_to_the_agency_is_made_by_a_crosswalk_only(string field)
    {
        foreach (var other in new InterfaceMappingChange[] { new InterfaceConstantChange(null, CallForServiceMessage.GeneralType), new InterfaceCopyChange("type") })
            Assert.Contains(InterfaceMappingRunner.Problems(Type, [.. Smallest.Where(l => l.To != field), new(field, other)], toGoLive: false),
                p => p.Contains("made by a crosswalk only", StringComparison.Ordinal));
    }

    [Fact]
    public void A_mapping_that_makes_the_closed_type_makes_its_code_too()
    {
        Assert.Empty(InterfaceMappingRunner.Problems(Type, Smallest, toGoLive: true));
        Assert.Empty(InterfaceMappingRunner.Problems(Type, WithClosedType, toGoLive: true));
        var problem = Assert.Single(InterfaceMappingRunner.Problems(Type, WithClosedType[..^1], toGoLive: true));
        Assert.Contains("is required with Type as closed", problem);
    }

    [Fact]
    public void The_closed_types_code_is_needed_only_when_there_is_a_closed_type()
    {
        var book = Answers(("THEFT", CallForServiceMessage.GeneralType));

        var open = InterfaceMappingRunner.Run(Type, WithClosedType, Item(("no", "1"), ("received", "2026-12-20T14:05"), ("type", "Theft"), ("final", "")), book, Chicago);
        Assert.Empty(open.Problems);
        var (call, _) = CallForServiceMessage.Read(open);
        Assert.Equal(("Theft", "THEFT", null, null), (call.TypeReceived, call.TypeReceivedKey, call.TypeClosed, call.TypeClosedKey));
        Assert.Equal(new DateTime(2026, 12, 20, 20, 5, 0, DateTimeKind.Utc), call.CallReceivedUtc);

        // Made from another field that came out empty: held, not stored with a closed type no mark covers.
        var lines = WithClosedType[..^1].Append(new(CallForServiceMessage.TypeClosedCode, new InterfaceCrosswalkChange("final code"))).ToArray();
        var closed = InterfaceMappingRunner.Run(Type, lines, Item(("no", "1"), ("received", "2026-12-20T14:05"), ("type", "THEFT"), ("final", "RUNAWAY")), book, Chicago);
        Assert.Equal((InterfaceMappingProblemKind.RequiredFieldMissing, CallForServiceMessage.TypeClosedCode),
            closed.Problems.Select(p => (p.Kind, p.Field)).Single());
    }

    [Fact]
    public void A_number_that_is_only_control_characters_is_a_missing_number()
    {
        var item = InterfaceMappingRunner.Run(Type, Smallest, Item(("no", "\u0001\u0002"), ("received", "2026-12-20T14:05"), ("type", "THEFT")),
            Answers(("THEFT", CallForServiceMessage.GeneralType)), Chicago);
        if (item.Problems.Count == 0)
            Assert.Equal("Call number", Assert.Throws<CallFieldMissingException>(() => CallForServiceMessage.Read(item)).FieldName);
    }

    [Fact]
    public void What_is_kept_apart_never_shows_itself_in_text()
    {
        var apart = new CallRemarksContent("Quillfeather", "555", null, "Secret line");

        Assert.Equal("Caller given, remarks given", apart.ToString());
        Assert.Equal(apart, CallRemarksContent.FromJson(apart.ToJson()));
        Assert.False(new CallRemarksContent(null, null, null, "x").HasCaller);
    }

    // ---- Breaks in the numbering ----

    private static string Breaks(params string[] numbers) =>
        string.Join("; ", CallNumbering.Breaks(numbers).Select(b => $"{b.FirstMissing}..{b.LastMissing} ({b.Missing})"));

    [Fact]
    public void A_break_is_what_a_series_passes_over_between_its_lowest_and_highest_number()
    {
        Assert.Equal("26-0009..26-0011 (3); 26-0014..26-0014 (1)", Breaks("26-0013", "26-0007", "26-0008", "26-0012", "26-0015", "26-0012"));
        Assert.Equal(string.Empty, Breaks("0001", "0002", "0003"));
        Assert.Equal(string.Empty, Breaks("0001"));
        Assert.Equal(string.Empty, Breaks());
    }

    [Fact]
    public void Series_are_told_apart_by_what_comes_before_the_digits_and_a_number_with_none_is_in_no_series()
    {
        Assert.Equal("F-2..F-2 (1); P-11..P-19 (9)", Breaks("P-10", "F-1", "p-20", "F-3", "walk-in", "20261220000000000001", "20261220000000000009"));
        // A counter that outgrows its zeros carries on.
        Assert.Equal("1000..1000 (1)", Breaks("999", "1001"));
    }
}
