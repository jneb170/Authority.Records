using FluentValidation;
using FluentValidation.Results;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Calls;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Application.Common.Exceptions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Incidents.Commands.AcquireIncidentLock;
using Modules.Records.Application.Incidents.Commands.CreateIncident;
using Modules.Records.Application.Incidents.Commands.ReleaseIncidentLock;
using Modules.Records.Application.Incidents.Commands.SaveIncidentPage;
using Modules.Records.Application.Incidents.Queries.GetIncidentById;
using Modules.Records.Application.Interfaces.Connections;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Interfaces;
using Modules.Records.Domain.ValueObjects;

namespace Modules.Records.Application.Interfaces.Suggestions;

/// <summary>
/// Accepts a suggestion (roadmap 1G.0, D15): the reviewer's own act. It sends the commands the report's screens send, as the reviewer,
/// so their permission for the report, its lock, its rules, the review freeze and the demo's limit all apply as they do there, and
/// each command writes the change rows it always writes; the accept's own access row covers them (roadmap 1.4, D4).
/// <c>interface.review</c> alone accepts nothing.
/// </summary>
/// <param name="Revision">The version of what it proposes the reviewer read; refused when dispatch has changed it since.</param>
/// <param name="Values">The reviewer's own values, for "edit then accept"; null takes those suggested.</param>
/// <param name="ExpectedVersion">For a change, the version of the report the reviewer read, as any save of a report sends.</param>
/// <remarks>
/// A refusal reaches the caller as the report's screen would give it, and stays on the suggestion as one of a fixed list
/// (<see cref="InterfaceSuggestionRefusal"/>). Two accepts at once make one report: each first marks the suggestion, in a save only one
/// of them wins, and the save that makes the report writes the answer. Sent again by the same user, it answers as it did.
/// </remarks>
[RequiresPermission(Permissions.InterfaceReview)]
[Audited(AuditKind.Change, Subject = AuditSubjects.InterfaceSuggestion, SubjectKey = nameof(SuggestionId))]
public sealed record AcceptSuggestionCommand(Guid SuggestionId, int Revision, SuggestedReportValues? Values = null, Guid? ExpectedVersion = null)
    : IRequest<AcceptedSuggestionDto>;

public sealed class AcceptSuggestionValidator : AbstractValidator<AcceptSuggestionCommand>
{
    public AcceptSuggestionValidator()
    {
        RuleFor(x => x.SuggestionId).NotEmpty();
        RuleFor(x => x.Revision).GreaterThan(0);
        // The values themselves are checked by the commands they go into. These say which place, so only one of them can be sent.
        RuleFor(x => x.Values!.KeepPlace).Equal(false).When(x => x.Values?.LocationId is not null)
            .OverridePropertyName($"{nameof(AcceptSuggestionCommand.Values)}.{nameof(SuggestedReportValues.KeepPlace)}")
            .WithMessage("Choose a place or keep the report's, not both.");
        RuleFor(x => x.Values!.CallNumber).Must(n => !string.IsNullOrWhiteSpace(n)).When(x => x.Values?.CallNumber is not null)
            .OverridePropertyName($"{nameof(AcceptSuggestionCommand.Values)}.{nameof(SuggestedReportValues.CallNumber)}")
            .WithMessage("Enter the call number, or leave it out to take dispatch's.");
    }
}

