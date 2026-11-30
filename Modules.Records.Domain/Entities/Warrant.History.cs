using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Warrants;

namespace Modules.Records.Domain.Entities;

public sealed record WarrantConfirmationInput(
    DateTime ConfirmedAtUtc,
    WarrantConfirmedWith With,
    WarrantConfirmationOutcome Outcome,
    string? WithWhom = null,
    string? Note = null);

public sealed record WarrantAttemptInput(
    DateTime AttemptedAtUtc,
    Guid ResultId,
    Guid? ByUserId = null,
    string? ByText = null,
    string? AddressTried = null,
    Guid? LocationId = null,
    string? Note = null);

public sealed record WarrantLocateInput(
    string HoldingAgency,
    DateOnly HeldSince,
    string? HoldingReference = null,
    string? Pickup = null);

public sealed record WarrantServiceInput(
    WarrantServiceMethod Method,
    DateTime ServedAtUtc,
    Guid? ArrestId = null,
    Guid? ByUserId = null,
    string? ByText = null,
    string? Place = null,
    Guid? ConfirmationId = null,
    string? Note = null);

public sealed record WarrantStatusInput(
    WarrantStatusKind Kind,
    DateOnly EffectiveOn,
    DateOnly LearnedOn,
    WarrantSource LearnedFrom,
    WarrantCancelReason? CancelReason = null,
    Guid? SupersededByWarrantId = null,
    string? Note = null);

public sealed record WarrantValidationInput(
    DateOnly ValidatedOn,
    WarrantValidationContact ContactKind,
    WarrantValidationOutcome Outcome,
    string? Contact = null,
    string? Note = null);

public sealed record WarrantStateFileEntryInput(
    WarrantStateFileEntryKind Kind,
    DateOnly On,
    Guid? ByUserId = null,
    string? ByText = null,
    string? Number = null,
    string? Note = null);

/// <summary>
/// A warrant's history (roadmap 1.16, PR 3): confirmations, service attempts, locates, service, closing entries, the
/// second-party check, validations and the hand-kept state file entries. None of it waits on the edit lock (D26): a clerk
/// typing never delays an officer recording an arrest or a dispatcher a recall. Each raises one
/// <see cref="WarrantHistoryRecordedDomainEvent"/> naming the entry, never its text.
/// </summary>
public sealed partial class Warrant
{
    public const int MaxEntriesPerKind = 100;
    public const int ByTextMaxLength = 100;
    public const int WithWhomMaxLength = 100;
    public const int PlaceMaxLength = 200;
    public const int HistoryNoteMaxLength = 1000;
    public const int ShortNoteMaxLength = 500;
    public const int HoldingReferenceMaxLength = 50;
    public const int PickupMaxLength = 300;
    public const int StateFileNumberMaxLength = 15;

    /// <summary>How far ahead of the server's clock an entry's time may be (a device clock a little fast).</summary>
    private static readonly TimeSpan ClockTolerance = TimeSpan.FromMinutes(10);

    private readonly List<WarrantConfirmation> _confirmations = [];
    public IReadOnlyList<WarrantConfirmation> Confirmations => _confirmations.AsReadOnly();

    private readonly List<WarrantServiceAttempt> _serviceAttempts = [];
    public IReadOnlyList<WarrantServiceAttempt> ServiceAttempts => _serviceAttempts.AsReadOnly();

    private readonly List<WarrantLocate> _locates = [];
    public IReadOnlyList<WarrantLocate> Locates => _locates.AsReadOnly();

    private readonly List<WarrantService> _services = [];
    public IReadOnlyList<WarrantService> Services => _services.AsReadOnly();

    private readonly List<WarrantStatusEntry> _statusEntries = [];
    public IReadOnlyList<WarrantStatusEntry> StatusEntries => _statusEntries.AsReadOnly();

    private readonly List<WarrantSecondPartyCheck> _secondPartyChecks = [];
    public IReadOnlyList<WarrantSecondPartyCheck> SecondPartyChecks => _secondPartyChecks.AsReadOnly();

    private readonly List<WarrantValidation> _validations = [];
    public IReadOnlyList<WarrantValidation> Validations => _validations.AsReadOnly();

    private readonly List<WarrantStateFileEntry> _stateFileEntries = [];
    public IReadOnlyList<WarrantStateFileEntry> StateFileEntries => _stateFileEntries.AsReadOnly();

    /// <summary>
    /// Each relink of the subject (D27): from whom, to whom and why, kept on the warrant, which only those who may see it
    /// read. A sealed warrant's event names neither person nor the reason (D21), so this is where its trail is complete.
    /// </summary>
    private readonly List<WarrantSubjectRelink> _subjectRelinks = [];
    public IReadOnlyList<WarrantSubjectRelink> SubjectRelinks => _subjectRelinks.AsReadOnly();

