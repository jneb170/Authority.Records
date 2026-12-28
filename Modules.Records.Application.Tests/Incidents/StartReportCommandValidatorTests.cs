using Modules.Records.Application.Incidents.Commands.StartReport;
using Modules.Records.Application.Incidents.Queries.FindPossibleDuplicateIncidents;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.ValueObjects;

namespace Modules.Records.Application.Tests.Incidents;

/// <summary>
/// The lengths of the lists of the request that saves a whole new report (roadmap 4.13 PR 9b). They are checked before the rules
/// that look one list's entries up in another, which two long lists would keep busy for minutes.
/// </summary>
public sealed class StartReportCommandValidatorTests
{
    private static readonly StartReportCommand Empty = new(Guid.NewGuid(), new IncidentDetails { Description = "Two cars", IncidentNum = "INC-1", LocalNum = "LOC-1" });

    private static List<string> Refused(StartReportCommand command) =>
        new StartReportCommandValidator().Validate(command).Errors.Select(e => e.PropertyName).ToList();

    public static TheoryData<string, StartReportCommand> TooLong() => new()
    {
        { "People", Empty with { People = Many(StartReportCommand.MaxPeople, i => new StartReportPerson(Ref: $"p{i}")) } },
        { "ChargeIds", Empty with { ChargeIds = Many(StartReportCommand.MaxCharges, _ => Guid.NewGuid()) } },
        { "Vehicles", Empty with { Vehicles = Many(StartReportCommand.MaxVehicles, i => new StartReportVehicle(Ref: $"v{i}")) } },
        { "Property", Empty with { Property = Many(StartReportCommand.MaxItems, i => new StartReportItem(Ref: $"i{i}")) } },
        { "Offenses", Empty with { Offenses = Many(IncidentOffense.MaxPerIncident, i => new StartReportOffense($"o{i}", "23F", new())) } },
        { "Offenders", Empty with { Offenders = Many(StartReportCommand.MaxVictimsOrOffenders, i => new StartReportOffender($"s{i}")) } },
        { "Victims", Empty with { Victims = Many(StartReportCommand.MaxVictimsOrOffenders, i => new StartReportVictim($"vi{i}", null, new())) } },
        { "FilledAnswers", Empty with { FilledAnswers = Many(StartReportCommand.MaxFilledAnswers, i => new StartReportFilledAnswer("7", $"o{i}", "C", FilledAnswerKind.FromEntries)) } },
        { "FamilyViolence", Empty with { FamilyViolence = new(new(), Many(StartReportCommand.MaxPeople, i => new StartReportFamilyViolenceVictim($"p{i}", Guid.NewGuid()))) } },
        { "NotTheSameReportAs", Empty with { NotTheSameReportAs = Many(FindPossibleDuplicateIncidentsQuery.MaxResults, _ => Guid.NewGuid()) } },
    };

    private static List<T> Many<T>(int most, Func<int, T> entry) => Enumerable.Range(0, most + 1).Select(entry).ToList();

    [Theory]
    [MemberData(nameof(TooLong), DisableDiscoveryEnumeration = true)]
    public void A_list_that_is_too_long_is_the_only_thing_refused(string list, StartReportCommand command) =>
        Assert.Equal([list], Refused(command));

    /// <summary>
    /// What 4 MB of a request holds. Looked up in each other the two lists are 60 billion comparisons, so a rule that still ran
    /// would keep this test from ending.
    /// </summary>
    [Fact]
    public void Two_lists_that_fill_a_whole_request_are_refused_for_their_length_alone()
    {
        var command = Empty with
        {
            Vehicles = Enumerable.Repeat(new StartReportVehicle(Ref: "x"), 150_000).ToList(),
            Property = Enumerable.Repeat<StartReportItem>(null!, 400_000).ToList(),
        };

        Assert.Equal(["Property", "Vehicles"], Refused(command).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Lists_at_their_limits_are_read()
    {
        var command = Empty with
        {
            ChargeIds = Many(StartReportCommand.MaxCharges - 1, _ => Guid.NewGuid()),
            Vehicles = [new StartReportVehicle(Ref: "v1")],
        };

        // The one thing wrong is what the rules after the lengths find: the vehicle has no role and no item names it.
        Assert.Contains("Vehicles", Refused(command));
        Assert.DoesNotContain("ChargeIds", Refused(command));
    }
}
