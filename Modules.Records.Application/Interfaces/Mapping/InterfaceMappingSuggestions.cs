using Modules.Records.Application.Interfaces.Messages;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.Application.Interfaces.Mapping;

/// <summary>A line "suggest matches" offers: our field, their field, the change it would use, and why. Nothing is saved.</summary>
public sealed record InterfaceMappingSuggestion(string To, string From, InterfaceMappingChange Change, string Why);

/// <summary>
/// "Suggest matches" (roadmap 1G.0 PR 4, D37): pairs our fields with the source's by their names and the shape of the
/// sample's values, and nothing else: no model, no learning, nothing sent anywhere. A name is compared with its letters and
/// digits only, in lower case, against our field's key, name and other names; a date and time field takes the first named
/// pattern that reads every sampled value. Each of their fields is offered once, to the field it fits best.
/// </summary>
public static class InterfaceMappingSuggestions
{
    private static readonly InterfaceDatePattern[] Patterns =
    [
        InterfaceDatePattern.Iso8601, InterfaceDatePattern.MonthDayYear24Hour, InterfaceDatePattern.MonthDayYear12Hour,
        InterfaceDatePattern.Compact, InterfaceDatePattern.UnixSeconds,
    ];

    public static IReadOnlyList<InterfaceMappingSuggestion> For(InterfaceMessageType type, IReadOnlyList<InterfaceReadItem> sample)
    {
        var theirs = sample.SelectMany(i => i.Fields.Keys).Distinct(StringComparer.Ordinal).ToList();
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
                var values = sample.Select(i => i.Fields.TryGetValue(their, out var v) ? v?.Trim() : null)
                    .Where(v => !string.IsNullOrEmpty(v)).Select(v => v!).Take(20).ToList();
                var (change, shape) = ChangeFor(field, their, values);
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
            if (used.Contains(c.Theirs) || made.Contains(c.Field.Key))
                continue;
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
