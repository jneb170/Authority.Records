using System.Text.Json;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Attachments;

/// <summary>
/// Raises the alarm for a stored file that did not hash to the SHA-256 recorded when it was stored, or was missing, when it
/// was to be served (roadmap 1.8, D16 with A7; NIST SI-7 under the CJIS Security Policy): a critical log, and an
/// <see cref="AuditCategories.Integrity"/> row (<see cref="IntegrityActions.RecordFileMismatch"/>) written through
/// <see cref="IAuditWriter"/> outside the request's own row, so it is in the trail whatever becomes of the request. Integrity
/// rows go in the jurisdiction's never-purged chain and are seen by those who manage the audit log only.
/// </summary>
/// <remarks>
/// Used by the content and download requests before the first byte is served, and by PR 5's endpoint when the streaming
/// check (<see cref="Sha256Stream"/>) fails while the response is sent. Never throws: the file is refused whether or not the
/// row could be written, and a row that could not be written is logged as critical too.
/// </remarks>
public sealed class AttachmentIntegrityAlarm(IAuditWriter writer, ITenantProvider tenant, ILogger<AttachmentIntegrityAlarm> logger)
{
    /// <summary>The <c>EventType</c> of the row.</summary>
    public const string Writer = "AttachmentIntegrity";

    public async Task RaiseAsync(AttachmentIntegrityFault fault)
    {
        ArgumentNullException.ThrowIfNull(fault);
        var missing = fault.ActualSha256 is null;
        logger.LogCritical(
            missing
                ? "The stored file of attachment {AttachmentId} ({Reference}) is missing from the file store; it was not served ({RequestName}). Restore it from backup (roadmap 1.8, D16)."
                : "The stored file of attachment {AttachmentId} ({Reference}) does not match the SHA-256 recorded when it was stored; it was not served ({RequestName}). It may have been altered (roadmap 1.8, D16).",
            fault.AttachmentId, fault.Reference, fault.RequestName);

        var scope = AuditScope.Current;
        // The request's actor as its row reads it, or, outside the pipeline (PR 5's streaming check), the signed-in user.
        var (jurisdictionId, agencyId, userId) = scope?.Actor ?? AuditActor.Of(tenant);
        var entry = new AuditAccessEntry
        {
            Category = AuditCategories.Integrity,
            ActionType = IntegrityActions.RecordFileMismatch,
            EventType = Writer,
            Outcome = AuditOutcomes.Succeeded,
            Severity = "Critical",
            OccurredOnUtc = DateTime.UtcNow,
            JurisdictionId = jurisdictionId,
            AgencyId = jurisdictionId is null ? null : agencyId,
            UserId = userId,
            Source = scope?.Source ?? AuditSources.System,
            ClientAddress = scope?.ClientAddress,
            SessionId = scope?.SessionId,
            CorrelationId = scope?.CorrelationId,
            RequestName = fault.RequestName,
            Subjects =
            [
                AuditSubject.ById(AuditSubjects.Attachment, fault.AttachmentId),
                AuditSubject.ById(AuditSubjects.FromOwnerType(fault.OwnerType), fault.OwnerId),
            ],
            Message = missing
                ? $"Attachment {fault.Reference}: its stored file is missing, so it was not served."
                : $"Attachment {fault.Reference}: its stored file does not match the SHA-256 recorded when it was stored, so it was not served.",
            // The hashes only: a file's SHA-256 is printed with the record (D25); never a byte or a name.
            Payload = JsonSerializer.Serialize(new
            {
                reference = fault.Reference,
                expectedSha256 = fault.ExpectedSha256,
                actualSha256 = fault.ActualSha256,
                missing,
            }),
        };
        try
        {
            // Under its own time limit, not the caller's: a reader who navigates away must not leave the alarm unrecorded.
            using var timeout = new CancellationTokenSource(AuditWriteLimits.WriteTimeout);
            await writer.WriteAsync(entry, timeout.Token);
        }
        catch (Exception exception)
        {
            logger.LogCritical(exception,
                "The integrity row for attachment {AttachmentId} could not be written. CJIS AU-5 requires audit staff to be alerted.",
                fault.AttachmentId);
        }
    }
}

/// <summary>A stored file that failed its check (roadmap 1.8, D16): which attachment, and what was read instead.</summary>
/// <param name="ActualSha256">The SHA-256 read from the store, or null when the file was missing.</param>
/// <param name="RequestName">The request that was to serve it, or the endpoint whose streaming check failed.</param>
public sealed record AttachmentIntegrityFault(
    Guid AttachmentId, string OwnerType, Guid OwnerId, string Reference, string ExpectedSha256, string? ActualSha256, string RequestName);