    /// <summary>Records a relink of the subject (called by <see cref="MoveSubject"/>).</summary>
    private void RecordRelink(Guid fromNameId, Guid toNameId, string reason, Guid userId)
    {
        EnsureCount(_subjectRelinks);
        _subjectRelinks.Add(new WarrantSubjectRelink(Id, userId, fromNameId, toNameId, reason));
    }

    /// <summary>
    /// The date the next validation counts from (D18), kept by the aggregate: the last validation that found the warrant
    /// still valid (<see cref="ValidationBaseIsValidation"/>), unless the warrant was entered in the state file again after
    /// it; else the latest entry in the state file (a modification does not restart the cycle); else the date received.
    /// </summary>
    public DateOnly ValidationBaseOn { get; private set; }
    public bool ValidationBaseIsValidation { get; private set; }

    // ---- What the reader must know (D5, D15, D17 to D19, D31, D33) ----

    public WarrantService? StandingService() => _services.FirstOrDefault(s => !s.IsWithdrawn);

    /// <summary>
    /// The closing entry that stands, if any. A late recall changes no status while the service it predates stands; once
    /// that service is withdrawn, the recall is what stands, and the warrant is recalled.
    /// </summary>
    public WarrantStatusEntry? StandingClosing() =>
        _statusEntries.FirstOrDefault(s => !s.IsWithdrawn && (!s.IsLateRecall || StandingService() is null));

    /// <summary>A recall dated on or before the service that stands (D5): the warrant stays served and the arrest is flagged.</summary>
    public WarrantStatusEntry? StandingLateRecall() =>
        StandingService() is null ? null : _statusEntries.FirstOrDefault(s => !s.IsWithdrawn && s.IsLateRecall);

    public WarrantLocate? StandingLocate() => IsActive() ? _locates.FirstOrDefault(l => !l.IsWithdrawn) : null;

    public WarrantSecondPartyCheck? StandingCheck() => _secondPartyChecks.FirstOrDefault(c => c.SupersededAtUtc is null);

    /// <summary>
    /// The latest confirmation that answered (D31): a later call that got no answer neither confirms the warrant nor clears
    /// a "not confirmed".
    /// </summary>
    public WarrantConfirmation? LatestAnswer() =>
        _confirmations.Where(c => !c.IsWithdrawn && c.Outcome != WarrantConfirmationOutcome.NoAnswer)
            .OrderBy(c => c.ConfirmedAtUtc).ThenBy(c => c.RecordedAtUtc).LastOrDefault();

    public WarrantConfirmation? LatestConfirmation() =>
        _confirmations.Where(c => !c.IsWithdrawn).OrderBy(c => c.ConfirmedAtUtc).ThenBy(c => c.RecordedAtUtc).LastOrDefault();

    public WarrantValidation? LatestValidation() =>
        _validations.Where(v => !v.IsWithdrawn).OrderBy(v => v.ValidatedOn).ThenBy(v => v.RecordedAtUtc).LastOrDefault();

    public WarrantStateFileEntry? LatestStateFileEntry() =>
        _stateFileEntries.Where(e => !e.IsWithdrawn).OrderBy(e => e.On).ThenBy(e => e.RecordedAtUtc).LastOrDefault();

    /// <summary>The upkeep of D17 to D19 is this agency's only when it enters the warrant itself (D32).</summary>
    public bool KeepsStateFileEntry() => StateFileOwner == WarrantStateFileOwner.ThisAgency;

    /// <summary>D17: entered for this agency, active, and not checked against the warrant since its facts last changed.</summary>
    public bool CheckPending() => IsActive() && KeepsStateFileEntry() && StandingCheck() is null;

    /// <summary>D19: recorded as in the state file while the warrant is closed here, so it must be cleared or cancelled there.</summary>
    public bool StateClearPending() =>
        // Only this agency's own entry (D32): another agency clears the record it keeps. A located record stays in the
        // file until cleared, so it counts.
        !IsActive() && KeepsStateFileEntry() && LatestStateFileEntry() is { Kind: WarrantStateFileEntryKind.Entered or WarrantStateFileEntryKind.Modified or WarrantStateFileEntryKind.Located };

    public bool NotConfirmed() => IsActive() && LatestAnswer()?.Outcome == WarrantConfirmationOutcome.NotConfirmed;

    public bool FoundNoLongerValid() => IsActive() && LatestValidation()?.Outcome == WarrantValidationOutcome.NoLongerValid;

    /// <summary>The next validation's due date (D18), for an active warrant this agency enters; null otherwise.</summary>
    public DateOnly? ValidationDueOn(int firstDays, int months) =>
        IsActive() && KeepsStateFileEntry() ? WarrantValidationDue.DueOn(ValidationBaseOn, ValidationBaseIsValidation, firstDays, months) : null;

    // ---- Recording ----

