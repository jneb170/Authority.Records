using MediatR;
using Modules.Records.Application.Admin;
using Modules.Records.Application.Admin.Commands.AcknowledgeAuditAlert;
using Modules.Records.Application.Admin.Commands.SetAuditSettings;
using Modules.Records.Application.Admin.Commands.VerifyAuditIntegrity;
using Modules.Records.Application.Admin.Queries.GetAuditSettings;
using Modules.Records.Application.Admin.Queries.GetAuditStatus;
using Modules.Records.Domain.Common;

namespace Modules.Records.UI.Api;

/// <summary>
/// The audit trail's integrity and the agency's audit settings over HTTP (roadmap 1.4 PR 6a;
/// <c>Documents/specs/1.4-complete-audit.md</c>, "Reading the audit log" and "Alerting"): the status with the open alerts, an
/// on-demand verification, acknowledging an alert (and the break it is about) with a reason, and reading and changing the
/// audit settings. Each endpoint sends one MediatR request and decides nothing: who may see and do what (D20), what a reader
/// is shown of the logs the agency shares, the reason's rules, the throttle, and the audit row each call writes are the
/// requests'.
/// </summary>
/// <remarks>
/// <para><b>Who.</b> <c>audit.read</c> (Command, the Auditor and the administrator by default) reads the status and verifies;
/// <c>audit.manage</c> (the administrator alone by default, never Command) acknowledges an alert and reads and changes the
/// settings. A reader without <c>audit.manage</c> is told that a break or alert is there, not what was found nor who
/// acknowledged it and why (the owner's ruling of 8 December 2026 on PR 5e). The agency is the caller's own: nothing in a
/// route or body chooses another, and the logs the agency shares with others (its jurisdiction's change log, the system's
/// logs, the integrity records, the audit trail as a whole) are shown only as healthy or not, their alerts Super's to see
/// and acknowledge, which no route here does.</para>
/// <para><b>Errors.</b> A caller without the permission is a 403 before anything is read. An alert that is not there, is
/// another agency's, is on a shared log, or whose record does not check out (Super's to close) is a 404 that does not tell
/// them apart. A reason out of bounds, an alert already acknowledged or one whose break's record does not check out is a 400.
/// A read (the status, the settings) whose audit row cannot be written is a 503 <c>audit-unavailable</c> and shows nothing;
/// so is an acknowledgement whose own entry cannot be written, and nothing is acknowledged. A verification and a settings
/// change are commands, as the pipeline classifies them: their row failing is logged, and they answer as they would.</para>
/// <para><b>Contracts.</b> The bodies live here, as the other areas added since 1.18 keep theirs. The reason travels only in a
/// body, and it is kept (in the trail and the accounts database) with an SSN- or phone-shaped number typed into it replaced
/// by its token; anything else typed into it is kept as typed.</para>
/// </remarks>
public static class AuditApiEndpoints
{
    public static RouteGroupBuilder MapAuditApi(this RouteGroupBuilder api)
    {
        var audit = api.MapGroup("/audit").WithTags("Audit");

        audit.MapGet("/status", (ISender sender, CancellationToken ct) => sender.Send(new GetAuditStatusQuery(), ct))
            .WithSummary("The audit trail's integrity as the agency's audit readers see it, with its open alerts")
            .WithDescription("Needs audit.read. logs holds the agency's own access log in full: how far it is sealed, verified and "
                + "trimmed by retention, its open and acknowledged breaks. sharedLogs names each log the agency shares with others "
                + "(its jurisdiction's change log, the system's change and access logs, the integrity records, the audit trail as a "
                + "whole) and says only whether it is healthy. alerts lists the open alerts on the agency's own access log, newest "
                + "first; acknowledgeable says the alert is the agency's to acknowledge, which needs audit.manage (POST "
                + "/audit/alerts/{id}/acknowledgements), and recordAltered that its record in the accounts database does not check "
                + "out, so only Super may close it. A break's "
                + "or an alert's detail, and who acknowledged a break and why, are null unless the caller holds audit.manage. "
                + "healthy is false while any log shown has an open break or alert. Audited as an audit read.");

        audit.MapPost("/verifications", (ISender sender, CancellationToken ct) => sender.Send(new VerifyAuditIntegrityCommand(), ct))
            .WithSummary("Verify the agency's audit logs now, then read the status")
            .WithDescription("Needs audit.read. Checks the entries added since the last trusted verification to the agency's "
                + "access log and its jurisdiction's change log, as the daily run would; the weekly check of every entry stays the "
                + "scheduled run's. At most once a minute for each agency: verified is false when the minute has not passed, or "
                + "another verification is running, and nextAllowedUtc says when to try again. status is the same answer as GET "
                + "/audit/status, after the verification. No body. Audited as an audit read.");

        audit.MapPost("/alerts/{id:guid}/acknowledgements", AcknowledgeAsync)
            .Produces(StatusCodes.Status204NoContent)
            .WithSummary("Acknowledge an open alert on the agency's own access log, with the reason")
            .WithDescription("Needs audit.manage. reason is 10 to 500 characters (errors.Reason); an SSN- or phone-shaped "
                + "number typed into it is kept only as its token, anything else as typed, so name no one in it. An alert about a break records the break as a known exception: the verifier keeps "
                + "checking every entry before and after it and reports it as acknowledged, and retention may remove the entries "
                + "after it once they are past the cutoff; the break's record and its BreakDetected entry stay. An alert already "
                + "acknowledged, or whose break's record does not check out, is a 400 under errors.AlertId. An alert that is not "
                + "there, is another agency's, is on a log the agency shares, or whose own record does not check out (recordAltered "
                + "in the status: only Super may close it) is a 404. The acknowledgement is written to the audit "
                + "log first: when it cannot be, the call is a 503 audit-unavailable and nothing is acknowledged. A verification "
                + "recording the same break further at that moment makes it a 409 concurrency: nothing is acknowledged, though its "
                + "entry stays in the audit log (written first), so read the status and try again.");

        audit.MapGet("/settings", (ISender sender, CancellationToken ct) => sender.Send(new GetAuditSettingsQuery(), ct))
            .WithSummary("The agency's audit settings, each with its range or choices, its default, the stored value and the value used")
            .WithDescription("Needs audit.manage: whether removing entries is suspended would tell someone being looked into that "
                + "they are. effective holds the values saved, which the application uses, except that retention applies a shorter "
                + "accessRetentionDays, or the end of a hold, only 30 days after it is saved; settings describes each as the agency settings view "
                + "does (kind, minimum, maximum, allowedValues, legalBasis, defaultValue, storedValue, effectiveValue, changedAtUtc). "
                + "These settings are changed only through PUT /audit/settings, never through /configuration/settings or an "
                + "import. Audited as an audit read.");

        audit.MapPut("/settings", SetSettingsAsync)
            .WithSummary("Change the agency's audit settings; answers the values saved")
            .WithDescription("Needs audit.manage. A field left out or null is kept as it is; at least one must be given "
                + "(errors.Settings). accessRetentionDays is a whole number of days from "
                + $"{ConfigurationKeys.MinAuditAccessRetentionDays} (one year, the CJIS minimum) to "
                + $"{ConfigurationKeys.MaxAuditAccessRetentionDays} (errors.AccessRetentionDays); a longer period applies at once, "
                + "a shorter one at least 30 days after it is "
                + "saved. purgeSuspended keeps every access entry while true (once false again, retention resumes 30 days later). "
                + "recordReferenceReads also records successful "
                + "reference reads. Each change is recorded in the audit log, shown only to audit managers.");

        return audit;
    }

