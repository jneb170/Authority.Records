using Modules.Records.Domain.Common.History;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// A person's physical description as of a date: height, weight, hair, eyes and skin tone.
/// Descriptions change (hair is dyed, weight changes), so each change is kept with the date it
/// took effect, who recorded it and the report that gave it. The newest entry is what the
/// name's own descriptor fields show.
/// </summary>
public sealed class NameDescriptorEntry : DatedHistoryEntry
{
    public int? HeightInches { get; private set; }
    public int? WeightLbs { get; private set; }
    public Guid? HairColorId { get; private set; }
    public Guid? EyeColorId { get; private set; }
    public Guid? SkinToneId { get; private set; }

    private NameDescriptorEntry() { } // EF Core materialization

    internal NameDescriptorEntry(
        Guid jurisdictionId,
        Guid nameId,
        DateTime effectiveDate,
        Guid recordedByUserId,
        SourceReport? source,
        NameDescriptors descriptors,
        DateTime? recordedAtUtc = null)
        : base(jurisdictionId, nameId, effectiveDate, recordedByUserId, source, recordedAtUtc)
    {
        HeightInches = descriptors.HeightInches;
        WeightLbs = descriptors.WeightLbs;
        HairColorId = descriptors.HairColorId;
        EyeColorId = descriptors.EyeColorId;
        SkinToneId = descriptors.SkinToneId;
    }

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

    /// <summary>These values, with any not given filled from <paramref name="fallback"/>.</summary>
    public NameDescriptors Over(NameDescriptors? fallback) => fallback is null
        ? this
        : new(
            HeightInches ?? fallback.HeightInches,
            WeightLbs ?? fallback.WeightLbs,
            HairColorId ?? fallback.HairColorId,
            EyeColorId ?? fallback.EyeColorId,
            SkinToneId ?? fallback.SkinToneId);
}