    /// <summary>A confirmation before service (D31), at any status.</summary>
    public Guid RecordConfirmation(WarrantConfirmationInput input, Guid userId, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(input);
        EnsureHistoryCanChange();
        EnsureCount(_confirmations);
        EnsureNotFuture(input.ConfirmedAtUtc, nowUtc, "The confirmation");
        if (!Enum.IsDefined(input.With) || !Enum.IsDefined(input.Outcome))
            throw Invalid("Whom the warrant was confirmed with, and the outcome, are required.");

        var entry = new WarrantConfirmation(Id, userId, input.ConfirmedAtUtc, input.With, input.Outcome,
            Clean(input.WithWhom, WithWhomMaxLength, "Whom it was confirmed with"),
            Clean(input.Note, ShortNoteMaxLength, "The note"));
        _confirmations.Add(entry);
        return Recorded(WarrantHistoryKind.Confirmation, entry.Id, userId,
            outcome: input.Outcome.ToString(), qualifier: input.With.ToString());
    }

    /// <summary>A service attempt (D16), while the warrant is active.</summary>
    public Guid RecordServiceAttempt(WarrantAttemptInput input, Guid userId, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(input);
        EnsureHistoryCanChange();
        EnsureActive("A service attempt");
        EnsureCount(_serviceAttempts);
        EnsureNotFuture(input.AttemptedAtUtc, nowUtc, "The attempt");
        EnsureNotBeforeIssue(input.AttemptedAtUtc, "The attempt");
        if (input.ResultId == Guid.Empty)
            throw Invalid("The attempt's result is required.");
        var byText = OneActor(input.ByUserId, input.ByText, "Who attempted service");

        var entry = new WarrantServiceAttempt(Id, userId, input.AttemptedAtUtc, input.ResultId, input.ByUserId, byText,
            Clean(input.AddressTried, PlaceMaxLength, "The address tried"), input.LocationId,
            Clean(input.Note, HistoryNoteMaxLength, "The note"));
        _serviceAttempts.Add(entry);
        return Recorded(WarrantHistoryKind.ServiceAttempt, entry.Id, userId, attemptResultId: input.ResultId);
    }

    /// <summary>Another agency holds the person on this warrant (D33). The warrant stays active until pickup.</summary>
    public Guid RecordLocate(WarrantLocateInput input, Guid userId, DateOnly agencyToday)
    {
        ArgumentNullException.ThrowIfNull(input);
        EnsureHistoryCanChange();
        EnsureActive("A locate");
        EnsureCount(_locates);
        if (_locates.Any(l => !l.IsWithdrawn))
            throw Invalid("A locate is already recorded. Withdraw it first.");
        if (input.HeldSince > agencyToday)
            throw Invalid("The date held cannot be in the future.");
        if (input.HeldSince < IssuedOn.AddDays(-1))
            throw Invalid("The date held cannot be before the issue date.");

        var agency = Clean(input.HoldingAgency, OwnerAgencyNameMaxLength, "The holding agency")
            ?? throw Invalid("Name the agency holding the person.");
        var entry = new WarrantLocate(Id, userId, agency, input.HeldSince,
            Clean(input.HoldingReference, HoldingReferenceMaxLength, "The holding agency's reference"),
            Clean(input.Pickup, PickupMaxLength, "The pickup or extradition note"));
        _locates.Add(entry);
        return Recorded(WarrantHistoryKind.Locate, entry.Id, userId);
    }

    /// <summary>
    /// Serves the warrant (D15): it is then <see cref="WarrantStatus.Served"/>. The caller checks that an arrest named is
    /// a finalized arrest of the agency, of the subject, that the caller may read.
    /// </summary>
    public Guid RecordService(WarrantServiceInput input, Guid userId, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(input);
        EnsureHistoryCanChange();
        EnsureActive("Service");
        if (!Enum.IsDefined(input.Method))
            throw Invalid("How the warrant was served is required.");
        if ((input.Method == WarrantServiceMethod.Arrested) != (input.ArrestId is not null))
            throw Invalid("Service by arrest names the arrest, and only service by arrest names one.");
        if (input.ArrestId == Guid.Empty)
            throw Invalid("Service by arrest names the arrest.");
        EnsureNotFuture(input.ServedAtUtc, nowUtc, "The service");
        EnsureNotBeforeIssue(input.ServedAtUtc, "The service");
        var byText = OneActor(input.ByUserId, input.ByText, "Who served the warrant");
        var note = Clean(input.Note, HistoryNoteMaxLength, "The note");
        if (input.Method == WarrantServiceMethod.Other && note is null)
            throw Invalid("Say how the warrant was served.");
        if (input.ConfirmationId is { } confirmationId && _confirmations.All(c => c.Id != confirmationId || c.IsWithdrawn))
            throw Invalid("The confirmation named is not one recorded on this warrant.");

        var entry = new WarrantService(Id, userId, input.Method, input.ServedAtUtc, input.ArrestId, input.ByUserId, byText,
            Clean(input.Place, PlaceMaxLength, "The place of service"), input.ConfirmationId, note);
        _services.Add(entry);
        WarrantStatus = WarrantStatus.Served;
        return Recorded(WarrantHistoryKind.Service, entry.Id, userId, outcome: input.Method.ToString(), arrestId: input.ArrestId);
    }