    private static async Task<IResult> AcknowledgeAsync(Guid id, AcknowledgeAuditAlertBody body, ISender sender, CancellationToken ct)
    {
        await sender.Send(new AcknowledgeAuditAlertCommand(id, body.Reason ?? string.Empty), ct);
        return Results.NoContent();
    }

    private static Task<AuditSettings> SetSettingsAsync(SetAuditSettingsBody body, ISender sender, CancellationToken ct) =>
        sender.Send(new SetAuditSettingsCommand(body.AccessRetentionDays, body.PurgeSuspended, body.RecordReferenceReads), ct);
}

/// <summary>The body of <c>POST /audit/alerts/{id}/acknowledgements</c>: why the alert is acknowledged (10 to 500 characters).</summary>
public sealed record AcknowledgeAuditAlertBody(string? Reason);

/// <summary>The body of <c>PUT /audit/settings</c>: each setting to change; one left out or null is kept as it is.</summary>
/// <param name="AccessRetentionDays">How many days the agency's access entries are kept.</param>
/// <param name="PurgeSuspended">While true, none of the agency's access entries is removed.</param>
/// <param name="RecordReferenceReads">Whether successful reference reads are recorded as well.</param>
public sealed record SetAuditSettingsBody(int? AccessRetentionDays = null, bool? PurgeSuspended = null, bool? RecordReferenceReads = null);
