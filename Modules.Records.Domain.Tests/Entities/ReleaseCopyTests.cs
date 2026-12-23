using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Domain.Tests.Entities;

/// <summary>Release copies (roadmap 1.19, D10 to D19): decisions, protections, confirmations, separation, issue.</summary>
public sealed class ReleaseCopyTests
{
    private static readonly Guid Clerk = Guid.NewGuid();
    private static readonly Guid Supervisor = Guid.NewGuid();
    private static readonly DateTime Now = new(2026, 11, 26, 16, 0, 0, DateTimeKind.Utc);
    private static readonly StateProfile Texas = StateProfile.Texas;

    private static ReleaseRequest Request() => ReleaseRequest.Log(Guid.NewGuid(), Guid.NewGuid(), 2026, 12,
        new ReleaseRequester("A. Requester", null, null, ReleaseRequests.PublicRequester),
        new ReleaseReceipt(Now, new DateOnly(2026, 11, 9), ReleaseRequests.Email, null), "The report", [], null,
        new ReleaseDeadlinePolicy(Texas, new PublicRecordsCalendar(Texas), 10, ReleaseRequests.BusinessDays), new DateOnly(2026, 11, 26), Clerk, Now);

    private static ReleaseCopy Copy(ReleaseRequest? request = null) =>
        ReleaseCopy.Create(request ?? Request(), 1, ReleaseCopies.Report, Guid.NewGuid(), 10023, [], Elements, Texas, Clerk, Now);

    private static readonly IReadOnlyDictionary<string, ReleaseElementFacts> Elements = new Dictionary<string, ReleaseElementFacts>
    {
        ["incident.number"] = new("incident.number", ReleaseProtection.None, false, 0, "f-number", null),
        ["incident.description"] = new("incident.description", ReleaseProtection.None, true, 40, "f-description", null),
        ["person.1.name"] = new("person.1.name", ReleaseProtection.Withheld, false, 0, "f-child", null),
        ["person.2.name"] = new("person.2.name", ReleaseProtection.Pseudonym, false, 0, "f-pseudonym", null),
        ["person.3.name"] = new("person.3.name", ReleaseProtection.NeedsAgeConfirmation, false, 0, "f-unknown", "person.3"),
        ["incident.location"] = new("incident.location", ReleaseProtection.NeedsLocationConfirmation, false, 0, "f-location", "incident.location"),
    };

    private static ReleaseDecisionInput Include(string key, bool reviewed = false, IReadOnlyList<ReleaseClerkSpan>? spans = null) =>
        new(key, ReleaseCopies.Included, null, null, reviewed, spans);

    private static ReleaseDecisionInput Withhold(string key, string? reason = ReleaseReasons.TexasLawEnforcementInterference, string? note = null) =>
        new(key, ReleaseCopies.Withheld, reason, note, false, null);

    [Fact]
    public void A_protected_element_can_only_be_withheld_and_takes_the_protection_reason()
    {
        var copy = Copy();
        Assert.Equal("release.protected", Assert.Throws<DomainException>(() =>
            copy.Decide([Include("person.1.name")], [], Elements, Texas, Clerk, Now)).Code);

        copy.Decide([Withhold("person.1.name", ReleaseReasons.TexasLawEnforcementInterference)], [], Elements, Texas, Clerk, Now);
        var decision = Assert.Single(copy.Decisions);
        Assert.Equal(ReleaseReasons.TexasProtected, decision.ReasonCode);
        Assert.Equal("Gov't Code 552.101", decision.PrintedCitation);
        Assert.Null(decision.Fingerprint); // a withheld value is never fingerprinted
    }

    [Fact]
    public void A_pseudonym_victims_name_may_be_included_as_the_pseudonym()
    {
        var copy = Copy();
        copy.Decide([Include("person.2.name")], [], Elements, Texas, Clerk, Now);
        Assert.Equal("f-pseudonym", Assert.Single(copy.Decisions, d => d.ElementKey == "person.2.name").Fingerprint);
    }