    /// <summary>
    /// Records a closing entry (D5) while the warrant is active. A recall effective on or before the standing service's
    /// date may be recorded on a served warrant: it changes no status and flags the arrest for review.
    /// </summary>
    /// <param name="localDateOf">
    /// The agency's calendar date of a UTC instant, to compare the recall's effective date with the day of service; the UTC
    /// date when not given (tests). An evening service west of UTC falls on the next UTC day.
    /// </param>
    public Guid RecordStatus(WarrantStatusInput input, Guid userId, DateOnly agencyToday, Func<DateTime, DateOnly>? localDateOf = null)
    {
        ArgumentNullException.ThrowIfNull(input);
        EnsureHistoryCanChange();
        EnsureCount(_statusEntries);
        if (!Enum.IsDefined(input.Kind) || !Enum.IsDefined(input.LearnedFrom))
            throw Invalid("The kind of closing and its source are required.");
        if (input.EffectiveOn < IssuedOn.AddDays(-1))
            throw Invalid("The effective date cannot be before the issue date.");
        if (input.EffectiveOn > agencyToday.AddDays(1))
            throw Invalid("The effective date cannot be in the future.");
        if (input.LearnedOn > agencyToday)
            throw Invalid("The date the agency learned of it cannot be in the future.");
        var note = Clean(input.Note, HistoryNoteMaxLength, "The note");
        if ((input.Kind == WarrantStatusKind.Cancelled) != (input.CancelReason is not null))
            throw Invalid("A cancellation gives its reason (entered in error or a duplicate), and only a cancellation does.");
        if (input.CancelReason is { } reason && !Enum.IsDefined(reason))
            throw Invalid("The cancellation's reason is not known.");
        if ((input.Kind == WarrantStatusKind.Superseded) != (input.SupersededByWarrantId is not null))
            throw Invalid("A superseded warrant names the later warrant, and only a superseded one does.");
        if (input.SupersededByWarrantId == Id)
            throw Invalid("A warrant cannot supersede itself.");
        if ((input.Kind == WarrantStatusKind.Cancelled || input.LearnedFrom == WarrantSource.Other) && note is null)
            throw Invalid("Add a note saying why, or from whom.");

        var lateRecall = false;
        if (!IsActive())
        {
            var service = StandingService();
            lateRecall = input.Kind == WarrantStatusKind.Recalled && service is not null
                         && input.EffectiveOn <= (localDateOf ?? DateOnly.FromDateTime)(service.ServedAtUtc)
                         && StandingLateRecall() is null;
            if (!lateRecall)
                throw new DomainException("warrant.closed", "This warrant is no longer active. Withdraw the closing entry to record another.");
        }

        var entry = new WarrantStatusEntry(Id, userId, input.Kind, input.EffectiveOn, input.LearnedOn, input.LearnedFrom,
            input.CancelReason, input.SupersededByWarrantId, note, lateRecall);
        _statusEntries.Add(entry);
        if (!lateRecall)
            WarrantStatus = StatusFor(input.Kind);
        return Recorded(WarrantHistoryKind.Status, entry.Id, userId, outcome: input.Kind.ToString(),
            qualifier: input.CancelReason?.ToString(), lateRecall: lateRecall, supersededByWarrantId: input.SupersededByWarrantId);
    }

    /// <summary>The second-party check (D17), by someone other than whoever entered or last changed what NCIC carries.</summary>
    public Guid RecordSecondPartyCheck(Guid userId, string? note)
    {
        EnsureHistoryCanChange();
        EnsureActive("A second-party check");
        if (!KeepsStateFileEntry())
            throw Invalid("This agency does not keep this warrant's state file entry, so it has no check of ours.");
        // The entry that stands in the state file: both whoever the entry names as its operator and whoever recorded it
        // here are its makers, so neither may check it (an operator named by text, or a colleague named, hides no one).
        var operative = _stateFileEntries
            .Where(e => !e.IsWithdrawn && e.Kind is WarrantStateFileEntryKind.Entered or WarrantStateFileEntryKind.Modified)
            .OrderBy(e => e.On).ThenBy(e => e.RecordedAtUtc)
            .LastOrDefault();
        // D17: the check compares the state file entry with the warrant, so it is refused to that entry's makers, and to
        // whoever last changed the facts; the person who entered the warrant here is refused only while no state file
        // entry stands (before one, they are its maker), so a two-person unit can always clear it.
        if ((operative is null && userId == EnteredByUserId) || userId == FactsLastEditedByUserId
            || (operative is not null && (operative.ByUserId == userId || operative.RecordedByUserId == userId)))
            throw new DomainException("warrant.check.self",
                "The second-party check is made by someone other than the person who entered or last changed the warrant.");
        if (StandingCheck() is not null)
            throw Invalid("The warrant is already checked.");

        var entry = new WarrantSecondPartyCheck(Id, userId, Clean(note, ShortNoteMaxLength, "The note"));
        _secondPartyChecks.Add(entry);
        return Recorded(WarrantHistoryKind.SecondPartyCheck, entry.Id, userId);
    }

