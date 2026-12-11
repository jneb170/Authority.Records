namespace Modules.Records.Domain.Common.Exceptions;

/// <summary>
/// A batch of custody acts refused (roadmap 1.11, D9): the batch is all or nothing, so nothing was recorded, and each item that
/// failed is named with its rule's code and message. An item the caller may not see is named as the caller named it (the tag or
/// id they sent) and refused in the words of one that does not exist, so a refusal never tells what state an unseen item is in.
/// </summary>
public sealed class EvidenceBatchRefusedException : DomainException
{
    public const string RefusedCode = "evidence.batch.refused";

    public IReadOnlyList<EvidenceBatchRefusal> Refusals { get; }

    public EvidenceBatchRefusedException(IReadOnlyList<EvidenceBatchRefusal> refusals)
        : base(RefusedCode, BuildMessage(refusals))
    {
        Refusals = refusals;
    }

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
