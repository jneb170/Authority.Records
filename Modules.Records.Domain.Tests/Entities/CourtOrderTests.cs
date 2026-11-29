using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Domain.Tests.Entities;

/// <summary>
/// The court order register (roadmap 1.20 and 3.3, <c>Documents/specs/3.3-sealing-and-expunction.md</c>): kinds per
/// state, dates, the scope and its two-person confirmation, holds and closing. Texas: CCP ch. 55A, Gov't Code ch. 411
/// subch. E-1 and Family Code ch. 58 subch. C-1, read 2026-11-29.
/// </summary>
public sealed class CourtOrderTests
{
    private static readonly Guid Jurisdiction = Guid.NewGuid();
    private static readonly Guid Agency = Guid.NewGuid();
    private static readonly Guid Clerk = Guid.NewGuid();
    private static readonly Guid Supervisor = Guid.NewGuid();
    private static readonly DateTime Now = new(2026, 11, 30, 16, 0, 0, DateTimeKind.Utc);
    private static readonly DateOnly Today = new(2026, 11, 30);
    private const string SubjectName = "Marlowe Quillfeather";

    private static CourtOrderKind Kind(string code) => CourtOrderKinds.FindAny(code)!;

    private static CourtOrderDetails Details(string? court = "County Court at Law No. 2", string? authority = null, bool returnOnly = false) =>
        new(court, "CR-2025-00417", "Travis", new DateOnly(2026, 11, 2), null, SubjectName, new DateOnly(1990, 4, 12), authority, returnOnly);

    private static CourtOrderReceipt Receipt(DateOnly? on = null, string from = CourtOrders.FromCourt) =>
        new(on ?? new DateOnly(2026, 11, 16), from, CourtOrders.SecureEmail);

    private static CourtOrder Log(
        string kind = CourtOrderKinds.TexasExpunction, CourtOrderDetails? details = null, CourtOrderReceipt? receipt = null,
        bool noticeOnly = false, int targetDays = 30) =>
        CourtOrder.Log(Jurisdiction, Agency, 2026, 7, Kind(kind), details ?? Details(), noticeOnly ? null : receipt ?? Receipt(),
            noticeOnly ? new DateOnly(2026, 12, 20) : null,
            [new CourtOrderMatterDetails("Theft of property", new DateOnly(2025, 3, 9), new DateOnly(2025, 3, 8), "CR-2025-00417", "Example Police Department", null)],
            targetDays, Today, Clerk, Now);

    private static string Code(Action act) => Assert.Throws<DomainException>(act).Code;

    // ---- Kinds and states ----

    [Fact]
    public void Texas_offers_its_statutes_kinds_and_the_generic_ones_and_another_state_only_the_generic_ones()
    {
        var texas = StateProfile.Texas.CourtOrderKinds;
        Assert.Contains(texas, k => k.Code == CourtOrderKinds.TexasExpunction && k.Effect == CourtOrders.Remove);
        Assert.Contains(texas, k => k.Code == CourtOrderKinds.TexasNondisclosure && k.Effect == CourtOrders.Restrict);
        Assert.Contains(texas, k => k.Code == CourtOrderKinds.TexasJuvenileSealing && k.Effect == CourtOrders.Seal);
        Assert.Contains(texas, k => k.Code == CourtOrderKinds.GenericRemove);

        foreach (var state in new[] { new StateProfile("OK"), StateProfile.Unknown })
        {
            var kinds = state.CourtOrderKinds;
            Assert.Equal(CourtOrders.Effects.Order(), kinds.Select(k => k.Effect).Order());
            // An agency outside Texas never has a Texas statute cited for it.
            Assert.All(kinds, k =>
            {
                Assert.Null(k.Authority);
                Assert.Null(k.DateRule.Basis);
                Assert.Null(k.ReturnOnlyHelp);
                Assert.False(k.DateRule.IsStatutory);
                Assert.DoesNotContain("TX", k.Code);
            });
            Assert.Null(state.FindCourtOrderKind(CourtOrderKinds.TexasExpunction));
        }
    }

    [Fact]
    public void Every_kind_has_a_known_effect_and_a_statutory_rule_names_its_provision()
    {
        var all = StateProfile.Texas.CourtOrderKinds;
        Assert.Equal(all.Count, all.Select(k => k.Code).Distinct().Count());
        Assert.All(all, k =>
        {
            Assert.Contains(k.Effect, CourtOrders.Effects);
            Assert.True(k.Code.Length <= CourtOrders.KindCodeMaxLength);
            Assert.Equal(k.DateRule.IsStatutory, k.DateRule.Basis is not null);
            Assert.True((k.DateRule.Basis?.Length ?? 0) <= CourtOrders.DueBasisMaxLength);
        });
    }