    [Fact]
    public void Free_text_needs_the_review_and_its_spans_must_lie_inside_it()
    {
        var copy = Copy();
        Assert.Equal("release.review", Assert.Throws<DomainException>(() =>
            copy.Decide([Include("incident.description")], [], Elements, Texas, Clerk, Now)).Code);
        Assert.Equal("release.spans", Assert.Throws<DomainException>(() =>
            copy.Decide([Include("incident.description", true, [new(35, 10, ReleaseReasons.Privacy)])], [], Elements, Texas, Clerk, Now)).Code);
        // A start and length whose sum would overflow an int lie outside the text too.
        Assert.Equal("release.spans", Assert.Throws<DomainException>(() =>
            copy.Decide([Include("incident.description", true, [new(int.MaxValue, int.MaxValue, ReleaseReasons.Privacy)])], [], Elements, Texas, Clerk, Now)).Code);
        Assert.Equal("release.spans", Assert.Throws<DomainException>(() =>
            copy.Decide([Include("incident.description", true, [new(1, int.MaxValue, ReleaseReasons.Privacy)])], [], Elements, Texas, Clerk, Now)).Code);
        Assert.Equal("release.reason", Assert.Throws<DomainException>(() =>
            copy.Decide([Include("incident.description", true, [new(1, 3, ReleaseReasons.TexasProtected)])], [], Elements, Texas, Clerk, Now)).Code);

        copy.Decide([Include("incident.description", true, [new(20, 5, ReleaseReasons.Privacy), new(2, 3, ReleaseReasons.TexasLawEnforcementInterference)])],
            [], Elements, Texas, Clerk, Now);
        var decision = Assert.Single(copy.Decisions, d => d.ElementKey == "incident.description");
        Assert.True(decision.Reviewed);
        Assert.Equal([new ReleaseClerkSpan(2, 3, ReleaseReasons.TexasLawEnforcementInterference), new ReleaseClerkSpan(20, 5, ReleaseReasons.Privacy)],
            decision.ClerkSpans());
    }

    [Fact]
    public void An_unknown_age_or_a_location_near_a_protected_person_needs_a_confirmation_first()
    {
        var copy = Copy();
        Assert.Equal("release.confirmation-needed", Assert.Throws<DomainException>(() =>
            copy.Decide([Include("person.3.name")], [], Elements, Texas, Clerk, Now)).Code);
        Assert.Equal("release.confirmation-needed", Assert.Throws<DomainException>(() =>
            copy.Decide([Include("incident.location")], [], Elements, Texas, Clerk, Now)).Code);

        copy.Decide([Include("person.3.name"), Include("incident.location")],
            [(ReleaseCopies.AgeConfirmation, "person.3"), (ReleaseCopies.LocationConfirmation, "incident.location")], Elements, Texas, Clerk, Now);
        Assert.Equal(2, copy.Decisions.Count(d => d.IsIncluded)); // and the protected child, withheld from the start
        Assert.Equal(2, copy.Confirmations.Count);
    }

    [Fact]
    public void A_withheld_item_needs_a_reason_the_state_knows_and_a_note_where_the_code_asks_for_one()
    {
        var copy = Copy();
        Assert.Equal("release.reason", Assert.Throws<DomainException>(() =>
            copy.Decide([Withhold("incident.number", "PROTECTED")], [], Elements, Texas, Clerk, Now)).Code);
        Assert.Equal("release.note", Assert.Throws<DomainException>(() =>
            copy.Decide([Withhold("incident.number", ReleaseReasons.TexasConfidentialByLaw)], [], Elements, Texas, Clerk, Now)).Code);
        copy.Decide([Withhold("incident.number", ReleaseReasons.TexasConfidentialByLaw, "Health and Safety Code 81.046")], [], Elements, Texas, Clerk, Now);

        // A non-Texas agency cannot cite a Texas code.
        Assert.Equal("release.reason", Assert.Throws<DomainException>(() =>
            Copy().Decide([Withhold("incident.number", ReleaseReasons.TexasMotorVehicle)], [], Elements, new StateProfile("OK"), Clerk, Now)).Code);
    }

    [Fact]
    public void Everyone_who_creates_decides_or_confirms_is_a_preparer()
    {
        var copy = Copy();
        copy.Decide([], [(ReleaseCopies.AgeConfirmation, "person.3")], Elements, Texas, Supervisor, Now);

        Assert.True(copy.WasPreparedBy(Clerk));
        Assert.True(copy.WasPreparedBy(Supervisor));
        Assert.False(copy.WasPreparedBy(Guid.NewGuid()));
    }

