using System.Text.Json;
using System.Text.Json.Serialization;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Primitives;

namespace Modules.Records.Domain.Entities.Interfaces;

/// <summary>Where a version of a mapping stands (roadmap 1G.0, "Mapping and crosswalks").</summary>
public enum InterfaceMappingStatus
{
    /// <summary>Being written: it changes nothing until it is put live.</summary>
    Draft = 0,

    /// <summary>The version the inbound worker uses for its connection and message type: at most one at a time.</summary>
    Live,

    /// <summary>Was live, and a later version took its place. Kept, and can be copied into a new draft (rolling back).</summary>
    Earlier,

    /// <summary>A draft that was given up without going live. Kept, so its number is never used again.</summary>
    Discarded,
}

/// <summary>The named patterns a date and time is read with (D37: chosen from a list, never typed as a format string).</summary>
public enum InterfaceDatePattern
{
    Unspecified = 0,

    /// <summary>ISO 8601: <c>2026-12-21T14:30</c>, with seconds, fractions, <c>Z</c> or an offset when the source gives them.</summary>
    Iso8601,

    /// <summary><c>12/21/2026 14:30</c>, with or without seconds.</summary>
    MonthDayYear24Hour,

    /// <summary><c>12/21/2026 2:30 PM</c>, with or without seconds.</summary>
    MonthDayYear12Hour,

    /// <summary><c>20261221143000</c> or <c>202612211430</c>.</summary>
    Compact,

    /// <summary>
    /// Whole seconds since 1 January 1970, UTC, written in nine or ten digits: an instant, so no time zone applies. A
    /// shorter run of digits is not read (it is a clock time or a date).
    /// </summary>
    UnixSeconds,
}

/// <summary>The fixed list of unit changes (D37): each gives a whole number in our unit.</summary>
public enum InterfaceUnitConversion
{
    Unspecified = 0,

    /// <summary>Feet and inches (<c>5'10"</c>, <c>5-10</c>, <c>5 ft 10 in</c>, <c>510</c>) to inches.</summary>
    FeetAndInchesToInches,

    /// <summary>Centimetres to inches.</summary>
    CentimetersToInches,

    /// <summary>Kilograms to pounds.</summary>
    KilogramsToPounds,
}

/// <summary>How the case and spacing change sets the letters' case.</summary>
public enum InterfaceLetterCase
{
    AsGiven = 0,
    Upper,
    Lower,
    Title,
}

/// <summary>
/// One change of the fixed list (roadmap 1G.0, D37, "Mapping and crosswalks"): how one of our fields is made from the
/// source's. The set is closed: there is no formula, script or expression, and no change runs anything the mapping holds.
/// Each change names the source's fields it reads by their names as the connector read them.
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "change")]
[JsonDerivedType(typeof(InterfaceCopyChange), "copy")]
[JsonDerivedType(typeof(InterfaceCombineChange), "combine")]
[JsonDerivedType(typeof(InterfaceSplitChange), "split")]
[JsonDerivedType(typeof(InterfaceDateTimeChange), "date-time")]
[JsonDerivedType(typeof(InterfaceUnitsChange), "units")]
[JsonDerivedType(typeof(InterfaceCaseAndSpacingChange), "case-and-spacing")]
[JsonDerivedType(typeof(InterfaceConstantChange), "constant")]
[JsonDerivedType(typeof(InterfaceCrosswalkChange), "crosswalk")]
public abstract record InterfaceMappingChange
{
    /// <summary>The longest name of a source's field a change may name.</summary>
    public const int FieldNameMaxLength = 200;

    /// <summary>The longest separator.</summary>
    public const int SeparatorMaxLength = 10;

    /// <summary>The longest constant.</summary>
    public const int ConstantMaxLength = 500;

    /// <summary>The most source fields one combine reads.</summary>
    public const int CombineMaxFields = 10;

    private protected InterfaceMappingChange() { }

    /// <summary>The source's fields it reads.</summary>
    public abstract IReadOnlyList<string> Reads();

    /// <summary>What is wrong with it in itself, in plain words, or null. Whether it suits our field is the message type's.</summary>
    public abstract string? Problem();

    private protected static string? FieldProblem(string? name, string what = "the source's field")
    {
        if (string.IsNullOrWhiteSpace(name))
            return $"name {what}";
        if (name.Length > FieldNameMaxLength)
            return $"{what} has a name over {FieldNameMaxLength} characters";
        if (name.Any(char.IsControl))
            return $"{what} has a name holding a control character";
        return null;
    }
}

/// <summary>Copy: their value as it is, trimmed.</summary>
public sealed record InterfaceCopyChange(string From) : InterfaceMappingChange
{
    public override IReadOnlyList<string> Reads() => [From];
    public override string? Problem() => FieldProblem(From);
}

