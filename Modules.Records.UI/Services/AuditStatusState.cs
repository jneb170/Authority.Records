using Modules.Records.Application.Admin.Queries.GetAuditStatus;

namespace Modules.Records.UI.Services;

/// <summary>
/// The audit trail's status as this circuit last read it (roadmap 1.4 PR 6c), shared by the layout's alert banner
/// (<c>AuditAlertBanner</c>) and the Logs page's integrity panel (<c>AuditIntegrityPanel</c>). Every status read is an
/// <c>AuditRead</c> row that is never coalesced (D18), so the banner does not read it on every page: it takes a status read
/// in the last <see cref="BannerInterval"/> for the same view and agency, joins a read already under way, and picks up the
/// panel's reads (after a verification or an acknowledgement) through <see cref="Changed"/>.
/// </summary>
/// <remarks>
/// Scoped: one per circuit, or per request while prerendering, which neither component reads in. A status is kept with the
/// view it was read for (an agency's, or Super's) and the agency active then, so a reader who switches agency is never
/// shown another agency's alerts.
/// </remarks>
public sealed class AuditStatusState(IAdminService admin, IActiveAgencyContext agency, TimeProvider time)
{
    /// <summary>How long the banner shows a status before it reads it again (the owner's question on PR 6c).</summary>
    public static readonly TimeSpan BannerInterval = TimeSpan.FromMinutes(5);

    /// <summary>
    /// How old a status the Logs page's panel takes when it opens: a read made as the circuit started (the banner's) is
    /// shown, not repeated.
    /// </summary>
    public static readonly TimeSpan PanelInterval = TimeSpan.FromSeconds(10);

    private AuditStatusView? _latest;
    private (bool Super, Guid AgencyId) _latestFor;
    private DateTimeOffset _latestAt;
    // Reads and publications in the order they began: an answer is held only when nothing begun after it is held already.
    private long _sequence;
    private long _latestSequence;
    private Task<AuditStatusView>? _reading;
    private (bool Super, Guid AgencyId) _readingFor;
    private DateTimeOffset _readingSince;
    private long _readingSequence;

    /// <summary>Raised when a status is read or published; a listener reads <see cref="Current"/>.</summary>
    public event Action? Changed;

    /// <summary>The status last held for <paramref name="super"/>'s view and the agency active now; null when none is held.</summary>
    public AuditStatusView? Current(bool super) => _latest is { } latest && _latestFor == Key(super) ? latest : null;

    /// <summary>
    /// The status for the view: one read at most <paramref name="maxAge"/> ago, or a read under way that started then, or a
    /// new read. <see cref="TimeSpan.Zero"/> always reads anew (after an acknowledgement). Throws as the request does.
    /// </summary>
    public async Task<AuditStatusView> ReadAsync(bool super, TimeSpan maxAge)
    {
        var key = Key(super);
        var now = time.GetUtcNow();
        if (maxAge > TimeSpan.Zero && _latest is { } held && _latestFor == key && now - _latestAt <= maxAge)
            return held;

        Task<AuditStatusView> reading;
        long sequence;
        if (maxAge > TimeSpan.Zero && _reading is { } underWay && _readingFor == key && now - _readingSince <= maxAge)
        {
            reading = underWay;
            sequence = _readingSequence;
        }
        else
        {
            sequence = ++_sequence;
            reading = super ? admin.GetSuperAuditStatusAsync() : admin.GetAuditStatusAsync();
            _reading = reading;
            _readingFor = key;
            _readingSince = now;
            _readingSequence = sequence;
        }

        try
        {
            var status = await reading;
            // A read or publication begun after this one may be held already, for this view or another: an older answer
            // never replaces it (and a read joined by two callers is held once).
            if (sequence > _latestSequence)
                Hold(status, key, now, sequence);
            return status;
        }
        finally
        {
            if (ReferenceEquals(_reading, reading))
                _reading = null;
        }
    }

    /// <summary>Holds a status another request answered with (a verification's), as if read now.</summary>
    public void Publish(AuditStatusView status, bool super) => Hold(status, Key(super), time.GetUtcNow(), ++_sequence);

    private void Hold(AuditStatusView status, (bool, Guid) key, DateTimeOffset at, long sequence)
    {
        _latest = status;
        _latestFor = key;
        _latestAt = at;
        _latestSequence = sequence;
        Changed?.Invoke();
    }

    private (bool Super, Guid AgencyId) Key(bool super) => (super, super ? Guid.Empty : agency.ActiveAgencyId);
}
