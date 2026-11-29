using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.Warrants;
using Xunit;

namespace Modules.Records.Domain.Tests.Warrants;

/// <summary>A warrant's history (roadmap 1.16, PR 3): service, closings, late recalls, the check, validation and the state file.</summary>
public sealed class WarrantHistoryTests
{
    private static readonly Guid Clerk = Guid.NewGuid();
    private static readonly Guid Officer = Guid.NewGuid();
    private static readonly Guid Checker = Guid.NewGuid();
    private static readonly DateOnly Today = new(2026, 11, 27);
    private static readonly DateTime NowUtc = new(2026, 11, 27, 18, 0, 0, DateTimeKind.Utc);

    private static Warrant Create(WarrantStateFileOwner owner = WarrantStateFileOwner.ThisAgency) =>
        new WarrantFactory().Create(Guid.NewGuid(), Guid.NewGuid(), new WarrantDetails
        {
            TypeId = Guid.NewGuid(),
            WarrantNumber = "W-1",
            IssuingCourtName = "County Court",
            IssuedOn = Today.AddDays(-30),
            ReceivedOn = Today.AddDays(-29),
            SubjectNameId = Guid.NewGuid(),
            SubjectNameAsOnWarrant = "SAMPLE, JO",
            Level = WarrantLevel.Felony,
            Charges = [new(null, "Theft")],
            Extradition = ExtraditionLimit.Full,
            StateFileOwner = owner,
            OwnerAgencyName = owner == WarrantStateFileOwner.OtherAgency ? "Dallas County Sheriff" : null,
            NotEnteredReason = owner == WarrantStateFileOwner.NotEntered ? "Local only" : null,
        }, Today, Clerk);

    private static WarrantServiceInput Served(Guid? arrestId = null) =>
        arrestId is { } id
            ? new(WarrantServiceMethod.Arrested, NowUtc.AddHours(-2), ArrestId: id, ByUserId: Officer)
            : new(WarrantServiceMethod.ServedInCustody, NowUtc.AddHours(-2), ByText: "County jail");

    [Fact]
    public void Service_closes_the_warrant_and_its_withdrawal_reopens_it()
    {
        var warrant = Create();
        var service = warrant.RecordService(Served(Guid.NewGuid()), Officer, NowUtc);
        Assert.Equal(WarrantStatus.Served, warrant.WarrantStatus);
        Assert.Throws<DomainException>(() => warrant.RecordService(Served(), Officer, NowUtc));
        Assert.Throws<DomainException>(() => warrant.RecordServiceAttempt(new(NowUtc, Guid.NewGuid(), Officer), Officer, NowUtc));

        warrant.WithdrawEntry(WarrantHistoryKind.Service, service, Clerk, "Wrong warrant");
        Assert.Equal(WarrantStatus.Active, warrant.WarrantStatus);
        Assert.True(warrant.Services.Single().IsWithdrawn);
    }

    [Fact]
    public void Service_by_arrest_names_the_arrest_and_other_methods_do_not()
    {
        var warrant = Create();
        Assert.Throws<DomainException>(() => warrant.RecordService(new(WarrantServiceMethod.Arrested, NowUtc, ByUserId: Officer), Officer, NowUtc));
        Assert.Throws<DomainException>(() => warrant.RecordService(new(WarrantServiceMethod.Surrendered, NowUtc, Guid.NewGuid(), Officer), Officer, NowUtc));
        Assert.Throws<DomainException>(() => warrant.RecordService(new(WarrantServiceMethod.Other, NowUtc, ByUserId: Officer), Officer, NowUtc));
        Assert.Throws<DomainException>(() => warrant.RecordService(new(WarrantServiceMethod.Surrendered, NowUtc), Officer, NowUtc));
        Assert.Throws<DomainException>(() => warrant.RecordService(new(WarrantServiceMethod.Surrendered, NowUtc.AddHours(2), ByUserId: Officer), Officer, NowUtc));
    }