/// <summary>Combine: two or more of their fields into one of ours, the values that are not empty joined by <see cref="Separator"/>.</summary>
public sealed record InterfaceCombineChange(IReadOnlyList<string> From, string Separator) : InterfaceMappingChange
{
    public override IReadOnlyList<string> Reads() => From ?? [];

    public override string? Problem()
    {
        if (From is null || From.Count < 2 || From.Count > CombineMaxFields)
            return $"combine 2 to {CombineMaxFields} of the source's fields";
        if (From.Select(f => FieldProblem(f)).FirstOrDefault(p => p is not null) is { } problem)
            return problem;
        if (Separator is null || Separator.Length > SeparatorMaxLength || Separator.Any(char.IsControl))
            return $"the separator is at most {SeparatorMaxLength} characters, none of them a control character";
        return null;
    }
}

/// <summary>
/// Split: one of their fields into several of ours, one line for each of ours: either the part numbered <see cref="Part"/>
/// (from 1) between <see cref="Separator"/>s, or <see cref="Length"/> characters from position <see cref="Start"/> (from 1).
/// </summary>
public sealed record InterfaceSplitChange(string From, string? Separator, int? Part, int? Start, int? Length) : InterfaceMappingChange
{
    /// <summary>The most parts or characters a split reaches into.</summary>
    public const int MaxPosition = 1000;

    public override IReadOnlyList<string> Reads() => [From];

    public override string? Problem()
    {
        if (FieldProblem(From) is { } problem)
            return problem;
        var bySeparator = Separator is not null || Part is not null;
        var byPosition = Start is not null || Length is not null;
        if (bySeparator == byPosition)
            return "split either by a separator and a part, or by a start and a length";
        if (bySeparator)
        {
            if (string.IsNullOrEmpty(Separator) || Separator.Length > SeparatorMaxLength || Separator.Any(char.IsControl))
                return $"the separator is 1 to {SeparatorMaxLength} characters, none of them a control character";
            if (Part is not (>= 1 and <= MaxPosition))
                return $"the part is 1 to {MaxPosition}";
            return null;
        }
        if (Start is not (>= 1 and <= MaxPosition) || Length is not (>= 1 and <= MaxPosition))
            return $"the start and the length are 1 to {MaxPosition}";
        return null;
    }
}

/// <summary>
/// Date and time: their value read with a named pattern; a time without an offset is read in <see cref="TimeZoneId"/>, or the
/// agency's time zone when that is null, and an hour that occurs twice at the end of daylight saving is read as the first.
/// </summary>
public sealed record InterfaceDateTimeChange(string From, InterfaceDatePattern Pattern, string? TimeZoneId) : InterfaceMappingChange
{
    public const int TimeZoneIdMaxLength = 64;

    public override IReadOnlyList<string> Reads() => [From];

    public override string? Problem()
    {
        if (FieldProblem(From) is { } problem)
            return problem;
        if (Pattern == InterfaceDatePattern.Unspecified || !Enum.IsDefined(Pattern))
            return "choose the pattern the source writes its dates in";
        if (TimeZoneId is not null && (TimeZoneId.Length is 0 or > TimeZoneIdMaxLength || TimeZoneId.Any(char.IsControl)))
            return "choose a time zone by its name";
        return null;
    }
}

/// <summary>Units: their measure to ours, from the fixed list, as a whole number.</summary>
public sealed record InterfaceUnitsChange(string From, InterfaceUnitConversion Conversion) : InterfaceMappingChange
{
    public override IReadOnlyList<string> Reads() => [From];

    public override string? Problem() =>
        FieldProblem(From)
        ?? (Conversion == InterfaceUnitConversion.Unspecified || !Enum.IsDefined(Conversion) ? "choose the units to change from" : null);
}

/// <summary>Case and spacing: upper, lower or title case; spaces collapsed; punctuation taken out of a number.</summary>
public sealed record InterfaceCaseAndSpacingChange(string From, InterfaceLetterCase Case, bool CollapseSpaces, bool RemovePunctuation)
    : InterfaceMappingChange
{
    public override IReadOnlyList<string> Reads() => [From];

    public override string? Problem()
    {
        if (FieldProblem(From) is { } problem)
            return problem;
        if (!Enum.IsDefined(Case))
            return "choose upper, lower, title or the case as given";
        if (Case == InterfaceLetterCase.AsGiven && !CollapseSpaces && !RemovePunctuation)
            return "choose a case, collapsing spaces or taking out punctuation";
        return null;
    }
}

/// <summary>Constant: <see cref="Value"/> when their field (<see cref="From"/>, if named) is empty; their value, trimmed, otherwise.</summary>
public sealed record InterfaceConstantChange(string? From, string Value) : InterfaceMappingChange
{
    public override IReadOnlyList<string> Reads() => From is null ? [] : [From];