public sealed class AcceptSuggestionHandler(
    IApplicationDbContext db, ISender sender, ITenantProvider tenant, ILogger<AcceptSuggestionHandler> logger, TimeProvider? time = null)
    : IRequestHandler<AcceptSuggestionCommand, AcceptedSuggestionDto>
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    public async Task<AcceptedSuggestionDto> Handle(AcceptSuggestionCommand request, CancellationToken cancellationToken)
    {
        InterfaceConnectionRules.RequireAgency(tenant);
        var me = tenant.GetUserId();
        // Sent again, its first answer lost on the way: the report it made is the answer, and no second one is made.
        if (await AnsweredAsync(request.SuggestionId, me, cancellationToken) is { } earlier)
            return earlier;

        // What the reviewer can put right themselves is refused before anything is marked.
        var suggestion = await SuggestionScope.FindAsync(db, request.SuggestionId, cancellationToken);
        suggestion.EnsureFree(Now);
        await SuggestionRules.EnsureOpenAsync(db, suggestion, cancellationToken);
        SuggestionRules.EnsureRevision(suggestion, request.Revision);
        var values = request.Values ?? new SuggestedReportValues();
        await EnsurePlaceAsync(values.LocationId, cancellationToken);
        var change = suggestion.Kind == InterfaceSuggestionKind.ReportChange
            ? await ReadChangeAsync(suggestion, values, request.ExpectedVersion, cancellationToken)
            : null;

        suggestion.Claim(me, Now);
        // Not given up half way: a request that ends while its mark is being saved would leave it marked.
        await SuggestionRules.SaveAnswerAsync(db, suggestion, Now, CancellationToken.None);
        // Its answer is written by the save that makes or changes the report, in that command's own context.
        db.Detach(suggestion);
        try
        {
            if (change is null)
            {
                await MakeReportAsync(suggestion, values, cancellationToken);
            }
            else
            {
                await SuggestedReport.SaveAsync(
                    sender, change.Report, change.After, request.ExpectedVersion, new SuggestionStep(suggestion.Id), me, logger, cancellationToken);
            }
        }
        catch (Exception ex)
        {
            await ReleaseAsync(suggestion.Id, me, ex);
            // The save went through, and only something after it failed: it is accepted, whatever this request met.
            if (ex is not OperationCanceledException && await AnsweredAsync(suggestion.Id, me, CancellationToken.None) is { } made)
            {
                await NoteWhatThePersonDidAsync(suggestion, values);
                return made;
            }
            throw;
        }

        var answer = await AnsweredAsync(suggestion.Id, me, CancellationToken.None) ?? throw new InvalidOperationException("The accept ended without a report.");
        await NoteWhatThePersonDidAsync(suggestion, values);
        return answer;
    }

    /// <summary>
    /// Where the engine decided about the suggestion and wrote nothing (a trial, or acceptance was stopped), its decision takes what the
    /// reviewer did: accepted it as it came, or with a value of their own (roadmap 1G.0 PR 23, automatic acceptance, A10). A save of its
    /// own after the accept's: the accept stands whatever becomes of this one, and a trial's result that lacks one row is not worth
    /// telling a reviewer that their accept failed.
    /// </summary>
    private async Task NoteWhatThePersonDidAsync(InterfaceSuggestion suggestion, SuggestedReportValues values)
    {
        try
        {
            await EngineAnswer.PersonAnsweredAsync(db, suggestion, WhatThePersonDid(suggestion, values), Now, CancellationToken.None);
            await db.SaveChangesAsync(CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "What the reviewer did with suggestion {SuggestionId} could not be written on the engine's decision.", suggestion.Id);
        }
    }

    /// <summary>
    /// <see cref="InterfaceAcceptancePersonDid.Same"/> when the reviewer took every value as dispatch sent it, to the minute;
    /// <see cref="InterfaceAcceptancePersonDid.Changed"/> when they typed another number or time, or kept the report's place. The place
    /// they chose for an address is not compared: no rule sets a place yet (PR 24).
    /// </summary>
    internal static string WhatThePersonDid(InterfaceSuggestion suggestion, SuggestedReportValues values)
    {
        var proposed = suggestion.Proposed.ToDictionary(v => v.Field, v => v.Value);
        var ownNumber = values.CallNumber?.Trim() is { } number
                        && !(proposed.TryGetValue(CallForServiceMessage.CallNumber, out var sent) && string.Equals(sent, number, StringComparison.Ordinal));
        var ownTime = values.ReportedOn is { } reported
                      && !(proposed.TryGetValue(CallForServiceMessage.ReceivedAt, out var received) && received is not null
                           && SuggestedValues.Minute(received) == SuggestedValues.ToTheMinute(reported.ToUniversalTime()));
        return ownNumber || ownTime || values.KeepPlace ? InterfaceAcceptancePersonDid.Changed : InterfaceAcceptancePersonDid.Same;
    }

    private DateTime Now => _time.GetUtcNow().UtcDateTime;

    /// <summary>"New report from call": the report is started from the call as the calls list starts one (D12), and nothing else is.</summary>
    private Task MakeReportAsync(InterfaceSuggestion suggestion, SuggestedReportValues values, CancellationToken cancellationToken) =>
        sender.Send(
            new CreateIncidentCommand(
                new IncidentDetails { IncidentNum = string.Empty, LocalNum = string.Empty, CFSNum = values.CallNumber?.Trim() ?? string.Empty },
                values.ReportedOn, suggestion.CallId, values.LocationId)
            {
                AcceptsSuggestionId = suggestion.Id,
            },
            cancellationToken);

    /// <summary>A change to save: the report as it was read, and what its fields are to hold.</summary>
    private sealed record ReportChange(IncidentDto Report, SuggestedFieldsOfReport After);

    /// <summary>
    /// The report a change is for, read as its screen reads it, and what it is to hold. It is saved whole, so what is not changed goes
    /// back as it was read, and must be what the reviewer read (<paramref name="expectedVersion"/>).
    /// </summary>
    private async Task<ReportChange> ReadChangeAsync(
        InterfaceSuggestion suggestion, SuggestedReportValues values, Guid? expectedVersion, CancellationToken cancellationToken)
    {
        if (expectedVersion is null)
            throw new ValidationException([new ValidationFailure(nameof(AcceptSuggestionCommand.ExpectedVersion), "Send the version of the report you read.")]);
        var report = await SuggestedReport.ReadAsync(sender, suggestion.RecordId!.Value, cancellationToken);
        if (expectedVersion != report.Version)
            throw new RecordVersionConflictException("incident");
        return new ReportChange(report, Changed(suggestion, values, SuggestedReport.FieldsOf(report)));
    }

    /// <summary>The report's fields with what was suggested, or the reviewer's own values for it.</summary>
    private static SuggestedFieldsOfReport Changed(InterfaceSuggestion suggestion, SuggestedReportValues values, SuggestedFieldsOfReport before)
    {
        var proposed = suggestion.Proposed.ToDictionary(v => v.Field, v => v.Value);
        List<ValidationFailure> refused = [];
        void Refuse(string value, string message) => refused.Add(new ValidationFailure($"{nameof(AcceptSuggestionCommand.Values)}.{value}", message));

        var after = before;
        if (proposed.TryGetValue(CallForServiceMessage.CallNumber, out var number))
            after = after with { CallNumber = values.CallNumber?.Trim() ?? number ?? before.CallNumber };
        else if (values.CallNumber is not null)
            Refuse(nameof(SuggestedReportValues.CallNumber), "This suggestion doesn't change the call number.");

        if (proposed.TryGetValue(CallForServiceMessage.ReceivedAt, out var received))
            after = after with { ReportedOnUtc = values.ReportedOn ?? (received is null ? before.ReportedOnUtc : SuggestedValues.Minute(received)) };
        else if (values.ReportedOn is not null)
            Refuse(nameof(SuggestedReportValues.ReportedOn), "This suggestion doesn't change when it was reported.");

        if (CallSuggestionWriter.PlaceFields.Any(proposed.ContainsKey))
        {
            // The index's place for the address is the reviewer's to choose (D14): none is guessed.
            if (values.LocationId is null && !values.KeepPlace)
                Refuse(nameof(SuggestedReportValues.LocationId), "Choose the place for the call's address, or keep the report's.");
            after = after with { LocationId = values.LocationId ?? before.LocationId };
        }
        else if (values.LocationId is not null)
        {
            Refuse(nameof(SuggestedReportValues.LocationId), "This suggestion doesn't change the place.");
        }

        if (refused.Count == 0 && before.ChangesTo(after).Count == 0)
            refused.Add(new ValidationFailure(nameof(AcceptSuggestionCommand.Values), "This would change nothing on the report. Reject the suggestion instead."));
        return refused.Count == 0 ? after : throw new ValidationException(refused);
    }

    /// <summary>A place takes the permission its picker asks for, refused as not found, before anything is marked.</summary>
    private async Task EnsurePlaceAsync(Guid? locationId, CancellationToken cancellationToken)
    {
        if (locationId is { } id
            && (!db.Access.CanReadLocations
                || !await db.Locations.AsNoTracking().AnyAsync(l => l.Id == id && l.JurisdictionId == tenant.GetJurisdictionId(), cancellationToken)))
            throw new InvalidOperationException(CreateIncidentHandler.LocationNotFound);
    }

    /// <summary>
    /// What accepting it made or changed, when <paramref name="me"/> did; null otherwise. Theirs to be told whether or not their roles
    /// let them read the report they made, which can hide the call from them.
    /// </summary>
    private async Task<AcceptedSuggestionDto?> AnsweredAsync(Guid suggestionId, Guid me, CancellationToken cancellationToken)
    {
        var answered = await db.InterfaceSuggestions.AsNoTracking()
            .Where(s => s.Id == suggestionId && s.Status == InterfaceSuggestionStatus.Accepted && s.AnsweredByUserId == me && s.RecordId != null)
            .Select(s => new { s.Kind, IncidentId = s.RecordId!.Value })
            .FirstOrDefaultAsync(cancellationToken);
        if (answered is null)
            return null;
        var recordNumber = await db.Incidents.AsNoTracking().WhereVisibleTo(db.Access).Where(i => i.Id == answered.IncidentId)
            .Select(i => (long?)i.RecordNumber).FirstOrDefaultAsync(cancellationToken);
        return new AcceptedSuggestionDto(suggestionId, answered.Kind, answered.IncidentId, recordNumber);
    }

    /// <summary>
    /// After an accept that ended in <paramref name="failure"/>: the suggestion waits again, with why when a rule refused it. Read
    /// afresh and finished whatever became of the request, so no closed browser leaves one marked. One the save did accept stays so.
    /// </summary>
    private async Task ReleaseAsync(Guid suggestionId, Guid me, Exception failure)
    {
        try
        {
            if (await db.InterfaceSuggestions.FirstOrDefaultAsync(s => s.Id == suggestionId, CancellationToken.None) is not { } suggestion)
                return;
            suggestion.Release(me, SuggestionRules.RefusalOf(failure), Now);
            await db.SaveChangesAsync(CancellationToken.None);
        }
        catch (Exception ex)
        {
            // Dispatch changed it meanwhile, or the database is gone: it is free again after AcceptTimeout either way, and the
            // failure the reviewer is told of is the first.
            logger.LogWarning(ex, "Suggestion {SuggestionId} could not be set waiting again after an accept that failed.", suggestionId);
        }
    }
}

