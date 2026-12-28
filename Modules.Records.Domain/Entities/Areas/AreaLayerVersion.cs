using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Domain.Entities.Areas;

/// <summary>The file a version was loaded from: what its audit rows keep of it, and never its content.</summary>
/// <param name="Format">One of <see cref="AreaFileFormats"/>.</param>
/// <param name="Sha256">The digest of its bytes, 64 lower-case hexadecimal digits: which file it was, for whoever has it.</param>
public sealed record AreaFile(string Format, string FileName, long Bytes, string Sha256);

/// <summary>
/// The boundaries of an <see cref="AreaLayer"/> from one date on (roadmap 1.12, D14), loaded whole from one file. Nothing in it changes
/// after the load but where it stands: a correction is another version, so what a report was once placed by can always be shown.
/// </summary>
/// <remarks>
/// The versions of a layer never overlap: the one in force on a day is the activated one with the latest date not after it
/// (<see cref="InForceOn"/>; the owner, 22 December 2026). A version may carry any date, before or after those already there; one of the
/// same date as another is activated only in its place, and the replaced one is kept and in force on no day.
/// </remarks>
public sealed class AreaLayerVersion : AggregateRoot, IMultiTenant, IAgencyOwned
{
    public const int FileNameMaxLength = 255;
    public const int MaxAreas = 2_000;

    public const string NotDraftCode = "area.version-not-draft";
    public const string DateTakenCode = "area.version-date-taken";
    public const string ReplacesCode = "area.version-replaces";
    public const string DateCode = "area.version-date";

    /// <summary>The earliest and the latest date a version takes: wide enough for any real one, and no room for a mistyped year.</summary>
    public static readonly DateOnly EarliestDate = new(1900, 1, 1), LatestDate = new(2100, 12, 31);

