using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Domain.Common.Exceptions;

namespace Modules.Records.Application.Names.Merging;

/// <summary>
/// Lock rules for moving links during a merge or unmerge. A report's lock is judged by its own
/// agency's lock timeout, so a lock past it counts as free, as it does when someone opens the
/// report. A report of another agency that is open for editing stops the move without naming it,
/// since a reviewer must not learn another agency's report numbers (issue #118).
/// </summary>
internal sealed class MergeLocks(IApplicationDbContext db, Guid reviewerAgencyId)
{
    private readonly Dictionary<Guid, TimeSpan> _timeouts = new();

    public async Task<TimeSpan> TimeoutForAsync(Guid agencyId, CancellationToken cancellationToken)
    {
        if (!_timeouts.TryGetValue(agencyId, out var timeout))
        {
            timeout = await LockTimeoutResolver.ResolveAsync(db, agencyId, cancellationToken);
            _timeouts[agencyId] = timeout;
        }

        return timeout;
    }

    /// <summary>Runs a move on a record of <paramref name="recordAgencyId"/>, hiding another agency's record in a lock refusal.</summary>
    public void Move(Guid recordAgencyId, Action move)
    {
        try
        {
            move();
        }
        catch (DomainException ex) when (ex.Code == "record.locked" && recordAgencyId != reviewerAgencyId)
        {
            throw new DomainException("record.locked",
                "A report of another agency linked to this name is being edited by another user. Try again when it is released.", ex);
        }
    }
}
