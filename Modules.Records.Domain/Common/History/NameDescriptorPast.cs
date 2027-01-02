namespace Modules.Records.Domain.Common.History;

/// <summary>
/// What the history of a person says of the five descriptors, as a report's description takes its place in it (roadmap 1.29, D12). Read by whoever records one:
/// the record itself holds only what it shows.
/// </summary>
public sealed class NameDescriptorPast
{
    /// <summary>One fact of a descriptor.</summary>
    /// <param name="Day">The day it counts from among the others; null where nothing is known.</param>
    /// <param name="Value">Null: the field was emptied.</param>
    /// <param name="IsOpen">The record can show it: not undone, closed or from a sealed report.</param>
    public sealed record Said(DateOnly? Day, string? Value, SourceReport? Source, bool IsOpen);

    private readonly DateOnly _madeOn;
    private readonly IReadOnlyDictionary<string, IReadOnlyList<Said>> _said;
    private readonly bool _fromSealed;

    /// <param name="madeOn">The day the record was made: what it shows without a fact counts from it.</param>
    /// <param name="said">The facts of each field by its property, in the order that decides what the record shows. None of a field: it has shown the same since it was made.</param>
    /// <param name="fromSealed">The report that the description comes from is sealed: nobody is shown what it gives.</param>
    public NameDescriptorPast(DateOnly madeOn, IReadOnlyDictionary<string, IReadOnlyList<Said>> said, bool fromSealed = false)
    {
        ArgumentNullException.ThrowIfNull(said);
        (_madeOn, _said, _fromSealed) = (madeOn, said, fromSealed);
    }

    /// <summary>
    /// The value as it joins the history; null where that says so already: somebody typed from no report what was in effect that day, or the report gave the
    /// same for that day before. What another report gives again is kept, so that it stands when the first report goes. And what somebody typed is kept where the
    /// record shows something else than its history says, so that it does show what was typed.
    /// </summary>
    /// <param name="shown">What the record shows now.</param>
    internal IndexFactGiven? Adds(string property, string value, DateOnly day, SourceReport? source, string? shown)
    {
        var said = _said.GetValueOrDefault(property) ?? [];
        var open = said.Count > 0 ? said.Where(s => s.IsOpen).ToList() : shown is null ? [] : [new Said(_madeOn, shown, Source: null, IsOpen: true)];
        var inEffect = open.LastOrDefault(s => !(s.Day > day))?.Value;
        var isShown = !_fromSealed && !(open.LastOrDefault()?.Day > day);
        if (source is null ? inEffect == value && !(isShown && shown != value) : said.Any(s => s.Source == source && s.Day == day && s.Value == value))
            return null;
        return new IndexFactGiven(Guid.NewGuid(), property, value, day, source, isShown, inEffect);
    }
}