    /// <summary>A validation (D18) of an active warrant this agency enters. "Still valid" restarts the cycle.</summary>
    public Guid RecordValidation(WarrantValidationInput input, Guid userId, DateOnly agencyToday)
    {
        ArgumentNullException.ThrowIfNull(input);
        EnsureHistoryCanChange();
        EnsureActive("A validation");
        if (!KeepsStateFileEntry())
            throw Invalid("This agency does not keep this warrant's state file entry, so it has no validation of ours.");
        EnsureCount(_validations);
        if (!Enum.IsDefined(input.ContactKind) || !Enum.IsDefined(input.Outcome))
            throw Invalid("Whom was contacted, and the outcome, are required.");
        if (input.ValidatedOn > agencyToday)
            throw Invalid("The validation date cannot be in the future.");
        if (input.ValidatedOn < ReceivedOn)
            throw Invalid("The validation date cannot be before the warrant was received.");

        var entry = new WarrantValidation(Id, userId, input.ValidatedOn, input.ContactKind, input.Outcome,
            Clean(input.Contact, WithWhomMaxLength, "Whom was contacted"), Clean(input.Note, HistoryNoteMaxLength, "The note"));
        _validations.Add(entry);
        RecomputeValidationBase();
        return Recorded(WarrantHistoryKind.Validation, entry.Id, userId,
            outcome: input.Outcome.ToString(), qualifier: input.ContactKind.ToString());
    }

    /// <summary>What a terminal operator did in the state file (D19), at any status. Sends nothing.</summary>
    public Guid RecordStateFileEntry(WarrantStateFileEntryInput input, Guid userId, DateOnly agencyToday)
    {
        ArgumentNullException.ThrowIfNull(input);
        EnsureHistoryCanChange();
        EnsureCount(_stateFileEntries);
        if (!Enum.IsDefined(input.Kind))
            throw Invalid("The kind of state file entry is not known.");
        if (input.On > agencyToday)
            throw Invalid("The date cannot be in the future.");
        if (input.On < ReceivedOn.AddDays(-1))
            throw Invalid("The date cannot be before the warrant was received.");
        // D32: only an agency that keeps the warrant's entry records one being made or changed; otherwise nothing would
        // ask for its check, its validation or its clear.
        if (input.Kind is WarrantStateFileEntryKind.Entered or WarrantStateFileEntryKind.Modified && !KeepsStateFileEntry())
            throw Invalid("This agency does not keep this warrant's state file entry. Record that it does before recording an entry.");
        var byText = OneActor(input.ByUserId, input.ByText, "Who made the entry");
        var number = Clean(input.Number, StateFileNumberMaxLength, "The state file number")?.ToUpperInvariant();
        if (number is not null && !number.All(char.IsAsciiLetterOrDigit))
            throw Invalid("The state file number is letters and digits.");

        var entry = new WarrantStateFileEntry(Id, userId, input.Kind, input.On, input.ByUserId, byText, number,
            Clean(input.Note, ShortNoteMaxLength, "The note"));
        _stateFileEntries.Add(entry);
        // D17: a new entry or modification is a new record in the state file, so the check of the old one no longer
        // stands, as after an edit of the facts.
        if (input.Kind is WarrantStateFileEntryKind.Entered or WarrantStateFileEntryKind.Modified)
            OnEntryFactsChanged(userId);
        RecomputeValidationBase();
        return Recorded(WarrantHistoryKind.StateFileEntry, entry.Id, userId, outcome: input.Kind.ToString());
    }

    // ---- Withdrawing ----

    /// <summary>
    /// Withdraws an entry recorded in error, with a reason. It stays visible. Withdrawing the standing service or closing
    /// entry makes the warrant active again; a second-party check is never withdrawn (a later edit supersedes it).
    /// </summary>
    public void WithdrawEntry(WarrantHistoryKind kind, Guid entryId, Guid userId, string reason)
    {
        EnsureHistoryCanChange();
        var text = Clean(reason, ReasonMaxLength, "The reason") ?? throw Invalid("A reason is required to withdraw an entry.");
        WarrantHistoryEntry entry = kind switch
        {
            WarrantHistoryKind.Confirmation => Find(_confirmations, entryId),
            WarrantHistoryKind.ServiceAttempt => Find(_serviceAttempts, entryId),
            WarrantHistoryKind.Locate => Find(_locates, entryId),
            WarrantHistoryKind.Service => Find(_services, entryId),
            WarrantHistoryKind.Status => Find(_statusEntries, entryId),
            WarrantHistoryKind.Validation => Find(_validations, entryId),
            WarrantHistoryKind.StateFileEntry => Find(_stateFileEntries, entryId),
            _ => throw Invalid("That entry cannot be withdrawn."),
        };
        entry.Withdraw(userId, text);

        // Recomputed from what stands: a withdrawn service leaves a late recall standing as the warrant's recall, and a
        // withdrawn late recall leaves the service.
        if (kind is WarrantHistoryKind.Service or WarrantHistoryKind.Status)
            WarrantStatus = StandingService() is not null ? WarrantStatus.Served
                : StandingClosing() is { } closing ? StatusFor(closing.Kind)
                : WarrantStatus.Active;
        if (kind is WarrantHistoryKind.Validation or WarrantHistoryKind.StateFileEntry)
            RecomputeValidationBase();
        AddDomainEvent(new WarrantHistoryRecordedDomainEvent(Id, kind, entryId, WarrantHistoryAction.Withdrawn, userId));
    }