    // ---- Dates (D9) ----

    [Fact]
    public void An_expunction_has_no_statutory_date_and_shows_the_agencys_target_as_a_target()
    {
        var order = Log(targetDays: 21);

        Assert.Equal(CourtOrders.Received, order.Status);
        Assert.Null(order.StatutoryDueOn);
        Assert.Equal(new DateOnly(2026, 12, 7), order.DueOn);
        Assert.Equal(CourtOrders.AgencyTargetBasis, order.DueBasis);
        Assert.Null(order.NoticeDueOn);
    }

    [Fact]
    public void A_nondisclosure_is_due_on_the_thirtieth_weekday_after_receipt_whatever_the_agencys_target()
    {
        // Received Monday 16 November 2026: thirty weekdays later, holidays not skipped, is Monday 28 December.
        var order = Log(CourtOrderKinds.TexasNondisclosure, receipt: Receipt(from: CourtOrders.FromStateRepository), targetDays: 5);

        Assert.Equal(new DateOnly(2026, 12, 28), order.StatutoryDueOn);
        Assert.Equal(order.StatutoryDueOn, order.DueOn);
        Assert.Equal("Government Code sec. 411.075(d)", order.DueBasis);
    }

    [Theory]
    [InlineData("2026-11-13", 1, "2026-11-16")] // Friday: the next weekday is Monday
    [InlineData("2026-11-14", 1, "2026-11-16")] // Saturday
    [InlineData("2026-12-24", 5, "2026-12-31")] // across Christmas: holidays are not skipped, which is never later
    [InlineData("2026-12-28", 5, "2027-01-04")] // across the year end
    public void Weekdays_are_counted_Monday_to_Friday(string from, int days, string expected) =>
        Assert.Equal(DateOnly.Parse(expected), CourtOrderDates.AddWeekdays(DateOnly.Parse(from), days));

    [Fact]
    public void A_juvenile_sealing_is_due_on_the_sixty_first_day_with_its_notices_on_the_thirtieth()
    {
        var order = Log(CourtOrderKinds.TexasJuvenileSealing);

        Assert.Equal(new DateOnly(2027, 1, 16), order.StatutoryDueOn);
        Assert.Equal(new DateOnly(2026, 12, 16), order.NoticeDueOn);
        Assert.Equal("Family Code sec. 58.259(a)", order.DueBasis);
    }

    [Fact]
    public void A_statutory_date_can_be_brought_forward_but_never_moved_back_and_a_target_moves_with_a_reason()
    {
        var sealing = Log(CourtOrderKinds.TexasJuvenileSealing);
        Assert.Equal("court-order.date", Code(() => sealing.SetDueOn(new DateOnly(2027, 1, 17), "More time.")));
        sealing.SetDueOn(new DateOnly(2026, 12, 20), null);
        Assert.Equal(new DateOnly(2026, 12, 20), sealing.DueOn);
        Assert.Equal(new DateOnly(2027, 1, 16), sealing.StatutoryDueOn);
        Assert.Equal("Family Code sec. 58.259(a)", sealing.DueBasis);

        var expunction = Log();
        Assert.Equal("court-order.note", Code(() => expunction.SetDueOn(new DateOnly(2027, 2, 1), " ")));
        Assert.Equal("court-order.date", Code(() => expunction.SetDueOn(new DateOnly(2026, 11, 15), "Before receipt.")));
        expunction.SetDueOn(new DateOnly(2027, 2, 1), "The adviser is reviewing the retention clause.");
        Assert.True(expunction.DueSetByHand);
        Assert.Equal(CourtOrders.AgencyTargetBasis, expunction.DueBasis);
    }

    [Fact]
    public void Correcting_the_receipt_works_the_dates_out_again_and_keeps_a_hand_date_only_while_it_fits()
    {
        var order = Log(CourtOrderKinds.TexasJuvenileSealing);
        order.SetDueOn(new DateOnly(2026, 12, 1), null);

        order.CorrectReceipt(Receipt(new DateOnly(2026, 11, 9)), 30, Today);
        Assert.Equal(new DateOnly(2027, 1, 9), order.StatutoryDueOn);
        Assert.Equal(new DateOnly(2026, 12, 1), order.DueOn); // still within the law's date

        order.SetDueOn(new DateOnly(2027, 1, 9), null);
        order.CorrectReceipt(Receipt(new DateOnly(2026, 11, 2)), 30, Today);
        Assert.Equal(new DateOnly(2027, 1, 2), order.DueOn); // the hand date no longer fits: the law's date
        Assert.False(order.DueSetByHand);
    }

