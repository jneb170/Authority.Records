namespace Modules.Records.UI.Services;

/// <summary>
/// Carries the automatic-link notice from Create Name to the record it opened, once. Scoped to
/// the circuit and cleared when read, so refreshing, going Back or opening a bookmark of the
/// record never shows "no new record was created" again.
/// </summary>
public sealed class NameAutoLinkNotice
{
    private (long RecordNumber, IReadOnlyList<string> DetailsNotSaved)? _pending;

    public void Set(long recordNumber, IReadOnlyList<string>? detailsNotSaved) =>
        _pending = (recordNumber, detailsNotSaved ?? []);

    /// <summary>The notice for this record, if one is waiting; reading it clears it.</summary>
    public bool TryTake(long recordNumber, out IReadOnlyList<string> detailsNotSaved)
    {
        if (_pending is { } pending && pending.RecordNumber == recordNumber)
        {
            _pending = null;
            detailsNotSaved = pending.DetailsNotSaved;
            return true;
        }

        detailsNotSaved = [];
        return false;
    }
}