/// <summary>The rules the answers to a suggestion share.</summary>
internal static class SuggestionRules
{
    public static async Task EnsureOpenAsync(IApplicationDbContext db, InterfaceSuggestion suggestion, CancellationToken cancellationToken)
    {
        if (await db.InterfaceSuggestions.AsNoTracking().Where(s => s.Id == suggestion.Id).WhereOpen(db.Access, db).AnyAsync(cancellationToken))
            return;
        throw new DomainException(InterfaceSuggestion.SettledCode, suggestion.Kind == InterfaceSuggestionKind.NewReport
            ? "A report was started from this call already, so there is nothing to answer."
            : "The report was deleted or voided, so there is nothing to answer.");
    }

    /// <summary>An answer is to what its reviewer read: a newer message of the call makes them look again.</summary>
    public static void EnsureRevision(InterfaceSuggestion suggestion, int revision)
    {
        if (suggestion.Revision != revision)
            throw new RecordVersionConflictException("suggestion");
    }

    /// <summary>
    /// Saves an answer, or the mark of one. When another save of the suggestion came first, the refusal says what it was: it is being
    /// accepted, or was answered; a change by dispatch is a conflict.
    /// </summary>
    public static async Task SaveAnswerAsync(IApplicationDbContext db, InterfaceSuggestion suggestion, DateTime nowUtc, CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            db.Detach(suggestion);
            (await SuggestionScope.FindAsync(db, suggestion.Id, cancellationToken)).EnsureFree(nowUtc);
            throw new RecordVersionConflictException("suggestion");
        }
    }

    /// <summary>
    /// Which refusal of the fixed list a failed accept was; null for a failure that is no rule's (a lost connection, a cancelled
    /// request), and for the suggestion's own refusals. Never a message: one can name a person or quote what was typed.
    /// </summary>
    public static InterfaceSuggestionRefusal? RefusalOf(Exception failure) => failure switch
    {
        ValidationException => InterfaceSuggestionRefusal.NotValid,
        DemoLimitExceededException => InterfaceSuggestionRefusal.LimitReached,
        UnauthorizedAccessException => InterfaceSuggestionRefusal.NotPermitted,
        RecordVersionConflictException or DbUpdateConcurrencyException => InterfaceSuggestionRefusal.ChangedMeanwhile,
        DomainException domain => domain.Code switch
        {
            "record.locked" or "record.lock.required" or "record.lock.ownership" => InterfaceSuggestionRefusal.Locked,
            "incident.review.pending" => InterfaceSuggestionRefusal.WaitingForReview,
            "incident.amendment.required" => InterfaceSuggestionRefusal.NeedsAmendment,
            _ when domain.Code.StartsWith("interface.suggestion.", StringComparison.Ordinal) => null,
            _ => InterfaceSuggestionRefusal.RuleRefused,
        },
        // A report out of the reviewer's reach reads as not there.
        InvalidOperationException ours when RequestExceptionClassifier.IsOurs(ours) =>
            RequestExceptionClassifier.IsNotFound(ours.Message) ? InterfaceSuggestionRefusal.NotPermitted : InterfaceSuggestionRefusal.RuleRefused,
        _ => null,
    };
}