    // ---- Logging ----

    [Fact]
    public void Logging_raises_one_event_that_names_the_order_and_nothing_about_the_person()
    {
        var order = Log();

        Assert.Equal("CO-2026-000007", order.DisplayNumber);
        Assert.Equal(CourtOrders.Remove, order.Effect);
        Assert.NotEqual(Guid.Empty, order.ContentVersion);
        var logged = Assert.IsType<CourtOrderLoggedDomainEvent>(Assert.Single(order.DomainEvents));
        Assert.Equal(order.Id, logged.OrderId);
        Assert.Single(order.Matters);
    }

    [Fact]
    public void No_court_order_event_can_carry_the_subject_the_court_the_kind_or_a_record_in_scope()
    {
        // D25: these events are copied into the outbox and the audit trail, which outlive the order.
        var events = typeof(CourtOrderLoggedDomainEvent).Assembly.GetTypes()
            .Where(t => t.Name.StartsWith("CourtOrder", StringComparison.Ordinal) && t.Name.EndsWith("DomainEvent", StringComparison.Ordinal))
            .ToList();
        Assert.True(events.Count >= 3);
        // No date: one counted from the receipt by the kind's rule would say which kind of order it is.
        string[] own = ["OrderId", "Year", "Number", "Status", "What", "From", "To"];
        string[] inherited = typeof(DomainEvent).GetProperties().Select(p => p.Name).ToArray();
        Assert.All(events, e => Assert.All(e.GetProperties().Select(p => p.Name), name => Assert.Contains(name, own.Concat(inherited))));
    }

    [Fact]
    public void What_changed_is_one_of_a_few_fixed_phrases_never_text_someone_typed()
    {
        var order = Log();
        order.AddScopeLine(CourtOrders.ArrestRecord, Guid.NewGuid(), 41, CourtOrders.Remove, null, null, null, Clerk, Now);
        order.Hold(CourtOrders.OtherHold, "Waiting for the adviser on Quillfeather.", Clerk, Now);
        order.ReleaseHold();
        order.Update(Details(court: "District Court 147"), null, Today);
        order.SetDueOn(new DateOnly(2027, 1, 5), "Quillfeather's attorney asked for time.");

        var changes = order.DomainEvents.OfType<CourtOrderChangedDomainEvent>().Select(e => e.What).ToList();
        Assert.Equal(["record added to scope", "put on hold", "hold released", "details corrected", "date set"], changes);
    }

    [Fact]
    public void A_generic_kind_needs_the_authority_the_order_cites_and_a_statutory_kind_keeps_none()
    {
        Assert.Equal("court-order.authority", Code(() => Log(CourtOrderKinds.GenericRemove)));
        var generic = Log(CourtOrderKinds.GenericRemove, Details(authority: " 22 O.S. sec. 18 "));
        Assert.Equal("22 O.S. sec. 18", generic.Authority);

        Assert.Null(Log(details: Details(authority: "typed by mistake")).Authority);
    }

    [Fact]
    public void The_court_is_required_unless_the_state_repository_sent_the_information_on()
    {
        Assert.Equal("court-order.court", Code(() => Log(details: Details(court: null))));
        var forwarded = Log(CourtOrderKinds.TexasNondisclosure, Details(court: null), Receipt(from: CourtOrders.FromStateRepository));
        Assert.Null(forwarded.Court);
        Assert.Equal("court-order.court", Code(() => forwarded.CorrectReceipt(Receipt(), 30, Today)));
    }

    [Fact]
    public void Dates_cannot_be_in_the_future_or_out_of_order_and_only_a_remove_order_is_return_only()
    {
        Assert.Equal("court-order.date", Code(() => Log(receipt: Receipt(Today.AddDays(1)))));
        Assert.Equal("court-order.date", Code(() => Log(receipt: Receipt(new DateOnly(2026, 11, 1))))); // before it was signed
        Assert.Equal("court-order.date", Code(() => Log(details: Details() with { FinalOn = Today.AddDays(2) })));
        // Finality unlocks a removal (D5), so a date before the order was signed is a typing error, not a final order.
        Assert.Equal("court-order.date", Code(() => Log(details: Details() with { FinalOn = new DateOnly(2026, 11, 1) })));
        Assert.Equal(new DateOnly(2026, 11, 2), Log(details: Details() with { FinalOn = new DateOnly(2026, 11, 2) }).FinalOn);
        Assert.Equal("court-order.date", Code(() => Log(details: Details() with { SubjectDateOfBirth = Today.AddDays(1) })));
        Assert.Equal("court-order.kind", Code(() => Log(CourtOrderKinds.TexasNondisclosure, Details(returnOnly: true))));
        Assert.Equal("court-order.subject", Code(() => Log(details: Details() with { SubjectName = "  " })));
    }

