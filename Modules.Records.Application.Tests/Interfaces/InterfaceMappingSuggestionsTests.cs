using Modules.Records.Application.Interfaces;
using Modules.Records.Application.Interfaces.Mapping;
using Modules.Records.Application.Interfaces.Messages;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.Application.Tests.Interfaces;

/// <summary>
/// "Suggest matches" (roadmap 1G.0 PR 4, D37): by field names and the shape of sample values only; each of their fields
/// offered once; a date and time field only when a pattern reads every sampled value; nothing suggested for a name that
/// matches nothing.
/// </summary>
public sealed class InterfaceMappingSuggestionsTests
{
    private static InterfaceReadItem Item(params (string Name, string? Value)[] fields) =>
        new(fields.ToDictionary(f => f.Name, f => f.Value, StringComparer.Ordinal));

    [Fact]
    public void Fields_are_paired_by_name_and_the_change_fits_the_kind_and_the_values()
    {
        var sample = new[]
        {
            Item(("Item Number", "A-1"), ("Date_Time", "7/4/2026 13:05"), ("Type", "P1"), ("Height", "70"), ("Summary", "Lost dog"), ("zzz", "x")),
            Item(("Item Number", "A-2"), ("Date_Time", "12/31/2026 23:59"), ("Type", "P2"), ("Height", "61"), ("Summary", "Found cat"), ("zzz", "y")),
        };

        var suggestions = InterfaceMappingSuggestions.For(InterfaceMessageTypes.TestItemIn, sample);

        Assert.Equal(["reference", "occurred", "kind", "length", "title"], suggestions.Select(s => s.To));
        Assert.Equal(new InterfaceCopyChange("Item Number"), suggestions[0].Change);
        Assert.Equal(new InterfaceDateTimeChange("Date_Time", InterfaceDatePattern.MonthDayYear24Hour, null), suggestions[1].Change);
        Assert.Equal(new InterfaceCrosswalkChange("Type"), suggestions[2].Change);
        Assert.Equal(new InterfaceCopyChange("Height"), suggestions[3].Change);
        Assert.Equal("the same name", suggestions[0].Why);
        Assert.DoesNotContain(suggestions, s => s.From == "zzz");
    }

    [Theory]
    [InlineData("1430", "0915")] // clock times
    [InlineData("20261221", "20261222")] // dates in digits
    [InlineData("12212026", "12222026")]
    public void Digits_that_are_a_clock_time_or_a_date_are_never_suggested_as_seconds_since_1970(string first, string second)
    {
        var sample = new[] { Item(("ref", "1"), ("time", first)), Item(("ref", "2"), ("date", second)) };
        Assert.DoesNotContain(InterfaceMappingSuggestions.For(InterfaceMessageTypes.TestItemIn, sample), s => s.To == "occurred");
    }

    [Fact]
    public void A_time_no_pattern_reads_is_left_for_the_person()
    {
        var sample = new[] { Item(("ref", "1"), ("time", "yesterday")), Item(("ref", "2"), ("time", "7/4/2026 13:05")) };

        var suggestions = InterfaceMappingSuggestions.For(InterfaceMessageTypes.TestItemIn, sample);

        Assert.Equal(["reference"], suggestions.Select(s => s.To));
    }

    [Fact]
    public void Each_of_their_fields_is_offered_once_to_the_field_it_fits_best()
    {
        // "notes" is an other name of Note and holds "note" too; "title" matches only Title.
        var sample = new[] { Item(("notes", "a"), ("title", "b"), ("description", "c")) };

        var suggestions = InterfaceMappingSuggestions.For(InterfaceMessageTypes.TestItemIn, sample);

        Assert.Equal(suggestions.Count, suggestions.Select(s => s.From).Distinct().Count());
        Assert.Equal(suggestions.Count, suggestions.Select(s => s.To).Distinct().Count());
        Assert.Contains(suggestions, s => s is { To: "note", From: "notes" });
        Assert.Contains(suggestions, s => s is { To: "title", From: "title" });
    }

    [Fact]
    public void An_empty_sample_suggests_nothing() =>
        Assert.Empty(InterfaceMappingSuggestions.For(InterfaceMessageTypes.TestItemIn, []));
}