/// <summary>A report read, locked and saved for a suggestion as its own screen does it, by the same requests, as the user.</summary>
internal static class SuggestedReport
{
    public static async Task<IncidentDto> ReadAsync(ISender sender, Guid incidentId, CancellationToken cancellationToken) =>
        await sender.Send(new GetIncidentByIdQuery(incidentId), cancellationToken) ?? throw new InvalidOperationException("Incident not found.");

    public static SuggestedFieldsOfReport FieldsOf(IncidentDto report) => new(report.Details.CFSNum, report.ReportedOn, report.LocationId);

    /// <summary>
    /// Saves <paramref name="report"/>, as it was read, with <paramref name="fields"/> in place of its own, under the user's lock, and
    /// lets go of the lock unless they held it before.
    /// </summary>
    public static async Task SaveAsync(
        ISender sender, IncidentDto report, SuggestedFieldsOfReport fields, Guid? expectedVersion, SuggestionStep step, Guid me, ILogger logger,
        CancellationToken cancellationToken)
    {
        var held = report.IsLocked && report.LockedByUserId == me;
        await sender.Send(new AcquireIncidentLockCommand(report.Id), cancellationToken);
        try
        {
            await sender.Send(
                new SaveIncidentPageCommand(
                    report.Id,
                    report.Details with { CFSNum = fields.CallNumber },
                    fields.LocationId,
                    report.OccurredOn,
                    OccurredOnTimeZoneId: report.OccurredOnTimeZoneId,
                    ExpectedVersion: expectedVersion,
                    When: new IncidentWhen(report.OccurredTo, fields.ReportedOnUtc))
                {
                    Suggestion = step,
                },
                cancellationToken);
        }
        finally
        {
            if (!held)
                await UnlockAsync(sender, report.Id, logger);
        }
    }

    /// <summary>Whatever became of the save, and of the request: a lock left behind only lapses, so failing to let go is no failure of either.</summary>
    private static async Task UnlockAsync(ISender sender, Guid incidentId, ILogger logger)
    {
        try
        {
            await sender.Send(new ReleaseIncidentLockCommand(incidentId), CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "The lock on incident {IncidentId} taken to answer a suggestion was not released; it will lapse.", incidentId);
        }
    }
}
