using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.History;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Domain.Tests.Entities;

/// <summary>An agency's hazard note on a place (roadmap 1.12, D17).</summary>
public sealed class PremiseNoteTests
{
    private static readonly Guid Location = Guid.NewGuid();
    private static readonly Guid Writer = Guid.NewGuid();
    private static readonly Guid Reviewer = Guid.NewGuid();
    private static readonly DateOnly ReviewOn = new(2027, 12, 25);
    private static readonly SourceReport Incident = new(InvolvementOwnerTypes.Incident, Guid.NewGuid());

    private static PremiseNote Note(string category = "Dog", string? remarks = "Large dog in the yard", string source = PremiseNoteSources.Officer, SourceReport? report = null) =>
        new(Guid.NewGuid(), Guid.NewGuid(), Location, category, remarks, source, report, ReviewOn, Writer);

    private static string CodeOf(Action act) => Assert.ThrowsAny<DomainException>(act).Code;

    [Fact]
    public void A_note_says_what_where_it_was_learned_and_when_to_look_again()
    {
        var note = Note(" Dog ", "  Large dog in the yard ", "report", Incident);

        Assert.Equal(("Dog", "Large dog in the yard", PremiseNoteSources.Report, Incident, ReviewOn, Writer),
            (note.CategoryCode, note.Remarks, note.SourceType, note.Source, note.ReviewOn, note.WrittenByUserId));
        Assert.Equal((null, false), (note.ReviewedAtUtc, note.IsRemoved));
        Assert.NotEqual(Guid.Empty, note.ContentVersion);
        var written = Assert.IsType<PremiseNoteWrittenDomainEvent>(Assert.Single(note.DomainEvents));
        Assert.Equal((note.Id, Location, "Dog", ReviewOn, Writer), (written.NoteId, written.LocationId, written.CategoryCode, written.ReviewOn, written.UserId));
        // The report is known to the note alone: an event that named it would outlive it.
        Assert.DoesNotContain(written.GetType().GetProperties(), p => p.Name.Contains("Owner", StringComparison.Ordinal));
    }

    [Fact]
    public void What_a_note_needs()
    {
        Assert.Equal("premise-note.category", CodeOf(() => Note(category: " ")));
        Assert.Equal("premise-note.category", CodeOf(() => Note(category: new string('x', PremiseNote.CategoryCodeMaxLength + 1))));
        Assert.Equal("premise-note.remarks", CodeOf(() => Note(remarks: new string('x', PremiseNote.RemarksMaxLength + 1))));
        Assert.Equal("premise-note.source", CodeOf(() => Note(source: "Rumor")));
        // An officer's own knowledge is not a report's.
        Assert.Equal("premise-note.source", CodeOf(() => Note(source: PremiseNoteSources.Officer, report: Incident)));
        Assert.Null(Note(remarks: "  ").Remarks);
        // One from a report that names none is one whose report a court order removed.
        Assert.Equal("premise-note.source", CodeOf(() => Note(source: PremiseNoteSources.Report)));
    }

    [Fact]
    public void A_review_sets_the_next_day_and_a_change_is_a_review_too()
    {
        var note = Note();
        note.ClearDomainEvents();
        var version = note.ContentVersion;

        note.Review("Dog", "Large dog in the yard ", ReviewOn.AddYears(1), Reviewer);
        Assert.Equal((ReviewOn.AddYears(1), Reviewer), (note.ReviewOn, note.ReviewedByUserId));
        Assert.NotNull(note.ReviewedAtUtc);
        Assert.NotEqual(version, note.ContentVersion);
        Assert.IsType<PremiseNoteReviewedDomainEvent>(Assert.Single(note.DomainEvents));

        note.ClearDomainEvents();
        note.Review("Dog", "Two dogs", ReviewOn.AddYears(2), Reviewer);
        var changed = Assert.IsType<PremiseNoteChangedDomainEvent>(Assert.Single(note.DomainEvents));
        Assert.Equal(("Two dogs", ReviewOn.AddYears(2)), (note.Remarks, changed.ReviewOn));
        Assert.Equal(Writer, note.WrittenByUserId);

        Assert.Equal(RecordVersionConflictException.ConflictCode, CodeOf(() => PremiseNote.EnsureVersion(note.ContentVersion, version)));
        Assert.Equal(RecordVersionConflictException.ConflictCode, CodeOf(() => PremiseNote.EnsureVersion(note.ContentVersion, null)));
        PremiseNote.EnsureVersion(note.ContentVersion, note.ContentVersion);
    }

    [Fact]
    public void A_note_that_no_longer_holds_is_removed_with_a_reason_and_never_deleted()
    {
        var note = Note();
        Assert.Equal("premise-note.reason", CodeOf(() => note.Remove(" ", Reviewer)));
        Assert.Equal("premise-note.reason", CodeOf(() => note.Remove(new string('x', PremiseNote.RemovedReasonMaxLength + 1), Reviewer)));
        note.ClearDomainEvents();

        note.Remove(" The tenant moved out ", Reviewer);
        Assert.Equal((true, "The tenant moved out", Reviewer), (note.IsRemoved, note.RemovedReason, note.RemovedByUserId));
        Assert.Equal("Large dog in the yard", note.Remarks);
        Assert.Equal("The tenant moved out", Assert.IsType<PremiseNoteRemovedDomainEvent>(Assert.Single(note.DomainEvents)).RemovedReason);

        Assert.Equal("premise-note.removed", CodeOf(() => note.Remove("Again", Reviewer)));
        Assert.Equal("premise-note.removed", CodeOf(() => note.Review("Dog", null, ReviewOn, Reviewer)));
        Assert.Equal("premise-note.delete", CodeOf(() => note.SoftDelete(Reviewer)));
        Assert.False(note.IsDeleted);
    }

    [Theory]
    // Shown until 90 days after its review day; the day it is out of view is the ninetieth.
    [InlineData(0, 90, false, false)]
    [InlineData(1, 90, true, false)]
    [InlineData(89, 90, true, false)]
    [InlineData(90, 90, true, true)]
    [InlineData(-1, 0, false, false)]
    [InlineData(0, 0, false, true)]
    public void It_is_due_after_its_review_day_and_lapses_some_days_later(int daysAfter, int lapseDays, bool isDue, bool hasLapsed)
    {
        var today = ReviewOn.AddDays(daysAfter);
        Assert.Equal(isDue, PremiseNote.IsDueOn(ReviewOn, today));
        Assert.Equal(hasLapsed, ReviewOn <= PremiseNote.LastLapsedReviewDay(today, lapseDays));
        Assert.Equal(hasLapsed, today >= PremiseNote.LapsesOn(ReviewOn, lapseDays));
    }
}