    [Fact]
    public void An_issued_copy_never_changes_and_cannot_be_discarded()
    {
        var copy = Copy();
        copy.MarkIssued(Guid.NewGuid(), "abc", 5, 2, withholdsUnderRuling: true, Supervisor, Now);

        Assert.True(copy.IsIssued);
        Assert.Equal("release.copy.not-draft", Assert.Throws<DomainException>(() =>
            copy.Decide([Include("incident.number")], [], Elements, Texas, Clerk, Now)).Code);
        Assert.Equal("release.copy.not-draft", Assert.Throws<DomainException>(() => copy.Discard("no", Clerk, Now)).Code);
    }

    [Fact]
    public void No_copy_is_started_under_a_closed_request()
    {
        var request = Request();
        request.Close(ReleaseRequests.Withdrawn, "Withdrawn.", Clerk, Now);
        Assert.Equal("release.closed", Assert.Throws<DomainException>(() => Copy(request)).Code);
    }

    [Fact]
    public void A_copy_starts_with_every_protected_element_withheld_whatever_it_was_started_with()
    {
        var copy = ReleaseCopy.Create(Request(), 2, ReleaseCopies.Report, Guid.NewGuid(), 10023,
            [("person.1.name", null, null, true), ("incident.description", null, null, true), ("person.3.name", null, null, true),
             ("incident.number", null, null, true), ("person.2.name", null, "f-pseudonym-before", true)],
            Elements, Texas, Clerk, Now);

        var child = Assert.Single(copy.Decisions, d => d.ElementKey == "person.1.name");
        Assert.False(child.IsIncluded);
        Assert.Equal(ReleaseReasons.TexasProtected, child.ReasonCode);
        // Free text not reviewed on this copy and an age not confirmed start undecided; a plain element keeps its start.
        Assert.DoesNotContain(copy.Decisions, d => d.ElementKey is "incident.description" or "person.3.name");
        Assert.True(Assert.Single(copy.Decisions, d => d.ElementKey == "incident.number").IsIncluded);
        // Carried from an earlier copy whose content has changed since: undecided again (D11).
        Assert.DoesNotContain(copy.Decisions, d => d.ElementKey == "person.2.name");
    }

    [Fact]
    public void An_element_that_became_protected_or_changed_since_it_was_decided_is_decided_again()
    {
        var copy = Copy();
        copy.Decide([Include("incident.number"), Include("person.2.name")], [], Elements, Texas, Clerk, Now);

        var later = new Dictionary<string, ReleaseElementFacts>(Elements)
        {
            ["person.2.name"] = new("person.2.name", ReleaseProtection.Withheld, false, 0, "f-pseudonym", null),
            ["incident.number"] = new("incident.number", ReleaseProtection.None, false, 0, "f-number-changed", null),
        };
        copy.Decide([], [], later, Texas, Clerk, Now);

        Assert.False(Assert.Single(copy.Decisions, d => d.ElementKey == "person.2.name").IsIncluded);
        Assert.DoesNotContain(copy.Decisions, d => d.ElementKey == "incident.number");
    }

    [Fact]
    public void A_withheld_part_under_a_reason_that_needs_a_note_needs_one()
    {
        var copy = Copy();
        var span = new ReleaseClerkSpan(0, 4, ReleaseReasons.TexasConfidentialByLaw);

        var error = Assert.Throws<DomainException>(() =>
            copy.Decide([Include("incident.description", reviewed: true, spans: [span])], [], Elements, Texas, Clerk, Now));
        Assert.Equal("release.note", error.Code);

        copy.Decide([new ReleaseDecisionInput("incident.description", ReleaseCopies.Included, null, "Health and Safety Code 81.046", true, [span])],
            [], Elements, Texas, Clerk, Now);
    }

    [Fact]
    public void A_part_the_preparer_cannot_read_cannot_be_decided_by_them_and_keeps_another_preparers_decision()
    {
        var copy = Copy();
        copy.Decide([Include("incident.number")], [], Elements, Texas, Clerk, Now);

        // Another preparer who cannot read the number, and is not given the persons at all.
        var theirs = new Dictionary<string, ReleaseElementFacts>
        {
            ["incident.number"] = new("incident.number", ReleaseProtection.Unreadable, false, 0, "", null),
            ["persons"] = new("persons", ReleaseProtection.Unreadable, false, 0, "", null),
        };
        Assert.Equal("release.unreadable", Assert.Throws<DomainException>(() =>
            copy.Decide([Withhold("incident.number")], [], theirs, Texas, Supervisor, Now)).Code);
        copy.Decide([], [], theirs, Texas, Supervisor, Now);

        Assert.True(Assert.Single(copy.Decisions, d => d.ElementKey == "incident.number").IsIncluded);
        Assert.Contains(copy.Decisions, d => d.ElementKey == "person.1.name"); // the child, withheld from the start
    }

