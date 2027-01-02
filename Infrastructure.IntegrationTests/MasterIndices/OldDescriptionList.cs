using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.History;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.MasterIndices;

/// <summary>
/// The list of descriptions of one name as the release before roadmap 1.29 PR 2b-1 wrote it: every row holds all five values, and what a report did not give is
/// carried on from the row that was in effect on its day, without those of the reports that were sealed then.
/// </summary>
/// <param name="plant">Writes a row (<c>MasterIndexHarness.PlantOldDescriptionAsync</c>).</param>
public sealed class OldDescriptionList(Func<DateTime, DateTime, NameDescriptors, SourceReport?, Task<Guid>> plant)
{
    private readonly List<(DateTime Day, DateTime At, NameDescriptors Said, SourceReport? Source)> _rows = [];

    /// <summary>The reports that are sealed as the next rows are written.</summary>
    public HashSet<Guid> Sealed { get; } = [];

    /// <summary>What the name shows, as that release had it.</summary>
    public NameDescriptors Shown { get; private set; } = NameDescriptors.None;

    /// <summary>What the name said when it was made.</summary>
    public Task<Guid> FirstAsync(DateTime madeAtUtc, NameDescriptors said) => WriteAsync(DayOf(madeAtUtc), madeAtUtc, said, null);

    public Task<Guid> ReportAsync(DateTime day, DateTime at, NameDescriptors reported, SourceReport source)
    {
        var inEffect = Open(source).LastOrDefault(r => r.Day <= day.Date).Said ?? NameDescriptors.None;
        return WriteAsync(day.Date, at, new(
            reported.HeightInches ?? inEffect.HeightInches, reported.WeightLbs ?? inEffect.WeightLbs, reported.HairColorId ?? inEffect.HairColorId,
            reported.EyeColorId ?? inEffect.EyeColorId, reported.SkinToneId ?? inEffect.SkinToneId), source);
    }

    /// <summary>An edit of the record, or a merge: the whole form is saved.</summary>
    public Task<Guid> EditAsync(DateTime at, Func<NameDescriptors, NameDescriptors> change)
    {
        var newest = Open(null).Select(r => r.Day).LastOrDefault();
        return WriteAsync(newest > DayOf(at) ? newest : DayOf(at), at, change(Shown), null);
    }

    private static DateTime DayOf(DateTime utc) => new AgencyCalendar(utc, AgencyTimeZone.FromConfigValue(null)).Today;

    /// <summary>A seal was put on or came off: the name shows the newest row that is open.</summary>
    public void ShowAgain() => Shown = Open(null).LastOrDefault().Said ?? NameDescriptors.None;

    private IEnumerable<(DateTime Day, DateTime At, NameDescriptors Said, SourceReport? Source)> Open(SourceReport? source) =>
        _rows.Where(r => source is not null && Sealed.Contains(source.OwnerId) || r.Source is null || !Sealed.Contains(r.Source.OwnerId)).OrderBy(r => r.Day).ThenBy(r => r.At);

    private async Task<Guid> WriteAsync(DateTime day, DateTime at, NameDescriptors said, SourceReport? source)
    {
        _rows.Add((day, at, said, source));
        if (source is null || !Sealed.Contains(source.OwnerId))
            ShowAgain();
        return await plant(day, at, said, source);
    }
}