    public override string? Problem()
    {
        if (From is not null && FieldProblem(From) is { } problem)
            return problem;
        if (string.IsNullOrWhiteSpace(Value) || Value.Length > ConstantMaxLength || Value.Any(char.IsControl))
            return $"the constant is 1 to {ConstantMaxLength} characters, none of them a control character";
        return null;
    }
}

/// <summary>Crosswalk: their code to one of ours, through the connection's crosswalk for our field's code list.</summary>
public sealed record InterfaceCrosswalkChange(string From) : InterfaceMappingChange
{
    public override IReadOnlyList<string> Reads() => [From];
    public override string? Problem() => FieldProblem(From);
}

/// <summary>One line of a mapping: our field <see cref="To"/> and the change that makes it.</summary>
public sealed record InterfaceMappingLine(string To, InterfaceMappingChange Change);

/// <summary>
/// One version of a mapping (roadmap 1G.0, D2, D9, D35, D37; "Mapping and crosswalks"): how one connection's received items
/// become one of our message types. A connection keeps a numbered series of versions per message type: one
/// <see cref="InterfaceMappingStatus.Live"/> at most, which the inbound worker uses; one
/// <see cref="InterfaceMappingStatus.Draft"/> at most, which changes nothing until it is put live; and the earlier and
/// discarded ones, kept. Rolling back is a new draft that copies an earlier version, put live like any other.
/// </summary>
/// <remarks>
/// <para>
/// A draft's lines are checked in themselves here, and against the message type's fields by the application (the fields
/// are ours and live in the message type catalog): a draft may be incomplete while it is written, and goes live only when
/// complete. Putting one live takes <c>interface.activate</c>, and with the agency's second-person setting on, the person
/// who last edited the draft cannot (D35), as for a connection.
/// </para>
/// <para>
/// A mapping holds no record and no person: their field names and our field names, the changes, and constants an
/// administrator typed. It is never deleted. <see cref="Revision"/> counts its edits, for the editor's version check; its
/// connection's row version is touched by every change of its mappings, so two changes to one connection's mappings at once
/// are a conflict.
/// </para>
/// </remarks>
public sealed class InterfaceMapping : AggregateRoot, IMultiTenant, IAgencyOwned
{
    public const int StatusMaxLength = 16;

