using System.Globalization;
using System.Text.Json;
using Modules.Records.Application.Calls;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.Application.Interfaces.Acceptance;

/// <summary>
/// One option of a kind (roadmap 1G.0, automatic acceptance, A3): a whole number inside bounds the kind declares. An agency chooses a
/// value; it cannot choose a rule the kind does not have.
/// </summary>
/// <param name="Key">Stable key, as the rule's JSON names it.</param>
/// <param name="Name">What the page calls it.</param>
/// <param name="Unit">The unit of its value, in the plural ("hours").</param>
/// <param name="LargerAcceptsMore">True when a larger value lets more through, so raising it is a change that accepts more (A12).</param>
public sealed record InterfaceAcceptanceOption(string Key, string Name, string Unit, int Default, int Minimum, int Maximum, bool LargerAcceptsMore = true);

/// <summary>
/// A kind of incoming data a connection can have a rule for (roadmap 1G.0 PR 22, automatic acceptance, A1): declared in code by the
/// message type that brings it, as the release table is. What is clean for it is the engine's own, fixed rule
/// (<c>CallDraftMaker</c>, <c>CallChangeApplier</c>); this says what the rule is about and which options an agency may set.
/// </summary>
/// <param name="Key">Stable key (<see cref="InterfaceAcceptanceKinds"/>).</param>
/// <param name="Name">What the page and the history call it.</param>
/// <param name="Sentence">What the engine does where it is on, in a sentence for the page.</param>
/// <param name="Answers">The kind of suggestion it answers.</param>
public sealed record InterfaceAcceptanceKind(string Key, string Name, string Sentence, InterfaceSuggestionKind Answers)
{
    /// <summary>
    /// The proposed fields it answers, by the message type's own keys: a suggestion is this kind's while every field it proposes is one of
    /// these. Empty for a kind that answers its suggestions whatever they propose (a new report always carries the whole call).
    /// </summary>
    public IReadOnlyList<string> Fields { get; init; } = [];

    /// <summary>Its options, in the order the page shows them.</summary>
    public IReadOnlyList<InterfaceAcceptanceOption> Options { get; init; } = [];

    /// <summary>The options with every one at its default, in the form a rule stores them.</summary>
    public string DefaultOptionsJson => ToJson(Options.ToDictionary(o => o.Key, o => o.Default, StringComparer.Ordinal));

    /// <summary>
    /// The options a rule stores, as this release reads them: every declared option, a missing one and one out of its bounds at the
    /// default, one the kind no longer declares ignored. Text that is not what a rule stores reads as the defaults.
    /// </summary>
    public IReadOnlyDictionary<string, int> ReadOptions(string? json)
    {
        Dictionary<string, JsonElement>? stored = null;
        try
        {
            stored = string.IsNullOrWhiteSpace(json) ? null : JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json);
        }
        catch (JsonException)
        {
            // Not ours to repair: the defaults stand until a person sets the rule again.
        }
        return Options.ToDictionary(
            o => o.Key,
            o => stored is not null && stored.TryGetValue(o.Key, out var value) && value.ValueKind == JsonValueKind.Number
                 && value.TryGetInt32(out var number) && number >= o.Minimum && number <= o.Maximum
                ? number
                : o.Default,
            StringComparer.Ordinal);
    }

    /// <summary>
    /// What a request sets, in the form a rule stores it: <paramref name="given"/> over <paramref name="standing"/> (the rule as it is, or
    /// null for the defaults). Null, with what is wrong in words, for an option the kind does not declare or a value outside its bounds.
    /// </summary>
    public string? Canonical(IReadOnlyDictionary<string, int>? given, string? standing, out string? problem)
    {
        problem = null;
        var values = new Dictionary<string, int>(ReadOptions(standing), StringComparer.Ordinal);
        foreach (var (key, value) in given ?? new Dictionary<string, int>())
        {
            if (Options.FirstOrDefault(o => o.Key == key) is not { } option)
            {
                problem = $"{Name} has no option \"{key}\".";
                return null;
            }
            if (value < option.Minimum || value > option.Maximum)
            {
                problem = $"{option.Name} is {option.Minimum} to {option.Maximum} {option.Unit}.";
                return null;
            }
            values[key] = value;
        }
        return ToJson(values);
    }

    /// <summary>Whether <paramref name="next"/> lets more through than <paramref name="standing"/>, by each option's own direction.</summary>
    public bool AcceptsMore(string? standing, string next)
    {
        var (before, after) = (ReadOptions(standing), ReadOptions(next));
        return Options.Any(o => o.LargerAcceptsMore ? after[o.Key] > before[o.Key] : after[o.Key] < before[o.Key]);
    }

    /// <summary>The options as the history says them: "largest change of a time 24 hours". Empty for a kind with none.</summary>
    public string InWords(string json)
    {
        var values = ReadOptions(json);
        return string.Join(", ", Options.Select(o =>
            $"{char.ToLowerInvariant(o.Name[0])}{o.Name[1..]} {values[o.Key].ToString(CultureInfo.InvariantCulture)} {o.Unit}"));
    }

    /// <summary>True when a suggestion of <paramref name="kind"/> that proposes <paramref name="fields"/> is this kind's alone to answer.</summary>
    public bool AnswersAll(InterfaceSuggestionKind kind, IEnumerable<string> fields) =>
        kind == Answers && (Fields.Count == 0 || fields.All(Fields.Contains));

    // Keys in the order the kind declares them, so the same choice is the same text.
    private string ToJson(IReadOnlyDictionary<string, int> values) =>
        "{" + string.Join(",", Options.Select(o => $"{JsonSerializer.Serialize(o.Key)}:{values[o.Key].ToString(CultureInfo.InvariantCulture)}")) + "}";
}

