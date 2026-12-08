using System.Collections.Concurrent;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Admin.Queries.GetAuditStatus;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Admin.Commands.VerifyAuditIntegrity;

/// <summary>
/// Verifies the agency's audit logs now (roadmap 1.4 PR 5e; spec, "Verifier"): the new entries of its own access log and of
/// its jurisdiction's change log, as the daily run would, then answers with the status (<see cref="GetAuditStatusQuery"/>).
/// At most once a minute for each agency (<see cref="AuditVerificationThrottle"/>), and never beside another run: the answer
/// then says it did not verify, and when it may again. The weekly check in full stays the scheduled run's.
/// </summary>
[RequiresPermission(Permissions.AuditRead)]
[Audited(AuditKind.AuditRead)]
public sealed record VerifyAuditIntegrityCommand : IRequest<AuditVerificationView>;

/// <param name="Verified">A verification ran now.</param>
/// <param name="NextAllowedUtc">When the agency may verify again.</param>
/// <param name="Status">The status after it (or as it stands, when none ran).</param>
public sealed record AuditVerificationView(bool Verified, DateTime NextAllowedUtc, AuditStatusView Status);

public sealed class VerifyAuditIntegrityHandler(
    IAuditIntegrity integrity, ITenantProvider tenant, AuditVerificationThrottle throttle, ICurrentUserContext? currentUser = null)
    : IRequestHandler<VerifyAuditIntegrityCommand, AuditVerificationView>
{
    public async Task<AuditVerificationView> Handle(VerifyAuditIntegrityCommand request, CancellationToken cancellationToken)
    {
        var scope = AuditIntegrityScope.Agency(tenant.GetJurisdictionId(), tenant.GetAgencyId());
        var verified = false;
        if (throttle.TryTake(scope.AgencyId!.Value, out var next))
        {
            verified = await integrity.VerifyAsync(scope, cancellationToken);
            // None started (another run is under way): the minute is given back, so the reader may try again at once.
            if (!verified)
                next = throttle.GiveBack(scope.AgencyId.Value, next);
        }
        var status = AuditStatusViews.For(scope, await integrity.ReadAsync(scope, cancellationToken),
            managesAudit: currentUser?.HasPermission(Permissions.AuditManage) == true);
        return new AuditVerificationView(verified, next, status);
    }
}

/// <summary>
/// At most one on-demand verification a minute for each agency (spec, "Verifier"), in this process: a verification reads
/// every new entry of the agency's logs, so a reader pressing the button repeatedly cannot load the database.
/// </summary>
public sealed class AuditVerificationThrottle(TimeProvider? time = null)
{
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly ConcurrentDictionary<Guid, DateTime> _last = new();

    /// <summary>Gives back the minute <see cref="TryTake"/> took (<paramref name="taken"/> is when it said the agency may next); returns now.</summary>
    public DateTime GiveBack(Guid agencyId, DateTime taken)
    {
        var at = taken - Interval;
        _last.TryRemove(new KeyValuePair<Guid, DateTime>(agencyId, at));
        return _time.GetUtcNow().UtcDateTime;
    }

    /// <summary>True, and the minute begins, when the agency has not verified in the last minute; either way, when it may next.</summary>
    public bool TryTake(Guid agencyId, out DateTime nextAllowedUtc)
    {
        var now = _time.GetUtcNow().UtcDateTime;
        while (true)
        {
            if (_last.TryGetValue(agencyId, out var last))
            {
                if (now - last < Interval)
                {
                    nextAllowedUtc = last + Interval;
                    return false;
                }
                if (!_last.TryUpdate(agencyId, now, last))
                    continue;
            }
            else if (!_last.TryAdd(agencyId, now))
                continue;

            nextAllowedUtc = now + Interval;
            if (_last.Count > 10_000)
            {
                foreach (var (agency, at) in _last)
                {
                    if (now - at >= Interval)
                        _last.TryRemove(new KeyValuePair<Guid, DateTime>(agency, at));
                }
            }
            return true;
        }
    }
}
