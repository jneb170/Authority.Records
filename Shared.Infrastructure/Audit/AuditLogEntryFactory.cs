using System.Globalization;
using System.Text.Json;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Admin.Queries.GetAuditLogs;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.FieldContacts;
using Modules.Records.Domain.Entities.Interfaces;
using Modules.Records.Domain.Entities.Lookups;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Evidence;
using Modules.Records.Domain.Retention;
using Modules.Records.Domain.ProtectionOrders;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.Audit;

internal static partial class AuditLogEntryFactory
{
    /// <summary>
    /// Event properties that name the user who performed the action, checked in order.
    /// Lock and lifecycle events carry the actor here; so do delete/restore/link events.
    /// </summary>
    private static readonly string[] ActorPropertyNames =
    [
        "UserId",
        "ChangedByUserId",
        "DeletedByUserId",
        "RestoredByUserId",
        "IssuedByUserId",
        "LinkedByUserId",
        "UnlinkedByUserId"
    ];

    /// <summary>How many of the contacts a disposal took the message of its row names; the row's payload has them all.</summary>
    private const int DisposedNamedInMessage = 20;

    private static string Contacts(int count) => count == 1 ? "1 field contact" : $"{count} field contacts";

    /// <summary>
    /// Builds the audit row for a domain event.
    /// </summary>
    /// <param name="actorUserId">
    /// The user executing the current save (from the request's claims), used when the event
    /// itself does not name its actor. The row is never attributed from the aggregate's
    /// CreatedBy/ModifiedBy stamps: those are only written by the save interceptor after this
    /// row is built, so they still hold the <em>previous</em> modifier (issue #119).
    /// </param>
    /// <param name="actorDisplayNames">Display names for the actors in this save, keyed by user ID.</param>
    public static AuditLogReadModel CreateFromDomainEvent(
        IDomainEvent domainEvent,
        Guid jurisdictionId,
        Guid? actorUserId,
        IReadOnlyDictionary<Guid, string>? actorDisplayNames = null,
        Guid? agencyId = null,
        IAuditIdentifierTokenizer? tokenizer = null)
    {
        tokenizer ??= NoKey;
        var metadata = DescribeDomainEvent(domainEvent, tokenizer);
        var userId = ResolveActor(domainEvent, actorUserId);

        string? displayName = null;
        if (userId.HasValue && actorDisplayNames is not null)
            actorDisplayNames.TryGetValue(userId.Value, out displayName);

        // A lock takeover names whom the lock was taken from, so the log alone shows who took
        // over from whom and why (#127). The row's user is the new holder.
        if (IsLockOverridden(domainEvent.GetType())
            && ReadGuidProperty(domainEvent, PreviousLockHolderPropertyName) is { } previousHolder)
        {
            string? previousName = null;
            actorDisplayNames?.TryGetValue(previousHolder, out previousName);
            metadata = metadata with
            {
                Message = Truncate(
                    $"{RestrictableRecordTypes.Title(metadata.RecordType)} lock taken over from {previousName ?? "another user"}. Reason: {Scrubbed(ReadProperty(domainEvent, "Reason"), tokenizer)}",
                    AuditMessageMaxLength)
            };
        }

        return AuditLogReadModel.Create(
            id: Guid.NewGuid(),
            eventId: domainEvent.EventId,
            eventType: AuditEventTypeFormatter.FromType(domainEvent.GetType()),
            severity: metadata.Severity,
            occurredOnUtc: domainEvent.OccurredOnUtc,
            jurisdictionId: jurisdictionId,
            aggregateId: domainEvent.AggregateId,
            aggregateVersion: domainEvent.AggregateVersion,
            recordType: metadata.RecordType,
            actionType: metadata.ActionType,
            userId: userId,
            message: metadata.Message,
            payload: Payload(domainEvent, tokenizer),
            userDisplayName: displayName,
            agencyId: agencyId);
    }

    /// <summary>
    /// The actor for an event: the user the event names, else the user executing the save,
    /// else null (a genuine system action, shown as "System"). The stop of a connection's automatic acceptance is always the
    /// system's (roadmap 1G.0 PR 23, A18), also in the save of a person who put a new matching live: that is their own row.
    /// </summary>
    public static Guid? ResolveActor(IDomainEvent domainEvent, Guid? actorUserId)
    {
        if (domainEvent is InterfaceConnectionChangedDomainEvent { Acceptance: InterfaceAcceptanceTurn.Stopped })
            return null;
        foreach (var propertyName in ActorPropertyNames)
        {
            var explicitActor = ReadGuidProperty(domainEvent, propertyName);
            if (explicitActor.HasValue)
                return explicitActor;
        }

        return actorUserId.HasValue && actorUserId.Value != Guid.Empty ? actorUserId : null;
    }

    /// <summary>
    /// Every user an event's audit row names: its actor, and for a lock takeover the user the lock
    /// was taken from. Their display names are looked up before the rows are built.
    /// </summary>
    public static IEnumerable<Guid> NamedUsers(IDomainEvent domainEvent, Guid? actorUserId)
    {
        if (ResolveActor(domainEvent, actorUserId) is { } actor)
            yield return actor;

        if (IsLockOverridden(domainEvent.GetType())
            && ReadGuidProperty(domainEvent, PreviousLockHolderPropertyName) is { } previousHolder)
            yield return previousHolder;
    }

    private const string PreviousLockHolderPropertyName = "PreviousHolderUserId";

    // ---- Typed text (roadmap 1.4, the conductor's ruling after #333) ----------------------------------------------

    /// <summary>
    /// The tokenizer of a caller that has none (a test building a row by hand): a scrubbed run is then written as [SSN] or
    /// [PHONE]. <c>AppDbContext</c> passes the host's, so the rows it saves carry the run's token (PR 5b).
    /// </summary>
    internal static readonly IAuditIdentifierTokenizer NoKey = new NoAuditIdentifierTokenizer();

