using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.CourtOrderRegister;

/// <summary>
/// What the trail holds of a record that a request about a court order showed (roadmap 1.20, D21 and D25). The request's own row names the
/// order alone; that a restricted record was opened (1.3, D22), and whose name behind a pseudonym was shown (1.27), is always recorded all the
/// same, on rows of the record's own with nothing of an order on them.
/// </summary>
public sealed class CourtOrderRecordTrail(
    ITenantProvider tenant, IRestrictedRecordAccessLog restrictedAccess, IAuditWriter auditWriter, ILogger<CourtOrderRecordTrail> logger)
{
    /// <summary>
    /// The scope one record is read in: the caller and where they are, as the request's own, under a correlation id of its own, so that
    /// nothing leads from the record's rows to the order's.
    /// </summary>
    internal AuditScope OpenScope()
    {
        var request = AuditScope.Current;
        return new AuditScope(Guid.NewGuid(), request?.Source ?? AuditSources.System, request?.ClientAddress, request?.SessionId,
            (tenant.GetJurisdictionId(), CourtOrderRules.RequireAgency(tenant), tenant.GetUserId()));
    }

    /// <summary>
    /// Writes that <paramref name="record"/> was opened, when it is restricted, and each victim pseudonym whose true name or protected files
    /// were shown in <paramref name="scope"/>. A record that is neither gets no row. As for any such open, a row that cannot be written refuses
    /// the request.
    /// </summary>
    /// <param name="opened">The request the record has for this anyway. A name used by nothing but court orders would say that one reached the record.</param>
    internal async Task RecordOpenAsync(
        AuditSubject record, (string RequestName, AuditKind Kind) opened, AuditScope scope, CancellationToken cancellationToken)
    {
        var (requestName, kind) = opened;
        var (jurisdictionId, agencyId, userId) = scope.Actor;
        await restrictedAccess.RecordOpenedAsync(
            new RestrictedAccessAttempt(requestName, kind, jurisdictionId, agencyId, userId,
                scope.Source, scope.ClientAddress, scope.SessionId, scope.CorrelationId),
            [record], cancellationToken);

        var shown = scope.ProtectedShown;
        if (shown.Count == 0)
            return;
        IReadOnlyList<AuditSubject> subjects = [record, .. shown];
        var entry = new AuditAccessEntry
        {
            Category = AuditCategories.Of(kind),
            ActionType = kind.ToString(),
            EventType = requestName,
            RequestName = requestName,
            Outcome = AuditOutcomes.Succeeded,
            Severity = "Information",
            OccurredOnUtc = DateTime.UtcNow,
            JurisdictionId = jurisdictionId,
            AgencyId = agencyId,
            UserId = userId,
            Source = scope.Source,
            ClientAddress = scope.ClientAddress,
            SessionId = scope.SessionId,
            CorrelationId = scope.CorrelationId,
            Subjects = subjects,
            Message = AuditMessages.For(kind, requestName, subjects, null, AuditOutcomes.Succeeded),
        };
        try
        {
            // Not the request's token: a user who navigates away must not leave what was shown unrecorded.
            using var timeout = new CancellationTokenSource(AuditWriteLimits.WriteTimeout);
            await auditWriter.WriteAsync(entry, timeout.Token);
        }
        catch (Exception exception)
        {
            logger.LogCritical(exception,
                "Audit logging of a protected detail shown for a court order failed; correlation {CorrelationId}. CJIS AU-5 requires audit staff to be alerted.",
                scope.CorrelationId);
            throw new AuditUnavailableException(exception);
        }
    }
}
