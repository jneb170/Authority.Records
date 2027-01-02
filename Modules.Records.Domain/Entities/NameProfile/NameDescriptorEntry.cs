using System.Globalization;
using Modules.Records.Domain.Common.History;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// A person's physical description as of a date, as it was kept until roadmap 1.29: all five values in one row, those that the report had not given carried on
/// from the row before. Nothing writes one any more but the release before, and nothing reads them but the copy into the facts.
/// </summary>
public sealed class NameDescriptorEntry : DatedHistoryEntry
{
    public int? HeightInches { get; private set; }
    public int? WeightLbs { get; private set; }
    public Guid? HairColorId { get; private set; }
    public Guid? EyeColorId { get; private set; }
    public Guid? SkinToneId { get; private set; }

    private NameDescriptorEntry() { } // EF Core materialization

    public NameDescriptors Descriptors => new(HeightInches, WeightLbs, HairColorId, EyeColorId, SkinToneId);

    public override bool HasSameValueAs(DatedHistoryEntry other) =>
        other is NameDescriptorEntry entry && entry.Descriptors == Descriptors;
}

/// <summary>The descriptor values of a person at one time. Null means not known.</summary>
public sealed record NameDescriptors(
    int? HeightInches,
    int? WeightLbs,
    Guid? HairColorId,
    Guid? EyeColorId,
    Guid? SkinToneId)
{
    public static readonly NameDescriptors None = new(null, null, null, null, null);

    public bool IsEmpty => this == None;

    /// <summary>The name's properties that make up a description, in the order they are read.</summary>
    public static readonly IReadOnlyList<string> Properties =
        [nameof(HeightInches), nameof(WeightLbs), nameof(HairColorId), nameof(EyeColorId), nameof(SkinToneId)];

    /// <summary>The values there are, by their property, as a fact writes them (roadmap 1.29).</summary>
    public IReadOnlyList<(string Property, string Value)> Values => Properties.Select(p => (Property: p, Value: Find(p)!)).Where(x => x.Value is not null).ToList();

    /// <param name="find">A value by its property, as a fact writes it; null where it is not known.</param>
    public static NameDescriptors Of(Func<string, string?> find)
    {
        ArgumentNullException.ThrowIfNull(find);
        return new(Number(nameof(HeightInches)), Number(nameof(WeightLbs)), Id(nameof(HairColorId)), Id(nameof(EyeColorId)), Id(nameof(SkinToneId)));

        int? Number(string property) => find(property) is { } value ? int.Parse(value, CultureInfo.InvariantCulture) : null;
        Guid? Id(string property) => find(property) is { } value ? Guid.Parse(value) : null;
    }

    /// <summary>One of <see cref="Properties"/> as a fact writes it; null where it is not known.</summary>
    public string? Find(string property) => property switch
    {
        nameof(HeightInches) => HeightInches?.ToString(CultureInfo.InvariantCulture),
        nameof(WeightLbs) => WeightLbs?.ToString(CultureInfo.InvariantCulture),
        nameof(HairColorId) => HairColorId?.ToString("D"),
        nameof(EyeColorId) => EyeColorId?.ToString("D"),
        nameof(SkinToneId) => SkinToneId?.ToString("D"),
        _ => throw new ArgumentException($"'{property}' is no part of a description.", nameof(property)),
    };
}