    private readonly List<Area> _areas = [];
    private readonly List<AreaAddressRange> _addressRanges = [];

    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }
    public Guid LayerId { get; private set; }

    /// <summary>The first day of the agency's calendar the boundaries apply to.</summary>
    public DateOnly EffectiveOn { get; private set; }

    /// <summary>One of <see cref="AreaVersionStatuses"/>.</summary>
    public string Status { get; private set; } = AreaVersionStatuses.Draft;

    /// <summary>One of <see cref="AreaFileFormats"/>.</summary>
    public string Format { get; private set; } = string.Empty;

    public string FileName { get; private set; } = string.Empty;
    public long FileBytes { get; private set; }
    public string FileSha256 { get; private set; } = string.Empty;
    public int AreaCount { get; private set; }
    public int AddressRangeCount { get; private set; }

    /// <summary>How many of the file's features or lines were refused and are not in the version.</summary>
    public int RefusedCount { get; private set; }

    /// <summary>The box around every area with a shape; null when none has one.</summary>
    public double? South { get; private set; }

    public double? West { get; private set; }
    public double? North { get; private set; }
    public double? East { get; private set; }

    public Guid LoadedByUserId { get; private set; }
    public DateTime LoadedAtUtc { get; private set; }
    public Guid? ActivatedByUserId { get; private set; }
    public DateTime? ActivatedAtUtc { get; private set; }

    /// <summary>The version of the same date that took this one's place, after which it is in force on no day.</summary>
    public Guid? ReplacedByVersionId { get; private set; }

    /// <summary>The areas, where they were read with it.</summary>
    public IReadOnlyCollection<Area> Areas => _areas.AsReadOnly();

    /// <summary>The address ranges, where they were read with it.</summary>
    public IReadOnlyCollection<AreaAddressRange> AddressRanges => _addressRanges.AsReadOnly();

    /// <summary>Activated, and not replaced since by one of its own date: it has days it is in force on.</summary>
    public bool Counts => Status != AreaVersionStatuses.Draft && ReplacedByVersionId is null;

    private AreaLayerVersion() { } // EF

    /// <summary>What a file held, as a draft.</summary>
    /// <param name="areas">At least one, each code once whatever its case.</param>
    /// <param name="refusedCount">What of the file was refused and left out.</param>
    public static AreaLayerVersion Load(
        AreaLayer layer, DateOnly effectiveOn, AreaFile file, IReadOnlyCollection<AreaContent> areas,
        IReadOnlyCollection<AddressRangeContent> addressRanges, int refusedCount, Guid userId, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(layer);
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(areas);
        ArgumentNullException.ThrowIfNull(addressRanges);
        if (effectiveOn < EarliestDate || effectiveOn > LatestDate)
            throw new DomainException(DateCode, $"The date a version takes effect is from {EarliestDate:yyyy} to {LatestDate:yyyy}.");
        if (areas.Count is 0 or > MaxAreas)
            throw new DomainException("area.version-areas", $"A version holds 1 to {MaxAreas:N0} areas.");
        var codes = areas.Select(a => a.Code).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (codes.Count != areas.Count)
            throw new DomainException("area.version-codes", "Each area of a version has a code of its own.");
        if (addressRanges.Any(r => !codes.Contains(r.AreaCode)))
            throw new DomainException("area.version-codes", "An address range belongs to an area of its version.");

        var boxes = areas.Select(a => a.Box).OfType<AreaBox>().ToList();
        var version = new AreaLayerVersion
        {
            Id = Guid.NewGuid(),
            JurisdictionId = layer.JurisdictionId,
            AgencyId = layer.AgencyId,
            LayerId = layer.Id,
            EffectiveOn = effectiveOn,
            Format = AreaFileFormats.Find(file.Format) ?? throw new DomainException("area.version-format", "Say what the file holds."),
            FileName = file.FileName,
            FileBytes = file.Bytes,
            FileSha256 = file.Sha256,
            AreaCount = areas.Count,
            AddressRangeCount = addressRanges.Count,
            RefusedCount = refusedCount,
            LoadedByUserId = userId,
            LoadedAtUtc = nowUtc,
        };
        if (boxes.Count > 0)
            (version.South, version.West, version.North, version.East) =
                (boxes.Min(b => b.South), boxes.Min(b => b.West), boxes.Max(b => b.North), boxes.Max(b => b.East));
        version._areas.AddRange(areas.Select(a => new Area(version, a)));
        version._addressRanges.AddRange(addressRanges.Select(r => new AreaAddressRange(version, r)));
        version.AddDomainEvent(version.Changed(AreaVersionChanges.Loaded, layer));
        return version;
    }

    /// <summary>
    /// Puts the draft in force from its date. The layer's activated versions are then <see cref="AreaVersionStatuses.Superseded"/> but the
    /// one with the latest date.
    /// </summary>
    /// <param name="others">Every other version of the layer.</param>
    /// <param name="replacesVersionId">The version of the same date whose place it takes: said by the caller, never guessed.</param>
    public void Activate(AreaLayer layer, IReadOnlyCollection<AreaLayerVersion> others, Guid? replacesVersionId, Guid userId, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(layer);
        ArgumentNullException.ThrowIfNull(others);
        if (Status != AreaVersionStatuses.Draft)
            throw NotDraft("activated");
        var counting = others.Where(v => v.LayerId == LayerId && v.Id != Id && v.Counts).ToList();
        var sameDate = counting.FirstOrDefault(v => v.EffectiveOn == EffectiveOn);
        if (sameDate is null && replacesVersionId is not null)
            throw new DomainException(ReplacesCode, "The version to replace is not the one that takes effect on the same date. Look at the layer's versions again.");
        if (sameDate is not null && replacesVersionId is null)
            throw new DomainException(DateTakenCode,
                $"Another version of the layer takes effect on {EffectiveOn:yyyy-MM-dd} already. Say that this one replaces it, or load the file with another date.");
        if (sameDate is not null && sameDate.Id != replacesVersionId)
            throw new DomainException(ReplacesCode, "The version to replace is not the one that takes effect on the same date. Look at the layer's versions again.");

        if (sameDate is not null)
        {
            sameDate.ReplacedByVersionId = Id;
            sameDate.Status = AreaVersionStatuses.Superseded;
            counting.Remove(sameDate);
        }
        (ActivatedByUserId, ActivatedAtUtc) = (userId, nowUtc);
        counting.Add(this);
        var last = counting.MaxBy(v => v.EffectiveOn);
        foreach (var version in counting)
            version.Status = version == last ? AreaVersionStatuses.Active : AreaVersionStatuses.Superseded;
        AddDomainEvent(Changed(AreaVersionChanges.Activated, layer, sameDate?.Id));
    }

    /// <summary>Records the deletion of a draft; the caller then removes it, and its areas go with it.</summary>
    public void MarkDeleted(AreaLayer layer)
    {
        ArgumentNullException.ThrowIfNull(layer);
        if (Status != AreaVersionStatuses.Draft)
            throw NotDraft("deleted");
        AddDomainEvent(Changed(AreaVersionChanges.Deleted, layer));
    }

    /// <summary>The version of a layer in force on a day, or null before the first one's date.</summary>
    public static AreaLayerVersion? InForceOn(IEnumerable<AreaLayerVersion> versions, DateOnly day) =>
        versions.Where(v => v.Counts && v.EffectiveOn <= day).MaxBy(v => v.EffectiveOn);

    /// <summary>
    /// The version a report of that day is placed by: the one in force on it, or for a day before the layer's first date the first one, which
    /// is later than the report (D21). Null only for a layer with none.
    /// </summary>
    public static AreaLayerVersion? ForReportOn(IEnumerable<AreaLayerVersion> versions, DateOnly eventDay)
    {
        var counting = versions.Where(v => v.Counts).ToList();
        return InForceOn(counting, eventDay) ?? counting.MinBy(v => v.EffectiveOn);
    }

    /// <summary>
    /// The last day this one is in force on, by the versions of its layer; null when no later one ends it. Asked only of one that
    /// <see cref="Counts"/>.
    /// </summary>
    public DateOnly? InForceThrough(IEnumerable<AreaLayerVersion> versions) =>
        versions.Where(v => v.Counts && v.EffectiveOn > EffectiveOn).Min(v => (DateOnly?)v.EffectiveOn)?.AddDays(-1);

    private static DomainException NotDraft(string what) =>
        new(NotDraftCode, $"Only a draft can be {what}. Reports may have been placed by this version, so it stays as it is: load a new one.");

    private AreaVersionChangedDomainEvent Changed(string change, AreaLayer layer, Guid? replacedVersionId = null) => new(
        Id, LayerId, AgencyId, change, layer.Name, EffectiveOn, Format, FileName, FileBytes, FileSha256, AreaCount, RefusedCount, replacedVersionId);
}
