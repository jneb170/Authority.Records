using Modules.Records.Application.Interfaces.Messages;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.Application.Interfaces.Mapping;

/// <summary>A line "suggest matches" offers: our field, their field, the change it would use, and why. Nothing is saved.</summary>
public sealed record InterfaceMappingSuggestion(string To, string From, InterfaceMappingChange Change, string Why);

/// <summary>
/// "Suggest matches" (roadmap 1G.0 PR 4, D37): pairs our fields with the source's by their names and the shape of the
/// sample's values, and nothing else: no model, no learning, nothing sent anywhere. A name is compared with its letters and
/// digits only, in lower case, against our field's key, name and other names; a date and time field takes the first named
/// pattern that reads every sampled value. Each of their fields is offered once, to the field it fits best, except that a code
/// only a crosswalk makes stands beside the text of the same field (a call's type and who sees it, PR 5a).
/// </summary>
public static class InterfaceMappingSuggestions
{
    private static readonly InterfaceDatePattern[] Patterns =
    [
        InterfaceDatePattern.Iso8601, InterfaceDatePattern.MonthDayYear24Hour, InterfaceDatePattern.MonthDayYear12Hour,
        InterfaceDatePattern.Compact, InterfaceDatePattern.UnixSeconds,
    ];

    /// <summary>How many of a field's values (the first with any text) its shape is judged by.</summary>
    private const int ValuesLooked = 20;

    public static IReadOnlyList<InterfaceMappingSuggestion> For(InterfaceMessageType type, IReadOnlyList<InterfaceReadItem> sample)
    {
        // One pass over the sample: each of their names, in the order first met, with its first values (at most 20).
        var firstValues = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var theirs = new List<string>();
        foreach (var (name, value) in sample.SelectMany(i => i.Fields))
        {
            if (!firstValues.TryGetValue(name, out var these))
            {
                firstValues[name] = these = [];
                theirs.Add(name);
            }
            if (these.Count < ValuesLooked && value?.Trim() is { Length: > 0 } trimmed)
                these.Add(trimmed);
        }
        var candidates = new List<(InterfaceMessageField Field, string Theirs, int Score, InterfaceMappingChange Change, string Why)>();
        foreach (var field in type.Fields)
        {
            var names = new[] { field.Key, field.Name }.Concat(field.Aliases).Select(InterfaceMappingRunner.Plain).Where(n => n.Length > 0).ToList();
            foreach (var their in theirs)
            {
                var plain = InterfaceMappingRunner.Plain(their);
                if (plain.Length == 0)
                    continue;
                var score = names.Contains(plain) ? 3 : names.Any(n => n.Length >= 3 && plain.Contains(n, StringComparison.Ordinal)) ? 2 : 0;
                if (score == 0)
                    continue;
                var (change, shape) = ChangeFor(field, their, firstValues[their]);
                if (change is null)
                    continue;
                candidates.Add((field, their, score + shape, change, score == 3 ? "the same name" : "a similar name"));
            }
        }

        var used = new HashSet<string>(StringComparer.Ordinal);
        var made = new HashSet<string>(StringComparer.Ordinal);
        var suggestions = new List<InterfaceMappingSuggestion>();
        foreach (var c in candidates.OrderByDescending(c => c.Score).ThenBy(c => type.Fields.ToList().IndexOf(c.Field)))
        {
            if ((used.Contains(c.Theirs) && !c.Field.CrosswalkOnly) || made.Contains(c.Field.Key))
                continue;
            if (!c.Field.CrosswalkOnly)
                used.Add(c.Theirs);
            made.Add(c.Field.Key);
            suggestions.Add(new(c.Field.Key, c.Theirs, c.Change, c.Why));
        }
        return suggestions.OrderBy(s => type.Fields.ToList().FindIndex(f => f.Key == s.To)).ToList();
    }

    /// <summary>The change a field of this kind would take from <paramref name="their"/>, and 1 when the sampled values fit it.</summary>
    private static (InterfaceMappingChange? Change, int Shape) ChangeFor(InterfaceMessageField field, string their, IReadOnlyList<string> values)
    {
        switch (field.Kind)
        {
            case InterfaceFieldKind.Instant:
                foreach (var pattern in Patterns)
                    if (values.Count > 0 && values.All(v => InterfaceMappingRunner.ReadInstant(v, pattern, TimeZoneInfo.Utc) is not null))
                        return (new InterfaceDateTimeChange(their, pattern, null), 1);
                return (null, 0); // No pattern reads them: the person chooses.
            case InterfaceFieldKind.Code:
                return (new InterfaceCrosswalkChange(their), values.All(v => v.Length <= 20) ? 1 : 0);
            case InterfaceFieldKind.WholeNumber:
                return (new InterfaceCopyChange(their), values.Count > 0 && values.All(v => int.TryParse(v, System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture, out _)) ? 1 : 0);
            default:
                return (new InterfaceCopyChange(their), 0);
        }
    }
}
