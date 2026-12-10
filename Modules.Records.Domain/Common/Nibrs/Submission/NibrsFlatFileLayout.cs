using System.Globalization;

namespace Modules.Records.Domain.Common.Nibrs.Submission;

/// <summary>
/// How a value fills its field in the NIBRS flat file (FBI NIBRS Technical Specification 4.2 and 4.3; roadmap 1.15
/// specification D9). A field with no value is blanks, never zeros.
/// </summary>
public enum NibrsFieldFill
{
    /// <summary>
    /// Left-justified with blank right-fill: DE 2 and DE 41 (errors 116, 616, 716), ages (408), alphabetic codes and dates.
    /// </summary>
    Left,

    /// <summary>
    /// Right-justified with zero left-fill, digits only (4.3): numeric codes, sequence numbers, counts, and the header's
    /// segment length, month and year.
    /// </summary>
    Zero,
}

/// <summary>
/// One field of a fixed-width segment, at a 1-based <paramref name="Start"/> for <paramref name="Length"/> characters.
/// <paramref name="Segment"/> is what a refusal on it is about when that is not its layout's (<see cref="NibrsSegments.OfLevel"/>):
/// Texas Segment 8's drug part is property, Segment 9's arrest numbers an arrestee's.
/// </summary>
public sealed record NibrsField(string Name, int Start, int Length, NibrsFieldFill Fill = NibrsFieldFill.Left, string? Segment = null)
{
    /// <summary>The last position the field takes, inclusive.</summary>
    public int End => Start + Length - 1;

    /// <summary>
    /// A field that repeats: <paramref name="count"/> occurrences named "#<paramref name="first"/>" onwards (#1 when not
    /// given), each starting <paramref name="stride"/> characters after the one before (the field's own length when not given).
    /// </summary>
    public static IReadOnlyList<NibrsField> Repeat(string name, int start, int length, int count,
        NibrsFieldFill fill = NibrsFieldFill.Left, int? stride = null, int first = 1, string? segment = null) =>
        Enumerable.Range(0, count)
            .Select(i => new NibrsField($"{name} #{first + i}", start + (i * (stride ?? length)), length, fill, segment))
            .ToList();
}

/// <summary>
/// One segment's position table (roadmap 1.15, D6): its level, its length and every field the writer may set. The writer,
/// the tests' reader and the response loading (a submission's own lines) read positions from here, and the response reader
/// its records' from <see cref="NibrsResponseLayouts"/>; no other code takes a substring of a line. Positions not covered by
/// a field stay blank.
/// </summary>
public sealed class NibrsSegmentLayout
{
    private readonly HashSet<NibrsField> fields;

    public NibrsSegmentLayout(string name, char level, int length, IEnumerable<NibrsField> fields)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(fields);
        if (length is < 1 or > 9999)
            throw new ArgumentOutOfRangeException(nameof(length), length, "A segment is 1 to 9999 characters.");

        var ordered = fields.OrderBy(f => f.Start).ToList();
        var previousEnd = 0;
        foreach (var field in ordered)
        {
            if (field.Length < 1 || field.Start < 1 || field.End > length)
                throw new ArgumentException($"{name}: {field.Name} ({field.Start}-{field.End}) is outside positions 1-{length}.", nameof(fields));
            if (field.Start <= previousEnd)
                throw new ArgumentException($"{name}: {field.Name} overlaps the field before it.", nameof(fields));
            previousEnd = field.End;
        }

        if (ordered.Select(f => f.Name).Distinct(StringComparer.Ordinal).Count() != ordered.Count)
            throw new ArgumentException($"{name}: two fields share a name.", nameof(fields));

