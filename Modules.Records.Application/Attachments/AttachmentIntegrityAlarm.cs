using System.Text.Json;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Attachments;

/// <summary>
/// Raises the alarm for a stored file that was missing, could not be read, or did not hash to the SHA-256 recorded when it was
/// stored, when it was to be served (roadmap 1.8, D16 with A7; NIST SI-7 under the CJIS Security Policy): a critical log, and an
/// <see cref="AuditCategories.Integrity"/> row (<see cref="IntegrityActions.RecordFileMismatch"/>) written through
/// <see cref="IAuditWriter"/> outside the request's own row, so it is in the trail whatever becomes of the request. Integrity
/// rows go in the jurisdiction's never-purged chain and are seen by those who manage the audit log only.
/// </summary>
/// <remarks>
/// Used by the content and download requests before the first byte is served, and by PR 5's endpoint when the streaming
/// check (<see cref="Sha256Stream"/>) fails while the response is sent. Never throws: the file is refused whether or not the
/// row could be written, and a row that could not be written is logged as critical too.
/// </remarks>
public sealed class AttachmentIntegrityAlarm(
    IAuditWriter writer, ITenantProvider tenant, IAuditOrigin origin, ILogger<AttachmentIntegrityAlarm> logger)
{
    /// <summary>The <c>EventType</c> of the row.</summary>
    public const string Writer = "AttachmentIntegrity";

    /// <param name="error">What the store threw, for a file it could not read: logged, never written to the row.</param>
    public async Task RaiseAsync(AttachmentIntegrityFault fault, Exception? error = null)
    {
        ArgumentNullException.ThrowIfNull(fault);
        logger.LogCritical(error,
            fault.Problem switch
            {
                AttachmentFileProblem.Missing =>
                    "The stored file of {Subject} {AttachmentId} ({Reference}) is missing from the file store; it was not served ({RequestName}). Restore it from backup (roadmap 1.8, D16).",
                AttachmentFileProblem.Unreadable =>
                    "The stored file of {Subject} {AttachmentId} ({Reference}) could not be read from the file store; it was not served ({RequestName}). Check the store and restore it from backup (roadmap 1.8, D16).",
                _ =>
                    "The stored file of {Subject} {AttachmentId} ({Reference}) does not match its recorded SHA-256; it was not served ({RequestName}). It may have been altered (roadmap 1.8, D16).",
            },
            fault.IsPhoto ? "booking photo" : "attachment", fault.AttachmentId, fault.Reference, fault.RequestName);

        var scope = AuditScope.Current;
        // The request's actor and origin as its row reads them, or, outside the pipeline (PR 5's streaming check, after the
        // request's row is written), the signed-in user and the HTTP request's own origin, so the row names the session and
        // the address the file was going to.
        var (jurisdictionId, agencyId, userId) = scope?.Actor ?? AuditActor.Of(tenant);
        var what = fault.IsPhoto ? "Booking photo" : "Attachment";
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
            Source = scope?.Source ?? origin.Source,
            ClientAddress = scope is null ? origin.ClientAddress : scope.ClientAddress,
            SessionId = scope is null ? origin.SessionId : scope.SessionId,
            CorrelationId = scope?.CorrelationId,
            RequestName = fault.RequestName,
            Subjects =
            [
                AuditSubject.ById(fault.IsPhoto ? AuditSubjects.Mugshot : AuditSubjects.Attachment, fault.AttachmentId),
                AuditSubject.ById(AuditSubjects.FromOwnerType(fault.OwnerType), fault.OwnerId),
            ],
            Message = fault.Problem switch
            {
                AttachmentFileProblem.Missing => $"{what} {fault.Reference}: its stored file is missing, so it was not served.",
                AttachmentFileProblem.Unreadable => $"{what} {fault.Reference}: its stored file could not be read, so it was not served.",
                _ => $"{what} {fault.Reference}: its stored file does not match the SHA-256 recorded {(fault.IsPhoto ? "in the packet it was sent with" : "when it was stored")}, so it was not served.",
            },
            // The hashes and what was wrong only: a file's SHA-256 is printed with the record (D25); never a byte, a name, a
            // path or the store's error.
            Payload = JsonSerializer.Serialize(new
            {
                reference = fault.Reference,
                expectedSha256 = fault.ExpectedSha256,
                actualSha256 = fault.ActualSha256,
                problem = fault.Problem.ToString(),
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

/// <summary>A stored file that failed its check (roadmap 1.8, D16): which attachment, what was wrong, and what was read instead.</summary>
/// <param name="ActualSha256">The SHA-256 read from the store, or null when the file was missing or could not be read.</param>
/// <param name="RequestName">The request that was to serve it, or the endpoint whose streaming check failed.</param>
/// <param name="IsPhoto">
/// A booking photo sent with a filing packet, not an attachment: <paramref name="AttachmentId"/> is the photo's, and its SHA-256 the one the packet recorded.
/// </param>
public sealed record AttachmentIntegrityFault(
    Guid AttachmentId, string OwnerType, Guid OwnerId, string Reference, string ExpectedSha256, AttachmentFileProblem Problem,
    string? ActualSha256, string RequestName, bool IsPhoto = false);

/// <summary>What was wrong with a stored file that was to be served (roadmap 1.8, D16).</summary>
public enum AttachmentFileProblem
{
    /// <summary>The store holds no file under its key.</summary>
    Missing,

    /// <summary>The file is there but could not be read (its permissions, a read error).</summary>
    Unreadable,

    /// <summary>The file does not hash to the SHA-256 recorded when it was stored.</summary>
    Mismatch,
}