    [Fact]
    public void A_petition_notice_has_no_date_until_the_order_arrives()
    {
        var order = Log(noticeOnly: true);

        Assert.Equal(CourtOrders.Noticed, order.Status);
        Assert.Null(order.ReceivedOn);
        Assert.Null(order.DueOn);
        Assert.Equal(new DateOnly(2026, 12, 20), order.HearingOn);
        Assert.Equal("court-order.status", Code(() => order.SetDueOn(Today, "Early.")));
        Assert.Equal("court-order.status", Code(() => order.CorrectReceipt(Receipt(), 30, Today)));

        order.ReceiveOrder(Receipt(), 30, Today, Clerk, Now);
        Assert.Equal(CourtOrders.Received, order.Status);
        Assert.Equal(new DateOnly(2026, 12, 16), order.DueOn);
        Assert.Equal("court-order.status", Code(() => order.ReceiveOrder(Receipt(), 30, Today, Clerk, Now)));
    }

    // ---- Scope (D11 to D19) ----

    [Theory]
    [InlineData(CourtOrders.Remove, CourtOrders.ArrestRecord, false, new[] { CourtOrders.Remove, CourtOrders.Retain })]
    [InlineData(CourtOrders.Remove, CourtOrders.CitationRecord, false, new[] { CourtOrders.Remove, CourtOrders.Retain })]
    [InlineData(CourtOrders.Remove, CourtOrders.IncidentRecord, false, new[] { CourtOrders.Obliterate, CourtOrders.Remove, CourtOrders.Retain })]
    [InlineData(CourtOrders.Remove, CourtOrders.CaseRecord, true, new[] { CourtOrders.Remove, CourtOrders.Retain })]
    [InlineData(CourtOrders.Remove, CourtOrders.NameRecord, false, new[] { CourtOrders.Remove })]
    [InlineData(CourtOrders.ReIdentify, CourtOrders.ArrestRecord, false, new[] { CourtOrders.ReIdentify })]
    [InlineData(CourtOrders.ReIdentify, CourtOrders.IncidentRecord, false, new[] { CourtOrders.ReIdentify })]
    [InlineData(CourtOrders.Seal, CourtOrders.CaseRecord, false, new[] { CourtOrders.Seal, CourtOrders.Exempt })]
    [InlineData("Inspect", CourtOrders.ArrestRecord, false, new string[0])] // inspection orders come with sealing, later
    [InlineData(CourtOrders.ReIdentify, CourtOrders.NameRecord, false, new[] { CourtOrders.Remove })]
    [InlineData(CourtOrders.Restrict, CourtOrders.IncidentRecord, false, new[] { CourtOrders.Restrict })]
    [InlineData(CourtOrders.Restrict, CourtOrders.NameRecord, false, new string[0])]
    [InlineData(CourtOrders.Seal, CourtOrders.ArrestRecord, false, new[] { CourtOrders.Seal, CourtOrders.Exempt })]
    [InlineData(CourtOrders.Seal, CourtOrders.NameRecord, false, new string[0])]
    [InlineData(CourtOrders.Remove, "Warrant", false, new string[0])]
    public void Each_effect_allows_its_own_dispositions_on_each_record_type(string effect, string recordType, bool returnOnly, string[] expected) =>
        Assert.Equal(expected, CourtOrders.AllowedDispositions(effect, recordType, returnOnly));

    [Fact]
    public void An_arrest_under_a_remove_order_is_removed_never_obliterated_and_one_record_is_one_line()
    {
        var order = Log();
        var arrest = Guid.NewGuid();

        Assert.Equal("court-order.disposition", Code(() =>
            order.AddScopeLine(CourtOrders.ArrestRecord, arrest, 41, CourtOrders.Obliterate, Guid.NewGuid(), "Shared report.", null, Clerk, Now)));
        Assert.Equal("court-order.disposition", Code(() =>
            order.AddScopeLine(CourtOrders.ArrestRecord, arrest, 41, CourtOrders.Seal, null, null, null, Clerk, Now)));
        order.AddScopeLine(CourtOrders.ArrestRecord, arrest, 41, CourtOrders.Remove, null, null, null, Clerk, Now);
        Assert.Equal("court-order.record", Code(() =>
            order.AddScopeLine(CourtOrders.ArrestRecord, arrest, 41, CourtOrders.Remove, null, null, null, Clerk, Now)));
        Assert.Equal("court-order.record", Code(() =>
            order.AddScopeLine("Warrant", Guid.NewGuid(), null, CourtOrders.Remove, null, null, null, Clerk, Now)));
    }

