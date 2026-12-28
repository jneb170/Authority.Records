using Modules.Records.Application.Calls;
using Modules.Records.Application.Interfaces;
using Modules.Records.Application.Interfaces.Acceptance;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.Application.Tests.Interfaces;

/// <summary>
/// The kinds of incoming data a connection can accept by itself (roadmap 1G.0 PR 22, automatic acceptance A2 and A3): what each is
/// declared to answer, how its options are read from what is stored, and what counts as accepting more.
/// </summary>
public sealed class InterfaceAcceptanceRegistryTests
{
    private static readonly InterfaceAcceptanceKind Correction = InterfaceAcceptanceRegistry.ReportCorrection;

    [Fact]
    public void The_two_kinds_of_this_release_are_declared_by_the_call_for_service_and_nothing_is_wrong_with_them()
    {
        Assert.Equal(
            [(CallForServiceMessage.Key, InterfaceAcceptanceKinds.ReportDraft), (CallForServiceMessage.Key, InterfaceAcceptanceKinds.ReportCorrection)],
            InterfaceAcceptanceRegistry.All.Select(k => (k.MessageTypeKey, k.Kind.Key)));
        Assert.Empty(InterfaceAcceptanceRegistry.Problems([CallForServiceMessage.Type]));
        Assert.Equal(InterfaceAcceptanceKinds.OfTheCheckbox.Order(), InterfaceAcceptanceRegistry.All.Select(k => k.Kind.Key).Order());
        Assert.Null(InterfaceAcceptanceRegistry.Find("report-place"));
        Assert.Same(Correction, InterfaceAcceptanceRegistry.Find(InterfaceAcceptanceKinds.ReportCorrection));

        // A draft answers the new report whole; a correction answers a change of these two fields and of no other.
        Assert.True(InterfaceAcceptanceRegistry.ReportDraft.AnswersAll(InterfaceSuggestionKind.NewReport, [CallForServiceMessage.Address]));
        Assert.False(InterfaceAcceptanceRegistry.ReportDraft.AnswersAll(InterfaceSuggestionKind.ReportChange, []));
        Assert.Equal([CallForServiceMessage.CallNumber, CallForServiceMessage.ReceivedAt], Correction.Fields);
        Assert.True(Correction.AnswersAll(InterfaceSuggestionKind.ReportChange, [CallForServiceMessage.ReceivedAt]));
        Assert.False(Correction.AnswersAll(InterfaceSuggestionKind.ReportChange, [CallForServiceMessage.ReceivedAt, CallForServiceMessage.Address]));
        Assert.False(Correction.AnswersAll(InterfaceSuggestionKind.NewReport, [CallForServiceMessage.ReceivedAt]));
        Assert.All(InterfaceAcceptanceRegistry.All, k => Assert.True(k.Kind.Key.Length <= InterfaceConnectionAcceptance.KindMaxLength));
    }

    [Fact]
    public void A_declaration_that_names_a_field_its_type_lacks_or_a_default_outside_its_bounds_is_a_problem()
    {
        var type = CallForServiceMessage.Type with
        {
            AcceptanceKinds =
            [
                Correction with { Fields = ["no-such-field"] },
                Correction with { Options = [new InterfaceAcceptanceOption("hours", "Hours", "hours", Default: 80, Minimum: 1, Maximum: 72)] },
            ],
        };

        var problems = InterfaceAcceptanceRegistry.Problems([type]);

        Assert.Contains(problems, p => p.Contains("no-such-field", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.Contains("declared twice", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.Contains("default outside its bounds", StringComparison.Ordinal));
    }

    [Fact]
    public void Options_are_read_from_what_is_stored_and_anything_unreadable_or_out_of_bounds_is_the_default()
    {
        const string key = InterfaceAcceptanceRegistry.LargestTimeChangeHours;
        Assert.Equal("{\"largest-time-change-hours\":24}", Correction.DefaultOptionsJson);
        Assert.Equal("{}", InterfaceAcceptanceRegistry.ReportDraft.DefaultOptionsJson);

        Assert.Equal(48, Correction.ReadOptions("{\"largest-time-change-hours\":48}")[key]);
        foreach (var stored in new[] { null, "", "{}", "not json", "{\"largest-time-change-hours\":\"48\"}", "{\"largest-time-change-hours\":0}", "{\"largest-time-change-hours\":73}", "[1]" })
            Assert.Equal(24, Correction.ReadOptions(stored)[key]);
        // An option a later release added beside it is not this release's to read or to judge.
        Assert.Equal(12, Correction.ReadOptions("{\"largest-time-change-hours\":12,\"smallest\":3}")[key]);
    }

    [Fact]
    public void What_a_person_gives_is_checked_against_the_bounds_and_kept_in_one_form()
    {
        const string key = InterfaceAcceptanceRegistry.LargestTimeChangeHours;

        Assert.Equal("{\"largest-time-change-hours\":24}", Correction.Canonical(null, null, out var problem));
        Assert.Null(problem);
        // Nothing given keeps what stands.
        Assert.Equal("{\"largest-time-change-hours\":6}", Correction.Canonical(null, "{\"largest-time-change-hours\":6}", out _));
        Assert.Equal("{\"largest-time-change-hours\":72}", Correction.Canonical(new Dictionary<string, int> { [key] = 72 }, "{\"largest-time-change-hours\":6}", out _));
        Assert.Null(Correction.Canonical(new Dictionary<string, int> { [key] = 0 }, null, out problem));
        Assert.Equal("Largest change of a time is 1 to 72 hours.", problem);
        Assert.Null(Correction.Canonical(new Dictionary<string, int> { ["other"] = 3 }, null, out problem));
        Assert.Contains("has no option", problem);
        Assert.Equal("largest change of a time 48 hours", Correction.InWords("{\"largest-time-change-hours\":48}"));
        Assert.Equal(string.Empty, InterfaceAcceptanceRegistry.ReportDraft.InWords("{}"));
    }

    [Theory]
    [InlineData(24, 25, true)]
    [InlineData(24, 24, false)]
    [InlineData(24, 2, false)]
    public void A_larger_change_of_a_time_accepts_more_and_a_smaller_one_does_not(int standing, int next, bool more) =>
        Assert.Equal(more, Correction.AcceptsMore($"{{\"largest-time-change-hours\":{standing}}}", $"{{\"largest-time-change-hours\":{next}}}"));
}
