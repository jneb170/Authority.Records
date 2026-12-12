using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.Common.Exceptions;

namespace Modules.Records.Application.Evidence.Items;

/// <summary>
/// A batch of custody acts refused (roadmap 1.11, D9): the batch is all or nothing, so nothing was recorded, and each item that
/// failed is named with its rule's code and message. An item the caller may not see is named as the caller named it (the tag or
/// id they sent) and refused in the words of one that does not exist, so a refusal never tells what state an unseen item is in.
/// </summary>
/// <remarks>
/// The refusal tells the caller the state of each item they may see that was refused, so its access row names those items, as a
/// refusal that showed records does (<see cref="IAuditSubjects"/>); an item not found is named by no id.
/// </remarks>
public sealed class EvidenceBatchRefusedException : DomainException, IAuditSubjects
{
    public const string RefusedCode = "evidence.batch.refused";

    private readonly IReadOnlyList<Guid> _seenItemIds;

    public IReadOnlyList<EvidenceBatchRefusal> Refusals { get; }

    /// <param name="seenItemIds">The items refused that the caller may see.</param>
    public EvidenceBatchRefusedException(IReadOnlyList<EvidenceBatchRefusal> refusals, IReadOnlyList<Guid> seenItemIds)
        : base(RefusedCode, BuildMessage(refusals))
    {
        Refusals = refusals;
        _seenItemIds = seenItemIds;
    }

    public IEnumerable<AuditSubject> GetAuditSubjects() => AuditSubjects.ByIds(AuditSubjects.EvidenceItem, _seenItemIds);

    private static string BuildMessage(IReadOnlyList<EvidenceBatchRefusal> refusals) =>
        refusals.Count == 1
            ? $"Nothing was recorded: {refusals[0].Item} was refused. {refusals[0].Message}"
            : $"Nothing was recorded: {refusals.Count} items were refused. {string.Join(" ", refusals.Select(r => $"{r.Item}: {r.Message}"))}";
}

/// <summary>
/// One item of a refused batch: <paramref name="Item"/> is its tag, or the id the request sent for an item that was not found;
/// <paramref name="Code"/> and <paramref name="Message"/> are the rule's.
/// </summary>
public sealed record EvidenceBatchRefusal(string Item, string Code, string Message);