    [Fact]
    public void An_inclusion_stays_while_its_section_is_hidden_from_the_preparer_and_goes_when_the_element_leaves_the_record()
    {
        var withPerson = new Dictionary<string, ReleaseElementFacts>(Elements)
        {
            ["person.4.name"] = new("person.4.name", ReleaseProtection.None, false, 0, "f-adult", null),
            ["narrative.1"] = new("narrative.1", ReleaseProtection.None, true, 10, "f-narrative", null),
        };
        var copy = ReleaseCopy.Create(Request(), 1, ReleaseCopies.Report, Guid.NewGuid(), 10023, [], withPerson, Texas, Clerk, Now);
        copy.Decide([Include("person.4.name"), Include("narrative.1", reviewed: true)], [], withPerson, Texas, Clerk, Now);

        // A preparer who cannot read persons sees one Unreadable element for the section: the inclusion under it stays.
        var hidden = Elements.Where(e => !e.Key.StartsWith("person.", StringComparison.Ordinal))
            .ToDictionary(e => e.Key, e => e.Value);
        hidden[ReleaseCopies.PersonsSection] = new(ReleaseCopies.PersonsSection, ReleaseProtection.Unreadable, false, 0, "", null);
        hidden["narrative.1"] = withPerson["narrative.1"];
        copy.Decide([], [], hidden, Texas, Supervisor, Now);
        Assert.True(Assert.Single(copy.Decisions, d => d.ElementKey == "person.4.name").IsIncluded);

        // The narrative was taken off the report: its inclusion goes, and a narrative linked again is decided again.
        copy.Decide([], [], withPerson.Where(e => e.Key != "narrative.1").ToDictionary(e => e.Key, e => e.Value), Texas, Clerk, Now);
        Assert.DoesNotContain(copy.Decisions, d => d.ElementKey == "narrative.1");
        Assert.True(Assert.Single(copy.Decisions, d => d.ElementKey == "person.4.name").IsIncluded);
    }

    [Fact]
    public void A_copy_is_issuable_only_when_every_item_is_decided_as_it_stands_and_every_age_is_confirmed()
    {
        var elements = new Dictionary<string, ReleaseElementFacts>
        {
            ["incident.number"] = new("incident.number", ReleaseProtection.None, false, 0, "f-number", null),
            ["person.1.name"] = new("person.1.name", ReleaseProtection.Withheld, false, 0, "f-child", null),
        };
        var copy = ReleaseCopy.Create(Request(), 1, ReleaseCopies.Report, Guid.NewGuid(), 10023, [], elements, Texas, Clerk, Now);

        Assert.Equal("release.undecided", Assert.Throws<DomainException>(() => copy.EnsureIssuable(elements, [], Texas)).Code);
        copy.Decide([Include("incident.number")], [], elements, Texas, Clerk, Now);
        copy.EnsureIssuable(elements, [], Texas);

        // A person whose age the copy needs confirmed, and the record changed since the number was decided.
        Assert.Equal("release.confirmation-needed", Assert.Throws<DomainException>(() => copy.EnsureIssuable(elements, ["arrest.1"], Texas)).Code);
        var changed = new Dictionary<string, ReleaseElementFacts>(elements)
        {
            ["incident.number"] = new("incident.number", ReleaseProtection.None, false, 0, "f-number-2", null),
        };
        Assert.Equal("release.changed", Assert.Throws<DomainException>(() => copy.EnsureIssuable(changed, [], Texas)).Code);
        var unreadable = new Dictionary<string, ReleaseElementFacts>(elements)
        {
            [ReleaseCopies.NarrativesSection] = new(ReleaseCopies.NarrativesSection, ReleaseProtection.Unreadable, false, 0, "", null),
        };
        Assert.Equal("release.unreadable", Assert.Throws<DomainException>(() => copy.EnsureIssuable(unreadable, [], Texas)).Code);

        // The agency's state changed since: the protected reason decided under Texas is not Oklahoma's.
        Assert.Equal("release.changed", Assert.Throws<DomainException>(() => copy.EnsureIssuable(elements, [], StateProfile.FromConfigValue("OK"))).Code);

        copy.MarkIssued(Guid.NewGuid(), "ab12", 1, 1, false, Supervisor, Now);
        Assert.Equal("release.copy.not-draft", Assert.Throws<DomainException>(() => copy.EnsureIssuable(elements, [], Texas)).Code);
    }