    // ---- Helpers ----

    partial void HasHistoryEntries(ref bool any) =>
        any = _confirmations.Count + _serviceAttempts.Count + _locates.Count + _services.Count + _statusEntries.Count
              + _secondPartyChecks.Count + _validations.Count + _stateFileEntries.Count > 0;

    /// <summary>D17: an edit of what NCIC carries clears the check; it stays in the history as superseded.</summary>
    partial void OnEntryFactsChanged(Guid userId)
    {
        foreach (var check in _secondPartyChecks.Where(c => c.SupersededAtUtc is null))
            check.Supersede();
    }

    /// <summary>Sets the base date the next validation counts from (D18). Called on every change that moves it.</summary>
    internal void RecomputeValidationBase()
    {
        var lastValid = _validations
            .Where(v => !v.IsWithdrawn && v.Outcome == WarrantValidationOutcome.StillValid)
            .OrderBy(v => v.ValidatedOn).ThenBy(v => v.RecordedAtUtc)
            .LastOrDefault();
        // N1, D18: the first validation counts from the entry in the state file; a modification does not restart it.
        var entered = _stateFileEntries
            .Where(e => !e.IsWithdrawn && e.Kind == WarrantStateFileEntryKind.Entered)
            .OrderBy(e => e.On).ThenBy(e => e.RecordedAtUtc)
            .LastOrDefault();

        // A re-entry (D19: a new Entered after a cancel or purge) is a new record in the file, so its first validation
        // is due again from it, even after an earlier "still valid".
        if (lastValid is not null && (entered is null || entered.On <= lastValid.ValidatedOn))
        {
            ValidationBaseOn = lastValid.ValidatedOn;
            ValidationBaseIsValidation = true;
            return;
        }

        ValidationBaseOn = entered?.On ?? ReceivedOn;
        ValidationBaseIsValidation = false;
    }

    private static WarrantStatus StatusFor(WarrantStatusKind kind) => kind switch
    {
        WarrantStatusKind.Recalled => WarrantStatus.Recalled,
        WarrantStatusKind.Quashed => WarrantStatus.Quashed,
        WarrantStatusKind.Expired => WarrantStatus.Expired,
        WarrantStatusKind.ReturnedUnserved => WarrantStatus.ReturnedUnserved,
        WarrantStatusKind.Superseded => WarrantStatus.Superseded,
        _ => WarrantStatus.Cancelled,
    };

    /// <summary>The event for a new entry: its coded facts, and its ids of other records only while the warrant is not sealed.</summary>
    private Guid Recorded(WarrantHistoryKind kind, Guid entryId, Guid userId, string? outcome = null, string? qualifier = null,
        bool lateRecall = false, Guid? arrestId = null, Guid? supersededByWarrantId = null, Guid? attemptResultId = null)
    {
        AddDomainEvent(new WarrantHistoryRecordedDomainEvent(Id, kind, entryId, WarrantHistoryAction.Recorded, userId,
            outcome, qualifier, lateRecall,
            ArrestId: IsSealed ? null : arrestId,
            SupersededByWarrantId: IsSealed ? null : supersededByWarrantId,
            AttemptResultId: attemptResultId));
        return entryId;
    }

    private void EnsureHistoryCanChange()
    {
        if (IsDeleted)
            throw new DomainException("record.deleted", "A deleted warrant cannot be changed.");
    }

    private void EnsureActive(string what)
    {
        if (!IsActive())
            throw new DomainException("warrant.closed", $"{what} can be recorded only while the warrant is active.");
    }

    private static void EnsureCount<T>(List<T> entries)
    {
        if (entries.Count >= MaxEntriesPerKind)
            throw Invalid($"A warrant holds at most {MaxEntriesPerKind} entries of each kind.");
    }

    private static void EnsureNotFuture(DateTime atUtc, DateTime nowUtc, string what)
    {
        if (atUtc.Kind != DateTimeKind.Utc && atUtc.Kind != DateTimeKind.Unspecified)
            throw Invalid($"{what}'s time must be a UTC instant.");
        if (atUtc > nowUtc + ClockTolerance)
            throw Invalid($"{what} cannot be in the future.");
    }