    [Fact]
    public void Obliterating_names_the_person_and_says_why_removal_is_impracticable_and_a_return_only_order_refuses_it()
    {
        var order = Log();
        var incident = Guid.NewGuid();
        var person = Guid.NewGuid();

        Assert.Equal("court-order.person", Code(() =>
            order.AddScopeLine(CourtOrders.IncidentRecord, incident, 9, CourtOrders.Obliterate, null, "A victim's report.", null, Clerk, Now)));
        Assert.Equal("court-order.note", Code(() =>
            order.AddScopeLine(CourtOrders.IncidentRecord, incident, 9, CourtOrders.Obliterate, person, null, null, Clerk, Now)));
        var lineId = order.AddScopeLine(CourtOrders.IncidentRecord, incident, 9, CourtOrders.Obliterate, person, "It is also a victim's report.", null, Clerk, Now);
        var line = Assert.Single(order.ScopeLines);
        Assert.Equal(person, line.PersonNameId);

        // The order cannot become return-only while a line is to be obliterated.
        Assert.Equal("court-order.disposition", Code(() => order.Update(Details(returnOnly: true), null, Today)));
        order.ChangeScopeLine(lineId, CourtOrders.Remove, person, null, null);
        Assert.Null(Assert.Single(order.ScopeLines).PersonNameId); // a removed record names no person
        order.Update(Details(returnOnly: true), null, Today);
        Assert.Equal("court-order.disposition", Code(() => order.ChangeScopeLine(lineId, CourtOrders.Obliterate, person, "Shared.", null)));
    }

    [Fact]
    public void Retaining_quotes_the_orders_clause_and_says_whether_the_record_is_closed()
    {
        var order = Log();
        var arrest = Guid.NewGuid();

        Assert.Equal("court-order.note", Code(() =>
            order.AddScopeLine(CourtOrders.ArrestRecord, arrest, 41, CourtOrders.Retain, null, null, true, Clerk, Now)));
        Assert.Equal("court-order.disposition", Code(() =>
            order.AddScopeLine(CourtOrders.ArrestRecord, arrest, 41, CourtOrders.Retain, null, "Paragraph 6 of the order.", null, Clerk, Now)));
        order.AddScopeLine(CourtOrders.ArrestRecord, arrest, 41, CourtOrders.Retain, null, "Paragraph 6 of the order.", true, Clerk, Now);
        Assert.True(Assert.Single(order.ScopeLines).RetainClosed);

        // No law on file exempts a record from an order to destroy, so the choice is not offered there (D16).
        Assert.Equal("court-order.disposition", Code(() =>
            order.AddScopeLine(CourtOrders.CitationRecord, Guid.NewGuid(), 3, CourtOrders.Exempt, null, "Not covered.", null, Clerk, Now)));
    }

    [Fact]
    public void A_record_is_exempt_only_from_sealing_and_the_line_says_why()
    {
        var sealing = Log(CourtOrderKinds.TexasJuvenileSealing);
        Assert.Equal("court-order.note", Code(() =>
            sealing.AddScopeLine(CourtOrders.CitationRecord, Guid.NewGuid(), 3, CourtOrders.Exempt, null, " ", null, Clerk, Now)));
        sealing.AddScopeLine(CourtOrders.CitationRecord, Guid.NewGuid(), 3, CourtOrders.Exempt, null, "Sex offender registration record (Family Code sec. 58.252).", null, Clerk, Now);
        Assert.Equal(CourtOrders.Exempt, Assert.Single(sealing.ScopeLines).Disposition);

        foreach (var kind in new[] { CourtOrderKinds.TexasExpunction, CourtOrderKinds.TexasExpunctionIdentity, CourtOrderKinds.TexasNondisclosure })
        {
            var order = Log(kind);
            Assert.Equal("court-order.disposition", Code(() =>
                order.AddScopeLine(CourtOrders.ArrestRecord, Guid.NewGuid(), 41, CourtOrders.Exempt, Guid.NewGuid(), "Not covered.", null, Clerk, Now)));
            Assert.Empty(order.ScopeLines);
        }
    }