    [Theory]
    [InlineData(WarrantStatusKind.Recalled, WarrantStatus.Recalled)]
    [InlineData(WarrantStatusKind.Quashed, WarrantStatus.Quashed)]
    [InlineData(WarrantStatusKind.Expired, WarrantStatus.Expired)]
    [InlineData(WarrantStatusKind.ReturnedUnserved, WarrantStatus.ReturnedUnserved)]
    public void A_closing_entry_sets_its_status_and_only_one_stands(WarrantStatusKind kind, WarrantStatus status)
    {
        var warrant = Create();
        var id = warrant.RecordStatus(new(kind, Today, Today, WarrantSource.Clerk), Clerk, Today);
        Assert.Equal(status, warrant.WarrantStatus);
        Assert.Throws<DomainException>(() => warrant.RecordStatus(new(WarrantStatusKind.Quashed, Today, Today, WarrantSource.Clerk), Clerk, Today));

        warrant.WithdrawEntry(WarrantHistoryKind.Status, id, Clerk, "Recorded on the wrong warrant");
        Assert.Equal(WarrantStatus.Active, warrant.WarrantStatus);
    }

    [Fact]
    public void Cancelled_needs_its_reason_and_superseded_its_later_warrant()
    {
        var warrant = Create();
        Assert.Throws<DomainException>(() => warrant.RecordStatus(new(WarrantStatusKind.Cancelled, Today, Today, WarrantSource.Other, Note: "x"), Clerk, Today));
        Assert.Throws<DomainException>(() => warrant.RecordStatus(new(WarrantStatusKind.Cancelled, Today, Today, WarrantSource.Clerk, WarrantCancelReason.Duplicate), Clerk, Today));
        Assert.Throws<DomainException>(() => warrant.RecordStatus(new(WarrantStatusKind.Superseded, Today, Today, WarrantSource.Clerk), Clerk, Today));
        Assert.Throws<DomainException>(() => warrant.RecordStatus(new(WarrantStatusKind.Superseded, Today, Today, WarrantSource.Clerk, SupersededByWarrantId: warrant.Id), Clerk, Today));

        warrant.RecordStatus(new(WarrantStatusKind.Cancelled, Today, Today, WarrantSource.Clerk, WarrantCancelReason.Duplicate, Note: "Same as 60012"), Clerk, Today);
        Assert.Equal(WarrantStatus.Cancelled, warrant.WarrantStatus);
    }

    [Fact]
    public void A_recall_dated_before_service_is_recorded_as_a_late_recall_without_changing_the_status()
    {
        var warrant = Create();
        warrant.RecordService(Served(), Officer, NowUtc);

        // A recall dated after the service is not a late recall: the warrant was served while still valid.
        Assert.Throws<DomainException>(() => warrant.RecordStatus(new(WarrantStatusKind.Recalled, Today.AddDays(1), Today, WarrantSource.Clerk), Clerk, Today));

        warrant.RecordStatus(new(WarrantStatusKind.Recalled, Today.AddDays(-2), Today, WarrantSource.Clerk), Clerk, Today);
        Assert.Equal(WarrantStatus.Served, warrant.WarrantStatus);
        Assert.NotNull(warrant.StandingLateRecall());
        Assert.Null(warrant.StandingClosing());
    }

    [Fact]
    public void A_late_recall_becomes_the_recall_when_the_service_is_withdrawn()
    {
        var warrant = Create();
        var service = warrant.RecordService(Served(), Officer, NowUtc);
        var recall = warrant.RecordStatus(new(WarrantStatusKind.Recalled, Today.AddDays(-2), Today, WarrantSource.Clerk), Clerk, Today);

        // Served on the wrong warrant: the court's recall is what stands, so the warrant is recalled, not active.
        warrant.WithdrawEntry(WarrantHistoryKind.Service, service, Clerk, "Served on the wrong warrant");
        Assert.Equal(WarrantStatus.Recalled, warrant.WarrantStatus);
        Assert.Null(warrant.StandingLateRecall());
        Assert.Equal(recall, warrant.StandingClosing()!.Id);
        Assert.False(warrant.IsActive());

        // The recall withdrawn as well, the warrant is active again.
        warrant.WithdrawEntry(WarrantHistoryKind.Status, recall, Clerk, "Recorded on the wrong warrant");
        Assert.Equal(WarrantStatus.Active, warrant.WarrantStatus);
    }