    private void EnsureNotBeforeIssue(DateTime atUtc, string what)
    {
        // The issue date is the court's calendar date; a day either way covers any time zone.
        if (DateOnly.FromDateTime(atUtc) < IssuedOn.AddDays(-1))
            throw Invalid($"{what} cannot be before the warrant was issued.");
    }

    private static string? OneActor(Guid? userId, string? text, string what)
    {
        var cleaned = Clean(text, ByTextMaxLength, what);
        if ((userId is null) == (cleaned is null) || userId == Guid.Empty)
            throw Invalid($"{what}: a user of the agency or a name written out, one of them.");
        return cleaned;
    }

    private static T Find<T>(List<T> entries, Guid id) where T : WarrantHistoryEntry =>
        entries.FirstOrDefault(e => e.Id == id) ?? throw new DomainException(EntryNotFoundCode, "That entry is not on this warrant.");

    /// <summary>The refusal of a history entry id that is not on the warrant, as that kind (the API answers it as a 404).</summary>
    public const string EntryNotFoundCode = "warrant.entry.not-found";
}

/// <summary>An entry of a warrant's history: who recorded it and when, and its withdrawal, if any.</summary>
public abstract class WarrantHistoryEntry
{
    public Guid Id { get; protected set; }
    public Guid WarrantId { get; protected set; }
    public Guid RecordedByUserId { get; protected set; }
    public DateTime RecordedAtUtc { get; protected set; }
    public Guid? WithdrawnByUserId { get; protected set; }
    public DateTime? WithdrawnAtUtc { get; protected set; }
    public string? WithdrawReason { get; protected set; }

    public bool IsWithdrawn => WithdrawnAtUtc is not null;

    protected void Stamp(Guid warrantId, Guid userId)
    {
        Id = Guid.NewGuid();
        WarrantId = warrantId;
        RecordedByUserId = userId;
        RecordedAtUtc = DateTime.UtcNow;
    }

    internal void Withdraw(Guid userId, string reason)
    {
        if (IsWithdrawn)
            throw Warrant.Invalid("That entry is already withdrawn.");
        WithdrawnByUserId = userId;
        WithdrawnAtUtc = DateTime.UtcNow;
        WithdrawReason = reason;
    }
}

public sealed class WarrantConfirmation : WarrantHistoryEntry
{
    public DateTime ConfirmedAtUtc { get; private set; }
    public WarrantConfirmedWith With { get; private set; }
    public WarrantConfirmationOutcome Outcome { get; private set; }
    public string? WithWhom { get; private set; }
    public string? Note { get; private set; }

    private WarrantConfirmation() { } // EF

    internal WarrantConfirmation(Guid warrantId, Guid userId, DateTime atUtc, WarrantConfirmedWith with, WarrantConfirmationOutcome outcome,
        string? withWhom, string? note)
    {
        Stamp(warrantId, userId);
        ConfirmedAtUtc = DateTime.SpecifyKind(atUtc, DateTimeKind.Utc);
        With = with;
        Outcome = outcome;
        WithWhom = withWhom;
        Note = note;
    }
}

public sealed class WarrantServiceAttempt : WarrantHistoryEntry
{
    public DateTime AttemptedAtUtc { get; private set; }
    public Guid ResultId { get; private set; }
    public Guid? ByUserId { get; private set; }
    public string? ByText { get; private set; }
    public string? AddressTried { get; private set; }
    public Guid? LocationId { get; private set; }
    public string? Note { get; private set; }

    private WarrantServiceAttempt() { } // EF

    internal WarrantServiceAttempt(Guid warrantId, Guid userId, DateTime atUtc, Guid resultId, Guid? byUserId, string? byText,
        string? addressTried, Guid? locationId, string? note)
    {
        Stamp(warrantId, userId);
        AttemptedAtUtc = DateTime.SpecifyKind(atUtc, DateTimeKind.Utc);
        ResultId = resultId;
        ByUserId = byUserId;
        ByText = byText;
        AddressTried = addressTried;
        LocationId = locationId;
        Note = note;
    }
}

public sealed class WarrantLocate : WarrantHistoryEntry
{
    public string HoldingAgency { get; private set; } = string.Empty;
    public DateOnly HeldSince { get; private set; }
    public string? HoldingReference { get; private set; }
    public string? Pickup { get; private set; }

    private WarrantLocate() { } // EF

    internal WarrantLocate(Guid warrantId, Guid userId, string holdingAgency, DateOnly heldSince, string? holdingReference, string? pickup)
    {
        Stamp(warrantId, userId);
        HoldingAgency = holdingAgency;
        HeldSince = heldSince;
        HoldingReference = holdingReference;
        Pickup = pickup;
    }
}

public sealed class WarrantService : WarrantHistoryEntry
{
    public WarrantServiceMethod Method { get; private set; }
    public DateTime ServedAtUtc { get; private set; }
    public Guid? ArrestId { get; private set; }
    public Guid? ByUserId { get; private set; }
    public string? ByText { get; private set; }
    public string? Place { get; private set; }
    public Guid? ConfirmationId { get; private set; }
    public string? Note { get; private set; }

