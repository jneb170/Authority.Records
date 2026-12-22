using System.Text.Json;
using Modules.Records.Application.Calls;
using Modules.Records.UI.Demo;

namespace Modules.Records.UI.Tests.Demo;

/// <summary>
/// The calls the simulated dispatch system sends (roadmap 1G.0 PR 10) and the sample of them an administrator uploads to set the
/// connection up: made-up callers, five calls that need a report in what a connection is first sent, and a sample that shows
/// every field and code they carry.
/// </summary>
public sealed class DemoDispatchCallsTests
{
    private static readonly IReadOnlyList<DemoDispatchCalls.Call> Sent = [.. DemoDispatchCalls.Opening, .. DemoDispatchCalls.ForReport];

    private static readonly DateTimeOffset Received = new(2026, 12, 21, 23, 50, 0, TimeSpan.FromHours(-6));

    private static Dictionary<string, string?> Fields(JsonElement call) =>
        call.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.ValueKind == JsonValueKind.Null ? null : p.Value.ToString());

    private static Dictionary<string, string?> Fields(DemoDispatchCalls.Call call)
    {
        using var message = JsonDocument.Parse(DemoDispatchCalls.Message(call, "N104401", Received));
        return Fields(message.RootElement);
    }

    [Fact]
    public void Every_phone_number_is_of_the_range_kept_for_fiction() =>
        Assert.All([.. Sent, .. DemoDispatchCalls.Trial], c => Assert.Matches(@"^972-555-01\d\d$", c.Phone));

    [Fact]
    public void A_connection_just_turned_on_is_sent_as_many_calls_for_a_report_as_are_kept_waiting()
    {
        Assert.Equal(NorthlineCadSimulator.KeptWaiting, DemoDispatchCalls.Opening.Count(c => c.Disposition == DemoDispatchCalls.ReportNeeded));
        Assert.All(DemoDispatchCalls.ForReport, c => Assert.Equal(DemoDispatchCalls.ReportNeeded, c.Disposition));
        // Of the ones that need none, one is about a child; none that waits for a reviewer is, so each of them sees all five.
        Assert.Contains(DemoDispatchCalls.Opening, c => c.Nature == DemoDispatchCalls.AboutChild);
        Assert.DoesNotContain(DemoDispatchCalls.ForReport, c => c.Nature == DemoDispatchCalls.AboutChild);
    }

    [Fact]
    public void Only_a_connection_in_test_is_sent_a_code_nobody_matched()
    {
        Assert.DoesNotContain(Sent, c => c.Nature == DemoDispatchCalls.NotMatched);
        Assert.Equal((4, 2), (DemoDispatchCalls.Trial.Count, DemoDispatchCalls.Trial.Count(c => c.Nature == DemoDispatchCalls.NotMatched)));
    }

    [Fact]
    public void The_seeded_matching_takes_every_field_sent()
    {
        var sent = Fields(DemoDispatchCalls.Opening[0]).Keys;

        Assert.Equal(sent.Order(StringComparer.Ordinal), DemoInterfaces.Lines.SelectMany(l => l.From!).Distinct().Order(StringComparer.Ordinal));
        Assert.Equal(DemoInterfaces.Lines.Count, DemoInterfaces.Lines.Select(l => l.To).Distinct().Count());
        Assert.Contains(DemoInterfaces.Lines, l => l.To == CallForServiceMessage.DispositionCode);
    }

    [Fact]
    public void A_calls_times_run_on_from_its_receipt_with_the_agencys_offset()
    {
        var fields = Fields(DemoDispatchCalls.Opening[0]);

        Assert.Equal(["2026-12-21T23:50:00-06:00", "2026-12-21T23:52:00-06:00", "2026-12-21T23:53:00-06:00", "2026-12-21T23:59:00-06:00", "2026-12-22T00:24:00-06:00"],
            new[] { "CallReceived", "Dispatched", "EnRoute", "OnScene", "Cleared" }.Select(f => fields[f]!));
        Assert.Equal(("N104401", "NL-N104401", "1"), (fields["EventNumber"], fields["EventId"], fields["Revision"]));
    }

    /// <summary>What the demo script has an administrator upload: the same fields, and every code they will meet, once.</summary>
    [Fact]
    public void The_sample_file_has_every_field_and_code_the_connection_will_be_sent()
    {
        using var file = JsonDocument.Parse(File.ReadAllText(Path.Combine(SolutionRoot(), "scripts", "demo-assets", "northline-cad-sample.json")));
        var sample = file.RootElement.EnumerateArray().Select(Fields).ToList();
        var sent = Sent.Select(Fields).ToList();

        Assert.All(sample, call => Assert.Equal(sent[0].Keys, call.Keys));
        Assert.All(sample, call => Assert.Matches(@"^972-555-01\d\d$", call[DemoDispatchCalls.Field.CallerPhone]!));
        foreach (var code in new[] { DemoDispatchCalls.Field.Nature, DemoDispatchCalls.Field.Disposition, DemoDispatchCalls.Field.Badge })
            Assert.Equal(sent.Select(c => c[code]).Distinct().Order(), sample.Select(c => c[code]).Distinct().Order());
    }

    private static string SolutionRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Authority.Records.sln")))
            directory = directory.Parent;
        return directory?.FullName ?? throw new InvalidOperationException("Could not find Authority.Records.sln above the test assembly.");
    }
}