    [Fact]
    public void A_nondisclosure_on_an_incident_names_the_person_and_on_an_arrest_does_not()
    {
        var order = Log(CourtOrderKinds.TexasNondisclosure);

        Assert.Equal("court-order.person", Code(() =>
            order.AddScopeLine(CourtOrders.IncidentRecord, Guid.NewGuid(), 9, CourtOrders.Restrict, null, null, null, Clerk, Now)));
        order.AddScopeLine(CourtOrders.ArrestRecord, Guid.NewGuid(), 41, CourtOrders.Restrict, Guid.NewGuid(), null, null, Clerk, Now);
        Assert.Null(Assert.Single(order.ScopeLines).PersonNameId);
        Assert.Equal("court-order.disposition", Code(() =>
            order.AddScopeLine(CourtOrders.NameRecord, Guid.NewGuid(), 5, CourtOrders.Restrict, null, null, null, Clerk, Now)));
    }

    // ---- Two people (D6, D32) ----

    private static CourtOrder Scoped()
    {
        var order = Log();
        order.AddScopeLine(CourtOrders.ArrestRecord, Guid.NewGuid(), 41, CourtOrders.Remove, null, null, null, Clerk, Now);
        order.DeclareScopeComplete(Clerk, Now);
        return order;
    }

    [Fact]
    public void A_scope_needs_a_record_and_is_confirmed_by_someone_else_at_the_version_they_read()
    {
        var empty = Log();
        Assert.Equal("court-order.scope", Code(() => empty.DeclareScopeComplete(Clerk, Now)));

        var order = Scoped();
        Assert.Equal(CourtOrders.Scoped, order.Status);
        Assert.Equal("court-order.second-person", Code(() => order.Confirm(order.ScopeVersion, Clerk, anotherUserRequired: true, Now)));
        Assert.Equal("court-order.scope.stale", Code(() => order.Confirm(Guid.NewGuid(), Supervisor, anotherUserRequired: true, Now)));

        order.Confirm(order.ScopeVersion, Supervisor, anotherUserRequired: true, Now);
        Assert.Equal(CourtOrders.Confirmed, order.Status);
        Assert.Equal(Supervisor, order.ConfirmedByUserId);
        Assert.Equal("court-order.status", Code(() => order.Confirm(order.ScopeVersion, Supervisor, true, Now)));
    }

    [Fact]
    public void A_declared_scope_always_has_a_matter_to_be_judged_against()
    {
        var order = Log();
        var only = order.Matters.Single().Id;
        order.AddScopeLine(CourtOrders.ArrestRecord, Guid.NewGuid(), 41, CourtOrders.Remove, null, null, null, Clerk, Now);

        order.RemoveMatter(only); // while the scope is open, the matters can be typed again
        Assert.Equal("court-order.matter", Code(() => order.DeclareScopeComplete(Clerk, Now)));

        var matter = order.AddMatter(new CourtOrderMatterDetails("Theft of property", new DateOnly(2025, 3, 9), null, null, null, null), Today);
        order.DeclareScopeComplete(Clerk, Now);
        Assert.Equal("court-order.matter", Code(() => order.RemoveMatter(matter)));
        order.Confirm(order.ScopeVersion, Supervisor, true, Now);
        Assert.Equal("court-order.matter", Code(() => order.RemoveMatter(matter)));
        Assert.Equal(CourtOrders.Confirmed, order.Status);
    }

    [Fact]
    public void A_records_unit_of_one_may_confirm_its_own_scope_when_the_agency_allows_it()
    {
        var order = Scoped();
        order.Confirm(order.ScopeVersion, Clerk, anotherUserRequired: false, Now);
        Assert.Equal(CourtOrders.Confirmed, order.Status);
    }

    [Fact]
    public void Changing_the_scope_after_it_was_confirmed_voids_the_confirmation()
    {
        var order = Scoped();
        var confirmedVersion = order.ScopeVersion;
        order.Confirm(confirmedVersion, Supervisor, true, Now);

        order.AddScopeLine(CourtOrders.CitationRecord, Guid.NewGuid(), 12, CourtOrders.Remove, null, null, null, Clerk, Now);

        Assert.Equal(CourtOrders.Received, order.Status);
        Assert.NotEqual(confirmedVersion, order.ScopeVersion);
        Assert.Null(order.ConfirmedByUserId);
        Assert.Null(order.ScopedByUserId);
        Assert.Equal("court-order.status", Code(() => order.Confirm(order.ScopeVersion, Supervisor, true, Now)));

        order.DeclareScopeComplete(Clerk, Now);
        order.ReopenScope();
        Assert.Equal(CourtOrders.Received, order.Status);
        Assert.Equal("court-order.status", Code(order.ReopenScope));
    }