        Name = name;
        Level = level;
        Length = length;
        Fields = ordered;
        this.fields = [.. ordered];
    }

    /// <summary>The segment's name and form, for messages: "Level 1 Administrative (0088)".</summary>
    public string Name { get; }

    /// <summary>The Segment Level written at position 5: 0 to 7, or Texas DPS's 8 and 9.</summary>
    public char Level { get; }

    /// <summary>What a refusal on one of its fields is about, unless the field says otherwise (<see cref="NibrsField.Segment"/>).</summary>
    public string Segment => NibrsSegments.OfLevel(Level);

    /// <summary>The Segment Length: every line of this layout is exactly this long.</summary>
    public int Length { get; }

    /// <summary>The fields, in position order.</summary>
    public IReadOnlyList<NibrsField> Fields { get; }

    public bool Contains(NibrsField field) => fields.Contains(field);

    /// <summary>
    /// Reads a line written to this layout back into its fields. Strict, for the writer's own tests: the line must be
    /// exactly <see cref="Length"/> long, carry this layout's length and level in its header, hold blanks wherever no field
    /// is declared, and hold each field as its fill writes it (a left-justified value never starts with a blank, a
    /// zero-filled one is all digits). Anything else is a <see cref="FormatException"/>.
    /// </summary>
    public NibrsSegmentValues Read(string line)
    {
        ArgumentNullException.ThrowIfNull(line);
        if (line.Length != Length)
            throw new FormatException($"{Name}: the line is {line.Length} characters, not {Length}.");

        var covered = new bool[Length];
        var values = new Dictionary<NibrsField, string?>();
        foreach (var field in Fields)
        {
            var raw = line.Substring(field.Start - 1, field.Length);
            values[field] = ReadField(field, raw);
            for (var i = field.Start - 1; i < field.End; i++)
                covered[i] = true;
        }

        for (var i = 0; i < Length; i++)
        {
            if (!covered[i] && line[i] != ' ')
                throw new FormatException($"{Name}: position {i + 1} is not in any field and is not blank.");
        }

        var read = new NibrsSegmentValues(this, values);
        if (read[NibrsSegmentLayouts.Header.SegmentLength] != Length.ToString("0000", CultureInfo.InvariantCulture))
            throw new FormatException($"{Name}: the Segment Length field does not say {Length:0000}.");
        if (read[NibrsSegmentLayouts.Header.SegmentLevel] != Level.ToString())
            throw new FormatException($"{Name}: the Segment Level field does not say {Level}.");
        return read;
    }

    private string? ReadField(NibrsField field, string raw)
    {
        if (raw.All(c => c == ' '))
            return null;

        if (field.Fill == NibrsFieldFill.Zero)
        {
            return raw.All(char.IsAsciiDigit)
                ? raw
                : throw new FormatException($"{Name}: {field.Name} is not right-justified digits.");
        }

        if (raw[0] == ' ')
            throw new FormatException($"{Name}: {field.Name} is not left-justified.");
        var value = raw.TrimEnd(' ');
        return value.Contains(' ', StringComparison.Ordinal)
            ? throw new FormatException($"{Name}: {field.Name} has a blank inside it.")
            : value;
    }
}

/// <summary>The fields of one line as <see cref="NibrsSegmentLayout.Read"/> found them: null where a field is blank.</summary>
public sealed class NibrsSegmentValues
{
    private readonly IReadOnlyDictionary<NibrsField, string?> values;

    internal NibrsSegmentValues(NibrsSegmentLayout layout, IReadOnlyDictionary<NibrsField, string?> values)
    {
        Layout = layout;
        this.values = values;
    }

    public NibrsSegmentLayout Layout { get; }

    /// <summary>The field's value as written, less its blank fill; null when it is blank.</summary>
    public string? this[NibrsField field] =>
        values.TryGetValue(field, out var value)
            ? value
            : throw new ArgumentException($"{Layout.Name} has no field {field.Name}.", nameof(field));

    /// <summary>The values of a repeated field that are not blank, in order.</summary>
    public IReadOnlyList<string> Each(IEnumerable<NibrsField> fields) =>
        fields.Select(f => this[f]).OfType<string>().ToList();
}