    [Fact]
    public void A_recall_effective_the_day_after_an_evening_service_is_not_a_late_recall()
    {
        // Served at 22:00 in Central time on the 26th, which is 04:00 UTC on the 27th.
        var warrant = Create();
        warrant.RecordService(new(WarrantServiceMethod.ServedInCustody, new DateTime(2026, 11, 27, 4, 0, 0, DateTimeKind.Utc), ByText: "County jail"),
            Officer, NowUtc);
        var central = TimeZoneInfo.FindSystemTimeZoneById("America/Chicago");
        DateOnly LocalDate(DateTime utc) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(utc, central));

        // The court recalled it on the 27th, after the service: not a late recall, and the warrant is closed already.
        var refused = Assert.Throws<DomainException>(() =>
            warrant.RecordStatus(new(WarrantStatusKind.Recalled, Today, Today, WarrantSource.Clerk), Clerk, Today, LocalDate));
        Assert.Equal("warrant.closed", refused.Code);

        // Effective on the 26th, the day of service: a late recall.
        warrant.RecordStatus(new(WarrantStatusKind.Recalled, Today.AddDays(-1), Today, WarrantSource.Clerk), Clerk, Today, LocalDate);
        Assert.NotNull(warrant.StandingLateRecall());
    }

    [Fact]
    public void The_second_party_check_is_by_someone_else_and_an_edit_of_the_facts_clears_it()
    {
        var warrant = Create();
        Assert.True(warrant.CheckPending());
        Assert.Throws<DomainException>(() => warrant.RecordSecondPartyCheck(Clerk, null));

        // Not the operator who keyed the state file entry either.
        warrant.RecordStateFileEntry(new(WarrantStateFileEntryKind.Entered, Today, ByUserId: Officer), Clerk, Today);
        Assert.Throws<DomainException>(() => warrant.RecordSecondPartyCheck(Officer, null));

        warrant.RecordSecondPartyCheck(Checker, "Matches the paper warrant");
        Assert.False(warrant.CheckPending());

        var edit = new WarrantDetails
        {
            TypeId = warrant.TypeId, WarrantNumber = "W-1A", IssuingCourtName = warrant.IssuingCourtName, IssuedOn = warrant.IssuedOn,
            ReceivedOn = warrant.ReceivedOn, SubjectNameId = warrant.SubjectNameId, SubjectNameAsOnWarrant = warrant.SubjectNameAsOnWarrant,
            Level = warrant.Level, Charges = [new(null, "Theft")], Extradition = warrant.Extradition,
        };
        warrant.Update(edit, new TestContext(Checker), Today);
        Assert.True(warrant.CheckPending());
        Assert.NotNull(warrant.SecondPartyChecks.Single().SupersededAtUtc);
        // The editor cannot check their own edit.
        Assert.Throws<DomainException>(() => warrant.RecordSecondPartyCheck(Checker, null));
    }

    [Fact]
    public void Whoever_recorded_the_state_file_entry_cannot_check_it_even_naming_someone_else_as_operator()
    {
        var warrant = Create();
        var recorder = Guid.NewGuid();

        // The recorder names the operator by text, or names a colleague: either way the entry is theirs.
        warrant.RecordStateFileEntry(new(WarrantStateFileEntryKind.Entered, Today, ByText: "TCIC operator"), recorder, Today);
        Assert.Throws<DomainException>(() => warrant.RecordSecondPartyCheck(recorder, null));

        warrant.RecordStateFileEntry(new(WarrantStateFileEntryKind.Modified, Today, ByUserId: Officer), recorder, Today);
        Assert.Throws<DomainException>(() => warrant.RecordSecondPartyCheck(recorder, null));
        Assert.Throws<DomainException>(() => warrant.RecordSecondPartyCheck(Officer, null));

        warrant.RecordSecondPartyCheck(Checker, null);
        Assert.False(warrant.CheckPending());
    }

    [Fact]
    public void A_new_state_file_entry_supersedes_the_standing_check()
    {
        var warrant = Create();
        warrant.RecordStateFileEntry(new(WarrantStateFileEntryKind.Entered, Today, ByUserId: Officer), Officer, Today);
        warrant.RecordSecondPartyCheck(Checker, null);
        Assert.False(warrant.CheckPending());

        // Cancelled and entered again by the person who checked the first entry: that check no longer stands, and the
        // re-entry is theirs, so another person checks it.
        warrant.RecordStateFileEntry(new(WarrantStateFileEntryKind.Cancelled, Today, ByUserId: Checker), Checker, Today);
        Assert.False(warrant.CheckPending());
        warrant.RecordStateFileEntry(new(WarrantStateFileEntryKind.Entered, Today, ByUserId: Checker), Checker, Today);
        Assert.True(warrant.CheckPending());
        Assert.NotNull(warrant.SecondPartyChecks.Single().SupersededAtUtc);
        Assert.Throws<DomainException>(() => warrant.RecordSecondPartyCheck(Checker, null));

        warrant.RecordSecondPartyCheck(Officer, null);
        Assert.False(warrant.CheckPending());
    }

    [Fact]
    public void Only_this_agencys_own_state_file_entry_is_left_to_clear_when_closed()
    {
        // Another agency keeps the record (D32): this agency records no entry of it, and has nothing to clear.
        var theirs = Create(WarrantStateFileOwner.OtherAgency);
        Assert.Throws<DomainException>(() =>
            theirs.RecordStateFileEntry(new(WarrantStateFileEntryKind.Entered, Today, ByText: "Their operator"), Clerk, Today));
        theirs.RecordStatus(new(WarrantStatusKind.Recalled, Today, Today, WarrantSource.Clerk), Clerk, Today);
        Assert.False(theirs.StateClearPending());

        var ours = Create();
        ours.RecordStateFileEntry(new(WarrantStateFileEntryKind.Entered, Today, ByText: "TCIC"), Clerk, Today);
        ours.RecordStatus(new(WarrantStatusKind.Recalled, Today, Today, WarrantSource.Clerk), Clerk, Today);
        Assert.True(ours.StateClearPending());
    }

    [Fact]
    public void A_re_entry_in_the_state_file_restarts_the_first_validation()
    {
        var warrant = Create();
        warrant.RecordStateFileEntry(new(WarrantStateFileEntryKind.Entered, Today.AddDays(-20), ByText: "TCIC"), Clerk, Today);
        warrant.RecordValidation(new(Today.AddDays(-10), WarrantValidationContact.Court, WarrantValidationOutcome.StillValid), Clerk, Today);
        Assert.Equal(Today.AddDays(-10).AddMonths(12), warrant.ValidationDueOn(90, 12));

        // Purged and entered again: a new record in the file, whose first validation is due from the new entry (N1).
        warrant.RecordStateFileEntry(new(WarrantStateFileEntryKind.Purged, Today.AddDays(-2), ByText: "TCIC"), Clerk, Today);
        warrant.RecordStateFileEntry(new(WarrantStateFileEntryKind.Entered, Today, ByText: "TCIC"), Clerk, Today);
        Assert.Equal(Today.AddDays(90), warrant.ValidationDueOn(90, 12));

        // A later "still valid" counts again.
        warrant.RecordValidation(new(Today, WarrantValidationContact.Court, WarrantValidationOutcome.StillValid), Clerk, Today);
        Assert.Equal(Today.AddMonths(12), warrant.ValidationDueOn(90, 12));
    }

    [Fact]
    public void The_person_who_entered_the_warrant_may_check_an_entry_someone_else_made()
    {
        var warrant = Create();
        // Before any state file entry the creator is its maker, so may not check it (D17).
        Assert.Throws<DomainException>(() => warrant.RecordSecondPartyCheck(Clerk, null));

        warrant.RecordStateFileEntry(new(WarrantStateFileEntryKind.Entered, Today, ByUserId: Officer), Officer, Today);
        warrant.RecordSecondPartyCheck(Clerk, "Checked against the paper warrant");
        Assert.False(warrant.CheckPending());
    }

    [Fact]
    public void An_entry_recorded_in_the_state_file_keeps_the_warrant_this_agencys()
    {
        var warrant = Create();
        warrant.RecordStateFileEntry(new(WarrantStateFileEntryKind.Entered, Today, ByText: "TCIC"), Clerk, Today);
        var handOver = new WarrantDetails
        {
            TypeId = warrant.TypeId, WarrantNumber = warrant.WarrantNumber, IssuingCourtName = warrant.IssuingCourtName, IssuedOn = warrant.IssuedOn,
            ReceivedOn = warrant.ReceivedOn, SubjectNameId = warrant.SubjectNameId, SubjectNameAsOnWarrant = warrant.SubjectNameAsOnWarrant,
            Level = warrant.Level, Charges = [new(null, "Theft")], Extradition = warrant.Extradition,
            StateFileOwner = WarrantStateFileOwner.NotEntered, NotEnteredReason = "Local only",
        };
        Assert.Throws<DomainException>(() => warrant.Update(handOver, new TestContext(Clerk), Today));

        // Once recorded cancelled there, it can be handed over.
        warrant.RecordStateFileEntry(new(WarrantStateFileEntryKind.Cancelled, Today, ByText: "TCIC"), Clerk, Today);
        warrant.Update(handOver, new TestContext(Clerk), Today);
        Assert.False(warrant.KeepsStateFileEntry());
    }

    [Fact]
    public void Another_agencys_warrant_has_no_check_or_validation_of_ours()
    {
        var warrant = Create(WarrantStateFileOwner.OtherAgency);
        Assert.False(warrant.CheckPending());
        Assert.Null(warrant.ValidationDueOn(90, 12));
        Assert.Throws<DomainException>(() => warrant.RecordSecondPartyCheck(Checker, null));
        Assert.Throws<DomainException>(() => warrant.RecordValidation(new(Today, WarrantValidationContact.Court, WarrantValidationOutcome.StillValid), Clerk, Today));
    }

    [Fact]
    public void Validation_counts_from_the_state_file_entry_then_from_the_last_validation()
    {
        var warrant = Create();
        Assert.Equal(warrant.ReceivedOn.AddDays(90), warrant.ValidationDueOn(90, 12));

        warrant.RecordStateFileEntry(new(WarrantStateFileEntryKind.Entered, Today.AddDays(-20), ByText: "Dispatch"), Clerk, Today);
        Assert.Equal(Today.AddDays(70), warrant.ValidationDueOn(90, 12));

        // A modification does not restart the first validation's clock (N1).
        warrant.RecordStateFileEntry(new(WarrantStateFileEntryKind.Modified, Today.AddDays(-5), ByText: "Dispatch"), Clerk, Today);
        Assert.Equal(Today.AddDays(70), warrant.ValidationDueOn(90, 12));

        warrant.RecordValidation(new(Today, WarrantValidationContact.Clerk, WarrantValidationOutcome.StillValid), Clerk, Today);
        Assert.Equal(Today.AddMonths(12), warrant.ValidationDueOn(90, 12));

        // "No longer valid" does not restart the cycle; it flags the warrant until a closing entry is recorded.
        warrant.RecordValidation(new(Today, WarrantValidationContact.Court, WarrantValidationOutcome.NoLongerValid), Clerk, Today);
        Assert.True(warrant.FoundNoLongerValid());
        Assert.Equal(Today.AddMonths(12), warrant.ValidationDueOn(90, 12));
    }

    [Theory]
    [InlineData("2027-02-28", 1)]  // due 2027-03-28 is after the cutoff
    [InlineData("2027-03-31", 1)]
    [InlineData("2026-12-31", 2)]
    [InlineData("2028-02-29", 12)]
    public void The_validation_cutoff_in_sql_agrees_with_the_due_date(string cutoffText, int months)
    {
        var cutoff = DateOnly.Parse(cutoffText);
        var latest = WarrantValidationDue.LatestValidationBase(cutoff, months);
        Assert.True(latest.AddMonths(months) <= cutoff);
        Assert.True(latest.AddDays(1).AddMonths(months) > cutoff);
        for (var day = latest.AddDays(-40); day <= latest.AddDays(40); day = day.AddDays(1))
            Assert.Equal(day.AddMonths(months) <= cutoff, day <= latest);
    }

    [Fact]
    public void A_closed_warrant_recorded_in_the_state_file_asks_for_the_clear_until_it_is_recorded()
    {
        var warrant = Create();
        warrant.RecordStateFileEntry(new(WarrantStateFileEntryKind.Entered, Today.AddDays(-5), ByText: "Dispatch", Number: "w12345"), Clerk, Today);
        Assert.Equal("W12345", warrant.StateFileEntries.Single().Number);
        Assert.False(warrant.StateClearPending());

        warrant.RecordService(Served(), Officer, NowUtc);
        Assert.True(warrant.StateClearPending());

        warrant.RecordStateFileEntry(new(WarrantStateFileEntryKind.Cleared, Today, ByText: "Dispatch"), Clerk, Today);
        Assert.False(warrant.StateClearPending());
    }

    [Fact]
    public void A_locate_keeps_the_warrant_active_until_pickup()
    {
        var warrant = Create();
        warrant.RecordLocate(new("Denton County Sheriff", Today), Officer, Today);
        Assert.True(warrant.IsActive());
        Assert.NotNull(warrant.StandingLocate());
        Assert.Throws<DomainException>(() => warrant.RecordLocate(new("Another", Today), Officer, Today));

        warrant.RecordService(Served(), Officer, NowUtc);
        Assert.Null(warrant.StandingLocate());
    }

    [Fact]
    public void A_not_confirmed_confirmation_flags_the_warrant_until_a_later_one_confirms_it()
    {
        var warrant = Create();
        warrant.RecordConfirmation(new(NowUtc.AddHours(-3), WarrantConfirmedWith.Clerk, WarrantConfirmationOutcome.NotConfirmed), Officer, NowUtc);
        Assert.True(warrant.NotConfirmed());
        // A later call that got no answer neither confirms it nor clears the warning (D31).
        warrant.RecordConfirmation(new(NowUtc.AddHours(-2), WarrantConfirmedWith.Court, WarrantConfirmationOutcome.NoAnswer), Officer, NowUtc);
        Assert.True(warrant.NotConfirmed());
        warrant.RecordConfirmation(new(NowUtc.AddHours(-1), WarrantConfirmedWith.Court, WarrantConfirmationOutcome.Confirmed), Officer, NowUtc);
        Assert.False(warrant.NotConfirmed());
    }

    [Fact]
    public void Anything_recorded_stops_the_delete_and_every_entry_raises_one_event_with_no_text()
    {
        var warrant = Create();
        warrant.ClearDomainEvents();
        warrant.RecordServiceAttempt(new(NowUtc.AddHours(-1), Guid.NewGuid(), Officer, AddressTried: "100 Elm St", Note: "Neighbour says moved"), Officer, NowUtc);

        var recorded = Assert.IsType<WarrantHistoryRecordedDomainEvent>(Assert.Single(warrant.DomainEvents));
        Assert.Equal(WarrantHistoryKind.ServiceAttempt, recorded.Kind);
        Assert.DoesNotContain("Elm", System.Text.Json.JsonSerializer.Serialize(recorded));
        Assert.Throws<DomainException>(() => warrant.SoftDelete(Clerk, "Entered in error"));
    }

    private sealed class TestContext(Guid userId) : IModificationContext
    {
        public Guid UserId { get; } = userId;
        public bool CanOverrideLocks => false;
        public bool CanModifyClosedRecords => false;
        public bool IsSystem => false;
    }
}