    [Fact]
    public void Correcting_what_the_order_says_while_the_scope_waits_makes_the_version_the_confirmer_read_stale()
    {
        var order = Scoped();
        var read = order.ScopeVersion;
        order.Update(Details(court: "County Court at Law No. 5"), null, Today);
        Assert.Equal(CourtOrders.Scoped, order.Status); // the scope did not change, so it stays declared
        Assert.Equal("court-order.scope.stale", Code(() => order.Confirm(read, Supervisor, true, Now)));

        read = order.ScopeVersion;
        var matter = order.AddMatter(
            new CourtOrderMatterDetails("Criminal trespass", new DateOnly(2025, 3, 9), null, null, null, null), Today);
        Assert.Equal("court-order.scope.stale", Code(() => order.Confirm(read, Supervisor, true, Now)));

        read = order.ScopeVersion;
        order.RemoveMatter(matter);
        Assert.Equal("court-order.scope.stale", Code(() => order.Confirm(read, Supervisor, true, Now)));

        // The day the order became final is typed later, often after the scope was confirmed, and voids nothing.
        order.Confirm(order.ScopeVersion, Supervisor, true, Now);
        var confirmed = order.ScopeVersion;
        order.Update(Details(court: "County Court at Law No. 5") with { FinalOn = new DateOnly(2026, 11, 20) }, new DateOnly(2026, 12, 1), Today);
        Assert.Equal(CourtOrders.Confirmed, order.Status);
        Assert.Equal(confirmed, order.ScopeVersion);
        Assert.Equal(Supervisor, order.ConfirmedByUserId);
    }

    [Fact]
    public void Changing_who_or_what_a_confirmed_order_is_about_voids_the_confirmation()
    {
        foreach (var change in new Action<CourtOrder>[]
        {
            o => o.Update(Details() with { SubjectName = "Someone Else" }, null, Today),
            o => o.Update(Details() with { SubjectDateOfBirth = new DateOnly(1991, 4, 12) }, null, Today),
            o => o.Update(Details() with { CauseNumber = "CR-2025-99999" }, null, Today),
            o => o.Update(Details(returnOnly: true), null, Today),
            o => o.AddMatter(new CourtOrderMatterDetails("Criminal trespass", new DateOnly(2025, 3, 9), null, null, null, null), Today),
            o => { var extra = o.AddMatter(new CourtOrderMatterDetails("Evading arrest", new DateOnly(2025, 3, 9), null, null, null, null), Today); o.Confirm(o.ScopeVersion, Supervisor, true, Now); o.ClearDomainEvents(); o.RemoveMatter(extra); },
        })
        {
            var order = Scoped();
            order.Confirm(order.ScopeVersion, Supervisor, true, Now);
            var confirmed = order.ScopeVersion;
            order.ClearDomainEvents();

            change(order);

            Assert.Equal(CourtOrders.Scoped, order.Status); // still declared; it waits for its second person again
            Assert.Null(order.ConfirmedByUserId);
            Assert.Null(order.ConfirmedAtUtc);
            Assert.NotNull(order.ScopedByUserId);
            Assert.NotEqual(confirmed, order.ScopeVersion);
            Assert.Contains(order.DomainEvents, e => e is CourtOrderStatusChangedDomainEvent { From: CourtOrders.Confirmed, To: CourtOrders.Scoped });
            Assert.Equal("court-order.scope.stale", Code(() => order.Confirm(confirmed, Supervisor, true, Now)));
            order.Confirm(order.ScopeVersion, Supervisor, true, Now);
            Assert.Equal(CourtOrders.Confirmed, order.Status);
        }
    }

    [Fact]
    public void An_order_on_hold_cannot_be_confirmed_and_its_date_does_not_move()
    {
        var order = Scoped();
        var due = order.DueOn;

        Assert.Equal("court-order.note", Code(() => order.Hold(CourtOrders.OtherHold, null, Clerk, Now)));
        Assert.Equal("court-order.hold", Code(() => order.Hold("Because", null, Clerk, Now)));
        order.Hold(CourtOrders.AppealPending, null, Clerk, Now);
        Assert.True(order.IsOnHold);
        Assert.Equal(due, order.DueOn);
        Assert.Equal("court-order.hold", Code(() => order.Confirm(order.ScopeVersion, Supervisor, true, Now)));
        Assert.Equal("court-order.hold", Code(() => order.Hold(CourtOrders.LitigationHold, null, Clerk, Now)));

        order.ReleaseHold();
        order.Confirm(order.ScopeVersion, Supervisor, true, Now);
        Assert.Equal("court-order.hold", Code(order.ReleaseHold));
    }