/// <summary>
/// Builds one line of a layout: initialized to blanks (4.2), its header's length and level set, then each value placed
/// by its field's fill. A value the field cannot hold is not written: it adds a refusal naming the field (D10), and the
/// writer then writes nothing for the report. Values are never echoed in a refusal.
/// </summary>
internal sealed class NibrsLineBuilder
{
    private readonly char[] chars;
    private readonly NibrsSegmentLayout layout;
    private readonly ICollection<NibrsWriteRefusal> refusals;

    public NibrsLineBuilder(NibrsSegmentLayout layout, ICollection<NibrsWriteRefusal> refusals)
    {
        this.layout = layout;
        this.refusals = refusals;
        chars = new string(' ', layout.Length).ToCharArray();
        Set(NibrsSegmentLayouts.Header.SegmentLength, layout.Length);
        Set(NibrsSegmentLayouts.Header.SegmentLevel, layout.Level.ToString());
    }

    public NibrsLineBuilder Set(NibrsField field, int? value)
    {
        if (value is < 0)
        {
            Refuse(field, "is negative");
            return this;
        }

        return Set(field, value?.ToString(CultureInfo.InvariantCulture));
    }

    public NibrsLineBuilder Set(NibrsField field, long? value)
    {
        if (value is < 0)
        {
            Refuse(field, "is negative");
            return this;
        }

        return Set(field, value?.ToString(CultureInfo.InvariantCulture));
    }

    public NibrsLineBuilder Set(NibrsField field, DateOnly? value) =>
        Set(field, value?.ToString("yyyyMMdd", CultureInfo.InvariantCulture));

    public NibrsLineBuilder Set(NibrsField field, string? value)
    {
        if (!layout.Contains(field))
            throw new InvalidOperationException($"{layout.Name} has no field {field.Name}.");
        if (string.IsNullOrEmpty(value))
            return this;

        if (value.Any(c => c is < '!' or > '~'))
        {
            // Printable ASCII only (D9): a blank inside a value (errors 115, 615, 715), a control character or a letter
            // outside ASCII would shift or corrupt the fixed positions.
            Refuse(field, value.Contains(' ', StringComparison.Ordinal)
                ? "has a blank inside it"
                : "has a character the file can't carry (only letters A to Z, digits and ASCII punctuation)");
            return this;
        }

        if (value.Length > field.Length)
        {
            Refuse(field, $"is longer than its {field.Length} positions");
            return this;
        }

        if (field.Fill == NibrsFieldFill.Zero)
        {
            if (!value.All(char.IsAsciiDigit))
            {
                Refuse(field, "must be digits");
                return this;
            }

            value = value.PadLeft(field.Length, '0');
        }

        value.CopyTo(0, chars, field.Start - 1, value.Length);
        return this;
    }

    /// <summary>
    /// A repeated field's values, left-packed with no gaps between them (T-202, T-402): the first value in occurrence #1.
    /// More values than occurrences is a refusal, never a silent cut.
    /// </summary>
    public NibrsLineBuilder SetEach(IReadOnlyList<NibrsField> fields, IReadOnlyList<string?> values)
    {
        var present = values.Where(v => !string.IsNullOrEmpty(v)).ToList();
        if (present.Count > fields.Count)
        {
            Refuse(fields[0] with { Name = fields[0].Name.Replace(" #1", string.Empty, StringComparison.Ordinal) },
                $"has {present.Count} values; the segment holds {fields.Count}");
            return this;
        }

        for (var i = 0; i < present.Count; i++)
            Set(fields[i], present[i]);
        return this;
    }

    public string Build() => new(chars);

    private void Refuse(NibrsField field, string problem) =>
        refusals.Add(new NibrsWriteRefusal(field.Segment ?? layout.Segment, null, $"{layout.Name}: {field.Name} {problem}."));
}