    [Fact]
    public void A_release_output_names_the_request_and_its_counts_never_the_requester()
    {
        var output = RecordOutput.Release(Guid.NewGuid(), Guid.NewGuid(), 2026, 99, "Incident", Guid.NewGuid(), 10023,
            ["offense-report", "withheld"], "R-2026-000012", 5, 3, Clerk, Now, prepared: true);

        Assert.Equal((RecordOutputs.Release, RecordOutputs.IncidentRelease, RecordOutputs.Prepared), (output.Kind, output.OutputType, output.Outcome));
        Assert.Equal(("Request R-2026-000012", 5, 3), (output.Recipient, output.RowCount, output.WithheldCount));
        Assert.Throws<ArgumentException>(() => RecordOutput.Release(Guid.NewGuid(), Guid.NewGuid(), 2026, 99, "Incident", Guid.NewGuid(), 10023,
            [], " ", 5, 3, Clerk, Now));
    }

    [Fact]
    public void A_name_withheld_for_the_clerks_reason_that_is_now_protected_is_decided_again_before_issue()
    {
        var adult = new Dictionary<string, ReleaseElementFacts>
        {
            ["person.4.name"] = new("person.4.name", ReleaseProtection.None, false, 0, "f-adult", null),
        };
        var copy = ReleaseCopy.Create(Request(), 1, ReleaseCopies.Report, Guid.NewGuid(), 10023, [], adult, Texas, Clerk, Now);
        copy.Decide([Withhold("person.4.name", ReleaseReasons.Privacy)], [], adult, Texas, Clerk, Now);
        copy.EnsureIssuable(adult, [], Texas);

        var child = new Dictionary<string, ReleaseElementFacts>
        {
            ["person.4.name"] = new("person.4.name", ReleaseProtection.Withheld, false, 0, "", null),
        };
        Assert.Equal("release.changed", Assert.Throws<DomainException>(() => copy.EnsureIssuable(child, [], Texas)).Code);
        copy.Decide([], [], child, Texas, Clerk, Now); // the next save withholds it as protected
        copy.EnsureIssuable(child, [], Texas);
    }

    /// <summary>
    /// 3.3 D26: an item withheld under an order of nondisclosure that no longer covers it cannot go out with that order's citation. The
    /// next save drops the decision; one the preparer cannot read is kept, and refuses the issue all the same.
    /// </summary>
    [Fact]
    public void What_an_order_of_nondisclosure_no_longer_withholds_is_decided_again()
    {
        const string key = "arrest.1.person";
        ReleaseElementFacts Facts(ReleaseProtection protection, string? under = null) => new(key, protection, false, 0, "fp", null, under);
        Dictionary<string, ReleaseElementFacts> One(ReleaseElementFacts facts) => new() { [key] = facts };
        var copy = ReleaseCopy.Create(Request(), 1, ReleaseCopies.Report, Guid.NewGuid(), 10023, [],
            One(Facts(ReleaseProtection.Withheld, ReleaseReasons.TexasNondisclosure)), Texas, Clerk, Now);
        Assert.Equal(ReleaseReasons.TexasNondisclosure, Assert.Single(copy.Decisions).ReasonCode);
        copy.EnsureIssuable(One(Facts(ReleaseProtection.Withheld, ReleaseReasons.TexasNondisclosure)), [], Texas);

        Assert.Equal("release.changed", Assert.Throws<DomainException>(() =>
            copy.EnsureIssuable(One(Facts(ReleaseProtection.None)), [], Texas)).Code);
        copy.Decide([], [], One(Facts(ReleaseProtection.Unreadable)), Texas, Clerk, Now);
        Assert.Single(copy.Decisions);
        copy.Decide([], [], One(Facts(ReleaseProtection.None)), Texas, Clerk, Now);

        Assert.Empty(copy.Decisions);
    }
}