    [Fact]
    public void One_person_cannot_close_an_order_as_no_records()
    {
        var order = Log();

        order.ProposeClose(CourtOrders.NoRecords, "Searched by name, date of birth and arrest date.", Clerk, Now);
        Assert.Equal(CourtOrders.Received, order.Status); // nothing has happened yet
        Assert.Equal(CourtOrders.NoRecords, order.ProposedOutcome);
        Assert.Equal("court-order.second-person", Code(() => order.ConfirmClose(CourtOrders.NoRecords, Clerk, anotherUserRequired: true, Now)));
        Assert.Equal("court-order.scope.stale", Code(() => order.ConfirmClose(CourtOrders.Withdrawn, Supervisor, true, Now)));

        order.ConfirmClose(CourtOrders.NoRecords, Supervisor, true, Now);
        Assert.Equal(CourtOrders.NoRecords, order.Status);
        Assert.False(order.IsOpen);
        Assert.Equal(Supervisor, order.ClosedByUserId);
        Assert.Null(order.ProposedOutcome);
        Assert.Equal("court-order.status", Code(() => order.AddMatter(new CourtOrderMatterDetails("Another matter", null, null, null, null, null), Today)));
    }

    [Fact]
    public void A_proposed_close_is_cleared_by_any_change_to_the_order_and_can_be_cancelled()
    {
        var order = Log();
        order.ProposeClose(CourtOrders.CannotIdentify, "No arrest on that date.", Clerk, Now);
        order.AddScopeLine(CourtOrders.ArrestRecord, Guid.NewGuid(), 41, CourtOrders.Remove, null, null, null, Clerk, Now);
        Assert.Null(order.ProposedOutcome);
        Assert.Equal("court-order.status", Code(() => order.ConfirmClose(CourtOrders.CannotIdentify, Supervisor, true, Now)));

        // With a record in scope the order cannot be closed as holding none.
        Assert.Equal("court-order.scope", Code(() => order.ProposeClose(CourtOrders.NoRecords, null, Clerk, Now)));

        order.ProposeClose(CourtOrders.Withdrawn, "Logged twice.", Clerk, Now);
        order.CancelProposedClose();
        Assert.Null(order.ProposedOutcome);
        Assert.Equal("court-order.status", Code(order.CancelProposedClose));
    }

    [Fact]
    public void Withdrawing_needs_a_reason_and_a_second_person_except_for_a_petition_that_never_became_an_order()
    {
        var order = Scoped();
        Assert.Equal("court-order.note", Code(() => order.ProposeClose(CourtOrders.Withdrawn, null, Clerk, Now)));
        order.ProposeClose(CourtOrders.Withdrawn, "Reversed on appeal.", Clerk, Now);
        Assert.Equal(CourtOrders.Scoped, order.Status);
        order.ConfirmClose(CourtOrders.Withdrawn, Supervisor, true, Now);
        Assert.Equal(CourtOrders.Withdrawn, order.Status);

        var petition = Log(noticeOnly: true);
        petition.ProposeClose(CourtOrders.Withdrawn, "Petition denied at the hearing.", Clerk, Now);
        Assert.Equal(CourtOrders.Withdrawn, petition.Status);
    }

    [Fact]
    public void A_corrected_order_reopens_one_the_court_was_told_could_not_be_matched_and_restarts_its_clock()
    {
        var order = Log(CourtOrderKinds.TexasJuvenileSealing);
        order.ProposeClose(CourtOrders.CannotIdentify, null, Clerk, Now);
        order.ConfirmClose(CourtOrders.CannotIdentify, Supervisor, true, Now);
        Assert.Equal(CourtOrders.CannotIdentify, order.Status);

        order.ReceiveOrder(Receipt(new DateOnly(2026, 11, 27)), 30, Today, Clerk, Now);

        Assert.Equal(CourtOrders.Received, order.Status);
        Assert.Equal(new DateOnly(2027, 1, 27), order.StatutoryDueOn);
        Assert.Null(order.ClosedAtUtc);
    }

    [Fact]
    public void A_stale_version_is_refused()
    {
        var order = Log();
        order.EnsureVersion(null);
        order.EnsureVersion(order.ContentVersion);
        Assert.Throws<RecordVersionConflictException>(() => order.EnsureVersion(Guid.NewGuid()));
    }
}
