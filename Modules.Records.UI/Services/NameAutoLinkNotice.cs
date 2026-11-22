namespace Modules.Records.UI.Services;

/// <summary>
/// Carries the automatic-link notice from Create Name to the record it opened, once. Scoped to
/// the circuit and cleared when read, so refreshing, going Back or opening a bookmark of the
/// record never shows "no new record was created" again.
/// </summary>
public sealed class NameAutoLinkNotice
{
    private (long RecordNumber, IReadOnlyList<string> DetailsProposed)? _pending;

    public void Set(long recordNumber, IReadOnlyList<string>? detailsProposed) =>
        _pending = (recordNumber, detailsProposed ?? []);

    /// <summary>The notice for this record, if one is waiting; reading it clears it.</summary>
    public bool TryTake(long recordNumber, out IReadOnlyList<string> detailsProposed)
    {
        if (_pending is { } pending && pending.RecordNumber == recordNumber)
        {
            _pending = null;
            detailsProposed = pending.DetailsProposed;
            return true;
        }

        detailsProposed = [];
        return false;
    }
}
