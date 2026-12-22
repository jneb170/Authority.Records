using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities.Evidence;
using Modules.Records.Domain.Evidence;

namespace Modules.Records.Domain.Tests.Entities.Evidence;

/// <summary>
/// Roadmap 1.11 PR 4a, D11: what a hold and its release must say, and that the events they raise carry ids, codes and the tag, never the
/// court, the number, the day or the words typed. Placing one on an item, and which items it reaches, is the integration tests'
/// (<c>EvidenceHoldFlowTests</c>).
/// </summary>
public class EvidenceHoldTests
{
    private static readonly Guid Jurisdiction = Guid.NewGuid();
    private static readonly Guid Agency = Guid.NewGuid();
    private static readonly Guid Report = Guid.NewGuid();
    private static readonly DateTime Now = new(2026, 12, 21, 15, 0, 0, DateTimeKind.Utc);
    private static readonly DateOnly Today = new(2026, 12, 21);
    private static readonly EvidencePerson Command = new(Guid.NewGuid(), "Cdr. Osei", null);

    private static EvidenceHold Hold(EvidenceHoldReason reason, string? court = null, string? number = null, string? note = null, EvidencePerson? by = null) =>
        EvidenceHold.OnReport(Jurisdiction, Agency, InvolvementOwnerTypes.Incident, Report, new EvidenceHoldTerms(reason, court, number, note), by ?? Command, Now);

    private static EvidenceHoldRelease Concluded(string? court = "199th District Court", string? reference = "199-80412-2026",
        DateOnly? on = null, string? note = null, string ownerType = InvolvementOwnerTypes.Arrest, DateTime? dayEndUtc = null) =>
        EvidenceHoldRelease.OfProsecution(Jurisdiction, Agency, ownerType, Report, court, reference, on ?? Today, note, Command, Now, Today, dayEndUtc ?? Now.AddHours(15));

    private static string Refused(Action act) => Assert.Throws<DomainException>(act).Code;