    /// <summary>The most lines one version holds: more than any message type has fields.</summary>
    public const int MaxLines = 100;

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }
    public Guid ConnectionId { get; private set; }
    public string MessageTypeKey { get; private set; } = string.Empty;
    public int MessageTypeVersion { get; private set; }

    /// <summary>Its number in its connection's series for its message type, from 1. Never used again.</summary>
    public int Number { get; private set; }

    public InterfaceMappingStatus Status { get; private set; }

    /// <summary>The version it was copied from (a roll back, or an edit of the live one); null when started empty.</summary>
    public int? CopiedFromNumber { get; private set; }

    /// <summary>The lines, as stored. Read <see cref="Lines"/>.</summary>
    public string LinesJson { get; private set; } = "[]";

    /// <summary>How many times its lines were saved: the editor's version check.</summary>
    public long Revision { get; private set; }

    /// <summary>Who made the draft or last saved its lines: the person D35 keeps from putting it live.</summary>
    public Guid LastEditedByUserId { get; private set; }

    public DateTime LastEditedUtc { get; private set; }
    public Guid? WentLiveByUserId { get; private set; }
    public DateTime? WentLiveUtc { get; private set; }

    /// <summary>When it stopped being live (a later version took its place) or was discarded.</summary>
    public DateTime? EndedUtc { get; private set; }

    private InterfaceMapping() { } // EF Core materialization.

    /// <summary>Its lines.</summary>
    public IReadOnlyList<InterfaceMappingLine> Lines =>
        JsonSerializer.Deserialize<List<InterfaceMappingLine>>(LinesJson, Json) ?? [];

    /// <summary>
    /// A new draft, numbered <paramref name="number"/> in its connection's series for the message type, holding
    /// <paramref name="lines"/> (an earlier version's when it is a copy, <paramref name="copiedFromNumber"/>).
    /// </summary>
    public static InterfaceMapping Draft(
        Guid jurisdictionId, Guid agencyId, Guid connectionId, string messageTypeKey, int messageTypeVersion, int number,
        IReadOnlyList<InterfaceMappingLine> lines, int? copiedFromNumber, Guid byUserId, DateTime atUtc)
    {
        if (jurisdictionId == Guid.Empty || agencyId == Guid.Empty || connectionId == Guid.Empty)
            throw new ArgumentException("A mapping belongs to a connection of an agency.");
        if (string.IsNullOrWhiteSpace(messageTypeKey) || messageTypeKey.Length > InterfaceMessage.MessageTypeKeyMaxLength || messageTypeVersion < 1)
            throw new ArgumentException("A mapping is of one message type and version.");
        if (number < 1 || copiedFromNumber is < 1 || copiedFromNumber >= number)
            throw new ArgumentException("A mapping's number follows the versions before it.");

        return new InterfaceMapping
        {
            Id = Guid.NewGuid(),
            JurisdictionId = jurisdictionId,
            AgencyId = agencyId,
            ConnectionId = connectionId,
            MessageTypeKey = messageTypeKey,
            MessageTypeVersion = messageTypeVersion,
            Number = number,
            Status = InterfaceMappingStatus.Draft,
            CopiedFromNumber = copiedFromNumber,
            LinesJson = Serialized(lines),
            LastEditedByUserId = byUserId,
            LastEditedUtc = atUtc,
        };
    }

    /// <summary>Replaces a draft's lines. A draft only: a version that went live never changes.</summary>
    public void SaveLines(IReadOnlyList<InterfaceMappingLine> lines, Guid byUserId, DateTime atUtc)
    {
        EnsureDraft("change its lines");
        LinesJson = Serialized(lines);
        Revision++;
        LastEditedByUserId = byUserId;
        LastEditedUtc = atUtc;
    }

    /// <summary>
    /// Puts a draft live (D35): refused to the person who last edited it when the agency requires a second person. The
    /// caller has checked the lines against the message type, and ends the version live before (<see cref="Supersede"/>).
    /// </summary>
    public void PutLive(bool secondPersonRequired, Guid byUserId, DateTime atUtc)
    {
        EnsureDraft("put it live");
        if (secondPersonRequired && LastEditedByUserId == byUserId)
            throw new DomainException("interface.second-person",
                "Your agency requires a second person to put a change live, and you made the last change to this mapping.");
        Status = InterfaceMappingStatus.Live;
        Revision++;
        WentLiveByUserId = byUserId;
        WentLiveUtc = atUtc;
    }

    /// <summary>The live version gives way to a later one; it is kept as an earlier version.</summary>
    public void Supersede(DateTime atUtc)
    {
        if (Status != InterfaceMappingStatus.Live)
            throw new InvalidOperationException($"Mapping {Id} is {Status}, not live.");
        Status = InterfaceMappingStatus.Earlier;
        Revision++;
        EndedUtc = atUtc;
    }

    /// <summary>Gives a draft up. It is kept, so its number is never used again.</summary>
    public void Discard(DateTime atUtc)
    {
        EnsureDraft("discard it");
        Status = InterfaceMappingStatus.Discarded;
        Revision++;
        EndedUtc = atUtc;
    }

    /// <summary>A mapping is never deleted: a draft is discarded, a live version gives way to a later one.</summary>
    public override void SoftDelete(Guid userId) =>
        throw new DomainException("interface.mapping.never-deleted", "A mapping is never deleted. Discard a draft, or put another version live.");

    /// <summary>What is wrong with <paramref name="lines"/> in themselves, in plain words; empty when nothing is.</summary>
    public static IReadOnlyList<string> Problems(IReadOnlyList<InterfaceMappingLine>? lines)
    {
        if (lines is null)
            return ["it has no lines"];
        var problems = new List<string>();
        if (lines.Count > MaxLines)
            problems.Add($"it has more than {MaxLines} lines");
        foreach (var (line, index) in lines.Select((l, i) => (l, i + 1)))
        {
            if (line?.Change is null || string.IsNullOrWhiteSpace(line.To) || line.To.Length > InterfaceMappingChange.FieldNameMaxLength)
                problems.Add($"line {index} names no field of ours or no change");
            else if (line.Change.Problem() is { } problem)
                problems.Add($"line {index}: {problem}");
        }
        var twice = lines.Where(l => l?.To is not null).GroupBy(l => l.To, StringComparer.Ordinal).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
        if (twice.Count > 0)
            problems.Add("more than one line makes " + string.Join(", ", twice));
        return problems;
    }

    private static string Serialized(IReadOnlyList<InterfaceMappingLine> lines)
    {
        if (Problems(lines) is { Count: > 0 } problems)
            throw new DomainException("interface.mapping.lines", "The mapping cannot be saved: " + string.Join("; ", problems) + ".");
        return JsonSerializer.Serialize(lines.ToList(), Json);
    }

    private void EnsureDraft(string what)
    {
        if (Status != InterfaceMappingStatus.Draft)
            throw new DomainException("interface.mapping.not-draft",
                $"Only a draft can {what}. Start a new draft from this version instead.");
    }
}
