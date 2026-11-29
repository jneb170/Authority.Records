namespace Modules.Records.Application.Common.Actions;

/// <summary>
/// Whether the caller may take one of a record's lifecycle actions now (1.25 PR 10), and if not, why: the code and the
/// message the action's own command would refuse it with (<c>forbidden</c> first, then <c>record.locked</c>,
/// <c>incident.review.required</c> and the rest), or <see cref="NoChangeCode"/> where the command would go through and
/// change nothing (closing a closed record), or <see cref="DeletedCode"/> for every action of a deleted record but its
/// restore. A deleted record's actions are answered only to a caller who may see the deleted record (roadmap 1.3, D30:
/// its type's delete permission beside its read); to anyone else they are not found, as the record is.
/// </summary>
public sealed record RecordActionDto(bool Allowed, string? Code, string? Reason)
{
    /// <summary>The record is already where the action would take it, so there is nothing to offer.</summary>
    public const string NoChangeCode = "action.no-change";

    /// <summary>The record is deleted: restore it first. Its commands would answer that it is not found.</summary>
    public const string DeletedCode = "record.deleted";

    public static RecordActionDto Yes { get; } = new(true, null, null);

    public static RecordActionDto No(string code, string reason) => new(false, code, reason);
}