    private WarrantService() { } // EF

    internal WarrantService(Guid warrantId, Guid userId, WarrantServiceMethod method, DateTime atUtc, Guid? arrestId, Guid? byUserId,
        string? byText, string? place, Guid? confirmationId, string? note)
    {
        Stamp(warrantId, userId);
        Method = method;
        ServedAtUtc = DateTime.SpecifyKind(atUtc, DateTimeKind.Utc);
        ArrestId = arrestId;
        ByUserId = byUserId;
        ByText = byText;
        Place = place;
        ConfirmationId = confirmationId;
        Note = note;
    }
}

public sealed class WarrantStatusEntry : WarrantHistoryEntry
{
    public WarrantStatusKind Kind { get; private set; }
    public DateOnly EffectiveOn { get; private set; }
    public DateOnly LearnedOn { get; private set; }
    public WarrantSource LearnedFrom { get; private set; }
    public WarrantCancelReason? CancelReason { get; private set; }
    public Guid? SupersededByWarrantId { get; private set; }
    public string? Note { get; private set; }

    /// <summary>A recall effective on or before the standing service (D5): it changes no status and flags the arrest.</summary>
    public bool IsLateRecall { get; private set; }

    private WarrantStatusEntry() { } // EF

    internal WarrantStatusEntry(Guid warrantId, Guid userId, WarrantStatusKind kind, DateOnly effectiveOn, DateOnly learnedOn,
        WarrantSource learnedFrom, WarrantCancelReason? cancelReason, Guid? supersededBy, string? note, bool lateRecall)
    {
        Stamp(warrantId, userId);
        Kind = kind;
        EffectiveOn = effectiveOn;
        LearnedOn = learnedOn;
        LearnedFrom = learnedFrom;
        CancelReason = cancelReason;
        SupersededByWarrantId = supersededBy;
        Note = note;
        IsLateRecall = lateRecall;
    }
}

public sealed class WarrantSecondPartyCheck : WarrantHistoryEntry
{
    public string? Note { get; private set; }

    /// <summary>When a later edit of the facts cleared the check (D17).</summary>
    public DateTime? SupersededAtUtc { get; private set; }

    private WarrantSecondPartyCheck() { } // EF

    internal WarrantSecondPartyCheck(Guid warrantId, Guid userId, string? note)
    {
        Stamp(warrantId, userId);
        Note = note;
    }

    internal void Supersede() => SupersededAtUtc = DateTime.UtcNow;
}

public sealed class WarrantValidation : WarrantHistoryEntry
{
    public DateOnly ValidatedOn { get; private set; }
    public WarrantValidationContact ContactKind { get; private set; }
    public WarrantValidationOutcome Outcome { get; private set; }
    public string? Contact { get; private set; }
    public string? Note { get; private set; }

    private WarrantValidation() { } // EF

    internal WarrantValidation(Guid warrantId, Guid userId, DateOnly validatedOn, WarrantValidationContact contactKind,
        WarrantValidationOutcome outcome, string? contact, string? note)
    {
        Stamp(warrantId, userId);
        ValidatedOn = validatedOn;
        ContactKind = contactKind;
        Outcome = outcome;
        Contact = contact;
        Note = note;
    }
}

/// <summary>A relink of the warrant's subject to another person (D27): never withdrawn; a further relink corrects it.</summary>
public sealed class WarrantSubjectRelink : WarrantHistoryEntry
{
    public Guid FromNameId { get; private set; }
    public Guid ToNameId { get; private set; }
    public string Reason { get; private set; } = string.Empty;

    private WarrantSubjectRelink() { } // EF

    internal WarrantSubjectRelink(Guid warrantId, Guid userId, Guid fromNameId, Guid toNameId, string reason)
    {
        Stamp(warrantId, userId);
        FromNameId = fromNameId;
        ToNameId = toNameId;
        Reason = reason;
    }
}

public sealed class WarrantStateFileEntry : WarrantHistoryEntry
{
    public WarrantStateFileEntryKind Kind { get; private set; }
    public DateOnly On { get; private set; }
    public Guid? ByUserId { get; private set; }
    public string? ByText { get; private set; }

    /// <summary>The NIC or state file number returned (an identifier of the court document's entry, not of a person).</summary>
    public string? Number { get; private set; }
    public string? Note { get; private set; }

    private WarrantStateFileEntry() { } // EF

    internal WarrantStateFileEntry(Guid warrantId, Guid userId, WarrantStateFileEntryKind kind, DateOnly on, Guid? byUserId,
        string? byText, string? number, string? note)
    {
        Stamp(warrantId, userId);
        Kind = kind;
        On = on;
        ByUserId = byUserId;
        ByText = byText;
        Number = number;
        Note = note;
    }
}
