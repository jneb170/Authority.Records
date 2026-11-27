namespace Modules.Records.Domain.Common.Exceptions;

/// <summary>
/// A save made against an older version of the record than the one stored: another user (or the same user in another
/// window, after their lock lapsed) saved it in between. Answered as the HTTP API's 409 <c>concurrency</c>.
/// </summary>
public sealed class RecordVersionConflictException(string what)
    : DomainException(
        ConflictCode,
        $"This {what} was changed after you opened it. Reload it to see the changes, then make yours again.")
{
    /// <summary>The code, the same as for a conflict the database reports.</summary>
    public const string ConflictCode = "concurrency";
}