    /// <summary>
    /// The text a user typed into a change, such as the reason for a void, a reopen, an amendment, a lock take-over, an
    /// exceptional clearance, a name merge or unmerge, or a protection order's change, or a location's comments. It is
    /// record content: the record keeps it as typed, and the audit row keeps it readable for the auditor, but every
    /// SSN- or phone-shaped run is replaced as in search text (<see cref="AuditCriteria.ScrubFreeText"/>). A property
    /// of an event is typed text when it holds text and its name ends in one of these: a description or a title too (an
    /// incident's or a citation's description, a narrative's title, a role's, an attachment's), and the name of a file a user
    /// chose (a mugshot's), a location's place names, apartment, county, place description and unread coordinate text. A custom report's or a code group's name (1.28, D25) is <c>ReportName</c> or <c>GroupName</c>, a
    /// narrative template's (2.4) <c>TemplateName</c>, one of its "What happened?" types' (4.13) <c>EntryTypeName</c>, the name an agency gives a role (1.3R, R4) <c>RoleDisplayName</c>,
    /// the name it gives an interface connection (1G.0, D2) <c>ConnectionName</c>, and the name of a field it adds to its
    /// reports (4.11, D12) <c>FieldName</c>, with the code of the role that field is about, <c>AboutRole</c>, and the name of a layer of
    /// its areas (1.12, D14) <c>LayerName</c>.
    /// </summary>
    [System.Text.RegularExpressions.GeneratedRegex(@"(Reason|Comments?|Notes?|Remarks|Explanation|Justification|Recipient|Description|Title|FileName|Reference|ReportName|GroupName|TemplateName|EntryTypeName|RoleDisplayName|ConnectionName|FieldName|LayerName|AboutRole|PlaceNames?|AptSuite|County|CoordinatesText)$",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex TypedTextName();

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Type, string[]> TypedTextByType = new();

    /// <summary>The typed-text properties of an event type (<see cref="TypedTextName"/>): what its row scrubs.</summary>
    public static IReadOnlyList<string> TypedTextProperties(Type eventType) => TypedTextByType.GetOrAdd(eventType, static t => t
        .GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)
        .Where(p => p.PropertyType == typeof(string) && TypedTextName().IsMatch(p.Name))
        .Select(p => p.Name)
        .ToArray());

    /// <summary>
    /// The payload of a change row a handler added itself (a duplicate override's reason, a VIN warning's), with each
    /// top-level text property named as typed text (<see cref="TypedTextName"/>) scrubbed as an event's is, so a reason
    /// typed past a duplicate check is masked like any other (roadmap 1.4 PR 5b). Scrubbing is idempotent (a token holds no
    /// digit), so an event's row, already scrubbed, is unchanged. A payload that is not a JSON object is left as it is.
    /// </summary>
    public static string ScrubTypedTextPayload(string payload, IAuditIdentifierTokenizer? tokenizer)
    {
        tokenizer ??= NoKey;
        System.Text.Json.Nodes.JsonObject? properties;
        try
        {
            properties = System.Text.Json.Nodes.JsonNode.Parse(payload) as System.Text.Json.Nodes.JsonObject;
        }
        catch (JsonException)
        {
            return payload;
        }
        if (properties is null)
            return payload;

        var changed = false;
        foreach (var (name, value) in properties.ToList())
        {
            // By the events' rule, whatever the payload's casing: a camelCase "reason" is typed text as "Reason" is.
            if (name.Length > 0 && TypedTextName().IsMatch(char.ToUpperInvariant(name[0]) + name[1..])
                && value is System.Text.Json.Nodes.JsonValue text && text.TryGetValue<string>(out var typed))
            {
                var scrubbed = AuditCriteria.ScrubFreeText(typed, tokenizer);
                if (scrubbed != typed)
                {
                    properties[name] = scrubbed;
                    changed = true;
                }
            }
        }
        return changed ? properties.ToJsonString() : payload;
    }

    /// <summary>Typed text as a change row's message carries it, scrubbed.</summary>
    private static string? Scrubbed(object? typed, IAuditIdentifierTokenizer tokenizer) =>
        typed is string text ? AuditCriteria.ScrubFreeText(text, tokenizer) : typed?.ToString();

    /// <summary>
    /// A warrant history entry's coded facts as the row's description gives them (": recalled (late recall)",
    /// ": still valid, with the court"), from the event's enum names only, never typed text.
    /// </summary>
    private static string WarrantHistoryFacts(WarrantHistoryRecordedDomainEvent history)
    {
        if (history.Outcome is null)
            return string.Empty;
        var text = ": " + WordsOf(history.Outcome);
        if (history.Qualifier is { } qualifier)
            text += history.Kind switch
            {
                Modules.Records.Domain.Warrants.WarrantHistoryKind.Confirmation => ", with " + WordsOf(qualifier),
                Modules.Records.Domain.Warrants.WarrantHistoryKind.Validation => ", contact " + WordsOf(qualifier),
                _ => ", " + WordsOf(qualifier),
            };
        if (history.LateRecall)
            text += " (late recall)";
        return text;
    }

    /// <summary>An enum name as words: "ReturnedUnserved" becomes "returned unserved".</summary>
    private static string WordsOf(string name) =>
        string.Concat(name.Select((c, i) => i > 0 && char.IsUpper(c) ? " " + char.ToLowerInvariant(c) : char.ToLowerInvariant(c).ToString()));

    /// <summary>
    /// The event as its row's payload: each identifier in it as its token, or as "provided", and every typed-text property
    /// scrubbed as the message's is. The outbox keeps the event as it was raised, for the handlers that build the read
    /// models from it.
    /// </summary>
    public static string Payload(IDomainEvent domainEvent, IAuditIdentifierTokenizer? tokenizer = null)
    {
        var type = domainEvent.GetType();
        if (MasksOf(type).Length == 0)
            return JsonSerializer.Serialize(domainEvent, type);

        var node = JsonSerializer.SerializeToNode(domainEvent, type);
        if (node is System.Text.Json.Nodes.JsonObject properties)
            MaskProperties(properties, domainEvent, tokenizer ?? NoKey);
        return node?.ToJsonString() ?? "null";
    }

    /// <summary>Matches the audit row's Message column length.</summary>
    private const int AuditMessageMaxLength = 512;

    /// <summary>
    /// The rules on how long evidence or records are kept that a save changed, each from what it was; null for any other setting, or where
    /// none changed. The stored value names every rule, and two of them side by side are longer than a message (the payload holds both).
    /// </summary>
    private static string? RetentionRulesChanged(AgencyConfigurationSetDomainEvent set)
    {
        IEnumerable<string> changed;
        if (set.Key == ConfigurationKeys.EvidenceRetentionRules)
        {
            var (was, now) = (EvidenceRetentionRules.FromSetting(set.PreviousValue), EvidenceRetentionRules.FromSetting(set.Value));
            changed = EvidenceRetentionRules.Names.Where(n => was[n] != now[n]).Select(n => $"{n} from {was[n]} to {now[n]}");
        }
        else if (RetentionRuleSet.All.FirstOrDefault(s => s.Key == set.Key) is { } rules)
        {
            var (was, now) = (rules.FromSetting(set.PreviousValue), rules.FromSetting(set.Value));
            changed = rules.Slots.Where(s => was[s.Name] != now[s.Name])
                .Select(s => $"{s.Name} from {was[s.Name].Write(s.Band)} to {now[s.Name].Write(s.Band)}");
        }
        else
        {
            return null;
        }
        var text = string.Join(", ", changed);
        return text.Length == 0 ? null : text;
    }

    /// <summary>
    /// The order the agency gave its roles (roadmap 3.11, D21), said as what it is now: with the one before beside it, the end of both
    /// would run past the message's length. The payload holds both whole. A custom role is named by its key, as this has no names.
    /// </summary>
    private static string RoleOrderSet(string value, string by) =>
        Truncate($"The order of the roles was changed.{by} Highest first: {Ranked(value)}.", AuditMessageMaxLength);

    /// <summary>The order taken away again, with what it was.</summary>
    private static string RoleOrderReset(string was, string by) =>
        Truncate($"The order of the roles went back to the standard one.{by} It was, highest first: {Ranked(was)}.", AuditMessageMaxLength);

    private static string Ranked(string order) => string.Join(", ", order.Split(',').Select(r => RoleNames.DisplayName(r)));

    /// <summary>
    /// The settings the application writes beside a change of another (roadmap 1.11, D27; 1.20R, D6), said as what they mean: a change that
    /// waits, and the states whose evidence rules or records schedule still apply. Null for any other key.
    /// </summary>
    private static string? DescribeKeptByTheApplication(string key, string value, string by)
    {
        if (SettingWaits.WaitsFor(key) is { } setting && WaitingChange.Find(value) is { } waiting)
            return $"Configuration {setting.Key} changes on {waiting.TakesEffectAtUtc:yyyy-MM-dd HH:mm} UTC to " +
                   $"{(waiting.Value is null ? "its default" : $"\"{waiting.Value}\"")}: what a change loosens of how {(setting.Area == SettingAreas.Evidence ? "evidence is" : "records are")} kept waits.{by}";
        var left = key switch
        {
            ConfigurationKeys.EvidenceFormerStates => "The agency left a state while it held evidence. Evidence rules still applied, until (UTC): ",
            ConfigurationKeys.RetentionFormerStates => "The agency left a state while its records schedule let records go. The rules of each state, and how grave it has each offense, still applied, until (UTC): ",
            _ => null,
        };
        return left is null ? null : $"{left}{string.Join(", ", FormerState.Read(value).Select(s => $"{UsStates.NameOf(s.Code)} {s.UntilUtc:yyyy-MM-dd HH:mm}"))}.{by}";
    }

    private static bool IsLockOverridden(Type type) =>
        type.IsGenericType && type.GetGenericTypeDefinition() == typeof(LockOverriddenDomainEvent<>);

    // A role in an audit row (1.3R, R24): its key, which settings and assignments hold, and the name the agency gave it, which
    // people read. A default role keeping the code's name is named by its key alone, as every row before 1.3R was.
    private static string RoleShown(string key, string? displayName, IAuditIdentifierTokenizer tokenizer)
        => string.IsNullOrWhiteSpace(displayName) ? key : $"{key} (\"{Scrubbed(displayName, tokenizer)}\")";

    // The restricted access a change to a role or to the structure confirmed (1.3R, R10), ahead of the lists so truncation never
    // cuts it; nothing when none needed it.
    private static string Confirmed(string[]? confirmed, int maxLength = ConfirmedMaxLength)
        => confirmed is { Length: > 0 }
            ? $" (confirmed as restricted access or limited to units: {Shortened(confirmed, maxLength)})"
            : "";

    // The permissions a change names: a long list is shortened by whole permissions, saying how many are left out; the row's
    // payload has them all.
    private static string Shortened(string[] permissions, int maxLength)
    {
        var named = 1;
        for (var length = permissions[0].Length; named < permissions.Length && length + permissions[named].Length + 2 <= maxLength; named++)
            length += permissions[named].Length + 2;
        var more = named < permissions.Length ? $" and {permissions.Length - named} more" : "";
        return $"{string.Join(", ", permissions.Take(named))}{more}";
    }

    // A change to a role the editor holds (1.3 D27; 1.3R, R24), ahead of the lists so truncation never cuts it.
    private static string OwnAccess(bool changesEditorsOwnAccess) => changesEditorsOwnAccess ? " (changes the editor's own access)" : "";

    private const int ConfirmedMaxLength = 240;

    // An acceptance from the default (1.3R, R9) names two lists ahead of what it added, so each is shorter.
    private const int AcceptedMaxLength = 110;

    // A sentence that what was confirmed ends: the sentence is shortened for it, never the other way round.
    private static string WithConfirmed(string? description, string[]? confirmed)
    {
        var ending = $"{Confirmed(confirmed)}.";
        return Truncate(description ?? "", AuditMessageMaxLength - ending.Length) + ending;
    }

    // An attachment's reference on its record (roadmap 1.8: INC-A3); never throws, since a row must be written whatever the
    // event holds.
    private static string AttachmentReference(string? ownerType, int sequence) =>
        AttachmentOwnerTypes.PrefixOf(ownerType) is { } prefix ? $"{prefix}-A{sequence}" : $"A{sequence}";

    /// <summary>What a hold is on: the item's tag, or its report's kind, which the row's record says (1.11, D11).</summary>
    private static string HeldBy(string? tagNumber, string? ownerType) =>
        tagNumber is null ? $"every item on this {ownerType?.ToLowerInvariant()}" : tagNumber;

    /// <summary>What was done to a disposition request, as a phrase of its row's message (1.11, D14).</summary>
    private static string DispositionAct(string change) => change switch
    {
        EvidenceDispositionChanges.TermsChanged => "terms changed",
        EvidenceDispositionChanges.ItemsAdded => "items added",
        EvidenceDispositionChanges.ItemsRemoved => "items removed",
        EvidenceDispositionChanges.CaseOfficerSignedOff => "signed off by the case officer",
        EvidenceDispositionChanges.SupervisorSignedOff => "signed off by a supervisor for a case officer who has left",
        EvidenceDispositionChanges.ProsecutorSignOffRecorded => "prosecutor's sign-off recorded",
        EvidenceDispositionChanges.WitnessAwaited => "destruction recorded, waiting for its witness",
        EvidenceDispositionChanges.CarriedOut => "carried out",
        EvidenceDispositionChanges.RecipientRelinked => "recipient's name record corrected",
        EvidenceDispositionChanges.RecipientMoved => "recipient's name record followed a merge of names or its undo",
        _ => change.ToLowerInvariant(),
    };

    private static string Truncate(string value, int maxLength)
    {
        if (value.Length <= maxLength)
            return value;

        // Never between the two halves of a character outside the basic plane: Npgsql refuses half of one.
        var cut = maxLength - 1;
        if (char.IsHighSurrogate(value[cut - 1]))
            cut--;
        return value[..cut] + "…";
    }

    public static AuditLogReadModel CreateSystemLockExpired(
        Guid jurisdictionId,
        Guid aggregateId,
        long aggregateVersion,
        string recordType,
        DateTime occurredOnUtc,
        Guid lockedByUserId,
        DateTime lockedAtUtc,
        Guid? agencyId = null)
    {
        var payload = JsonSerializer.Serialize(new
        {
            AggregateType = recordType,
            LockedByUserId = lockedByUserId,
            LockedAtUtc = lockedAtUtc,
            ExpiredAtUtc = occurredOnUtc
        });

        return AuditLogReadModel.Create(
            id: Guid.NewGuid(),
            eventId: Guid.NewGuid(),
            eventType: "SystemLockExpired",
            severity: "Warning",
            occurredOnUtc: occurredOnUtc,
            jurisdictionId: jurisdictionId,
            aggregateId: aggregateId,
            aggregateVersion: aggregateVersion,
            recordType: recordType,
            actionType: "LockExpired",
            userId: null,
            message: $"System released an expired {RestrictableRecordTypes.Noun(recordType)} lock.",
            payload: payload,
            agencyId: agencyId);
    }

    /// <summary>An organization type's fixed label (roadmap 1.13), or "not recorded".</summary>
    private static string OrganizationTypeShown(string? code) => code is null ? "not recorded" : OrganizationTypes.Label(code);

    private static AuditLogMetadata DescribeDomainEvent(IDomainEvent domainEvent, IAuditIdentifierTokenizer tokenizer)
    {
        var type = domainEvent.GetType();

        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(LockAcquiredDomainEvent<>))
        {
            var recordType = type.GenericTypeArguments[0].Name;
            return new AuditLogMetadata("Information", recordType, "LockAcquired", $"{RestrictableRecordTypes.Title(recordType)} lock acquired.");
        }

        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(LockReleasedDomainEvent<>))
        {
            var recordType = type.GenericTypeArguments[0].Name;
            return new AuditLogMetadata("Information", recordType, "LockReleased", $"{RestrictableRecordTypes.Title(recordType)} lock released.");
        }

        if (IsLockOverridden(type))
        {
            // CreateFromDomainEvent rewrites the message with the previous holder's name.
            var recordType = type.GenericTypeArguments[0].Name;
            return new AuditLogMetadata("Warning", recordType, "LockOverridden",
                $"{RestrictableRecordTypes.Title(recordType)} lock taken over from another user. Reason: {Scrubbed(ReadProperty(domainEvent, "Reason"), tokenizer)}");
        }

        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(LifecycleStatusChangedDomainEvent<>))
        {
            var recordType = type.GenericTypeArguments[0].Name;
            var previous = ReadProperty(domainEvent, "PreviousStatus")?.ToString() ?? "Unknown";
            var next = ReadProperty(domainEvent, "NewStatus")?.ToString() ?? "Unknown";
            return new AuditLogMetadata(
                "Information",
                recordType,
                "StatusChanged",
                $"{recordType} status changed from {previous} to {next}.");
        }

        // A void names the status it left and the reason, so the audit log alone shows why (#122).
        if (domainEvent is IncidentVoidedDomainEvent voided)
        {
            return new AuditLogMetadata("Warning", "Incident", "Voided",
                $"Incident voided (was {voided.PreviousStatus}). Reason: {Scrubbed(voided.Reason, tokenizer)}");
        }

        // A corrected incident number names both numbers and the reason (the owner's ruling of 14 December 2026), so the
        // log alone shows what the report was known as before and why it changed.
        if (domainEvent is IncidentNumberCorrectedDomainEvent renumbered)
        {
            return new AuditLogMetadata("Warning", "Incident", "NumberCorrected",
                $"Incident number corrected from {renumbered.PreviousNumber} to {renumbered.NewNumber}. Reason: {Scrubbed(renumbered.Reason, tokenizer)}");
        }

        // Supervisor review (roadmap 1.1). No comments or notes: they stay on the report, for its authors and reviewers.
        switch (domainEvent)
        {
            case IncidentReviewSubmittedDomainEvent submitted:
                return new AuditLogMetadata("Information", "Incident", "ReviewSubmitted",
                    $"Submitted for review (NIBRS: {submitted.NibrsErrorCount} errors, {submitted.NibrsWarningCount} warnings).");
            case IncidentReviewWithdrawnDomainEvent withdrawn:
                return new AuditLogMetadata("Information", "Incident", "ReviewWithdrawn",
                    withdrawn.OnVoid ? "Submission for review withdrawn when the report was voided." : "Submission for review withdrawn.");
            case IncidentReviewApprovedDomainEvent approved:
                var what = approved.IsSelfApproval ? "Self-approved" : "Approved";
                var opened = approved.OpenedReport ? " and opened" : string.Empty;
                var nibrsNote = approved.NibrsErrorCount > 0 ? $" with {approved.NibrsErrorCount} NIBRS error(s)" : string.Empty;
                return new AuditLogMetadata(approved.IsSelfApproval ? "Warning" : "Information", "Incident", "ReviewApproved",
                    $"{what}{opened}{nibrsNote}.");
            case IncidentReviewReturnedDomainEvent:
                return new AuditLogMetadata("Information", "Incident", "ReviewReturned",
                    "Returned to the author with comments.");
            // Amendments after approval (PR 3): the reason is the one text an amendment carries, as a void's is.
            case IncidentAmendmentStartedDomainEvent started:
                return new AuditLogMetadata("Information", "Incident", "AmendmentStarted",
                    Truncate($"Amendment of the approved report started. Reason: {Scrubbed(started.Reason, tokenizer)}", AuditMessageMaxLength));
            // Reopen on request (PR 8): the request's reason is the one text it carries, as a reopen's is; a decline's
            // reason stays on the request, shown to its requester and to those who may reopen reports.
            case IncidentReopenRequestedDomainEvent requested:
                return new AuditLogMetadata("Information", "Incident", "ReopenRequested",
                    Truncate($"Asked for the closed report to be reopened. Reason: {Scrubbed(requested.Reason, tokenizer)}", AuditMessageMaxLength));
            case IncidentReopenRequestApprovedDomainEvent reopenApproved:
                return new AuditLogMetadata("Information", "Incident", "ReopenRequestApproved",
                    reopenApproved.ReopenedDirectly
                        ? "Request to reopen the report ended: the report was reopened directly, with its own reason."
                        : "Request to reopen the report approved; the report was reopened with the request's reason.");
            case IncidentReopenRequestDeclinedDomainEvent:
                return new AuditLogMetadata("Information", "Incident", "ReopenRequestDeclined",
                    "Request to reopen the report declined, with a reason for the requester.");
            case IncidentReopenRequestWithdrawnDomainEvent reopenWithdrawn:
                return new AuditLogMetadata("Information", "Incident", "ReopenRequestWithdrawn",
                    reopenWithdrawn.OnVoid ? "Request to reopen the report withdrawn when the report was voided."
                    : reopenWithdrawn.OnReopen ? "Request to reopen the report withdrawn: its requester reopened the report."
                    : "Request to reopen the report withdrawn.");
            case IncidentAmendedDomainEvent:
                return new AuditLogMetadata("Information", "Incident", "Amended",
                    "Changed in an amendment after approval; it needs approval again before it closes.");
            // Supplement review (PR 6), raised by the supplement's link: no comments or notes, as for the report.
            case SupplementReviewSubmittedDomainEvent:
                return new AuditLogMetadata("Information", "Supplement", "ReviewSubmitted", "Supplement submitted for review.");
            case SupplementReviewWithdrawnDomainEvent:
                return new AuditLogMetadata("Information", "Supplement", "ReviewWithdrawn", "Supplement's submission for review withdrawn.");
            case SupplementReviewApprovedDomainEvent supplementApproved:
                return new AuditLogMetadata(supplementApproved.IsSelfApproval ? "Warning" : "Information", "Supplement", "ReviewApproved",
                    supplementApproved.IsSelfApproval ? "Supplement self-approved." : "Supplement approved.");
            case SupplementReviewReturnedDomainEvent:
                return new AuditLogMetadata("Information", "Supplement", "ReviewReturned", "Supplement returned to its author with comments.");
        }

        // The court appearance and the earlier-hearing demand live on the offense details, which raise no events of
        // their own (#219): the message names the old and new values of both, so the log alone shows how the appearance
        // time and the demand changed. The other offense details (the court location among them) are not covered.
        if (domainEvent is CitationCourtAppearanceChangedDomainEvent appearance)
        {
            return new AuditLogMetadata("Information", "Citation", "CourtAppearanceChanged",
                Truncate(DescribeCourtAppearanceChange(appearance), AuditMessageMaxLength));
        }

        // A change saved to an issued citation: the reason is the one text a correction carries, as an amendment's is.
        // What changed is on the save's other rows (details updated, court appearance changed, charges and links).
        if (domainEvent is CitationCorrectedDomainEvent corrected)
        {
            return new AuditLogMetadata("Information", "Citation", "Corrected",
                Truncate(corrected.Reason is { } reason
                    ? $"Issued citation corrected. Reason: {Scrubbed(reason, tokenizer)}"
                    : "Issued citation corrected. No reason given (the agency does not require one).", AuditMessageMaxLength));
        }

        // Settings changes name the key and both values, e.g. TimeZoneId (#125).
        // Roadmap 1.26: setup lists what it applied, so the new agency's trail starts with it.
        if (domainEvent is AgencySetUpDomainEvent setUp)
        {
            var agency = setUp.AgencyName is null ? "the agency" : $"{setUp.AgencyName} ({setUp.AgencyCode})";
            var what = setUp.NewAgency
                ? $"Agency {(setUp.AgencyName is null ? string.Empty : agency + " ")}set up from the defaults; the person who set it up was made a member"
                : $"Missing defaults applied to {agency}";
            var settings = setUp.SettingsWritten.Count == 0 ? "none" : string.Join(", ", setUp.SettingsWritten);
            // A count, not the names: some forty picklists would run past the message's length.
            return new AuditLogMetadata("Warning", "Configuration", "Created", Truncate(
                $"{what}: state {setUp.State}, time zone {setUp.TimeZoneId}. Settings stored: {settings}. " +
                $"{setUp.PicklistsSeeded.Count} picklist(s) given their default items. Every other setting follows its default.{RolesAndUnits(setUp)}",
                AuditMessageMaxLength));
        }

        if (domainEvent is AgencyConfigurationSetDomainEvent set)
        {
            // Roadmap 1.26: a change made by importing a configuration file says so.
            var by = set.Imported ? " By import of a configuration file." : string.Empty;
            if (DescribeKeptByTheApplication(set.Key, set.Value, by) is { } kept)
                return new AuditLogMetadata("Warning", "Configuration", "Updated", kept);
            if (RetentionRulesChanged(set) is { } rules)
                return new AuditLogMetadata(set.PreviousValue is null && !set.Restored ? "Information" : "Warning", "Configuration",
                    set.PreviousValue is null && !set.Restored ? "Created" : "Updated", Truncate($"Configuration {set.Key} changed: {rules}.{by}", AuditMessageMaxLength));
            if (set.Key == ConfigurationKeys.RoleOrder)
                return new AuditLogMetadata("Warning", "Configuration", "Updated", RoleOrderSet(set.Value, by));
            // The lock first (roadmap 3.11, D20), so that two long values never cut it off the message.
            var also = set.LockChangedTo switch { true => "locked against roles' and people's own, and ", false => "unlocked, and ", null => "" };
            if (set.Restored)
                return new AuditLogMetadata("Warning", "Configuration", "Updated", $"Configuration {set.Key} {also}set to \"{set.Value}\" (was the default).{by}");
            if (set.LockChangedTo is { } nowLocked && set.PreviousValue == set.Value)
                return new AuditLogMetadata("Warning", "Configuration", "Updated",
                    $"Configuration {set.Key} {(nowLocked ? "locked against roles' and people's own" : "unlocked")} at \"{set.Value}\".{by}");
            return set.PreviousValue is null
                ? new AuditLogMetadata("Information", "Configuration", "Created", $"Configuration {set.Key} {also}set to \"{set.Value}\".{by}")
                : new AuditLogMetadata("Warning", "Configuration", "Updated", Truncate(
                    $"Configuration {set.Key} {also}changed from \"{set.PreviousValue}\" to \"{set.Value}\"{Confirmed(set.Confirmed)}.{by}", AuditMessageMaxLength));
        }

        // A print or export of records (1.7): what, how, and the output number printed on the paper.
        if (domainEvent is RecordOutputRecordedDomainEvent output)
            return DescribeOutput(output, tokenizer);

        // Records release (1.19): the request number and dates, never the requester's details or a victim's name.
        switch (domainEvent)
        {
            case ReleaseRequestLoggedDomainEvent logged:
                return new AuditLogMetadata("Information", "ReleaseRequest", "Logged",
                    $"Records request {ReleaseRequests.FormatNumber(logged.Year, logged.Number)} logged, received {logged.ReceivedOn:MM/dd/yyyy}" +
                    (logged.DueOn is { } due ? $", due {due:MM/dd/yyyy}." : "."));
            case ReleaseRequestChangedDomainEvent changed:
                return new AuditLogMetadata("Information", "ReleaseRequest", "Changed",
                    Truncate($"Records request {ReleaseRequests.FormatNumber(changed.Year, changed.Number)}: {changed.What}.", AuditMessageMaxLength));
            case VictimPseudonymRecordedDomainEvent recorded:
                return new AuditLogMetadata("Warning", AuditSubjects.VictimPseudonym, "PseudonymRecorded",
                    $"Victim pseudonym recorded ({VictimPseudonyms.Label(recorded.Basis)}; form received {recorded.FormReceivedOn:MM/dd/yyyy}).");
            case VictimPseudonymWithdrawnDomainEvent:
                return new AuditLogMetadata("Warning", AuditSubjects.VictimPseudonym, "PseudonymWithdrawn", "Victim pseudonym withdrawn.");
            case ReleaseCopyCreatedDomainEvent created:
                return new AuditLogMetadata("Information", AuditSubjects.ReleaseCopy, "Prepared",
                    $"Release copy {created.Sequence} ({(created.Kind == ReleaseCopies.BasicInformation ? "basic information" : "report")}) of incident record {created.RecordNumber} started under records request {ReleaseRequests.FormatNumber(created.RequestYear, created.RequestNumber)}.");
            case ReleaseCopyDecidedDomainEvent decided:
                return new AuditLogMetadata("Information", AuditSubjects.ReleaseCopy, "Decided",
                    $"Release copy {decided.Sequence}: {decided.Decisions} decision(s) and {decided.Confirmations} confirmation(s) recorded.");
            case ReleaseCopyDiscardedDomainEvent discarded:
                return new AuditLogMetadata("Information", AuditSubjects.ReleaseCopy, "Discarded", $"Release copy {discarded.Sequence} discarded.");
            case VictimPseudonymChangedDomainEvent duty:
                return new AuditLogMetadata("Information", AuditSubjects.VictimPseudonym, "PseudonymDuty", Truncate($"Victim pseudonym: {duty.What}.", AuditMessageMaxLength));
            // Letters to a requester (3.4): the request's number, the letter's place and kind, and what was done; never its text or the address.
            case ReleaseLetterChangedDomainEvent letter:
                return new AuditLogMetadata("Information", "ReleaseLetter", "Letter", Truncate(
                    $"Records request {ReleaseRequests.FormatNumber(letter.RequestYear, letter.RequestNumber)}: letter {letter.Sequence} " +
                    $"({ReleaseLetters.Label(letter.Kind).ToLowerInvariant()}) {letter.What}.", AuditMessageMaxLength));
            case ReleaseLetterWordingChangedDomainEvent wording:
                return new AuditLogMetadata("Warning", "Configuration", "Updated",
                    $"Letters to requesters, {ReleaseLetters.Label(wording.Kind).ToLowerInvariant()}: {wording.What}.");
        }

        // The media blotter and public statistics (1.21, D40): the output by its kind and its date or table and period, never a
        // record or a person.
        switch (domainEvent)
        {
            case PublicOutputPreparedDomainEvent prepared:
                return new AuditLogMetadata("Information", "PublicOutput", "Prepared", Truncate(
                    $"{DescribePublicOutput(prepared.Kind, prepared.BlotterDate, prepared.Table, prepared.Period, prepared.PeriodStart)} prepared for issue " +
                    $"({prepared.RowCount} {(prepared.Kind == RecordOutputs.PublicStatistics ? "figures" : prepared.RowCount == 1 ? "row" : "rows")}" +
                    $"{(prepared.HeldCount > 0 ? $", {prepared.HeldCount} held" : "")}{(prepared.Decisions > 0 ? $", {prepared.Decisions} decision(s) about held rows" : "")}).",
                    AuditMessageMaxLength));
            case PublicOutputIssuedDomainEvent issued:
                return new AuditLogMetadata("Warning", "PublicOutput", "Issued", Truncate(
                    $"{DescribePublicOutput(issued.Kind, issued.BlotterDate, issued.Table, issued.Period, issued.PeriodStart)} issued as output {issued.OutputNumber}" +
                    $"{(issued.ReplacesId is null ? "" : ", replacing an earlier issue")}.", AuditMessageMaxLength));
        }

        // Court orders (1.20, 3.3): the order's number and status, never its subject, court, kind or scope (decision D25).
        switch (domainEvent)
        {
            case CourtOrderLoggedDomainEvent logged:
                return new AuditLogMetadata("Warning", AuditSubjects.CourtOrder, "Logged",
                    $"Court order {CourtOrders.FormatNumber(logged.Year, logged.Number)} logged ({CourtOrders.StatusLabel(logged.Status).ToLowerInvariant()}).");
            case CourtOrderChangedDomainEvent changed:
                return new AuditLogMetadata("Information", AuditSubjects.CourtOrder, "Changed",
                    Truncate($"Court order {CourtOrders.FormatNumber(changed.Year, changed.Number)}: {changed.What}.", AuditMessageMaxLength));
            case CourtOrderCarriedOutDomainEvent carriedOut:
                return new AuditLogMetadata("Warning", AuditSubjects.CourtOrder, "CarriedOut",
                    $"Court order {CourtOrders.FormatNumber(carriedOut.Year, carriedOut.Number)} carried out ({carriedOut.LineCount} {(carriedOut.LineCount == 1 ? "record" : "records")} in its scope).");
            case CourtOrderStatusChangedDomainEvent status:
                return new AuditLogMetadata("Warning", AuditSubjects.CourtOrder, "StatusChanged",
                    $"Court order {CourtOrders.FormatNumber(status.Year, status.Number)}: {CourtOrders.StatusLabel(status.From).ToLowerInvariant()} to {CourtOrders.StatusLabel(status.To).ToLowerInvariant()}.");
        }

        // The interface engine's connections (roadmap 1G.0, D2; CJIS AC-2(4), CA-3): the connection by its name, which is typed
        // text, scrubbed; never a record (a connection holds none) and never the agreement's values.
        switch (domainEvent)
        {
            case InterfaceConnectionCreatedDomainEvent created:
                return new AuditLogMetadata("Information", InterfaceConnectionRecordType, "Created", Truncate(
                    $"Interface connection \"{Scrubbed(created.ConnectionName, tokenizer)}\" made for the connector {created.ConnectorKey}, in set-up.",
                    AuditMessageMaxLength));
            case InterfaceConnectionChangedDomainEvent changed:
                return new AuditLogMetadata("Information", InterfaceConnectionRecordType, "Updated", Truncate(
                    $"Interface connection \"{Scrubbed(changed.ConnectionName, tokenizer)}\": {changed.What}.", AuditMessageMaxLength));
            case InterfaceConnectionStatusChangedDomainEvent status:
                return new AuditLogMetadata("Warning", InterfaceConnectionRecordType, "StatusChanged", Truncate(
                    $"Interface connection \"{Scrubbed(status.ConnectionName, tokenizer)}\": {InterfaceKindLabels.Of(status.From).ToLowerInvariant()} to {InterfaceKindLabels.Of(status.To).ToLowerInvariant()}.",
                    AuditMessageMaxLength));
            case InterfaceMessagesSentBackDomainEvent sent:
                var why = sent.HeldCause == InterfaceHeldCause.None ? sent.Outcome.ToString() : $"{sent.Outcome}, {sent.HeldCause}";
                return new AuditLogMetadata("Information", InterfaceConnectionRecordType, "MessagesProcessedAgain", Truncate(
                    $"Interface connection \"{Scrubbed(sent.ConnectionName, tokenizer)}\": {sent.Messages} {(sent.TestMode ? "test " : "")}{(sent.Messages == 1 ? "message" : "messages")} sent back to be processed again ({why}).",
                    AuditMessageMaxLength));
            case InterfaceBatchLetThroughDomainEvent batch:
                var brought = LowerFirst(InterfaceAcceptanceBatchOrigins.InWords(batch.Origin, batch.Size));
                return new AuditLogMetadata("Information", InterfaceConnectionRecordType, "BatchLetThrough", Truncate(
                    $"Interface connection \"{Scrubbed(batch.ConnectionName, tokenizer)}\": {brought}: " + (batch.LetThrough == InterfaceAcceptanceLetThrough.Confirmed
                        ? $"automatic acceptance of {batch.Reports ?? 0} new reports and {batch.Corrections ?? 0} corrections confirmed."
                        : $"let through to automatic acceptance with nobody asked, because the connection accepts files of any size (its choice for files, version {batch.FileRuleRevision})."),
                    AuditMessageMaxLength));
            case InterfaceRecordsSentAgainDomainEvent again:
                return new AuditLogMetadata("Information", InterfaceConnectionRecordType, "RecordsSentAgain", Truncate(
                    $"Interface connection \"{Scrubbed(again.ConnectionName, tokenizer)}\": {(again.Records is { } records ? $"{records} {(records == 1 ? "record" : "records")}" : "records")} to be sent again ({again.What}).",
                    AuditMessageMaxLength));
            case InterfaceKeyMadeDomainEvent made:
                return new AuditLogMetadata("Warning", InterfaceConnectionRecordType, "KeyMade", Truncate(
                    $"Interface connection \"{Scrubbed(made.ConnectionName, tokenizer)}\": {made.Mode.ToString().ToLowerInvariant()} key {made.KeyIdentifier} made{(made.Replaces is null ? "" : $" in place of {made.Replaces}")}{(made.NetworkRanges == 0 ? "" : $", held to {made.NetworkRanges} network {(made.NetworkRanges == 1 ? "range" : "ranges")}")}.",
                    AuditMessageMaxLength));
            case InterfaceKeyStoppedDomainEvent stopped:
                return new AuditLogMetadata("Warning", InterfaceConnectionRecordType, "KeyStopped", Truncate(
                    $"Interface connection \"{Scrubbed(stopped.ConnectionName, tokenizer)}\": {stopped.Mode.ToString().ToLowerInvariant()} key {stopped.KeyIdentifier} {InterfaceConnection.DescribeStop(stopped.Why, stopped.WorksForHours)}.",
                    AuditMessageMaxLength));
            case InterfaceConnectionCheckedDomainEvent asked:
                var came = asked.Cause switch
                {
                    InterfaceFailureCause.None => asked.Answered ? "the other system answered and took our signature" : "the check ended before an answer was known",
                    InterfaceFailureCause.RecordRefused => "the other system refused the message", // a check tells of no record
                    _ => LowerFirst(InterfaceKindLabels.Of(asked.Cause)),
                };
                return new AuditLogMetadata("Information", InterfaceConnectionRecordType, "Checked", Truncate(
                    $"Interface connection \"{Scrubbed(asked.ConnectionName, tokenizer)}\" checked: {came}.", AuditMessageMaxLength));
            case InterfaceSigningSecretStoredDomainEvent secret:
                return new AuditLogMetadata("Warning", InterfaceConnectionRecordType, "SigningSecretStored", Truncate(
                    $"Interface connection \"{Scrubbed(secret.ConnectionName, tokenizer)}\": signing secret {(secret.Replaces ? "replaced" : "stored")}.",
                    AuditMessageMaxLength));
        }

        // State and national lookups (roadmap 1G.1, D17): the lookup's kind alone, and never what was asked, why, for whom or how it ended.
        switch (domainEvent)
        {
            case LookupAskedDomainEvent asked:
                return new AuditLogMetadata("Information", AuditSubjects.Lookup, "Asked", $"State and national lookup asked: {LookupLabels.Of(asked.Kind)}.");
            case LookupOperatorChangedDomainEvent person:
                return new AuditLogMetadata("Warning", AuditSubjects.LookupOperator, "OperatorRecordChanged", Truncate(
                    $"State system operator record of user {person.OperatorUserId}: {person.What}.", AuditMessageMaxLength));
        }

        // The custom report builder's saved reports and code groups (1.28, D31): the report or group by its name, its source
        // or kind and who it is shared with, never a record (a definition holds none). The name is typed text, scrubbed.
        switch (domainEvent)
        {
            case SavedReportSavedDomainEvent saved:
                return new AuditLogMetadata("Information", SavedReportRecordType, saved.Created ? "Created" : "Updated", Truncate(
                    $"Custom report \"{Scrubbed(saved.ReportName, tokenizer)}\" {(saved.Created ? "saved" : "changed")} ({saved.Definition.Source}, {saved.Definition.Output}).",
                    AuditMessageMaxLength));
            case SavedReportSharedDomainEvent shared:
                return new AuditLogMetadata("Warning", SavedReportRecordType, "Shared", Truncate(
                    $"Custom report \"{Scrubbed(shared.ReportName, tokenizer)}\" {DescribeSharing(shared.Sharing, shared.UnitIds.Count)}{(shared.ByOwner ? "." : " by an administrator.")}",
                    AuditMessageMaxLength));
            case SavedReportDeletedDomainEvent deletedReport:
                return new AuditLogMetadata("Warning", SavedReportRecordType, "Deleted", Truncate(
                    $"Custom report \"{Scrubbed(deletedReport.ReportName, tokenizer)}\" deleted{(deletedReport.ByOwner ? "." : " by an administrator.")}", AuditMessageMaxLength));
            case ReportCodeGroupSavedDomainEvent group:
                return new AuditLogMetadata("Information", ReportCodeGroupRecordType, group.Created ? "Created" : "Updated", Truncate(
                    $"Report code group \"{Scrubbed(group.GroupName, tokenizer)}\" {(group.Created ? "saved" : "changed")} ({group.Kind}, {group.Codes.Count} codes).",
                    AuditMessageMaxLength));
            case ReportCodeGroupSharedDomainEvent groupShared:
                return new AuditLogMetadata("Warning", ReportCodeGroupRecordType, "Shared", Truncate(
                    $"Report code group \"{Scrubbed(groupShared.GroupName, tokenizer)}\" {DescribeSharing(groupShared.Sharing, groupShared.UnitIds.Count)}{(groupShared.ByOwner ? "." : " by an administrator.")}",
                    AuditMessageMaxLength));
            case ReportCodeGroupDeletedDomainEvent groupDeleted:
                return new AuditLogMetadata("Warning", ReportCodeGroupRecordType, "Deleted", Truncate(
                    $"Report code group \"{Scrubbed(groupDeleted.GroupName, tokenizer)}\" deleted{(groupDeleted.ByOwner ? "." : " by an administrator.")}", AuditMessageMaxLength));
        }

        // A narrative's kind (post-MVP item 12): both by what the agency's list called them, which is the agency's wording and no
        // text of the record.
        if (domainEvent is NarrativeKindChangedDomainEvent narrativeKind)
            return new AuditLogMetadata("Information", "Narrative", "Updated", Truncate(
                $"Narrative kind: {narrativeKind.PreviousKind ?? "none"} to {narrativeKind.Kind ?? "none"}.", AuditMessageMaxLength));

        // Narrative templates (roadmap 2.4): the name, scrubbed as typed text, and what kind of change; never the template's text.
        if (domainEvent is NarrativeTemplateSavedDomainEvent template)
            return new AuditLogMetadata("Information", "NarrativeTemplate", template.Created ? "Created" : "Updated", Truncate(
                $"Narrative template \"{Scrubbed(template.TemplateName, tokenizer)}\" {(template.Created ? "added" : "changed")} ({template.CodeCount} offense codes{(template.Created || !template.TextChanged ? "" : ", text changed")}{(template.Created || !template.KindChanged ? "" : ", kind changed")}).",
                AuditMessageMaxLength));
        if (domainEvent is NarrativeTemplateActiveChangedDomainEvent templateActive)
            return new AuditLogMetadata("Information", "NarrativeTemplate", templateActive.IsActive ? "Activated" : "Deactivated", Truncate(
                $"Narrative template \"{Scrubbed(templateActive.TemplateName, tokenizer)}\" switched {(templateActive.IsActive ? "on" : "off")}.",
                AuditMessageMaxLength));

        // An agency's "What happened?" types (roadmap 4.13, entry by type, E6): the name, scrubbed as typed text, the pattern and
        // what changed. The payload holds the charges before and after. A change that names no record.
        switch (domainEvent)
        {
            case ReportEntryTypeSavedDomainEvent entryType:
                return new AuditLogMetadata("Information", ReportEntryTypeRecordType, entryType.Created ? "Created" : "Updated", Truncate(
                    $"Entry type \"{Scrubbed(entryType.EntryTypeName, tokenizer)}\" {(entryType.Created ? "added" : "changed")} ({entryType.Pattern} pattern, "
                    + $"{ChargesChosen(entryType.ChargeIds)}){DescribeEntryTypeChange(entryType, tokenizer)}.",
                    AuditMessageMaxLength));
            case ReportEntryTypeActiveChangedDomainEvent entryTypeActive:
                return new AuditLogMetadata("Information", ReportEntryTypeRecordType, entryTypeActive.IsActive ? "Activated" : "Deactivated", Truncate(
                    $"Entry type \"{Scrubbed(entryTypeActive.EntryTypeName, tokenizer)}\" switched {(entryTypeActive.IsActive ? "on" : "off")}.",
                    AuditMessageMaxLength));
            case ReportEntryTypesReorderedDomainEvent reordered:
                return new AuditLogMetadata("Information", ReportEntryTypeRecordType, "Updated",
                    $"The order of the agency's entry types changed ({reordered.Moved} moved).");
        }

        // The fields an agency added to its reports (roadmap 4.11, D12): the name, scrubbed as typed text, and what changed of them.
        switch (domainEvent)
        {
            case AddedFieldSavedDomainEvent field:
                return new AuditLogMetadata(
                    ChangesAccess(field) ? "Warning" : "Information", AddedFieldRecordType, field.Created ? "Created" : "Updated",
                    Truncate($"Added field \"{Scrubbed(field.FieldName, tokenizer)}\" {DescribeAddedField(field, tokenizer)}.", AuditMessageMaxLength));
            case AddedFieldActiveChangedDomainEvent fieldActive:
                return new AuditLogMetadata("Information", AddedFieldRecordType, fieldActive.IsActive ? "Activated" : "Deactivated", Truncate(
                    $"Added field \"{Scrubbed(fieldActive.FieldName, tokenizer)}\" switched {(fieldActive.IsActive ? "on" : "off")}.", AuditMessageMaxLength));
            case AddedFieldMovedDomainEvent moved:
                return new AuditLogMetadata("Information", AddedFieldRecordType, "Moved", Truncate(
                    $"Added field \"{Scrubbed(moved.FieldName, tokenizer)}\" moved from place {moved.From} to {moved.To}.", AuditMessageMaxLength));
            case AddedFieldDeletedDomainEvent fieldDeleted:
                return new AuditLogMetadata("Warning", AddedFieldRecordType, "Deleted", Truncate(
                    $"Added field \"{Scrubbed(fieldDeleted.FieldName, tokenizer)}\" deleted.", AuditMessageMaxLength));
            case AreaLayerSavedDomainEvent layer:
                return new AuditLogMetadata("Information", AreaLayerRecordType, layer.Created ? "Created" : "Updated",
                    Truncate(DescribeAreaLayer(layer, tokenizer), AuditMessageMaxLength));
            case AreaVersionChangedDomainEvent areas:
                // Every report's area follows from the version in force (1.12, D13): putting one in force stands out.
                return new AuditLogMetadata(
                    areas.Change == AreaVersionChanges.Activated ? "Warning" : "Information", AreaLayerRecordType, "Version" + areas.Change,
                    Truncate(DescribeAreaVersion(areas, tokenizer), AuditMessageMaxLength));
            case ReportsFirstStampedDomainEvent stamped:
                return new AuditLogMetadata("Information", AreaLayerRecordType, "ReportsStamped", Truncate(
                    $"The agency's reports were given their areas of layer \"{Scrubbed(stamped.LayerName, tokenizer)}\" for the first time.",
                    AuditMessageMaxLength));
            case ReportAreasRederiveRequestedDomainEvent rederive:
                // Figures by area that were given out before may read otherwise after it.
                return new AuditLogMetadata("Warning", AreaLayerRecordType, "ReportAreasRederived", Truncate(DescribeRederive(rederive, tokenizer), AuditMessageMaxLength));
        }

        if (domainEvent is AgencyPrintLogoChangedDomainEvent logo)
        {
            return logo.Removed
                ? new AuditLogMetadata("Warning", "Configuration", "PrintLogoRemoved", "Print logo removed.")
                : new AuditLogMetadata("Warning", "Configuration", "PrintLogoSet",
                    $"Print logo set ({(logo.ContentType == "image/png" ? "PNG" : "JPEG")}, {(logo.SizeBytes + 1023) / 1024} KB).");
        }

        // A role change names what was added and removed, so the log alone shows who gave which powers (1.3), the role by key
        // and name, and the restricted access the request confirmed (1.3R, R10 and R24), ahead of the lists so a long change
        // never cuts it. The agency's name and description for a role are typed text, scrubbed as a report's name is.
        if (domainEvent is AgencyRolePermissionsChangedDomainEvent role)
        {
            var parts = new List<string>();
            if (role.Added.Length > 0) parts.Add("added " + string.Join(", ", role.Added));
            if (role.Removed.Length > 0) parts.Add("removed " + string.Join(", ", role.Removed));
            var change = parts.Count > 0 ? string.Join("; ", parts) : "no permissions changed";
            var reset = role.FollowsDefault ? " It now follows the default." : "";
            // A default role reset follows its default again; a custom role never does (R2), so its reset says, ahead of the
            // lists, which default it was given as it is now (R8, the spec's request table: "reset to the default"). An
            // acceptance says so (R9), and names what the editor accepted without holding it, as the code's grant.
            var changed = role.AcceptedFromDefault
                ? role.AcceptedWithoutHolding is { Length: > 0 } withoutHolding
                    ? $"changed, accepted from the default (beyond what the editor holds: {Shortened(withoutHolding, AcceptedMaxLength)})"
                    : "changed, accepted from the default"
                : !role.Reset ? "changed"
                : role.BasedOn is null ? "reset to the default (none: it was made empty)"
                : $"reset to the default (the {role.BasedOn} default as it is now, which it does not follow)";
            return new AuditLogMetadata("Warning", "Role", "PermissionsChanged",
                Truncate($"Role {RoleShown(role.RoleName, role.RoleDisplayName, tokenizer)} {changed}{OwnAccess(role.ChangesEditorsOwnAccess)}{Confirmed(role.Confirmed, role.AcceptedFromDefault ? AcceptedMaxLength : ConfirmedMaxLength)}: {change}.{reset}",
                    AuditMessageMaxLength));
        }

        // Roles as data (1.3R, R24): a role made, renamed, retired or reinstated names its key and name.
        if (domainEvent is AgencyRoleCreatedDomainEvent roleCreated)
        {
            var source = roleCreated.CopiedFrom is not null ? $", copied from {roleCreated.CopiedFrom}" : "";
            var basis = roleCreated.BasedOn is not null ? $", based on {roleCreated.BasedOn}" : "";
            var grants = roleCreated.Grants.Length > 0 ? string.Join(", ", roleCreated.Grants) : "nothing";
            return new AuditLogMetadata("Warning", "Role", "Created",
                Truncate($"Role {RoleShown(roleCreated.RoleName, roleCreated.RoleDisplayName, tokenizer)} created{source}{basis}{Confirmed(roleCreated.Confirmed)}: holds {grants}.",
                    AuditMessageMaxLength));
        }
        if (domainEvent is AgencyRoleRenamedDomainEvent renamed)
        {
            // A new name names both, so the role is named by its key; a description alone names the role by key and name. A
            // changed description says what it is now and then what it was, so the 512-character cut takes the old one first.
            var parts = new List<string>();
            var nameChanged = renamed.PreviousRoleDisplayName != renamed.RoleDisplayName;
            if (nameChanged)
                parts.Add($"name \"{Scrubbed(RoleNames.DisplayName(renamed.RoleName, renamed.PreviousRoleDisplayName), tokenizer)}\" to \"{Scrubbed(RoleNames.DisplayName(renamed.RoleName, renamed.RoleDisplayName), tokenizer)}\"");
            if (renamed.PreviousRoleDescription != renamed.RoleDescription)
                parts.Add((renamed.PreviousRoleDescription, renamed.RoleDescription) switch
                {
                    (null, { } given) => $"description set to \"{Scrubbed(given, tokenizer)}\"",
                    ({ } was, null) => $"description cleared (was \"{Scrubbed(was, tokenizer)}\")",
                    ({ } was, { } now) => $"description changed to \"{Scrubbed(now, tokenizer)}\" (was \"{Scrubbed(was, tokenizer)}\")",
                    _ => "description changed",
                });
            var shown = nameChanged ? renamed.RoleName : RoleShown(renamed.RoleName, renamed.RoleDisplayName, tokenizer);
            return new AuditLogMetadata("Warning", "Role", "Renamed",
                Truncate($"Role {shown} {(nameChanged ? "renamed" : "described")}: {string.Join("; ", parts)}.", AuditMessageMaxLength));
        }
        if (domainEvent is AgencyRoleRetiredDomainEvent retiredRole)
            return new AuditLogMetadata("Warning", "Role", "Retired",
                Truncate($"Role {RoleShown(retiredRole.RoleName, retiredRole.RoleDisplayName, tokenizer)} retired: it grants nothing until reinstated.",
                    AuditMessageMaxLength));
        if (domainEvent is AgencyRoleReinstatedDomainEvent reinstated)
            return new AuditLogMetadata("Warning", "Role", "Reinstated",
                Truncate($"Role {RoleShown(reinstated.RoleName, reinstated.RoleDisplayName, tokenizer)} reinstated{OwnAccess(reinstated.ChangesEditorsOwnAccess)}{Confirmed(reinstated.Confirmed)}.",
                    AuditMessageMaxLength));

        // What the agency gave the people of a role (roadmap 3.11, D22 and D28): how the product looks or starts, never access.
        if (domainEvent is AgencyRoleSettingChangedDomainEvent roleSetting)
        {
            var ofRole = RoleShown(roleSetting.RoleName, roleSetting.RoleDisplayName, tokenizer);
            var title = SettingsCatalog.Find(roleSetting.Key)?.Title ?? roleSetting.Key;
            var (from, to) = (Quoted(roleSetting.PreviousValue), Quoted(roleSetting.Value));
            var lockSaid = roleSetting.Locked == roleSetting.WasLocked ? roleSetting.Locked ? ", still locked" : ""
                : roleSetting.Locked ? ", and locked" : ", and unlocked";
            return new AuditLogMetadata("Information", "Role", "SettingChanged", Truncate(
                $"Role {ofRole}: {title} " + (roleSetting.Value is not null && roleSetting.Value == roleSetting.PreviousValue
                    ? $"{(roleSetting.Locked ? "locked" : "unlocked")} at {to}."
                    : $"changed from {from} to {to}{lockSaid}."),
                AuditMessageMaxLength));

            static string Quoted(string? value) => value is null ? "the agency's" : $"\"{value}\"";
        }

        // The upgrade to the default role set kept a role on its legacy basis (1.3 PR 6, D26): the row names what the agency
        // keeps beyond the new default, so the log shows why its role holds more than a new agency's.
        if (domainEvent is AgencyRoleKeptOnLegacyBasisDomainEvent legacy)
        {
            var kept = legacy.Kept.Length > 0 ? $" It keeps, beyond the default: {string.Join(", ", legacy.Kept)}." : "";
            return new AuditLogMetadata("Warning", "Role", "KeptOnLegacyBasis",
                Truncate($"Role {legacy.RoleName} kept on its legacy basis: it holds what it held before the default role set, together with the default.{kept}",
                    AuditMessageMaxLength));
        }

        // An agency's pairs of permissions kept apart (1.3 PR 7c, D27): which pair, and what the agency does about it.
        if (domainEvent is PermissionConflictAddedDomainEvent pairAdded)
            return new AuditLogMetadata("Warning", "Separation", "PairAdded",
                $"Permissions {pairAdded.First} and {pairAdded.Second} kept apart ({pairAdded.Mode}).");
        if (domainEvent is PermissionConflictModeChangedDomainEvent pairChanged)
            return new AuditLogMetadata("Warning", "Separation", "PairModeChanged",
                $"Permissions {pairChanged.First} and {pairChanged.Second}: {pairChanged.PreviousMode} changed to {pairChanged.Mode}.");
        if (domainEvent is PermissionConflictRemovedDomainEvent pairRemoved)
            return new AuditLogMetadata("Warning", "Separation", "PairRemoved",
                $"Permissions {pairRemoved.First} and {pairRemoved.Second} no longer kept apart (was {pairRemoved.Mode}).");

        // A module switched on or off names it, so the log shows when a whole area appeared or disappeared (1.3).
        if (domainEvent is AgencyModuleChangedDomainEvent module)
        {
            var name = ModuleCatalog.Find(module.ModuleKey)?.Name ?? module.ModuleKey;
            return new AuditLogMetadata("Warning", "Module", module.IsEnabled ? "SwitchedOn" : "SwitchedOff",
                Truncate($"Module {name} switched {(module.IsEnabled ? "on" : "off")}{Confirmed(module.Confirmed)}.", AuditMessageMaxLength));
        }

        // Picklist changes (roadmap 1.26): which item, of which picklist, and what it was before.
        if (domainEvent is PicklistItemCreatedDomainEvent itemCreated)
            return new AuditLogMetadata("Information", "Picklist", "Created",
                $"Picklist {itemCreated.PicklistType}: item \"{itemCreated.Value}\" added as \"{itemCreated.Label}\".");
        if (domainEvent is PicklistItemUpdatedDomainEvent itemUpdated)
            return new AuditLogMetadata("Information", "Picklist", "Updated", itemUpdated.PicklistType is null
                ? $"Picklist item relabelled \"{itemUpdated.Label}\", order {itemUpdated.SortOrder}."
                : itemUpdated.PreviousLabel is not null
                    ? $"Picklist {itemUpdated.PicklistType}: item \"{itemUpdated.Value}\" relabelled from \"{itemUpdated.PreviousLabel}\" to \"{itemUpdated.Label}\"."
                    : $"Picklist {itemUpdated.PicklistType}: item \"{itemUpdated.Value}\" moved from order {itemUpdated.PreviousSortOrder} to {itemUpdated.SortOrder}.");
        if (domainEvent is PicklistItemDeactivatedDomainEvent itemOff)
            return new AuditLogMetadata("Warning", "Picklist", "Deactivated", itemOff.PicklistType is null
                ? "Picklist item switched off."
                : $"Picklist {itemOff.PicklistType}: item \"{itemOff.Value}\" (\"{itemOff.Label}\") switched off.");
        if (domainEvent is PicklistItemActivatedDomainEvent itemOn)
            return new AuditLogMetadata("Information", "Picklist", "Activated", itemOn.PicklistType is null
                ? "Picklist item switched on."
                : $"Picklist {itemOn.PicklistType}: item \"{itemOn.Value}\" (\"{itemOn.Label}\") switched on.");
        if (domainEvent is PicklistSettingChangedDomainEvent required)
            return new AuditLogMetadata("Warning", "Picklist", "Updated",
                $"Picklist {required.PicklistType}: a value is {(required.IsRequired ? "now required" : "no longer required")}"
                + $" (was {(required.PreviousIsRequired == true ? "required" : "optional")}).");

        // The agency's structure (1.3): units, shifts and assignments name what changed.
        if (domainEvent is OrgUnitChangedDomainEvent unit)
        {
            // A default restriction decides who sees the unit's records from their creation (1.3, PR 4c).
            if (unit.Change == OrgUnitChanges.DefaultRestriction)
                return new AuditLogMetadata("Warning", "Unit", unit.Change,
                    Truncate($"Unit default restriction changed: {Scrubbed(unit.Description, tokenizer)}.", AuditMessageMaxLength));
            var severity = unit.Change is OrgUnitChanges.Deactivated or OrgUnitChanges.Moved ? "Warning" : "Information";
            return new AuditLogMetadata(severity, "Unit", unit.Change,
                Truncate($"Unit {unit.Change.ToLowerInvariant()}{Confirmed(unit.Confirmed)}: {Scrubbed(unit.Description, tokenizer)}.", AuditMessageMaxLength));
        }

        // Evidence storage locations (1.11, D10): the code and kind, and an update's changed fields; never a name or address
        // someone typed (the spec's "What rows hold").
        if (domainEvent is EvidenceLocationChangedDomainEvent location)
        {
            var severity = location.Change is EvidenceLocationChanges.Deactivated or EvidenceLocationChanges.Moved ? "Warning" : "Information";
            var fields = string.IsNullOrEmpty(location.ChangedFields) ? "" : $" ({location.ChangedFields.Replace(",", ", ")})";
            var was = location.PreviousCode is null ? "" : $", was {location.PreviousCode}";
            return new AuditLogMetadata(severity, "EvidenceLocation", location.Change,
                Truncate($"Evidence location {location.Code} ({location.Kind}) {location.Change.ToLowerInvariant()}{fields}{was}.", AuditMessageMaxLength));
        }

        // Roadmap 1.11: an evidence item and its chain of custody. The tag, the kind and the sequence; never a name, a value someone
        // typed, the notes or a reason (the spec's "What rows hold").
        if (domainEvent is EvidenceItemTakenInDomainEvent takenIn)
        {
            return new AuditLogMetadata("Information", "EvidenceItem", "TakenIn",
                Truncate($"Evidence {takenIn.TagNumber} taken in ({takenIn.CustodyReason}, {takenIn.RetentionClass}).", AuditMessageMaxLength));
        }

        if (domainEvent is EvidenceCustodyEventRecordedDomainEvent custody)
        {
            var severity = custody.Kind is nameof(Modules.Records.Domain.Entities.Evidence.EvidenceCustodyKind.Corrected) or nameof(Modules.Records.Domain.Entities.Evidence.EvidenceCustodyKind.ReportedMissing)
                or nameof(Modules.Records.Domain.Entities.Evidence.EvidenceCustodyKind.MissingConfirmed) or nameof(Modules.Records.Domain.Entities.Evidence.EvidenceCustodyKind.ReclassifyConfirmed) || custody.IsLateEntry
                || (Enum.TryParse<Modules.Records.Domain.Entities.Evidence.EvidenceCustodyKind>(custody.Kind, out var custodyKind) && Modules.Records.Domain.Evidence.EvidenceDisposals.EndsCustody(custodyKind))
                ? "Warning"
                : "Information";
            var late = custody.IsLateEntry ? ", a late entry" : "";
            return new AuditLogMetadata(severity, "EvidenceItem", custody.Kind,
                Truncate($"Evidence {custody.TagNumber}: custody event {custody.Sequence}, {custody.Kind}{late}.", AuditMessageMaxLength));
        }

        if (domainEvent is EvidenceItemNotesUpdatedDomainEvent notes)
        {
            return new AuditLogMetadata("Information", "EvidenceItem", "NotesUpdated",
                Truncate($"Evidence {notes.TagNumber}: notes changed.", AuditMessageMaxLength));
        }

        // An inventory or audit of a storage location (1.11, D19): its kind and, completed, how many items had each outcome. Never a
        // tag, which would tell the state of an item the audit reader may not see (D24), nor why it was cancelled.
        if (domainEvent is EvidenceInventoryChangedDomainEvent count)
        {
            var discrepancies = (count.FoundElsewhere ?? 0) + (count.Unexpected ?? 0) + (count.UnknownTag ?? 0) + (count.Missing ?? 0);
            var outcome = count.Change == EvidenceInventoryChanges.Completed
                ? $": {count.Found} found, {count.FoundElsewhere} found elsewhere, {count.Unexpected} unexpected, {count.UnknownTag} unknown, "
                  + $"{count.MovedDuringCount} moved during the count, {count.Missing} missing"
                : "";
            return new AuditLogMetadata(
                discrepancies > 0 || count.Change == EvidenceInventoryChanges.Cancelled ? "Warning" : "Information",
                "EvidenceInventory", count.Change,
                Truncate($"Evidence {count.Kind.ToLowerInvariant()} {count.Change.ToLowerInvariant()} ({count.Expected} items expected){outcome}.", AuditMessageMaxLength));
        }

        // A recording another system holds, named on an incident (1.11, D22): the system and what it shows. Never the system's id for
        // it, its hash or why it was withdrawn (the spec's "What rows hold"). The incident is in the row's payload, so the row is
        // withheld with it.
        if (domainEvent is DigitalEvidenceReferenceChangedDomainEvent digital)
        {
            return new AuditLogMetadata(digital.Change == DigitalEvidenceReferenceChanges.Withdrawn ? "Warning" : "Information",
                "DigitalEvidenceReference", digital.Change,
                Truncate($"Digital evidence reference {digital.Change.ToLowerInvariant()} ({digital.SystemCode}, {digital.CategoryCode}).", AuditMessageMaxLength));
        }

        // A hold on evidence (1.11, D11): the reason's code and the item's tag. Never the court, a number, a date or the words typed
        // (the spec's "What rows hold"). One on a report names it in the payload, so the row is withheld with the report.
        if (domainEvent is EvidenceHoldPlacedDomainEvent placed)
        {
            return new AuditLogMetadata("Information", "EvidenceHold", "Placed",
                Truncate($"Evidence hold placed ({placed.ReasonCode}) on {HeldBy(placed.TagNumber, placed.OwnerType)}.", AuditMessageMaxLength));
        }

        if (domainEvent is EvidenceHoldLiftedDomainEvent lifted)
        {
            return new AuditLogMetadata("Warning", "EvidenceHold", "Lifted",
                Truncate($"Evidence hold lifted ({lifted.ReasonCode}) from {HeldBy(lifted.TagNumber, lifted.OwnerType)}.", AuditMessageMaxLength));
        }

        if (domainEvent is EvidenceDerivedHoldReleasedDomainEvent released)
        {
            return new AuditLogMetadata("Warning", "EvidenceHold", released.Release,
                Truncate(released.Release switch
                {
                    nameof(Modules.Records.Domain.Entities.Evidence.EvidenceHoldReleaseKind.VoidedReport) =>
                        $"Evidence of a voided {released.OwnerType.ToLowerInvariant()} released from its hold.",
                    nameof(Modules.Records.Domain.Entities.Evidence.EvidenceHoldReleaseKind.LinkEnded) =>
                        $"Evidence this {released.OwnerType.ToLowerInvariant()} held through a link released with the link.",
                    _ => $"Prosecution recorded as concluded for the evidence of this {released.OwnerType.ToLowerInvariant()}.",
                }, AuditMessageMaxLength));
        }

        // A request to dispose of evidence (1.11, D14): the act, the kind asked for and how many items. Never the words typed, the
        // prosecutor, the party, or that a court order is its basis (the spec's "What rows hold").
        if (domainEvent is EvidenceDispositionChangedDomainEvent disposing)
        {
            return new AuditLogMetadata(
                disposing.Change is EvidenceDispositionChanges.Approved or EvidenceDispositionChanges.Denied or EvidenceDispositionChanges.Cancelled
                    or EvidenceDispositionChanges.WitnessAwaited or EvidenceDispositionChanges.CarriedOut
                    or EvidenceDispositionChanges.RecipientMoved or EvidenceDispositionChanges.RecipientRelinked
                    ? "Warning" : "Information",
                "EvidenceDisposition", disposing.Change,
                Truncate($"Evidence disposition ({disposing.Kind}): {DispositionAct(disposing.Change)}, {disposing.EvidenceItemIds.Count} item(s).", AuditMessageMaxLength));
        }

        if (domainEvent is ShiftChangedDomainEvent shift)
        {
            return new AuditLogMetadata("Information", "Shift", shift.Change,
                Truncate($"Shift {shift.Change.ToLowerInvariant()}: {Scrubbed(shift.Description, tokenizer)}.", AuditMessageMaxLength));
        }

        if (domainEvent is PersonnelAssignmentChangedDomainEvent assignment)
        {
            return new AuditLogMetadata("Warning", "Assignment", assignment.Change,
                WithConfirmed(Scrubbed(assignment.Description, tokenizer), assignment.Confirmed));
        }

        // A badge number is printed on every report the person is named on from now (officers of record), so its change is
        // logged as an assignment's is.
        if (domainEvent is PersonnelBadgeChangedDomainEvent badge)
        {
            return new AuditLogMetadata("Warning", "Personnel", "BadgeChanged",
                Truncate($"{Scrubbed(badge.Description, tokenizer)}.", AuditMessageMaxLength));
        }

        // The officers of record of an incident or arrest (post-MVP item 1): who was named or taken off, by name and part. An
        // officer of another agency is typed in, so the wording is scrubbed as typed text is (and the payload's ChangeNotes).
        if (domainEvent is OfficersOfRecordChangedDomainEvent officers)
        {
            return new AuditLogMetadata("Information", officers.RecordType, "OfficersChanged",
                Truncate($"Officers of record changed: {Scrubbed(officers.ChangeNotes, tokenizer)}.", AuditMessageMaxLength));
        }

        // Logged against the record itself, so its history shows which unit it was moved to and when.
        if (domainEvent is RecordOwningUnitChangedDomainEvent owning)
        {
            var from = owning.PreviousUnitId is null ? "from no unit "
                : owning.PreviousUnitName is { } previousName ? $"from unit {previousName} " : "";
            return new AuditLogMetadata("Warning", owning.RecordType, "OwningUnitChanged",
                Truncate($"{RestrictableRecordTypes.Title(owning.RecordType)} {owning.RecordNumber} moved {from}to unit {owning.UnitName}.", AuditMessageMaxLength));
        }

        if (domainEvent is AgencyModuleUnitsChangedDomainEvent limited)
        {
            var name = ModuleCatalog.Find(limited.ModuleKey)?.Name ?? limited.ModuleKey;
            var what = limited.UnitIds switch
            {
                null => "no longer limited to units",
                { Length: 0 } => "limited to no unit, so hidden from everyone",
                var ids => $"limited to {ids.Length} unit(s)",
            };
            return new AuditLogMetadata("Warning", "Module", "UnitsChanged", Truncate($"Module {name} {what}{Confirmed(limited.Confirmed)}.", AuditMessageMaxLength));
        }

        if (domainEvent is PicklistCodeTableImportedDomainEvent imported)
        {
            return new AuditLogMetadata("Information", "Picklist", "Imported",
                $"{imported.Added} codes loaded into the {imported.PicklistType} picklist from {imported.Source}.");
        }

        if (domainEvent is AgencyConfigurationDeletedDomainEvent deleted)
        {
            if (SettingWaits.WaitsFor(deleted.Key) is { } settled)
                return new AuditLogMetadata("Warning", "Configuration", "Updated",
                    (WaitingChange.Find(deleted.PreviousValue) is { } due && due.TakesEffectAtUtc <= deleted.OccurredOnUtc
                        ? $"Configuration {settled.Key}: the change that waited took effect on {due.TakesEffectAtUtc:yyyy-MM-dd HH:mm} UTC"
                        : $"Configuration {settled.Key}: the waiting change was withdrawn before it took effect")
                    + $" (was \"{deleted.PreviousValue}\").{(deleted.Imported ? " By import of a configuration file." : string.Empty)}");
            if (deleted.Key == ConfigurationKeys.RoleOrder)
                return new AuditLogMetadata("Warning", "Configuration", "Deleted",
                    RoleOrderReset(deleted.PreviousValue, deleted.Imported ? " By import of a configuration file." : string.Empty));
            // A key the settings catalog does not declare has no default to go back to (roadmap 1.26).
            return new AuditLogMetadata("Warning", "Configuration", "Deleted",
                SettingsCatalog.Find(deleted.Key) is null
                    ? $"Configuration {deleted.Key} deleted (was \"{deleted.PreviousValue}\"); it is not a setting."
                    : Truncate($"Configuration {deleted.Key} reset to the default (was \"{deleted.PreviousValue}\"{(deleted.WasLocked ? ", locked" : string.Empty)}){Confirmed(deleted.Confirmed)}.{(deleted.Imported ? " By import of a configuration file." : string.Empty)}", AuditMessageMaxLength));
        }

        // NIBRS exceptional clearance (DE 4, DE 5): the code, date and reason, and the case behind it.
        if (domainEvent is IncidentExceptionalClearanceChangedDomainEvent clearance)
        {
            // Before the free-text reason, so truncation never cuts it off.
            var selfApproved = clearance.SelfApproved
                ? " Self-approved: made by the case's own investigator, which the agency's self-approval setting allows."
                : string.Empty;
            if (clearance.Code is null)
            {
                return new AuditLogMetadata("Warning", "Incident", "ExceptionalClearanceRemoved", Truncate(
                    $"Exceptional clearance removed (was {clearance.PreviousCode} on {clearance.PreviousDate:yyyy-MM-dd}).{selfApproved} Reason: {Scrubbed(clearance.Reason, tokenizer)}",
                    AuditMessageMaxLength));
            }

            var label = Modules.Records.Domain.Common.Nibrs.NibrsCodes.ClearedExceptionally.Describe(clearance.Code);
            var through = clearance.CaseId is null ? string.Empty : " by closing its case";
            var replaced = clearance.PreviousCode is null ? string.Empty : $" (was {clearance.PreviousCode} on {clearance.PreviousDate:yyyy-MM-dd})";
            var reason = clearance.Reason is null ? string.Empty : $" Reason: {Scrubbed(clearance.Reason, tokenizer)}";
            var confirmed = clearance.ConditionsConfirmedByUserId is { } by && by != clearance.UserId
                ? "The four conditions were confirmed by whoever asked for the case's closure."
                : "The four conditions were confirmed.";
            return new AuditLogMetadata("Information", "Incident", "ExceptionalClearanceSet", Truncate(
                $"Incident cleared exceptionally{through}: {label}, {clearance.Date:yyyy-MM-dd}{replaced}. {confirmed}{selfApproved}{reason}",
                AuditMessageMaxLength));
        }

        if (domainEvent is IncidentEntryTypeChangedDomainEvent entryTypeChanged)
            return new AuditLogMetadata("Information", "Incident", "EntryTypeChanged",
                Truncate(DescribeDraftsTypeChange(entryTypeChanged), AuditMessageMaxLength));

        // NIBRS segments: the label names the offense code or the victim or offender number, never a descriptor.
        if (domainEvent is IncidentNibrsSegmentChangedDomainEvent nibrs)
        {
            var severity = nibrs.Change == IncidentNibrsChanges.Removed ? "Warning" : "Information";
            var verb = nibrs.Change switch
            {
                IncidentNibrsChanges.Added => "added",
                IncidentNibrsChanges.Removed => "removed",
                _ => "updated",
            };
            var what = nibrs.Segment == IncidentNibrsSegments.Offense ? $"NIBRS offense {nibrs.Label}" : nibrs.Label;
            return new AuditLogMetadata(severity, "Incident", "Nibrs" + nibrs.Segment + nibrs.Change, $"{what} {verb}.");
        }

        // NIBRS report status at the state program (roadmap 1.2, section 5): the record by kind and record number, the
        // change by segment name, never the projection or a person's descriptors.
        switch (domainEvent)
        {
            case NibrsReportAcceptedDomainEvent accepted:
            {
                var reference = accepted.Reference is null ? string.Empty : $", confirmation {Scrubbed(accepted.Reference, tokenizer)}";
                var again = accepted.PreviousStatus is null ? string.Empty : $" (was {DescribeNibrsStatus(accepted.PreviousStatus.Value)})";
                return new AuditLogMetadata("Information", NibrsReportRecordType, "Accepted", Truncate(
                    $"{DescribeNibrsReport(accepted.ReportType, accepted.SourceKind, accepted.SourceRecordNumber)} recorded as accepted by the state on {accepted.AcceptedOn:yyyy-MM-dd}{reference}{again}.",
                    AuditMessageMaxLength));
            }
            case NibrsReportDeletedDomainEvent reportDeleted:
                return new AuditLogMetadata("Warning", NibrsReportRecordType, "Deleted", Truncate(
                    $"{DescribeNibrsReport(reportDeleted.ReportType, reportDeleted.SourceKind, reportDeleted.SourceRecordNumber)} recorded as deleted by the state on {reportDeleted.DeletedOn:yyyy-MM-dd} (was {DescribeNibrsStatus(reportDeleted.PreviousStatus)}).",
                    AuditMessageMaxLength));
            case NibrsReportStateCopyRecordedDomainEvent copy:
            {
                var again = copy.PreviousStatus is null ? string.Empty : $" (was {DescribeNibrsStatus(copy.PreviousStatus.Value)})";
                return new AuditLogMetadata("Warning", NibrsReportRecordType, "StateCopyRecorded", Truncate(
                    $"{DescribeNibrsReport(copy.ReportType, copy.SourceKind, copy.SourceRecordNumber)}: the state holds a copy this agency did not record, learned on {copy.RecordedOn:yyyy-MM-dd}; the next submission replaces it{again}.",
                    AuditMessageMaxLength));
            }
            case NibrsReportStatusChangedDomainEvent status:
            {
                var why = string.IsNullOrEmpty(status.ChangeSummary) ? string.Empty : " " + status.ChangeSummary;
                return new AuditLogMetadata(status.Status == NibrsReportStatus.Accepted ? "Information" : "Warning", NibrsReportRecordType, "StatusChanged", Truncate(
                    $"{DescribeNibrsReport(status.ReportType, status.SourceKind, status.SourceRecordNumber)} now {DescribeNibrsStatus(status.Status)} (was {DescribeNibrsStatus(status.PreviousStatus)}).{why}",
                    AuditMessageMaxLength));
            }
        }

        // NIBRS submissions (roadmap 1.15): the month, the sequence and counts, a record by its kind and record number,
        // never a value from a report; the state's batch reference is scrubbed as a confirmation number is.
        switch (domainEvent)
        {
            case NibrsSubmissionRequestedDomainEvent requested:
                return new AuditLogMetadata("Information", NibrsSubmissionRecordType, "PreparationRequested",
                    $"{DescribeSubmission(requested.ReportingYear, requested.ReportingMonth, requested.Sequence)} preparation requested{(requested.ZeroReportRequested ? ", with a zero report" : string.Empty)}.");
            case NibrsSubmissionPreparedDomainEvent prepared:
                return new AuditLogMetadata("Information", NibrsSubmissionRecordType, "Prepared", Truncate(
                    $"{DescribeSubmission(prepared.ReportingYear, prepared.ReportingMonth, prepared.Sequence)} prepared: {prepared.NewReports} new, {prepared.Replacements} replaced, {prepared.Deletes} deleted, {prepared.Held} held; {prepared.LineCount} lines.",
                    AuditMessageMaxLength));
            case NibrsSubmissionFailedDomainEvent failed:
                return new AuditLogMetadata("Warning", NibrsSubmissionRecordType, "Failed", Truncate(
                    $"{DescribeSubmission(failed.ReportingYear, failed.ReportingMonth, failed.Sequence)} failed to prepare: {Scrubbed(failed.Reason, tokenizer)}",
                    AuditMessageMaxLength));
            case NibrsSubmissionDiscardedDomainEvent discarded:
                return new AuditLogMetadata(discarded.FileWasDownloaded ? "Warning" : "Information", NibrsSubmissionRecordType, "Discarded",
                    $"{DescribeSubmission(discarded.ReportingYear, discarded.ReportingMonth, discarded.Sequence)} discarded{(discarded.FileWasDownloaded ? " after its file was downloaded, confirmed not uploaded" : string.Empty)}.");
            case NibrsSubmissionSentDomainEvent sent:
            {
                var reference = sent.StateReference is null ? string.Empty : $", state reference {Scrubbed(sent.StateReference, tokenizer)}";
                return new AuditLogMetadata("Information", NibrsSubmissionRecordType, "Sent", Truncate(
                    $"{DescribeSubmission(sent.ReportingYear, sent.ReportingMonth, sent.Sequence)} recorded as sent on {sent.SentOn:yyyy-MM-dd} ({sent.Items} reports{reference}).",
                    AuditMessageMaxLength));
            }
            case NibrsSubmissionWithdrawnDomainEvent withdrawn:
                return new AuditLogMetadata("Warning", NibrsSubmissionRecordType, "Withdrawn",
                    $"{DescribeSubmission(withdrawn.ReportingYear, withdrawn.ReportingMonth, withdrawn.Sequence)} withdrawn: the state did not process it; its {withdrawn.Items} reports are due again.");
            case NibrsSubmissionResponseLoadedDomainEvent loaded:
                return new AuditLogMetadata("Information", NibrsSubmissionRecordType, "ResponseLoaded",
                    $"{DescribeSubmission(loaded.ReportingYear, loaded.ReportingMonth, loaded.Sequence)} response loaded ({loaded.Kind}{(loaded.HasEndingRecord ? ", with its ending record" : string.Empty)}): {loaded.Matched} lines matched, {loaded.Unmatched} unmatched.");
            case NibrsSubmissionResponseRemovedDomainEvent removed:
                return new AuditLogMetadata("Warning", NibrsSubmissionRecordType, "ResponseRemoved",
                    $"{DescribeSubmission(removed.ReportingYear, removed.ReportingMonth, removed.Sequence)} response removed; {removed.OutcomesReset} outcomes back to pending{(removed.AcceptancesRestored > 0 ? $", {removed.AcceptancesRestored} acceptances given back" : string.Empty)}.");
            case NibrsSubmissionClosedDomainEvent closed:
                return new AuditLogMetadata("Information", NibrsSubmissionRecordType, "Closed",
                    $"{DescribeSubmission(closed.ReportingYear, closed.ReportingMonth, closed.Sequence)} closed: {closed.Accepted} accepted, {closed.AcceptedWithWarnings} accepted with warnings, {closed.Rejected} rejected.");
            case NibrsSubmissionItemOutcomeDomainEvent outcome:
            {
                var what = outcome.SourceKind is { } kind && outcome.SourceRecordNumber is { } number
                    ? $"{outcome.Action} of {kind} record {number}"
                    : "Zero report";
                return new AuditLogMetadata(outcome.Outcome == NibrsSubmissionOutcome.Rejected ? "Warning" : "Information",
                    NibrsSubmissionRecordType, "Outcome" + outcome.Outcome, Truncate(
                        $"{DescribeSubmission(outcome.ReportingYear, outcome.ReportingMonth, outcome.Sequence)}: {what} {DescribeOutcome(outcome.Outcome)} (was {DescribeOutcome(outcome.PreviousOutcome)}), {(outcome.Source == NibrsOutcomeSource.Response ? "from a response" : "recorded by hand")}.",
                        AuditMessageMaxLength));
            }
        }

        // Vehicle plates (roadmap 1.9): ids only, never the plate (D21), so the message says what happened to "a plate".
        switch (domainEvent)
        {
            case VehiclePlateRecordedDomainEvent:
                return new AuditLogMetadata("Information", "Vehicle", "PlateRecorded", "Vehicle plate recorded.");
            case VehiclePlateEndedDomainEvent:
                return new AuditLogMetadata("Information", "Vehicle", "PlateEnded", "Vehicle plate ended.");
            case VehiclePlateRemovedDomainEvent:
                return new AuditLogMetadata("Warning", "Vehicle", "PlateRemoved", "Vehicle plate removed as entered in error.");

            // Person links (D5): on the shared vehicle's history; the person is an id in the payload, never a name.
            case VehiclePersonLinkedDomainEvent linked:
                return new AuditLogMetadata("Information", "Vehicle", "PersonLinked",
                    $"Person linked to the vehicle ({VehiclePersonRoles.Label(linked.Role)}).");
            case VehiclePersonLinkEndedDomainEvent:
                return new AuditLogMetadata("Information", "Vehicle", "PersonLinkEnded", "Person link on the vehicle ended.");
            case VehiclePersonLinkRemovedDomainEvent:
                return new AuditLogMetadata("Warning", "Vehicle", "PersonLinkRemoved", "Person link removed from the vehicle as entered in error.");
            case VehiclePersonLinkMovedDomainEvent moved:
                return new AuditLogMetadata("Information", "Vehicle", "PersonLinkMoved", moved.MergeId is null
                    ? "Person link on the vehicle moved to another name."
                    : "Person link on the vehicle moved by a name merge or unmerge.");

            // Status entries (D6): the recording agency's own trail (the entry is agency-owned), never the remarks or reason.
            case VehicleStatusRecordedDomainEvent:
                return new AuditLogMetadata("Information", "VehicleStatus", "Recorded", "Vehicle status recorded.");
            // The reason is record content, kept readable as a void's is; the row is the recording agency's own.
            case VehicleStatusRemovedDomainEvent removed:
                return new AuditLogMetadata("Warning", "VehicleStatus", "Removed",
                    Truncate($"Vehicle status entry removed as entered in error. Reason: {Scrubbed(removed.Reason, tokenizer)}", AuditMessageMaxLength));

            // Who said that a shared location is right (roadmap 1.12, D8, D23): its own act, told from a change of what the location says.
            case LocationVerifiedDomainEvent:
                return new AuditLogMetadata("Information", AuditSubjects.Location, "Verified", "Location verified.");

            // Hazard notes on a place (roadmap 1.12, D17, D23): the writing agency's own trail. The remarks can hold a gate code, so they are in no
            // message; the payload keeps them, masked as typed text, since what officers were told of a place can matter later.
            case PremiseNoteWrittenDomainEvent:
                return new AuditLogMetadata("Information", AuditSubjects.PremiseNote, "Written", "Hazard note on a location written.");
            case PremiseNoteChangedDomainEvent:
                return new AuditLogMetadata("Information", AuditSubjects.PremiseNote, "Changed", "Hazard note on a location changed.");
            case PremiseNoteReviewedDomainEvent:
                return new AuditLogMetadata("Information", AuditSubjects.PremiseNote, "Reviewed", "Hazard note on a location reviewed: it still holds.");
            case PremiseNoteRemovedDomainEvent removed:
                return new AuditLogMetadata("Warning", AuditSubjects.PremiseNote, "Removed",
                    Truncate($"Hazard note on a location removed. Reason: {Scrubbed(removed.RemovedReason, tokenizer)}", AuditMessageMaxLength));

            // Attachments (roadmap 1.8, D21 and D22): named by their reference on the record (INC-A3), never by the file's
            // original name, which no event carries; the title and description stay in the payload, masked as typed text.
            case AttachmentAddedDomainEvent added:
                return new AuditLogMetadata("Information", "Attachment", "Added",
                    $"Attachment {AttachmentReference(added.OwnerType, added.Sequence)} added ({added.FileKind}).");
            case AttachmentDetailsChangedDomainEvent changed:
                return new AuditLogMetadata("Information", "Attachment", "DetailsChanged",
                    $"Details of attachment {AttachmentReference(changed.OwnerType, changed.Sequence)} changed.");
            // The reason is record content, kept readable as a void's is.
            case AttachmentRemovedDomainEvent removed:
                return new AuditLogMetadata("Warning", "Attachment", "Removed",
                    Truncate($"Attachment {AttachmentReference(removed.OwnerType, removed.Sequence)} removed as added in error. " +
                             $"Reason: {Scrubbed(removed.RemovedReason, tokenizer)}", AuditMessageMaxLength));
            case AttachmentRestoredDomainEvent restored:
                return new AuditLogMetadata("Information", "Attachment", "Restored",
                    $"Attachment {AttachmentReference(restored.OwnerType, restored.Sequence)} restored.");
            // Clearing (D13): who may see the file changed, not the file. The withdrawal's reason is record content, as a removal's.
            case AttachmentClearedOfProtectedNamesDomainEvent cleared:
                return new AuditLogMetadata("Information", "Attachment", "ClearedOfProtectedNames",
                    $"Attachment {AttachmentReference(cleared.OwnerType, cleared.Sequence)} cleared: it names and shows no protected victim.");
            case AttachmentClearanceWithdrawnDomainEvent withdrawn:
                return new AuditLogMetadata("Warning", "Attachment", "ClearanceWithdrawn",
                    Truncate($"Clearance of attachment {AttachmentReference(withdrawn.OwnerType, withdrawn.Sequence)} withdrawn. " +
                             $"Reason: {Scrubbed(withdrawn.WithdrawnReason, tokenizer)}", AuditMessageMaxLength));
            // A name merge or its undoing (D35): the file's own agency's trail, by reference only.
            case AttachmentMovedDomainEvent moved:
                return new AuditLogMetadata("Information", "Attachment", "Moved",
                    $"Attachment {AttachmentReference(moved.OwnerType, moved.PreviousSequence)} moved to another name record by a name merge or unmerge, now {AttachmentReference(moved.OwnerType, moved.Sequence)}.");

            // A citation's vehicle link (D16): the citation's agency's own trail, ids and the state only, never the plate.
            case CitationVehicleLinkedDomainEvent linked:
                return new AuditLogMetadata("Information", "CitationVehicleLink", "Linked", linked.LinkedBy == CitationVehicleLinkers.User
                    ? "Citation vehicle linked to a vehicle record by a user."
                    : "Citation vehicle linked to a vehicle record by the citation vehicle indexer.");
            case CitationVehicleLinkStateChangedDomainEvent changed:
                return new AuditLogMetadata("Information", "CitationVehicleLink", changed.State, changed.State switch
                {
                    CitationVehicleLinkStates.Pending => "Citation vehicle link handed back to the citation vehicle indexer.",
                    CitationVehicleLinkStates.Ambiguous => $"Citation vehicle left for a person to link ({changed.FailureCode}).",
                    CitationVehicleLinkStates.Failed => $"Citation vehicle could not be indexed ({changed.FailureCode}).",
                    CitationVehicleLinkStates.NotIndexable => "Citation vehicle has no plate to index.",
                    CitationVehicleLinkStates.Off => "Citation vehicle not indexed: the agency's VehicleIndexFromCitations is Off.",
                    _ => "Citation vehicle link changed.",
                });
        }

        // Finalising an arrest lets its incidents close and the arrest be archived (roadmap 1.4 PR 4c).
        if (domainEvent is ArrestFinalizedDomainEvent)
            return new AuditLogMetadata("Information", "Arrest", "Finalized", "Arrest finalized.");

        // Supervisor review of arrest reports (roadmap 1.1 PR 7): no comments or notes, as for incident reports.
        switch (domainEvent)
        {
            case ArrestReviewSubmittedDomainEvent:
                return new AuditLogMetadata("Information", "Arrest", "ReviewSubmitted", "Arrest report submitted for review.");
            case ArrestReviewWithdrawnDomainEvent:
                return new AuditLogMetadata("Information", "Arrest", "ReviewWithdrawn", "Arrest report's submission for review withdrawn.");
            case ArrestReviewApprovedDomainEvent arrestApproved:
                return new AuditLogMetadata(arrestApproved.IsSelfApproval ? "Warning" : "Information", "Arrest", "ReviewApproved",
                    $"Arrest report {(arrestApproved.IsSelfApproval ? "self-approved" : "approved")}{(arrestApproved.OpenedReport ? " and opened" : string.Empty)}.");
            case ArrestReviewReturnedDomainEvent:
                return new AuditLogMetadata("Information", "Arrest", "ReviewReturned", "Arrest report returned to the author with comments.");
            // Amendments of the approved arrest report (#501): the reason is the one text it carries, as an incident's.
            case ArrestAmendmentStartedDomainEvent arrestAmendment:
                return new AuditLogMetadata("Information", "Arrest", "AmendmentStarted",
                    Truncate($"Amendment of the approved arrest report started. Reason: {Scrubbed(arrestAmendment.Reason, tokenizer)}", AuditMessageMaxLength));
            case ArrestAmendedDomainEvent:
                return new AuditLogMetadata("Information", "Arrest", "Amended",
                    "Changed after approval; it needs approval again before it is closed or finalized.");
        }

        // NIBRS arrestee fields (roadmap 1.2): the data elements that changed, never their values, as
        // for the incident's victims and offenders. The link flag says whether the record clears the incident.
        switch (domainEvent)
        {
            case ArrestNibrsArresteeUpdatedDomainEvent arrestNibrs:
                return new AuditLogMetadata("Information", "Arrest", "NibrsArresteeUpdated",
                    $"NIBRS arrestee fields updated: {string.Join(", ", arrestNibrs.ChangedElements)}.");
            case CitationNibrsArresteeUpdatedDomainEvent citationNibrs:
                return new AuditLogMetadata("Information", "Citation", "NibrsArresteeUpdated",
                    $"NIBRS arrestee fields updated: {string.Join(", ", citationNibrs.ChangedElements)}.");
            case CitationMotorVehicleStopAnsweredDomainEvent citationStop:
                return new AuditLogMetadata("Information", "Citation", "MotorVehicleStopAnswered", StopAnswer("Citation", citationStop.FromMotorVehicleStop, citationStop.Previous));
            case ArrestMotorVehicleStopAnsweredDomainEvent arrestStop:
                return new AuditLogMetadata("Information", "Arrest", "MotorVehicleStopAnswered", StopAnswer("Arrest", arrestStop.FromMotorVehicleStop, arrestStop.Previous));
            case ArrestTrackingUpdatedDomainEvent tracking:
                return new AuditLogMetadata("Information", "Arrest", "TrackingUpdated", $"Arrest numbers changed: {string.Join(", ", tracking.ChangedFields)}.");
            case ArrestCustodyUpdatedDomainEvent arrestCustody:
                return new AuditLogMetadata("Information", "Arrest", "CustodyUpdated", CustodyChange(arrestCustody));
            // Post-MVP item 12, PR 2: the affidavit's marking. Never before whom: a name typed for the oath is not kept here.
            case ArrestAffidavitSwornDomainEvent affidavitSworn:
                return new AuditLogMetadata("Information", "Arrest", "AffidavitSworn",
                    $"Affidavit {affidavitSworn.Number} marked as sworn ({(affidavitSworn.Form == AffidavitForms.Declaration ? "a declaration under penalty of perjury" : "an oath")}, signed on {affidavitSworn.SignedHow.ToLowerInvariant()}).");
            case ArrestAffidavitMarkingCorrectedDomainEvent affidavitCorrected:
                return new AuditLogMetadata("Information", "Arrest", "AffidavitMarkingCorrected",
                    $"Affidavit {affidavitCorrected.Number}: the marking of its signing was corrected ({string.Join(", ", affidavitCorrected.ChangedParts)}). The reason is on the affidavit.");
            // Which parts changed, never what they say: whether it is family violence is read on the incident, under its own checks (post-MVP item 7).
            case IncidentFamilyViolenceUpdatedDomainEvent familyViolence:
                return new AuditLogMetadata("Information", "Incident", "FamilyViolenceUpdated", $"Family violence section changed: {string.Join(", ", familyViolence.ChangedParts)}.");
            case IncidentArrestLinkReportingChangedDomainEvent arrestLink:
                return new AuditLogMetadata("Information", "Arrest", "NibrsLinkReportingChanged", arrestLink.ReportAsArrestee
                    ? "Arrest now reported as the linked incident's arrestee (NIBRS), which clears the incident."
                    : "Arrest not reported as the linked incident's arrestee (NIBRS).");
            case IncidentCitationLinkReportingChangedDomainEvent citationLink:
                return new AuditLogMetadata("Information", "Citation", "NibrsLinkReportingChanged", citationLink.ReportAsArrestee
                    ? "Citation now reported as the linked incident's arrestee (NIBRS), which clears the incident."
                    : "Citation no longer reported as the linked incident's arrestee (NIBRS).");
            // A report started from a call for service, or linked to one (roadmap 1G.0, D12). The payload names the report and the call, by id.
            case CallLinkedToIncidentDomainEvent linked:
                return new AuditLogMetadata("Information", "Incident", "CallLinked",
                    linked.ToExistingReport ? "Report linked to a call for service." : "Report started from a call for service.");
            // A suggestion accepted or undone (roadmap 1G.0, D15, D16): the report's own row, beside those of the save that did it.
            // The payload names the connection and the message, by id, and the fields; never a value.
            case InterfaceSuggestionAppliedDomainEvent applied:
                if (applied.DraftedForUserId is not null) // Nobody accepted it (D17): the row names no person, and the payload names the officer, by id.
                    return new AuditLogMetadata("Information", "Incident", "DraftMadeFromCall",
                        "Draft report made automatically from a call dispatch marked as needing one, for the call's first officer to finish.");
                if (applied.AcceptedByUserId == Guid.Empty) // Nor this change: its connection accepts by itself (D17).
                    return new AuditLogMetadata("Information", "Incident", "SuggestionAppliedAutomatically",
                        $"Dispatch's correction written automatically, by an interface connection set to accept incoming data: {SuggestedFields(applied.Fields)}.");
                return new AuditLogMetadata("Information", "Incident", "SuggestionAccepted", applied.MadeReport
                    ? "Report made by accepting a suggestion from an interface connection."
                    : $"Suggestion from an interface connection accepted: {SuggestedFields(applied.Fields)}.");
            case InterfaceSuggestionUndoneDomainEvent undone:
                return new AuditLogMetadata("Information", "Incident", "SuggestionUndone", undone.MadeReport
                    ? "Accepting a suggestion from an interface connection undone: the draft it made was deleted."
                    : $"Accepting a suggestion from an interface connection undone: {SuggestedFields(undone.Fields)}.");
        }

        // Name detail rows: the event carries the kind and ids only, so the message names the kind (LEITSC section 2).
        switch (domainEvent)
        {
            case NameProfileItemAddedDomainEvent added:
                return new AuditLogMetadata("Information", "Name", "DetailAdded",
                    $"Name {NameProfileItemKinds.Describe(added.Kind)} added.");
            case NameProfileItemChangedDomainEvent changed:
                return new AuditLogMetadata("Information", "Name", "DetailUpdated",
                    $"Name {NameProfileItemKinds.Describe(changed.Kind)} corrected.");
            case NameProfileItemRemovedDomainEvent removed:
                return new AuditLogMetadata("Warning", "Name", "DetailRemoved",
                    $"Name {NameProfileItemKinds.Describe(removed.Kind)} removed.");
            case NameDescriptorsRecordedDomainEvent recorded:
                return new AuditLogMetadata("Information", "Name", "DescriptorsRecorded", recorded.BecameCurrent
                    ? "Name description recorded."
                    : $"Earlier name description recorded, as of {recorded.EffectiveDate:yyyy-MM-dd}.");
            case NameOrganizationDetailsChangedDomainEvent organization:
                // Roadmap 1.13 PR 2: fixed codes and a calendar date, nothing about a person.
                return new AuditLogMetadata("Information", "Name", "OrganizationDetailsUpdated",
                    $"Organization type {OrganizationTypeShown(organization.PreviousOrganizationTypeCode)} -> "
                    + $"{OrganizationTypeShown(organization.OrganizationTypeCode)}; closed on "
                    + $"{organization.PreviousClosedOn?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "none"} -> "
                    + $"{organization.ClosedOn?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "none"}.");
            case NameDuplicateDismissedDomainEvent:
                return new AuditLogMetadata("Information", "Name", "DuplicateDismissed",
                    "Possible duplicate names marked as not the same.");
            case NameUpdateProposedDomainEvent proposed:
                return new AuditLogMetadata("Information", "Name", "UpdateProposed",
                    $"Details entered for an existing person held for review instead of saved: {string.Join(", ", proposed.Fields)}.");
            case NameProposedUpdateResolvedDomainEvent resolved:
                return new AuditLogMetadata("Information", "Name",
                    resolved.Outcome == NameProposedUpdateStatuses.Applied ? "ProposedUpdateApplied" : "ProposedUpdateDismissed",
                    resolved.Outcome == NameProposedUpdateStatuses.Applied
                        ? "Proposed update copied into the name record."
                        : "Proposed update dismissed; its details were not added.");
            case NameDuplicateReopenedDomainEvent:
                return new AuditLogMetadata("Information", "Name", "DuplicateReopened",
                    "Possible duplicate names put back on the review queue.");
            case NameNicknameAddedDomainEvent nicknameAdded:
                return new AuditLogMetadata("Information", "Nickname", "Created",
                    $"Nickname pair added: {nicknameAdded.Nickname} for {nicknameAdded.GivenName}.");
            case NameNicknameDeactivatedDomainEvent:
                return new AuditLogMetadata("Information", "Nickname", "Deactivated", "Nickname pair switched off.");
            case NameNicknameActivatedDomainEvent:
                return new AuditLogMetadata("Information", "Nickname", "Activated", "Nickname pair switched on.");
            case NameNicknamesLoadedDomainEvent loaded:
                return new AuditLogMetadata("Information", "Nickname", "Loaded",
                    $"Standard nickname list loaded: {loaded.Added} pairs added.");
            // Merges carry ids and the reason, and the row does not keep the evidence codes (PayloadMask.Withheld); the message names no values.
            // The count is what the agency the row is written in may see: the names' own changes and its own records'
            // links; another agency's links are counted in that agency's own row (roadmap 1.3, D35).
            case NameMergedDomainEvent merged:
                return new AuditLogMetadata("Warning", "Name", "Merged",
                    $"Names merged: one record retired into another ({merged.EntryCount} changes recorded for undoing).");
            case NameMergeLinksMovedDomainEvent linksMoved:
                return new AuditLogMetadata("Warning", "Name", "MergeLinksMoved",
                    $"Name merge: {linksMoved.LinksMoved} link{(linksMoved.LinksMoved == 1 ? "" : "s")} on this agency's records moved to the surviving name.");
            case NameUnmergedDomainEvent:
                return new AuditLogMetadata("Warning", "Name", "Unmerged",
                    "Name merge undone: the retired record is back in the index.");
            // What a report says about a person: flags and ages only, never the description.
            case ReportPersonDetailsUpdatedDomainEvent:
                return new AuditLogMetadata("Information", "Involvement", "PersonDetailsUpdated",
                    "Details of a person on a report updated.");
            case ReportPersonSnapshotRefreshedDomainEvent:
                return new AuditLogMetadata("Information", "Involvement", "PersonSnapshotRefreshed",
                    "A report's copy of a person was refreshed from the name record.");
            // What a report says about property: changed field names only, never remarks or numbers.
            case PropertyInvolvementDetailsUpdatedDomainEvent:
                return new AuditLogMetadata("Information", "Involvement", "PropertyDetailsUpdated",
                    "Details of property on a report updated.");
            case ReportPropertySnapshotRefreshedDomainEvent:
                return new AuditLogMetadata("Information", "Involvement", "PropertySnapshotRefreshed",
                    "A report's copy of a property item was refreshed from the index.");
            // What a report says about a vehicle (roadmap 1.9): changed field names only, never a plate, damage or remarks.
            case VehicleInvolvementDetailsUpdatedDomainEvent:
                return new AuditLogMetadata("Information", "Involvement", "VehicleDetailsUpdated",
                    "Details of a vehicle on a report updated.");
            case ReportVehicleSnapshotRefreshedDomainEvent:
                return new AuditLogMetadata("Information", "Involvement", "VehicleSnapshotRefreshed",
                    "A report's copy of a vehicle was refreshed from the index.");
            case NameLinkMovedDomainEvent moved:
                return new AuditLogMetadata("Information", moved.RecordType switch
                    {
                        NameLinkRecordTypes.Arrest => "Arrest",
                        NameLinkRecordTypes.Citation => "Citation",
                        NameLinkRecordTypes.CaseFiling => "Case",
                        NameLinkRecordTypes.Involvement or NameLinkRecordTypes.PropertyOwner
                            or NameLinkRecordTypes.VehicleDriver or NameLinkRecordTypes.VehicleOwner => "Involvement",
                        NameLinkRecordTypes.IncidentVictim or NameLinkRecordTypes.IncidentOffender => "Incident",
                        _ => "Name"
                    },
                    "NameLinkMoved",
                    moved.MergeId is null
                        ? $"Link to the name index moved to another name ({NameLinkRecordTypes.Describe(moved.RecordType)})."
                        : $"Link to the name index moved by a name merge or unmerge ({NameLinkRecordTypes.Describe(moved.RecordType)}).");
        }

        // Case events: say what changed without the free-text reason, which stays in the case history.
        switch (domainEvent)
        {
            case CaseOpenedDomainEvent:
                return new AuditLogMetadata("Information", "Case", "Created", "Case opened.");
            case CaseAssignedDomainEvent assigned:
                return new AuditLogMetadata("Information", "Case", "Assigned",
                    assigned.PreviousInvestigatorUserId is null ? "Case assigned." : "Case reassigned.");
            case CaseUnassignedDomainEvent:
                return new AuditLogMetadata("Information", "Case", "Unassigned", "Case returned to the unassigned queue.");
            case CaseActivityLoggedDomainEvent logged:
                return new AuditLogMetadata("Information", "Case", "ActivityLogged",
                    $"Case activity logged ({logged.TypeCode}).");
            case CaseActivityStruckDomainEvent:
                return new AuditLogMetadata("Information", "Case", "ActivityStruck", "Case activity entry struck.");
            case CaseTaskAssignedDomainEvent task:
                return new AuditLogMetadata("Information", "Case", "TaskAssigned",
                    $"Case task assigned ({task.TypeCode}, due {task.DueOn:yyyy-MM-dd}).");
            case CaseTaskChangedDomainEvent taskChanged:
                return new AuditLogMetadata("Information", "Case", "TaskChanged",
                    taskChanged.PreviousAssigneeUserId != taskChanged.AssigneeUserId
                        ? (taskChanged.PreviousDueOn != taskChanged.DueOn
                            ? $"Case task reassigned and due date moved to {taskChanged.DueOn:yyyy-MM-dd}."
                            : "Case task reassigned.")
                        : $"Case task due date moved from {taskChanged.PreviousDueOn:yyyy-MM-dd} to {taskChanged.DueOn:yyyy-MM-dd}.");
            case CaseTaskCompletedDomainEvent:
                return new AuditLogMetadata("Information", "Case", "TaskCompleted", "Case task completed.");
            case CaseTaskCancelledDomainEvent:
                return new AuditLogMetadata("Information", "Case", "TaskCancelled", "Case task cancelled.");
            case CaseSolvabilityAssessedDomainEvent assessed:
                return new AuditLogMetadata("Information", "Case", "SolvabilityAssessed",
                    assessed.FactorCount == 0
                        ? "Case solvability factors recorded (none present)."
                        : $"Case solvability factors recorded ({assessed.Factors.Replace(",", ", ")}).");
            case CaseScreenedDomainEvent screened:
                return new AuditLogMetadata("Information", "Case", "Screened",
                    screened.Decision == CaseScreening.Declined
                        ? $"Case screened out ({CaseScreening.DeclineReasonLabel(screened.DeclineReason)})."
                        : "Case screened in for follow-up.");
            case CaseClosureRequestedDomainEvent requested:
                return new AuditLogMetadata("Information", "Case", "ClosureRequested",
                    $"Case {CaseClosureRequests.KindLabel(requested.Kind)} requested ({CaseDispositions.Label(requested.Disposition)}).");
            case CaseClosureRequestDecidedDomainEvent decided:
                return new AuditLogMetadata("Information", "Case", "ClosureRequestDecided",
                    $"Case {CaseClosureRequests.KindLabel(decided.Kind)} request {CaseClosureRequests.OutcomeLabel(decided.Outcome).ToLowerInvariant()} ({CaseDispositions.Label(decided.Disposition)}).");
            case CaseFilingDraftedDomainEvent drafted:
                return new AuditLogMetadata("Information", "Case", "FilingDrafted",
                    drafted.RefilesFilingId is null
                        ? $"Case filing {drafted.Number} started."
                        : $"Case filing {drafted.Number} started, refiling a returned filing.");
            case CaseFilingChangedDomainEvent:
                return new AuditLogMetadata("Information", "Case", "FilingChanged", "Case filing changed.");
            case CaseFilingDiscardedDomainEvent:
                return new AuditLogMetadata("Information", "Case", "FilingDiscarded", "Draft case filing discarded.");
            case CaseFiledDomainEvent filed:
                return new AuditLogMetadata("Information", "Case", "Filed",
                    $"Case filing {filed.Number} sent to the prosecutor ({CaseFilings.MethodLabel(filed.Method).ToLowerInvariant()}, defendant {CaseFilings.CustodyLabel(filed.CustodyStatus).ToLowerInvariant()}, {filed.ChargeCount} charge(s), {filed.ItemCount} item(s) disclosed, disclosure certified).");
            case CaseFilingDisclosedDomainEvent disclosed:
                return new AuditLogMetadata("Information", "Case", "FilingDisclosed",
                    $"Supplemental disclosure {disclosed.DisclosureNumber} sent to the prosecutor ({disclosed.ItemCount} item(s), certified).");
            case CaseFilingDecidedDomainEvent decided:
                return new AuditLogMetadata("Information", "Case", "FilingDecided",
                    decided.Decision == CaseFilings.Declined
                        ? $"Prosecutor's decision recorded: declined ({CaseFilings.DeclineReasonLabel(decided.DeclineReason)})."
                        : $"Prosecutor's decision recorded: {CaseFilings.StatusLabel(decided.Decision).ToLowerInvariant()}.");
            case CaseFilingPacketExportedDomainEvent exported:
                return new AuditLogMetadata("Information", "Case", "FilingPacketExported",
                    exported.DisclosureNumber is not { } n ? $"Draft filing packet previewed (filing {exported.FilingNumber})."
                    : exported.FileCount is { } files ? $"Filing packet downloaded with {files} file(s) (filing {exported.FilingNumber}, disclosure {n})."
                    : $"Filing packet printed or downloaded (filing {exported.FilingNumber}, disclosure {n}).");
            case CaseStatusChangedDomainEvent changed:
                var disposition = changed.Disposition is null ? "" : $" ({CaseDispositions.Label(changed.Disposition)})";
                return new AuditLogMetadata("Information", "Case", "StatusChanged",
                    $"Case status changed from {CaseStatuses.Label(changed.PreviousStatus)} to {CaseStatuses.Label(changed.NewStatus)}{disposition}.");
        }

        // Protection orders (roadmap 1.18). Field names only: the confidential details' values never reach the trail (D11).
        switch (domainEvent)
        {
            case ProtectionOrderConfidentialDetailsUpdatedDomainEvent confidential:
                return new AuditLogMetadata("Information", "ProtectionOrder", "ConfidentialDetailsUpdated",
                    $"Protection order confidential details updated ({string.Join(", ", confidential.ChangedFields)}).");
            case ProtectionOrderPartyNameMovedDomainEvent:
                return new AuditLogMetadata("Information", "ProtectionOrder", "PartyNameMoved",
                    "Protection order party moved to another name by a name merge, unmerge or relink.");
            case WarrantLinksChangedDomainEvent:
                return new AuditLogMetadata("Information", "Warrant", "LinksChanged",
                    "Warrant's incident, citation or case links changed.");
            case WarrantSealedDomainEvent:
                return new AuditLogMetadata("Warning", "Warrant", "Sealed", "Warrant sealed.");
            case WarrantUnsealedDomainEvent:
                return new AuditLogMetadata("Warning", "Warrant", "Unsealed", "Warrant unsealed.");
            case WarrantHistoryRecordedDomainEvent warrantHistory:
                var entryWord = warrantHistory.Kind switch
                {
                    Modules.Records.Domain.Warrants.WarrantHistoryKind.Confirmation => "confirmation",
                    Modules.Records.Domain.Warrants.WarrantHistoryKind.ServiceAttempt => "service attempt",
                    Modules.Records.Domain.Warrants.WarrantHistoryKind.Locate => "locate",
                    Modules.Records.Domain.Warrants.WarrantHistoryKind.Service => "service",
                    Modules.Records.Domain.Warrants.WarrantHistoryKind.Status => "closing entry",
                    Modules.Records.Domain.Warrants.WarrantHistoryKind.SecondPartyCheck => "second-party check",
                    Modules.Records.Domain.Warrants.WarrantHistoryKind.Validation => "validation",
                    _ => "state file entry",
                };
                var entryDone = warrantHistory.Action == Modules.Records.Domain.Warrants.WarrantHistoryAction.Withdrawn ? "withdrawn" : "recorded";
                return new AuditLogMetadata("Information", "Warrant", $"{warrantHistory.Kind}{warrantHistory.Action}",
                    $"Warrant {entryWord} {entryDone}{WarrantHistoryFacts(warrantHistory)}.");
            case WarrantSubjectMovedDomainEvent { Relinked: true }:
                return new AuditLogMetadata("Information", "Warrant", "SubjectMoved",
                    "Warrant subject relinked to another name.");
            case WarrantSubjectMovedDomainEvent:
                return new AuditLogMetadata("Information", "Warrant", "SubjectMoved",
                    "Warrant subject moved to another name by a name merge or unmerge.");
            // Field contacts (roadmap 1.17, D20a): what changed, never what it says and nobody it names.
            case FieldContactChangedDomainEvent contactChanged:
                return new AuditLogMetadata("Information", RestrictableRecordTypes.FieldContact, "Updated",
                    $"Field contact updated: {string.Join(", ", contactChanged.Changed.Select(FieldContactPart))}.");
            case FieldContactOfficersChangedDomainEvent contactOfficers:
                return new AuditLogMetadata("Information", RestrictableRecordTypes.FieldContact, "OfficersChanged",
                    contactOfficers.ReportingOfficerUserId == contactOfficers.PreviousReportingOfficerUserId
                        ? "Field contact's officers present changed."
                        : "Field contact's reporting officer changed.");
            case FieldContactSubmittedDomainEvent:
                return new AuditLogMetadata("Information", RestrictableRecordTypes.FieldContact, "Submitted", "Field contact submitted.");
            case FieldContactReviewedDomainEvent:
                return new AuditLogMetadata("Information", RestrictableRecordTypes.FieldContact, "Reviewed", "Field contact marked reviewed.");
            case FieldContactReturnedDomainEvent:
                return new AuditLogMetadata("Information", RestrictableRecordTypes.FieldContact, "Returned", "Field contact returned to its officer.");
            case FieldContactLinkedDomainEvent contactLinked:
                return new AuditLogMetadata("Information", RestrictableRecordTypes.FieldContact, "Linked",
                    $"Field contact linked to {LinkedReport(contactLinked.LinkedRecordType)}.");
            case FieldContactUnlinkedDomainEvent contactUnlinked:
                return new AuditLogMetadata("Information", RestrictableRecordTypes.FieldContact, "Unlinked",
                    $"Field contact unlinked from {LinkedReport(contactUnlinked.LinkedRecordType)}.");
            case FieldContactHoldPlacedDomainEvent held:
                return new AuditLogMetadata("Information", RestrictableRecordTypes.FieldContact, "HoldPlaced",
                    $"Field contact put on hold until {held.ReviewOn:yyyy-MM-dd}.");
            case FieldContactHoldReleasedDomainEvent:
                return new AuditLogMetadata("Information", RestrictableRecordTypes.FieldContact, "HoldReleased", "Hold on a field contact released.");
            // A disposal (D20): how many, and once it is carried out which, by number. Never what was typed about it.
            case FieldContactDisposalProposedDomainEvent proposed:
                return new AuditLogMetadata("Information", AuditSubjects.FieldContactDisposal, "Proposed",
                    $"Disposal of {Contacts(proposed.ContactCount)} proposed.");
            case FieldContactDisposalConfirmedDomainEvent disposed:
                return new AuditLogMetadata("Warning", AuditSubjects.FieldContactDisposal, "Confirmed",
                    $"{Contacts(disposed.RecordNumbers.Count)} disposed of for good: {string.Join(", ", disposed.RecordNumbers.Take(DisposedNamedInMessage))}"
                    + (disposed.RecordNumbers.Count > DisposedNamedInMessage ? $" and {disposed.RecordNumbers.Count - DisposedNamedInMessage} more." : "."));
            case FieldContactDisposalWithdrawnDomainEvent withdrawn:
                return new AuditLogMetadata("Information", AuditSubjects.FieldContactDisposal, "Withdrawn",
                    $"Proposed disposal of {Contacts(withdrawn.ContactCount)} withdrawn.");
            case FieldContactPersonMovedDomainEvent { MergeId: null }:
                return new AuditLogMetadata("Information", RestrictableRecordTypes.FieldContact, "PersonMoved",
                    "A person on the field contact relinked to another name.");
            case FieldContactPersonMovedDomainEvent:
                return new AuditLogMetadata("Information", RestrictableRecordTypes.FieldContact, "PersonMoved",
                    "A person on the field contact moved to another name by a name merge or unmerge.");
            case ProtectionOrderHistoryRecordedDomainEvent history:
                var what = history.Kind switch
                {
                    ProtectionOrderHistoryKind.Service => "service entry",
                    ProtectionOrderHistoryKind.Modification => "court modification",
                    ProtectionOrderHistoryKind.ExpiryChange => "expiry change",
                    ProtectionOrderHistoryKind.CustodyNotice => "custody notice",
                    ProtectionOrderHistoryKind.Termination => "termination",
                    ProtectionOrderHistoryKind.RelatedOrder => "related order link",
                    _ => "incident and arrest links",
                };
                var done = history.Action switch
                {
                    ProtectionOrderHistoryAction.Withdrawn => "withdrawn",
                    ProtectionOrderHistoryAction.Removed => "removed",
                    _ => "recorded",
                };
                return new AuditLogMetadata("Information", "ProtectionOrder", $"{history.Kind}{history.Action}",
                    $"Protection order {what} {done}.");
        }

        var eventName = type.Name.EndsWith("DomainEvent", StringComparison.Ordinal)
            ? type.Name[..^"DomainEvent".Length]
            : type.Name;

        foreach (var suffix in KnownActionSuffixes)
        {
            if (!eventName.EndsWith(suffix.Key, StringComparison.Ordinal))
                continue;

            var recordType = eventName[..^suffix.Key.Length];
            if (string.IsNullOrWhiteSpace(recordType))
                break;

            return new AuditLogMetadata(
                suffix.Value.Severity,
                recordType,
                suffix.Value.ActionType,
                $"{RestrictableRecordTypes.Title(recordType)} {suffix.Value.MessageVerb}.");
        }

        return new AuditLogMetadata(
            "Information",
            "System",
            eventName,
            eventName);
    }

    /// <summary>
    /// "Court appearance changed from 2026-12-01 09:00 to 2026-12-08 09:00." and, when the demand changed,
    /// "Defendant demanded an earlier hearing (minimum days to appearance waived)." or that it is no longer recorded.
    /// "No longer recorded" rather than "withdrawn": it may also be dropped because the offense details were cleared, or
    /// because the agency's state no longer lets the demand waive the minimum, and nobody withdrew it. The times are the
    /// wall-clock times as entered, so they are written as stored, never converted, with the abbreviation of the zone
    /// they are read in ("CST", "CDT"; time-handling decision, display rule 5). A time the zone does not resolve to one
    /// offset (the repeated or skipped hour) names the zone instead.
    /// </summary>
    internal static string DescribeCourtAppearanceChange(CitationCourtAppearanceChangedDomainEvent change)
    {
        var parts = new List<string>(2);
        var zone = AgencyTimeZone.TryFind(change.CourtAppearanceTimeZoneId, out var found) ? found : null;
        // The old time in the zone it was read in, which a save that moved the zone leaves behind; with no zone known
        // for it, the old time is shown as stored rather than in a zone it was never in.
        var previousZone = AgencyTimeZone.TryFind(change.PreviousCourtAppearanceTimeZoneId, out var foundPrevious)
            ? foundPrevious
            : null;

        if (change.PreviousAppearance != change.Appearance)
        {
            parts.Add((change.PreviousAppearance, change.Appearance) switch
            {
                (null, { } set) => $"Court appearance set to {FormatAppearance(set, zone)}.",
                ({ } was, null) => $"Court appearance removed (was {FormatAppearance(was, previousZone)}).",
                ({ } was, { } now) => $"Court appearance changed from {FormatAppearance(was, previousZone)} to {FormatAppearance(now, zone)}.",
                _ => "Court appearance changed.",
            });
        }

        if (change.PreviousDemandedEarlierHearing != change.DemandedEarlierHearing)
        {
            parts.Add(change.DemandedEarlierHearing
                ? "Defendant demanded an earlier hearing (minimum days to appearance waived)."
                : "Defendant's demand for an earlier hearing no longer recorded (minimum days to appearance apply).");
        }

        return parts.Count == 0 ? "Court appearance unchanged." : string.Join(" ", parts);
    }

    internal static string FormatAppearance(DateTime wallClock, TimeZoneInfo? zone)
    {
        var text = wallClock.ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture);
        if (zone is null)
            return text;

        var local = DateTime.SpecifyKind(wallClock, DateTimeKind.Unspecified);
        if (zone.IsAmbiguousTime(local) || zone.IsInvalidTime(local))
            return $"{text} ({AgencyTimeZone.IanaId(zone)})";

        return $"{text} {AgencyTimeZone.Abbreviation(zone.IsDaylightSavingTime(local), zone.GetUtcOffset(local), zone)}";
    }

    /// <summary>
    /// A changed part of a field contact (<see cref="FieldContactChangedDomainEvent.Changed"/>) in words: "legal basis", "people", or,
    /// of the stop data, "race or ethnicity source (stop data)".
    /// </summary>
    private static string FieldContactPart(string part)
    {
        var words = part.StartsWith($"{FieldContactStopData.Part}.", StringComparison.Ordinal) ? $"{part[(FieldContactStopData.Part.Length + 1)..]} (StopData)" : part;
        return System.Text.RegularExpressions.Regex.Replace(words, "(?<=[a-z])(?=[A-Z])", " ").ToLowerInvariant();
    }

    /// <summary>Where the person went, before and now, and which other parts changed: never what they say (a nationality among them).</summary>
    private static string CustodyChange(ArrestCustodyUpdatedDomainEvent custody)
    {
        static string Answer(string? code) => code is null ? "not recorded" : $"\"{ArrestCustodyAnswers.Label(code)}\"";
        var others = custody.ChangedFields.Where(f => f != ArrestCustodyFields.Label(ArrestCustodyFields.Answer)).ToList();
        var went = custody.PreviousAnswer == custody.Answer ? "" : $"Where the arrested person went: {Answer(custody.Answer)} (before: {Answer(custody.PreviousAnswer)}).";
        return $"{went}{(others.Count == 0 ? "" : $" Custody record changed: {string.Join(", ", others)}.")}".Trim();
    }

    private static string StopAnswer(string record, bool fromStop, bool? previous) =>
        $"{record} recorded as {(fromStop ? "from" : "not from")} a motor vehicle stop{(previous is { } was ? $" (before: {(was ? "from one" : "not from one")})" : "")}.";

    private static string LinkedReport(string recordType) => recordType switch
    {
        RestrictableRecordTypes.Citation => "a citation",
        RestrictableRecordTypes.Arrest => "an arrest",
        _ => "an incident",
    };

    private static object? ReadProperty(object target, string propertyName) =>
        target.GetType().GetProperty(propertyName)?.GetValue(target);

    private static Guid? ReadGuidProperty(object target, string propertyName)
    {
        var value = ReadProperty(target, propertyName);

        if (value is Guid guid && guid != Guid.Empty)
        {
            return guid;
        }

        return null;
    }

    private static readonly IReadOnlyDictionary<string, (string ActionType, string MessageVerb, string Severity)> KnownActionSuffixes =
        new Dictionary<string, (string ActionType, string MessageVerb, string Severity)>(StringComparer.Ordinal)
        {
            ["DetailsUpdated"] = ("Updated", "updated", "Information"),
            ["Updated"] = ("Updated", "updated", "Information"),
            ["Created"] = ("Created", "created", "Information"),
            ["Issued"] = ("Issued", "issued", "Information"),
            ["SoftDeleted"] = ("SoftDeleted", "soft deleted", "Warning"),
            ["Restored"] = ("Restored", "restored", "Information")
        };

    /// <summary>
    /// "Incident report (record 12) printed (PDF; front, persons, narratives) for Harris County DA. Output P-2026-000045."
    /// or "Incident list exported (CSV, 214 rows, 3 juvenile rows withheld; status Open). Output P-2026-000046."
    /// or "Report result exported (PDF, 5 rows of figures, naming no record; Offenses by period and area; …)."
    /// A refused export is a warning. Cut to the column, since the filter description and recipient are free-ish text.
    /// </summary>
    private static AuditLogMetadata DescribeOutput(RecordOutputRecordedDomainEvent e, IAuditIdentifierTokenizer tokenizer)
    {
        var label = RecordOutputs.Label(e.OutputType);
        var format = RecordOutputs.FormatLabel(e.Format);
        var number = RecordOutputs.FormatNumber(e.Year, e.Number);

        // A Prepared output is handed over only with the access row that records the request (roadmap 1.4), which
        // says it was printed or exported; this row, written with the output, says only that it was prepared.
        var prepared = e.Outcome == RecordOutputs.Prepared;
        // Roadmap 1.21, D40: the media blotter or a public statistics table, which has no subject record and no request. It
        // says which output it is (its date, or its table and period) and how many rows or figures it holds; what was left
        // out for its preparer is counted only in the prepared output.
        if (e.Kind == RecordOutputs.Release && RecordOutputs.PublicReleaseTypes.Contains(e.OutputType))
        {
            var what = string.IsNullOrEmpty(e.FilterDescription) ? "" : $": {Scrubbed(e.FilterDescription, tokenizer)}";
            var unit = e.OutputType == RecordOutputs.PublicStatistics ? "figures" : (e.RowCount == 1 ? "row" : "rows");
            return new AuditLogMetadata("Information", "PublicOutput", "Released",
                Truncate($"{label} {(prepared ? "prepared for release" : "released")} ({format}, {e.RowCount} {unit}){what}. Output {number}.",
                    AuditMessageMaxLength));
        }
        if (e.Kind == RecordOutputs.Release)
        {
            // Roadmap 1.19, D20: the record, the counts and the request; never the requester's details or a withheld value.
            var subject = e.SubjectRecordNumber is { } n ? $" (record {n})" : "";
            var request = string.IsNullOrEmpty(e.Recipient) ? "" : $" {Scrubbed(e.Recipient, tokenizer)}.";
            return new AuditLogMetadata("Information", e.SubjectRecordType ?? "Record", "Released",
                Truncate($"{label}{subject} {(prepared ? "prepared for release" : "released")} ({format}; {e.RowCount} included, " +
                         $"{e.WithheldCount} withheld). Output {number}.{request}", AuditMessageMaxLength));
        }
        if (e.Kind == RecordOutputs.Print)
        {
            // A print of several records (roadmap 1.11: labels, a receipt) says how many; its rows in the output log name each.
            var subject = e.SubjectRecordNumber is { } n ? $" (record {n})" : e.RowCount is { } several and > 1 ? $" ({several} records)" : "";
            var sections = string.IsNullOrEmpty(e.Sections) ? "" : "; " + e.Sections.Replace(",", ", ", StringComparison.Ordinal);
            var recipient = string.IsNullOrEmpty(e.Recipient) ? "" : $" for {Scrubbed(e.Recipient, tokenizer)}";
            return new AuditLogMetadata("Information", e.SubjectRecordType ?? "Record", "Printed",
                Truncate($"{label}{subject} {(prepared ? "prepared for printing" : "printed")} ({format}{sections}){recipient}. Output {number}.",
                    AuditMessageMaxLength));
        }

        // Roadmap 1.8, D23: a file kept on a record, downloaded as stored, by its reference and kind (never its title or
        // original name) and the record it is on.
        if (e.OutputType == RecordOutputs.Attachment)
        {
            var file = string.IsNullOrEmpty(e.FilterDescription) ? "" : $" {Scrubbed(e.FilterDescription, tokenizer)}";
            var record = $"{(e.SubjectRecordType ?? "record").ToLowerInvariant()}{(e.SubjectRecordNumber is { } n ? $" (record {n})" : "")}";
            return new AuditLogMetadata("Information", e.SubjectRecordType ?? "Record", "Exported",
                Truncate($"{label}{file} of {record} {(prepared ? "prepared for download" : "downloaded")} ({format}). Output {number}.",
                    AuditMessageMaxLength));
        }

        var filter = string.IsNullOrEmpty(e.FilterDescription) ? "" : "; " + Scrubbed(e.FilterDescription, tokenizer);
        if (e.Outcome == RecordOutputs.Refused)
        {
            return new AuditLogMetadata("Warning", "Export", "ExportRefused",
                Truncate($"{label} export refused: {e.RowCount} rows is over the agency's limit ({format}{filter}). Output {number}.", AuditMessageMaxLength));
        }

        // A report's result is figures, never records (roadmap 1.21, D32): its rows are the table's, and it names none.
        if (e.OutputType == RecordOutputs.ReportResult)
        {
            return new AuditLogMetadata("Information", "Export", "Exported",
                Truncate($"{label} {(prepared ? "export prepared" : "exported")} ({format}, {e.RowCount} {(e.RowCount == 1 ? "row" : "rows")} of figures, " +
                         $"naming no record{filter}). Output {number}.", AuditMessageMaxLength));
        }

        var withheld = e.WithheldCount is > 0 ? $", {e.WithheldCount} juvenile {(e.WithheldCount == 1 ? "row" : "rows")} withheld" : "";
        return new AuditLogMetadata("Information", "Export", "Exported",
            Truncate($"{label} {(prepared ? "export prepared" : "exported")} ({format}, {e.RowCount} rows{withheld}{filter}). Output {number}.",
                AuditMessageMaxLength));
    }

    /// <summary>"Media blotter for 12/03/2026", "Public statistics: offenses-by-month, March 2026".</summary>
    private static string DescribePublicOutput(string kind, DateOnly? date, string? table, string? period, DateOnly? start) =>
        kind == RecordOutputs.MediaBlotter
            ? $"Media blotter for {date?.ToString("MM/dd/yyyy", CultureInfo.InvariantCulture)}"
            : $"Public statistics: {table}, {(period is not null && start is { } s ? PublicOutputs.PeriodLabel(period, s) : "")}";

    /// <summary>The audit record type of a report's state at the state program (roadmap 1.2): its own row, not the record's.</summary>
    private const string NibrsReportRecordType = "NibrsReport";
    private const string SavedReportRecordType = "SavedReport";
    private const string InterfaceConnectionRecordType = "InterfaceConnection";
    private const string ReportCodeGroupRecordType = "ReportCodeGroup";

    /// <summary>The audit record type of a field an agency added to its reports (roadmap 4.11).</summary>
    private const string AddedFieldRecordType = "AddedField";

    /// <summary>The audit record type of one of an agency's "What happened?" types (roadmap 4.13, entry by type): no record of a person or an event.</summary>
    private const string ReportEntryTypeRecordType = "ReportEntryType";

    /// <summary>The audit record type of a layer of an agency's areas and of its boundary versions (roadmap 1.12).</summary>
    private const string AreaLayerRecordType = "AreaLayer";

    private static string DescribeAreaLayer(AreaLayerSavedDomainEvent layer, IAuditIdentifierTokenizer tokenizer)
    {
        var shown = layer.UsableInPublicOutputs ? "may be used in what is published" : "not used in what is published";
        var within = layer.ParentLayerName is { } parent ? $"; within \"{Scrubbed(parent, tokenizer)}\"" : null;
        if (layer.Created)
            return $"Area layer \"{Scrubbed(layer.LayerName, tokenizer)}\" added (kind {layer.LayerKind}; {shown}{within}).";
        var renamed = layer.PreviousLayerName is { } name ? $", renamed from \"{Scrubbed(name, tokenizer)}\"" : null;
        return $"Area layer \"{Scrubbed(layer.LayerName, tokenizer)}\" changed{renamed}: {layer.ChangedFields} (kind {layer.LayerKind}; {shown}{within}).";
    }

    /// <summary>The file by its name, size, counts and digest, by which it can be told from another; never what it holds (1.12, D23).</summary>
    private static string DescribeAreaVersion(AreaVersionChangedDomainEvent areas, IAuditIdentifierTokenizer tokenizer)
    {
        var done = areas.Change switch
        {
            AreaVersionChanges.Loaded => "loaded as a draft",
            AreaVersionChanges.Activated => "put in force",
            _ => "deleted while it was a draft"
        };
        var refused = areas.RefusedCount > 0 ? $", {areas.RefusedCount.ToString(CultureInfo.InvariantCulture)} refused" : null;
        var replaced = areas.ReplacedVersionId is null ? null : " It replaced the version of the same date.";
        return $"Boundaries of area layer \"{Scrubbed(areas.LayerName, tokenizer)}\" from {areas.EffectiveOn.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)} "
            + $"{done} ({areas.AreaCount.ToString(CultureInfo.InvariantCulture)} areas{refused}).{replaced} "
            // The name last: of the row's text, only the end of a long one is ever cut off.
            + $"File of {areas.FileBytes.ToString(CultureInfo.InvariantCulture)} bytes, SHA-256 {areas.FileSha256}, named \"{Scrubbed(areas.FileName, tokenizer)}\".";
    }

    /// <summary>The reason last, since only the end of a long row is ever cut off.</summary>
    private static string DescribeRederive(ReportAreasRederiveRequestedDomainEvent rederive, IAuditIdentifierTokenizer tokenizer) =>
        $"The areas of layer \"{Scrubbed(rederive.LayerName, tokenizer)}\" are worked out again for the reports of "
        + $"{rederive.FromDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)} to {rederive.ToDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}. "
        + $"Reason: {Scrubbed(rederive.RederiveReason, tokenizer)}";

    /// <summary>Whether a change moved who can change or see the field's answers.</summary>
    private static bool ChangesAccess(AddedFieldSavedDomainEvent field) =>
        field.PreviousRules is { } before && (before.IsLocked != field.Rules.IsLocked || before.IsRestricted != field.Rules.IsRestricted);

    private static string ChargesChosen(IReadOnlyList<Guid>? charges) => charges switch
    {
        null => "its state's usual charges",
        { Count: 1 } => "1 charge chosen",
        _ => $"{charges.Count} charges chosen",
    };

    // What a save of an entry type changed, by the names of its parts: the name before a rename, scrubbed, and how many charges there were.
    private static string DescribeEntryTypeChange(ReportEntryTypeSavedDomainEvent type, IAuditIdentifierTokenizer tokenizer) =>
        type.Changed.Count == 0 ? "" : ": " + string.Join(", ", type.Changed.Select(part => part switch
        {
            ReportEntryTypeParts.Name when type.PreviousEntryTypeName is { } was => $"renamed from \"{Scrubbed(was, tokenizer)}\"",
            ReportEntryTypeParts.Charges => $"charges (before: {ChargesChosen(type.PreviousChargeIds)})",
            _ => part,
        }));

    // A draft's change of type (roadmap 4.13, entry by type, E10): patterns and offense codes, the product's own words.
    private static string DescribeDraftsTypeChange(IncidentEntryTypeChangedDomainEvent change)
    {
        var from = change.PreviousPattern is null ? "none, a blank report," : $"one on the {change.PreviousPattern} pattern";
        var putOn = change.OffensesPutOn.Count == 0 ? "" : $" The type put on NIBRS offense {string.Join(", ", change.OffensesPutOn)}.";
        var tookOff = change.OffensesTakenOff.Count == 0 ? "" : $" Taken off with the old type: {string.Join(", ", change.OffensesTakenOff)}.";
        return $"The report's entry type was changed from {from} to one on the {change.Pattern} pattern.{putOn}{tookOff}";
    }

    /// <summary>
    /// What a new field asks, or what a change made of it, each rule by what it was and is. Who can change and see it comes first, so
    /// that no name, however long its tokens make it, cuts that off the message.
    /// </summary>
    private static string DescribeAddedField(AddedFieldSavedDomainEvent field, IAuditIdentifierTokenizer tokenizer)
    {
        if (field.Created)
            return $"added, switched off ({string.Join("; ", Access(field.Rules).Concat(Others(field.Rules)))})";
        var changes = new List<string>();
        if (field.PreviousRules is { } was)
            changes.AddRange(Changed(Access(was), Access(field.Rules)));
        if (field.PreviousFieldName is { } name)
            changes.Add($"renamed from \"{Scrubbed(name, tokenizer)}\"");
        if (field.HelpChanged)
            changes.Add("help changed");
        if (field.PreviousRules is { } before)
            changes.AddRange(Changed(Others(before), Others(field.Rules)));
        return "changed: " + string.Join("; ", changes);

        static IEnumerable<string> Changed(string[] before, string[] now) =>
            before.Zip(now).Where(r => r.First != r.Second).Select(r => $"{r.First}, now {r.Second}");

        static string[] Access(AddedFieldRules rules) =>
        [
            rules.IsLocked ? "locked" : "anyone can change it",
            rules.IsRestricted ? "restricted" : "anyone can see it",
        ];

        string[] Others(AddedFieldRules rules) =>
        [
            AddedFieldKinds.Label(rules.Kind),
            rules.AboutRole is { } role ? $"about \"{Scrubbed(Quotable(role), tokenizer)}\"" : "about the event",
            rules.IsRequired ? "required" : "not required",
            rules.Prints ? "prints" : "does not print",
        ];

        // The role is a code of the agency's own list, typed by whoever keeps it, with no rule on its characters: one that could end
        // the quotes, or hide what follows, is shown as "?".
        static string Quotable(string code) =>
            string.Concat(code.EnumerateRunes().Select(r => AgencyRole.UnsafeCharacter(r.ToString()) is null ? r.ToString() : "?"));
    }

    private static string LowerFirst(string text) => char.ToLowerInvariant(text[0]) + text[1..];

    /// <summary>The report's fields a suggestion wrote, in words.</summary>
    private static string SuggestedFields(IReadOnlyList<string> fields) =>
        string.Join(", ", fields.Select(f => Enum.TryParse<InterfaceReportField>(f, out var field)
            ? field switch
            {
                InterfaceReportField.CallNumber => "call number",
                InterfaceReportField.ReportedOn => "reported on",
                InterfaceReportField.Location => "location",
                _ => "a field",
            }
            : "a field"));

    private static string DescribeSharing(string sharing, int units) => sharing switch
    {
        ReportSharings.Agency => "shared with the agency",
        ReportSharings.Units => $"shared with {units} unit{(units == 1 ? string.Empty : "s")}",
        _ => "made private",
    };

    private static string DescribeNibrsReport(NibrsReportType type, NibrsReportSourceKind kind, long recordNumber) =>
        $"{(type == NibrsReportType.GroupAIncident ? "NIBRS Group A incident report" : "NIBRS Group B arrest report")} of {kind} record {recordNumber}";

    /// <summary>The audit record type of a NIBRS submission (roadmap 1.15).</summary>
    private const string NibrsSubmissionRecordType = "NibrsSubmission";

    /// <summary>"NIBRS submission 2 for November 2026".</summary>
    private static string DescribeSubmission(int year, int month, int sequence) =>
        $"NIBRS submission {sequence} for {new DateOnly(year, month, 1).ToString("MMMM yyyy", CultureInfo.InvariantCulture)}";

    private static string DescribeOutcome(NibrsSubmissionOutcome outcome) => outcome switch
    {
        NibrsSubmissionOutcome.AcceptedWithWarnings => "accepted with warnings",
        _ => outcome.ToString().ToLowerInvariant(),
    };

    private static string DescribeNibrsStatus(NibrsReportStatus status) => status switch
    {
        NibrsReportStatus.Accepted => "as the state accepted it",
        NibrsReportStatus.ChangedSinceAcceptance => "changed since the state accepted it",
        NibrsReportStatus.DeletionNeeded => "to be deleted at the state",
        NibrsReportStatus.Deleted => "deleted at the state",
        _ => status.ToString(),
    };

    /// <summary>
    /// The calls for service the agency's own period deleted in one pass (roadmap 1G.0, D34): how many and by what period, never
    /// which. Nobody did this but the setting, whose change is a row of its own.
    /// </summary>
    public static AuditLogReadModel CreateSystemCallsDeleted(
        Guid jurisdictionId, Guid agencyId, int calls, int keptDays, DateTime heldBeforeUtc, DateTime occurredOnUtc) =>
        AuditLogReadModel.Create(
            id: Guid.NewGuid(),
            eventId: Guid.NewGuid(),
            eventType: "SystemCallsDeleted",
            severity: "Warning",
            occurredOnUtc: occurredOnUtc,
            jurisdictionId: jurisdictionId,
            aggregateId: agencyId,
            aggregateVersion: 0,
            recordType: "CallForService",
            actionType: "Deleted",
            userId: null,
            message: $"System deleted {calls} {(calls == 1 ? "call" : "calls")} for service kept for the agency's {keptDays} days.",
            payload: JsonSerializer.Serialize(new { Calls = calls, KeptDays = keptDays, HeldBeforeUtc = heldBeforeUtc }),
            agencyId: agencyId);

    private sealed record AuditLogMetadata(
        string Severity,
        string RecordType,
        string ActionType,
        string Message);

    /// <summary>
    /// What setup did with the default roles, by key, and the units (roadmap 1.3R PR 9), ready to follow the rest; empty when it left them.
    /// Shortest first, and what was retired before what was renamed: the message is cut at its length, and each role and unit has a row of
    /// its own, with its name.
    /// </summary>
    private static string RolesAndUnits(AgencySetUpDomainEvent setUp) => string.Concat(
        setUp.UnitsCreated > 0 ? $" {setUp.UnitsCreated} unit(s) created." : "",
        setUp.RolesRetired is { Count: > 0 } retired ? $" Roles retired: {string.Join(", ", retired)}." : "",
        setUp.RolesRenamed is { Count: > 0 } renamed ? $" Roles renamed: {string.Join(", ", renamed)}." : "");
}