    [Fact]
    public void A_hold_on_a_report_keeps_what_was_said_and_raises_an_event_without_it()
    {
        var hold = Hold(EvidenceHoldReason.CourtOrder, " 199th District Court ", " 199-80412-2026 ", " Keep the bag as it is. ");

        Assert.Equal((InvolvementOwnerTypes.Incident, (Guid?)Report, (Guid?)null), (hold.OwnerType, hold.OwnerId, hold.EvidenceItemId));
        Assert.Equal(("199th District Court", "199-80412-2026", "Keep the bag as it is."), (hold.Court, hold.OrderNumber, hold.Note));
        Assert.Equal((Now, Command.UserId, "Cdr. Osei"), (hold.PlacedAtUtc, hold.PlacedByUserId, hold.PlacedByName));
        var raised = Assert.IsType<EvidenceHoldPlacedDomainEvent>(Assert.Single(hold.DomainEvents));
        Assert.Equal((hold.Id, "CourtOrder", (Guid?)Report), (raised.EvidenceHoldId, raised.ReasonCode, raised.OwnerId));
        Assert.DoesNotContain("199-80412", raised.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("District", raised.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("Keep the bag", raised.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void A_court_order_needs_its_court_and_number_and_no_other_reason_takes_them()
    {
        Assert.Equal("evidence.hold.court", Refused(() => Hold(EvidenceHoldReason.CourtOrder, null, "12-1")));
        Assert.Equal("evidence.hold.order-number", Refused(() => Hold(EvidenceHoldReason.CourtOrder, "County Court", " ")));
        Assert.Equal("evidence.hold.court", Refused(() => Hold(EvidenceHoldReason.LegalHold, "County Court")));
        Assert.Equal("evidence.hold.court", Refused(() => Hold(EvidenceHoldReason.Prosecutor, null, "12-1")));
        Assert.Null(Hold(EvidenceHoldReason.LegalHold, " ", "").Court);
    }

    [Fact]
    public void Another_reason_is_said_in_words_and_a_derived_one_is_never_placed()
    {
        Assert.Equal("evidence.hold.note", Refused(() => Hold(EvidenceHoldReason.Other)));
        Assert.Equal("evidence.hold.note", Refused(() => Hold(EvidenceHoldReason.Other, note: "a b")));
        Assert.Equal("evidence.hold.note", Refused(() => Hold(EvidenceHoldReason.LegalHold, note: new string('x', EvidenceHold.NoteMaxLength + 1))));
        Assert.Equal("evidence.hold.note", Refused(() => Hold(EvidenceHoldReason.LegalHold, note: "See \u202Egnp.exe")));
        Assert.Equal("Insurer asked.", Hold(EvidenceHoldReason.Other, note: "Insurer asked.").Note);
        foreach (var derived in new[] { EvidenceHoldReason.ReportOpen, EvidenceHoldReason.ReportVoided, EvidenceHoldReason.CaseOpen, EvidenceHoldReason.ProsecutionPending })
            Assert.Equal("evidence.hold.reason", Refused(() => Hold(derived)));
    }

    [Fact]
    public void A_hold_is_someones_and_on_a_report_of_a_kind_that_holds_property()
    {
        Assert.Throws<UnauthorizedAccessException>(() => Hold(EvidenceHoldReason.LegalHold, by: new EvidencePerson(Guid.Empty, "Nobody", null)));
        Assert.Throws<ArgumentException>(() => EvidenceHold.OnReport(Jurisdiction, Agency, "Warrant", Report,
            new EvidenceHoldTerms(EvidenceHoldReason.LegalHold, null, null, null), Command, Now));
    }

    [Fact]
    public void A_lift_says_why_and_a_courts_order_is_lifted_by_the_releasing_order()
    {
        var legal = Hold(EvidenceHoldReason.LegalHold);
        Assert.Equal("evidence.hold.reason", Refused(() => EvidenceHoldRelease.Lift(legal, null, " ", null, null, Command, Now)));
        Assert.Equal("evidence.hold.court", Refused(() => EvidenceHoldRelease.Lift(legal, null, "The suit settled.", "County Court", "7", Command, Now)));
        var lift = EvidenceHoldRelease.Lift(legal, null, "The suit settled.", null, null, Command, Now);
        Assert.Equal((EvidenceHoldReleaseKind.Lifted, (Guid?)legal.Id, (Guid?)null, "The suit settled."), (lift.Kind, lift.EvidenceHoldId, lift.OwnerId, lift.Reason));
        var raised = Assert.IsType<EvidenceHoldLiftedDomainEvent>(Assert.Single(lift.DomainEvents));
        Assert.Equal((legal.Id, (Guid?)Report), (raised.EvidenceHoldId, raised.OwnerId));
        Assert.DoesNotContain("settled", raised.ToString(), StringComparison.Ordinal);

        var ordered = Hold(EvidenceHoldReason.CourtOrder, "County Court", "12-1");
        Assert.Equal("evidence.hold.court", Refused(() => EvidenceHoldRelease.Lift(ordered, null, "Released by the court.", null, "12-2", Command, Now)));
        Assert.Equal("evidence.hold.order-number", Refused(() => EvidenceHoldRelease.Lift(ordered, null, "Released by the court.", "County Court", null, Command, Now)));
        var byOrder = EvidenceHoldRelease.Lift(ordered, null, "Released by the court.", "County Court", "12-2", Command, Now);
        Assert.Equal(("County Court", "12-2"), (byOrder.Court, byOrder.Reference));
    }

    [Fact]
    public void A_prosecution_concludes_in_a_named_court_or_office_on_a_day_not_in_the_future()
    {
        Assert.Equal("evidence.hold.court", Refused(() => Concluded(court: null)));
        Assert.Equal("evidence.hold.reference", Refused(() => Concluded(reference: "--")));
        Assert.Equal("evidence.hold.concluded-on", Refused(() => Concluded(on: Today.AddDays(1))));
        Assert.Equal("evidence.hold.concluded-on", Refused(() => Concluded(on: new DateOnly(26, 12, 1))));
        Assert.Equal("evidence.hold.reason", Refused(() => Concluded(note: "ok")));

        var release = Concluded(on: Today, note: "Plea, sentence served.");
        Assert.Equal((EvidenceHoldReleaseKind.ProsecutionConcluded, (Guid?)null, InvolvementOwnerTypes.Arrest, (Guid?)Report, (DateOnly?)Today),
            (release.Kind, release.EvidenceHoldId, release.OwnerType, release.OwnerId, release.ProsecutionConcludedOn));
        var raised = Assert.IsType<EvidenceDerivedHoldReleasedDomainEvent>(Assert.Single(release.DomainEvents));
        Assert.Equal(("ProsecutionConcluded", Report), (raised.Release, raised.OwnerId));
        Assert.DoesNotContain("District", raised.ToString(), StringComparison.Ordinal);
        Assert.Null(Concluded().Reason);

        // It covers what was sent by the end of that day, and nothing sent after it was recorded.
        Assert.Equal(Now, release.CoversFilingsUntilUtc);
        Assert.Equal(Now.AddDays(-3), Concluded(on: Today.AddDays(-4), dayEndUtc: Now.AddDays(-3)).CoversFilingsUntilUtc);
    }

    [Fact]
    public void A_voided_reports_evidence_is_released_with_the_reason()
    {
        EvidenceHoldRelease Release(string? reason) =>
            EvidenceHoldRelease.OfVoidedReport(Jurisdiction, Agency, InvolvementOwnerTypes.Citation, Report, reason, Command, Now);

        Assert.Equal("evidence.hold.reason", Refused(() => Release(null)));
        Assert.Equal("evidence.hold.reason", Refused(() => Release("dup")));
        var release = Release("Entered twice; the item is on the other report.");
        Assert.Equal((EvidenceHoldReleaseKind.VoidedReport, (Guid?)Report, (string?)null, (DateOnly?)null),
            (release.Kind, release.OwnerId, release.Court, release.ProsecutionConcludedOn));
    }

    [Fact]
    public void An_ended_link_releases_one_item_from_the_report_that_held_it_through_the_link()
    {
        var (item, arrest) = (Guid.NewGuid(), Guid.NewGuid());
        var release = EvidenceHoldRelease.OfEndedLink(Jurisdiction, Agency, item, InvolvementOwnerTypes.Arrest, arrest, Command, Now);

        Assert.Equal((EvidenceHoldReleaseKind.LinkEnded, (Guid?)item, InvolvementOwnerTypes.Arrest, (Guid?)arrest, (Guid?)null, (string?)null),
            (release.Kind, release.EvidenceItemId, release.OwnerType, release.OwnerId, release.EvidenceHoldId, release.Reason));
        Assert.Equal((Now, Command.UserId, "Cdr. Osei"), (release.RecordedAtUtc, release.RecordedByUserId, release.RecordedByName));
        // Its row names the report whose hold it was and not the item, which may be on a report the reader does not see.
        var raised = Assert.IsType<EvidenceDerivedHoldReleasedDomainEvent>(Assert.Single(release.DomainEvents));
        Assert.Equal((release.Id, "LinkEnded", arrest), (raised.ReleaseId, raised.Release, raised.OwnerId));
        Assert.DoesNotContain(item.ToString(), raised.ToString(), StringComparison.Ordinal);
        Assert.Throws<ArgumentException>(() => EvidenceHoldRelease.OfEndedLink(Jurisdiction, Agency, Guid.Empty, InvolvementOwnerTypes.Arrest, arrest, Command, Now));
    }
}
