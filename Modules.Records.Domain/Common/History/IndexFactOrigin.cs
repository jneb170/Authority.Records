namespace Modules.Records.Domain.Common.History;

/// <summary>What the record says of a change under way that the save can't know (roadmap 1.29, D4): that it is a merge, or takes a proposed update.</summary>
public sealed record IndexFactOrigin
{
    /// <summary>One of <see cref="IndexFactOrigins"/>.</summary>
    public string Code { get; }

    public Guid? MergeId { get; private init; }
    public Guid? ProposalId { get; private init; }

    /// <summary>The merge is being undone.</summary>
    public bool Undoes { get; private init; }

    /// <summary>
    /// The row names the record that the one it named was merged into, or split from again: the same employer, the same contact, so no change (D13).
    /// </summary>
    public bool IsSameLink { get; private init; }

    /// <summary>The detail row of the retired record whose parts the row took, where a merge kept one of two that say the same.</summary>
    public Guid? TakenFromItemId { get; private init; }

    private IndexFactOrigin(string code) => Code = code;

    public static readonly IndexFactOrigin Edit = new(IndexFactOrigins.Edit);
    public static readonly IndexFactOrigin Report = new(IndexFactOrigins.Report);

    public static IndexFactOrigin Merge(Guid mergeId, Guid? takenFromItemId = null) =>
        new(IndexFactOrigins.Merge) { MergeId = mergeId, TakenFromItemId = takenFromItemId };

    public static IndexFactOrigin Unmerge(Guid mergeId) => new(IndexFactOrigins.Merge) { MergeId = mergeId, Undoes = true };

    public static IndexFactOrigin LinkMoved(Guid? mergeId) => new(IndexFactOrigins.Merge) { MergeId = mergeId, IsSameLink = true };

    public static IndexFactOrigin Proposal(Guid proposalId) => new(IndexFactOrigins.Proposal) { ProposalId = proposalId };

    /// <summary>
    /// The same, naming the merge and the proposal that gave a part of the value it repeats: an extension typed beside a number that a merge brought is an
    /// edit, and its fact holds the number as well. What the origin names itself stays.
    /// </summary>
    public IndexFactOrigin Repeating(Guid? mergeId, Guid? proposalId) =>
        this with { MergeId = MergeId ?? mergeId, ProposalId = ProposalId ?? proposalId };
}

/// <summary>
/// The origins a record's methods name for what they set, kept until the save has written the facts and then dropped, as its events are. What no method
/// named is an edit.
/// </summary>
public sealed class IndexFactOriginsSaid
{
    private readonly Dictionary<string, IndexFactOrigin> _properties = new(StringComparer.Ordinal);
    private readonly Dictionary<Guid, IndexFactOrigin> _items = [];
    private readonly List<IndexFactGiven> _given = [];

    /// <summary>What a report or somebody by hand said for a day, whether or not the record shows it: the save writes each.</summary>
    public IReadOnlyList<IndexFactGiven> Given => _given;

    public void Give(IndexFactGiven given) => _given.Add(given);

    public void OfProperties(IEnumerable<string> properties, IndexFactOrigin origin)
    {
        foreach (var property in properties)
            _properties[property] = origin;
    }

    public void OfItem(Guid itemId, IndexFactOrigin origin) => _items[itemId] = origin;

    /// <summary>
    /// The origin of a value whose <paramref name="changed"/> properties this save changes: what was said of any of them, and otherwise an edit. A number taken
    /// from a proposal stays the proposal's with an extension typed beside it: an order that removes the proposal has to find it. Of two, the first property's.
    /// </summary>
    public IndexFactOrigin ForProperties(IEnumerable<string> changed) =>
        changed.Select(p => _properties.GetValueOrDefault(p)).FirstOrDefault(said => said is not null) ?? IndexFactOrigin.Edit;

    /// <summary>What was said of a detail row; null where nothing was.</summary>
    public IndexFactOrigin? ForItem(Guid itemId) => _items.GetValueOrDefault(itemId);

    public void Clear()
    {
        _properties.Clear();
        _items.Clear();
        _given.Clear();
    }
}

/// <summary>An index record whose past values are kept (roadmap 1.29).</summary>
public interface IHasIndexHistory
{
    /// <summary>Not stored.</summary>
    IndexFactOriginsSaid HistoryOrigins { get; }
}