/// <summary>
/// The kinds this release declares (A1), each by the inbound message type that brings it. A kind a later release stored a rule for is not
/// here: its rule is skipped, never an error (A27).
/// </summary>
public static class InterfaceAcceptanceRegistry
{
    /// <summary>The option of <see cref="ReportCorrection"/>: how far a corrected time may move the report's.</summary>
    public const string LargestTimeChangeHours = "largest-time-change-hours";

    /// <summary>The draft report of a call that needs one (PR 5c, as built), for the first officer dispatch lists.</summary>
    public static readonly InterfaceAcceptanceKind ReportDraft = new(
        InterfaceAcceptanceKinds.ReportDraft, "Draft reports from calls",
        "A call that dispatch marks as needing a report starts a draft for the first officer on the call, who finishes and submits it as any report.",
        InterfaceSuggestionKind.NewReport);

    /// <summary>Dispatch's correction of the call number or the time received, on the report that took the older value (PR 5d, as built).</summary>
    public static readonly InterfaceAcceptanceKind ReportCorrection = new(
        InterfaceAcceptanceKinds.ReportCorrection, "Dispatch's corrections to reports",
        "A call number or a time received that dispatch corrects goes into the report that took the older value. A corrected address still waits for a person.",
        InterfaceSuggestionKind.ReportChange)
    {
        Fields = [CallForServiceMessage.CallNumber, CallForServiceMessage.ReceivedAt],
        Options = [new(LargestTimeChangeHours, "Largest change of a time", "hours", Default: 24, Minimum: 1, Maximum: 72)],
    };

    /// <summary>Every kind, with the key of the message type that declares it.</summary>
    public static IReadOnlyList<(string MessageTypeKey, InterfaceAcceptanceKind Kind)> All => Declared.Value;

    // Read on first use, not when this class is first touched: the message type names the kinds above, and whichever of the two
    // classes is touched first must find the other's fields set.
    private static readonly Lazy<IReadOnlyList<(string MessageTypeKey, InterfaceAcceptanceKind Kind)>> Declared =
        new(() => [.. CallForServiceMessage.Type.AcceptanceKinds.Select(k => (CallForServiceMessage.Key, k))]);

    /// <summary>The kind with <paramref name="key"/>, or null for one this release does not declare.</summary>
    public static InterfaceAcceptanceKind? Find(string? key) => All.FirstOrDefault(k => k.Kind.Key == key).Kind;

    /// <summary>The key of the message type that declares <paramref name="kind"/>.</summary>
    public static string MessageTypeOf(InterfaceAcceptanceKind kind) => All.First(k => k.Kind.Key == kind.Key).MessageTypeKey;

    /// <summary>The kinds a connector offers: those of the message types it receives. None for one that brings nothing to accept.</summary>
    public static IReadOnlyList<InterfaceAcceptanceKind> OfferedBy(InterfaceConnectorDescriptor connector) =>
        [.. All.Where(k => connector.MessageTypes.Any(t => t.Key == k.MessageTypeKey && t.Direction != InterfaceDirection.Outbound)).Select(k => k.Kind)];

    /// <summary>
    /// What is wrong with the declarations, in plain words; empty when nothing is. A kind names only fields its message type has, an option's
    /// default lies inside its bounds, and no key is used twice.
    /// </summary>
    public static IReadOnlyList<string> Problems(IEnumerable<InterfaceMessageType> types)
    {
        List<string> problems = [];
        HashSet<string> keys = new(StringComparer.Ordinal);
        foreach (var type in types)
            foreach (var kind in type.AcceptanceKinds)
            {
                if (!keys.Add(kind.Key))
                    problems.Add($"The kind {kind.Key} is declared twice.");
                if (kind.Key.Length > InterfaceConnectionAcceptance.KindMaxLength)
                    problems.Add($"The kind {kind.Key} has a key longer than a rule keeps.");
                if (type.Direction == InterfaceDirection.Outbound)
                    problems.Add($"The kind {kind.Key} is declared by {type.Key}, which is not received.");
                foreach (var field in kind.Fields.Where(f => type.Field(f) is null))
                    problems.Add($"The kind {kind.Key} names the field {field}, which {type.Key} does not have.");
                foreach (var option in kind.Options.Where(o => o.Minimum > o.Maximum || o.Default < o.Minimum || o.Default > o.Maximum))
                    problems.Add($"The option {option.Key} of {kind.Key} has a default outside its bounds.");
                if (kind.Options.Select(o => o.Key).Distinct(StringComparer.Ordinal).Count() != kind.Options.Count)
                    problems.Add($"The kind {kind.Key} declares an option twice.");
                if (kind.DefaultOptionsJson.Length > InterfaceConnectionAcceptance.OptionsMaxLength)
                    problems.Add($"The options of {kind.Key} are longer than a rule keeps.");
            }
        return problems;
    }
}
