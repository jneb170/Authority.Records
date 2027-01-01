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
        // Carrying out says the effect (what the order did, never its kind) and how many records it had (D31).
        string[] own = ["OrderId", "Year", "Number", "Status", "What", "From", "To", "Effect", "LineCount"];
        string[] inherited = typeof(DomainEvent).GetProperties().Select(p => p.Name).ToArray();
        Assert.All(events, e => Assert.All(e.GetProperties().Select(p => p.Name), name => Assert.Contains(name, own.Concat(inherited))));
    }

    [Fact]
    public void A_corrected_order_asks_for_what_was_answered_against_its_scope_again_while_the_scope_is_open_too()
    {
        // What somebody said of a text of a record that stays is held against the scope's version (D23, B8). A scope opened again keeps it.
        var order = Log();
        order.AddScopeLine(CourtOrders.ArrestRecord, Guid.NewGuid(), 41, CourtOrders.Remove, null, null, null, Clerk, Now);
        order.DeclareScopeComplete(Clerk, Now, undecidedCandidates: 0);
        order.Confirm(order.ScopeVersion, Supervisor, anotherUserRequired: true, Now, undecidedCandidates: 0);
        var answered = order.ScopeVersion;
        order.ReopenScope();
        Assert.Equal((CourtOrders.Received, answered), (order.Status, order.ScopeVersion));

        // A date that says nothing of whom or what the order reaches leaves it; what the order says does not.
        order.Update(Details(), new DateOnly(2027, 2, 1), Today);
        Assert.Equal(answered, order.ScopeVersion);
        order.Update(Details(court: "District Court 147"), null, Today);
        Assert.NotEqual(answered, order.ScopeVersion);
        var corrected = order.ScopeVersion;
        order.AddMatter(new CourtOrderMatterDetails("Evading arrest", new DateOnly(2025, 3, 9), null, null, null, null), Today);
        Assert.NotEqual(corrected, order.ScopeVersion);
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
        order.AnswerEvidence(CourtOrders.EvidenceToDo, Clerk, Now);

        var changes = order.DomainEvents.OfType<CourtOrderChangedDomainEvent>().Select(e => e.What).ToList();
        Assert.Equal(["record added to scope", "put on hold", "hold released", "details corrected", "date set", "what it says of evidence answered"], changes);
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
    [InlineData(CourtOrders.Inspect, CourtOrders.ArrestRecord, false, new[] { CourtOrders.Inspect })]
    [InlineData(CourtOrders.Inspect, CourtOrders.CitationRecord, false, new[] { CourtOrders.Inspect })]
    [InlineData(CourtOrders.Inspect, CourtOrders.IncidentRecord, false, new[] { CourtOrders.Inspect })]
    [InlineData(CourtOrders.Inspect, CourtOrders.CaseRecord, false, new[] { CourtOrders.Inspect })]
    [InlineData(CourtOrders.Inspect, CourtOrders.NameRecord, false, new string[0])]
    [InlineData(CourtOrders.Inspect, CourtOrders.FieldContactRecord, false, new string[0])] // no print of a field contact
    [InlineData(CourtOrders.ReIdentify, CourtOrders.NameRecord, false, new[] { CourtOrders.Remove })]
    [InlineData(CourtOrders.Restrict, CourtOrders.IncidentRecord, false, new[] { CourtOrders.Restrict })]
    [InlineData(CourtOrders.Restrict, CourtOrders.NameRecord, false, new string[0])]
    [InlineData(CourtOrders.Seal, CourtOrders.ArrestRecord, false, new[] { CourtOrders.Seal, CourtOrders.Exempt })]
    [InlineData(CourtOrders.Seal, CourtOrders.NameRecord, false, new string[0])]
    [InlineData(CourtOrders.Remove, "Warrant", false, new string[0])]
    [InlineData(CourtOrders.Seal, "Warrant", false, new string[0])]
    [InlineData(CourtOrders.Seal, CourtOrders.FieldContactRecord, false, new[] { CourtOrders.Seal, CourtOrders.Exempt })]
    [InlineData(CourtOrders.Remove, CourtOrders.FieldContactRecord, false, new string[0])]
    [InlineData(CourtOrders.ReIdentify, CourtOrders.FieldContactRecord, false, new string[0])]
    [InlineData(CourtOrders.Restrict, CourtOrders.FieldContactRecord, false, new string[0])]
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
        Assert.Equal(CourtOrders.InvolvementCode, Code(() =>
            order.AddScopeLine(CourtOrders.IncidentRecord, incident, 9, CourtOrders.Obliterate, person, "It is also a victim's report.", null, Clerk, Now)));
        var lineId = order.AddScopeLine(CourtOrders.IncidentRecord, incident, 9, CourtOrders.Obliterate, person, "It is also a victim's report.", null, Clerk, Now,
            involvementIds: [Guid.NewGuid()]);
        var line = Assert.Single(order.ScopeLines);
        Assert.Equal(person, line.PersonNameId);

        // The order cannot become return-only while a line is to be obliterated.
        Assert.Equal("court-order.disposition", Code(() => order.Update(Details(returnOnly: true), null, Today)));
        order.ChangeScopeLine(lineId, CourtOrders.Remove, person, null, null);
        Assert.Null(Assert.Single(order.ScopeLines).PersonNameId); // a removed record names no person
        order.Update(Details(returnOnly: true), null, Today);
        Assert.Equal("court-order.disposition", Code(() =>
            order.ChangeScopeLine(lineId, CourtOrders.Obliterate, person, "Shared.", null, involvementIds: [Guid.NewGuid()])));
    }

    [Fact]
    public void A_line_that_takes_a_person_out_of_a_report_names_which_of_their_entries_go_and_no_other_line_does()
    {
        var order = Log();
        var (person, suspect, witness) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        Guid Add(string recordType, string disposition, params Guid[]? entries) => order.AddScopeLine(
            recordType, Guid.NewGuid(), 9, disposition, person, disposition == CourtOrders.Obliterate ? "Shared." : null, null, Clerk, Now, involvementIds: entries);
        List<Guid> Of(Guid line) => order.ScopeLines.Single(l => l.Id == line).Involvements.Select(i => i.InvolvementId).ToList();

        Assert.Equal(CourtOrders.InvolvementCode, Code(() => Add(CourtOrders.IncidentRecord, CourtOrders.Obliterate, null)));
        Assert.Equal(CourtOrders.InvolvementCode, Code(() => Add(CourtOrders.IncidentRecord, CourtOrders.Obliterate, suspect, Guid.Empty)));
        Assert.Equal(CourtOrders.InvolvementCode, Code(() => Add(
            CourtOrders.IncidentRecord, CourtOrders.Obliterate, [.. Enumerable.Range(0, CourtOrders.MaxLineInvolvements + 1).Select(_ => Guid.NewGuid())])));
        Assert.Empty(order.ScopeLines);

        var line = Add(CourtOrders.IncidentRecord, CourtOrders.Obliterate, suspect, suspect, witness);
        Assert.Equal([suspect, witness], Of(line));
        Assert.Empty(Of(Add(CourtOrders.IncidentRecord, CourtOrders.Obliterate))); // said, and not left out: the person has none on it
        // A case has no entries of its own, and a record that goes whole goes with all of them.
        Assert.Empty(Of(Add(CourtOrders.CaseRecord, CourtOrders.Obliterate, suspect)));
        Assert.Empty(Of(Add(CourtOrders.IncidentRecord, CourtOrders.Remove, suspect)));

        // What the line says is replaced whole, and a scope that says something else is another scope.
        var (kept, scope) = (order.ScopeLines.Single(l => l.Id == line).Involvements[0], order.ScopeVersion);
        order.ChangeScopeLine(line, CourtOrders.Obliterate, person, "Shared.", null, involvementIds: [suspect]);
        Assert.Same(kept, Assert.Single(order.ScopeLines.Single(l => l.Id == line).Involvements));
        Assert.NotEqual(scope, order.ScopeVersion);
        order.ChangeScopeLine(line, CourtOrders.Remove, null, null, null);
        Assert.Empty(Of(line));
    }

    [Fact]
    public void An_order_that_took_a_person_out_of_a_report_is_carried_out_again_only_as_what_it_was()
    {
        var order = Scoped();
        order.AddScopeLine(CourtOrders.IncidentRecord, Guid.NewGuid(), 9, CourtOrders.Obliterate, Guid.NewGuid(), "Shared.", null, Clerk, Now,
            involvementIds: [Guid.NewGuid()]);
        Ready(order);
        var (arrest, report) = (LineOf(order, CourtOrders.ArrestRecord), LineOf(order, CourtOrders.IncidentRecord));

        Assert.False(order.WasCarriedOutAs([arrest.Id])); // the journal would have the other line too
        // Decided another way after the backup: the journal's order is not this one.
        Assert.False(order.WasCarriedOutAs(new Dictionary<Guid, string> { [arrest.Id] = CourtOrders.Remove, [report.Id] = CourtOrders.Remove }, None));
        Assert.True(order.WasCarriedOutAs(new Dictionary<Guid, string> { [arrest.Id] = CourtOrders.Remove, [report.Id] = CourtOrders.Obliterate }, None));

        order.CarryOutAgain([arrest.Id, report.Id], Removed(arrest).Concat(Removed(report)).ToDictionary(), None, Now);

        Assert.Equal(CourtOrders.CarriedOut, order.Status);
        Assert.All(order.ScopeLines, l => Assert.NotNull(l.JournalEntryId));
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

    // ---- Mistaken identity (D17) ----

    private static readonly CourtOrderIdentity GaveAName = new(CourtOrders.GivenFalsely);
    private static readonly string Read = new('a', CourtOrders.DigestLength);

    /// <summary>An order for mistaken identity with one line, on which <paramref name="person"/> was wrongly named.</summary>
    private static (CourtOrder Order, CourtOrderScopeLine Line) Mistaken(
        Guid person, CourtOrderIdentity? identity = null, string recordType = CourtOrders.ArrestRecord)
    {
        var order = Log(CourtOrderKinds.TexasExpunctionIdentity);
        order.AddScopeLine(recordType, Guid.NewGuid(), 41, CourtOrders.ReIdentify, person, null, null, Clerk, Now,
            involvementIds: recordType == CourtOrders.IncidentRecord ? [Guid.NewGuid()] : null, identity: identity ?? GaveAName);
        return (order, Assert.Single(order.ScopeLines));
    }

    private static CourtOrderRowChoice Choice(Guid row, string decision, char read = 'a') => new(row, new string(read, CourtOrders.DigestLength), decision);

    [Fact]
    public void Taking_a_wrongly_named_person_off_a_record_says_whom_and_how_it_happened()
    {
        var order = Log(CourtOrderKinds.TexasExpunctionIdentity);
        void Add(Guid? person, CourtOrderIdentity? identity) => order.AddScopeLine(
            CourtOrders.ArrestRecord, Guid.NewGuid(), 41, CourtOrders.ReIdentify, person, null, null, Clerk, Now, identity: identity);

        Assert.Equal("court-order.person", Code(() => Add(null, GaveAName)));
        Assert.Equal(CourtOrders.IdentityCode, Code(() => Add(Guid.NewGuid(), null)));
        Assert.Equal(CourtOrders.IdentityCode, Code(() => Add(Guid.NewGuid(), new CourtOrderIdentity(null))));
        Assert.Equal(CourtOrders.IdentityCode, Code(() => Add(Guid.NewGuid(), new CourtOrderIdentity("Unknown"))));
        Assert.Empty(order.ScopeLines);

        foreach (var basis in CourtOrders.IdentityBases)
            Add(Guid.NewGuid(), new CourtOrderIdentity(basis));
        Assert.Equal(CourtOrders.IdentityBases, order.ScopeLines.Select(l => l.IdentityBasis));
        Assert.All(order.ScopeLines, l => Assert.Null(l.SubstituteNameId)); // nobody knows who it was: the place is left empty
    }

    [Fact]
    public void Whoever_takes_the_persons_place_is_somebody_else()
    {
        var person = Guid.NewGuid();
        Assert.Equal(CourtOrders.SubstituteCode, Code(() => Mistaken(person, GaveAName with { SubstituteNameId = person })));
        Assert.Equal(CourtOrders.SubstituteCode, Code(() => Mistaken(person, GaveAName with { SubstituteNameId = Guid.Empty })));

        var substitute = Guid.NewGuid();
        var (order, line) = Mistaken(person, GaveAName with { SubstituteNameId = substitute });
        Assert.Equal(substitute, line.SubstituteNameId);
        Assert.Equal(CourtOrders.SubstituteCode, Code(() => order.ChangeScopeLine(
            line.Id, CourtOrders.ReIdentify, substitute, null, null, identity: GaveAName with { SubstituteNameId = substitute })));
        Assert.Equal(person, line.PersonNameId);
    }

    [Fact]
    public void A_name_record_the_order_removes_cannot_take_the_persons_place()
    {
        var (person, substitute) = (Guid.NewGuid(), Guid.NewGuid());
        var (order, line) = Mistaken(person);
        order.AddScopeLine(CourtOrders.NameRecord, substitute, 88, CourtOrders.Remove, null, null, null, Clerk, Now);

        Assert.True(order.RemovesName(substitute));
        Assert.False(order.RemovesName(person));
        Assert.Equal(CourtOrders.SubstituteCode, Code(() => order.ChangeScopeLine(
            line.Id, CourtOrders.ReIdentify, person, null, null, identity: GaveAName with { SubstituteNameId = substitute })));
        Assert.Null(line.SubstituteNameId);
    }

    [Fact]
    public void Only_an_arrest_says_whether_its_protection_order_named_the_wrong_person()
    {
        var said = GaveAName with { ProtectionOrderNamedWrongPerson = true };
        Assert.True(Mistaken(Guid.NewGuid(), said).Line.ProtectionOrderNamedWrongPerson);
        Assert.Null(Mistaken(Guid.NewGuid(), said, CourtOrders.CitationRecord).Line.ProtectionOrderNamedWrongPerson);
        Assert.Null(Mistaken(Guid.NewGuid(), said, CourtOrders.IncidentRecord).Line.ProtectionOrderNamedWrongPerson);
    }

    [Fact]
    public void Nothing_of_a_mistaken_identity_stays_on_a_line_of_another_disposition()
    {
        // No kind of today has both, so the line is one of another disposition from the start.
        var order = Log();
        order.AddScopeLine(CourtOrders.ArrestRecord, Guid.NewGuid(), 41, CourtOrders.Remove, null, null, null, Clerk, Now,
            identity: new CourtOrderIdentity(CourtOrders.ClericalError, Guid.NewGuid(), true));

        var line = Assert.Single(order.ScopeLines);
        Assert.Equal((null, null, null), (line.IdentityBasis, line.SubstituteNameId, line.ProtectionOrderNamedWrongPerson));
        Assert.Equal(CourtOrders.RowsCode, Code(() => order.DecideRows(line.Id, [Choice(Guid.NewGuid(), CourtOrders.KeepRow)])));
    }

    [Fact]
    public void A_wrongly_named_person_is_taken_off_a_report_entry_by_entry()
    {
        var order = Log(CourtOrderKinds.TexasExpunctionIdentity);
        Assert.Equal(CourtOrders.InvolvementCode, Code(() => order.AddScopeLine(
            CourtOrders.IncidentRecord, Guid.NewGuid(), 9, CourtOrders.ReIdentify, Guid.NewGuid(), null, null, Clerk, Now, identity: GaveAName)));
        var (entry, line) = (Guid.NewGuid(), Guid.Empty);
        line = order.AddScopeLine(CourtOrders.IncidentRecord, Guid.NewGuid(), 9, CourtOrders.ReIdentify, Guid.NewGuid(), null, null, Clerk, Now,
            involvementIds: [entry], identity: GaveAName);
        Assert.Equal(entry, Assert.Single(order.ScopeLines.Single(l => l.Id == line).Involvements).InvolvementId);
    }

    [Fact]
    public void Each_detail_is_named_once_with_what_was_read_and_moves_only_to_somebody()
    {
        var person = Guid.NewGuid();
        var (order, line) = Mistaken(person);
        var row = Guid.NewGuid();
        void Refused(params CourtOrderRowChoice[] choices) => Assert.Equal(CourtOrders.RowsCode, Code(() => order.DecideRows(line.Id, choices)));

        Refused();
        Refused(Choice(Guid.Empty, CourtOrders.KeepRow));
        Refused(new CourtOrderRowChoice(row, "abc", CourtOrders.KeepRow));
        Refused(Choice(row, CourtOrders.KeepRow), Choice(row, CourtOrders.DeleteRow));
        Refused(Choice(row, "Hide"));
        Refused(Choice(row, CourtOrders.MoveRow)); // the line names nobody to move it to
        Refused([.. Enumerable.Range(0, CourtOrders.MaxLineRows + 1).Select(_ => Choice(Guid.NewGuid(), CourtOrders.KeepRow))]);
        Assert.Empty(line.RowDecisions);

        order.ChangeScopeLine(line.Id, CourtOrders.ReIdentify, person, null, null, identity: GaveAName with { SubstituteNameId = Guid.NewGuid() });
        order.DecideRows(line.Id, [Choice(row, CourtOrders.MoveRow)]);
        var decided = Assert.Single(line.RowDecisions);
        Assert.Equal((line.Id, row, CourtOrders.MoveRow, Read), (decided.LineId, decided.RowId, decided.Decision, decided.Digest));

        order.DecideRows(line.Id, [Choice(row, CourtOrders.DeleteRow, read: 'b')]); // the last word holds, for the content it was given on
        Assert.Same(decided, Assert.Single(line.RowDecisions));
        Assert.Equal((CourtOrders.DeleteRow, 'b'), (decided.Decision, decided.Digest[0]));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Deciding_a_detail_opens_a_scope_the_second_person_has_or_would_have_confirmed(bool confirmed)
    {
        var (order, line) = Mistaken(Guid.NewGuid());
        var row = Guid.NewGuid();
        order.DecideRows(line.Id, [Choice(row, CourtOrders.KeepRow)]);
        order.DeclareScopeComplete(Clerk, Now, undecidedCandidates: 0);
        if (confirmed)
            order.Confirm(order.ScopeVersion, Supervisor, anotherUserRequired: true, Now, undecidedCandidates: 0);
        var (status, scope) = (order.Status, order.ScopeVersion);

        order.DecideRows(line.Id, [Choice(row, CourtOrders.KeepRow)]); // said already: nothing to confirm again
        Assert.Equal((status, scope), (order.Status, order.ScopeVersion));

        order.DecideRows(line.Id, [Choice(row, CourtOrders.DeleteRow)]);
        Assert.Equal(CourtOrders.Received, order.Status);
        Assert.NotEqual(scope, order.ScopeVersion);
        Assert.Null(order.ConfirmedByUserId);
    }

    [Fact]
    public void What_was_decided_about_the_details_holds_only_for_the_same_people_and_the_same_mistake()
    {
        var (person, substitute) = (Guid.NewGuid(), Guid.NewGuid());
        var identity = GaveAName with { SubstituteNameId = substitute };

        int LeftAfter(Guid thenPerson, CourtOrderIdentity thenIdentity, string? note = null)
        {
            var (order, line) = Mistaken(person, identity);
            order.DecideRows(line.Id, [Choice(Guid.NewGuid(), CourtOrders.MoveRow)]);
            order.ChangeScopeLine(line.Id, CourtOrders.ReIdentify, thenPerson, note, null, identity: thenIdentity);
            return line.RowDecisions.Count;
        }

        Assert.Equal(1, LeftAfter(person, identity, "Told the court clerk."));
        Assert.Equal(1, LeftAfter(person, identity with { ProtectionOrderNamedWrongPerson = true }));
        Assert.Equal(0, LeftAfter(Guid.NewGuid(), identity));
        Assert.Equal(0, LeftAfter(person, identity with { Basis = CourtOrders.ClericalError }));
        Assert.Equal(0, LeftAfter(person, identity with { SubstituteNameId = Guid.NewGuid() }));
        Assert.Equal(0, LeftAfter(person, identity with { SubstituteNameId = null }));
    }

    [Fact]
    public void A_line_from_before_the_question_was_asked_has_to_answer_it_before_anybody_approves_it()
    {
        var (order, line) = Mistaken(Guid.NewGuid());
        order.DeclareScopeComplete(Clerk, Now, undecidedCandidates: 0);
        Unsay(line);
        Assert.Equal(CourtOrders.IdentityCode, Code(() => order.Confirm(order.ScopeVersion, Supervisor, anotherUserRequired: true, Now, undecidedCandidates: 0)));

        order.ReopenScope();
        Assert.Equal(CourtOrders.IdentityCode, Code(() => order.DeclareScopeComplete(Clerk, Now, undecidedCandidates: 0)));
        // Nor is a detail decided before: the answer would clear it again.
        Assert.Equal(CourtOrders.IdentityCode, Code(() => order.DecideRows(line.Id, [Choice(Guid.NewGuid(), CourtOrders.KeepRow)])));
        order.ChangeScopeLine(line.Id, CourtOrders.ReIdentify, line.PersonNameId, null, null, identity: GaveAName);
        order.DeclareScopeComplete(Clerk, Now, undecidedCandidates: 0);
        Assert.Equal(CourtOrders.Scoped, order.Status);

        // As the database holds a line of PR 2, which had no such column.
        static void Unsay(CourtOrderScopeLine line) =>
            typeof(CourtOrderScopeLine).GetProperty(nameof(CourtOrderScopeLine.IdentityBasis))!.SetValue(line, null);
    }

    [Fact]
    public void A_closed_order_decides_no_more_details()
    {
        var (order, line) = Mistaken(Guid.NewGuid());
        order.ProposeClose(CourtOrders.Withdrawn, "The court set it aside.", Clerk, Now, undecidedCandidates: 0);
        order.ConfirmClose(CourtOrders.Withdrawn, Supervisor, anotherUserRequired: true, Now, undecidedCandidates: 0);

        Assert.Equal("court-order.status", Code(() => order.DecideRows(line.Id, [Choice(Guid.NewGuid(), CourtOrders.KeepRow)])));
    }

    // ---- Two people (D6, D32) ----

    private static CourtOrder Scoped()
    {
        var order = Log();
        order.AddScopeLine(CourtOrders.ArrestRecord, Guid.NewGuid(), 41, CourtOrders.Remove, null, null, null, Clerk, Now);
        order.DeclareScopeComplete(Clerk, Now, undecidedCandidates: 0);
        return order;
    }

    [Fact]
    public void A_scope_needs_a_record_and_is_confirmed_by_someone_else_at_the_version_they_read()
    {
        var empty = Log();
        Assert.Equal("court-order.scope", Code(() => empty.DeclareScopeComplete(Clerk, Now, undecidedCandidates: 0)));

        var order = Scoped();
        Assert.Equal(CourtOrders.Scoped, order.Status);
        Assert.Equal("court-order.second-person", Code(() => order.Confirm(order.ScopeVersion, Clerk, anotherUserRequired: true, Now, undecidedCandidates: 0)));
        Assert.Equal("court-order.scope.stale", Code(() => order.Confirm(Guid.NewGuid(), Supervisor, anotherUserRequired: true, Now, undecidedCandidates: 0)));

        order.Confirm(order.ScopeVersion, Supervisor, anotherUserRequired: true, Now, undecidedCandidates: 0);
        Assert.Equal(CourtOrders.Confirmed, order.Status);
        Assert.Equal(Supervisor, order.ConfirmedByUserId);
        Assert.Equal("court-order.status", Code(() => order.Confirm(order.ScopeVersion, Supervisor, true, Now, undecidedCandidates: 0)));
    }

    [Fact]
    public void A_declared_scope_always_has_a_matter_to_be_judged_against()
    {
        var order = Log();
        var only = order.Matters.Single().Id;
        order.AddScopeLine(CourtOrders.ArrestRecord, Guid.NewGuid(), 41, CourtOrders.Remove, null, null, null, Clerk, Now);

        order.RemoveMatter(only);
        Assert.Equal("court-order.matter", Code(() => order.DeclareScopeComplete(Clerk, Now, undecidedCandidates: 0)));

        var matter = order.AddMatter(new CourtOrderMatterDetails("Theft of property", new DateOnly(2025, 3, 9), null, null, null, null), Today);
        order.DeclareScopeComplete(Clerk, Now, undecidedCandidates: 0);
        order.Confirm(order.ScopeVersion, Supervisor, true, Now, undecidedCandidates: 0);

        // Taking the last matter out opens the scope again, so it cannot stay declared or confirmed without one.
        order.RemoveMatter(matter);
        Assert.Equal(CourtOrders.Received, order.Status);
        Assert.Equal("court-order.matter", Code(() => order.DeclareScopeComplete(Clerk, Now, undecidedCandidates: 0)));
    }

    [Fact]
    public void A_records_unit_of_one_may_confirm_its_own_scope_when_the_agency_allows_it()
    {
        var order = Scoped();
        order.Confirm(order.ScopeVersion, Clerk, anotherUserRequired: false, Now, undecidedCandidates: 0);
        Assert.Equal(CourtOrders.Confirmed, order.Status);
    }

    [Fact]
    public void Changing_the_scope_after_it_was_confirmed_voids_the_confirmation()
    {
        var order = Scoped();
        var confirmedVersion = order.ScopeVersion;
        order.Confirm(confirmedVersion, Supervisor, true, Now, undecidedCandidates: 0);

        order.AddScopeLine(CourtOrders.CitationRecord, Guid.NewGuid(), 12, CourtOrders.Remove, null, null, null, Clerk, Now);

        Assert.Equal(CourtOrders.Received, order.Status);
        Assert.NotEqual(confirmedVersion, order.ScopeVersion);
        Assert.Null(order.ConfirmedByUserId);
        Assert.Null(order.ScopedByUserId);
        Assert.Equal("court-order.status", Code(() => order.Confirm(order.ScopeVersion, Supervisor, true, Now, undecidedCandidates: 0)));

        order.DeclareScopeComplete(Clerk, Now, undecidedCandidates: 0);
        order.ReopenScope();
        Assert.Equal(CourtOrders.Received, order.Status);
        Assert.Equal("court-order.status", Code(order.ReopenScope));
    }

    [Fact]
    public void Correcting_what_the_order_says_opens_a_declared_or_confirmed_scope_again()
    {
        foreach (var confirmFirst in new[] { false, true })
        {
            foreach (var change in new Action<CourtOrder>[]
            {
                o => o.Update(Details() with { SubjectName = "Someone Else" }, null, Today),
                o => o.Update(Details() with { SubjectDateOfBirth = new DateOnly(1991, 4, 12) }, null, Today),
                o => o.Update(Details() with { CauseNumber = "CR-2025-99999" }, null, Today),
                o => o.Update(Details(court: "County Court at Law No. 5"), null, Today),
                o => o.Update(Details(returnOnly: true), null, Today),
                o => o.AddMatter(new CourtOrderMatterDetails("Criminal trespass", new DateOnly(2025, 3, 9), null, null, null, null), Today),
                o => o.RemoveMatter(o.Matters.First().Id),
            })
            {
                var order = Scoped();
                if (confirmFirst)
                    order.Confirm(order.ScopeVersion, Supervisor, true, Now, undecidedCandidates: 0);
                var read = order.ScopeVersion;
                var from = order.Status;
                order.ClearDomainEvents();

                change(order);

                // As after a change to the scope: nobody has judged the scope against the order as it now reads.
                Assert.Equal(CourtOrders.Received, order.Status);
                Assert.Null(order.ScopedByUserId);
                Assert.Null(order.ConfirmedByUserId);
                Assert.Null(order.ConfirmedAtUtc);
                Assert.NotEqual(read, order.ScopeVersion);
                Assert.Contains(order.DomainEvents, e => e is CourtOrderStatusChangedDomainEvent s && s.From == from && s.To == CourtOrders.Received);
                Assert.Equal("court-order.status", Code(() => order.Confirm(read, Supervisor, true, Now, undecidedCandidates: 0)));
                Assert.Single(order.ScopeLines); // the lines stay; the scope is declared again
            }
        }
    }

    [Fact]
    public void The_day_an_order_became_final_and_a_hearing_date_open_nothing()
    {
        // The final date is typed later, often after the scope was confirmed, and says nothing about which records.
        var order = Scoped();
        var read = order.ScopeVersion;
        order.Update(Details() with { FinalOn = new DateOnly(2026, 11, 20) }, new DateOnly(2026, 12, 1), Today);
        Assert.Equal(CourtOrders.Scoped, order.Status);
        Assert.Equal(read, order.ScopeVersion);

        order.Confirm(read, Supervisor, true, Now, undecidedCandidates: 0);
        order.Update(Details() with { FinalOn = new DateOnly(2026, 11, 21) }, null, Today);
        Assert.Equal(CourtOrders.Confirmed, order.Status);
        Assert.Equal(read, order.ScopeVersion);
        Assert.Equal(Supervisor, order.ConfirmedByUserId);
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
        Assert.Equal("court-order.hold", Code(() => order.Confirm(order.ScopeVersion, Supervisor, true, Now, undecidedCandidates: 0)));
        Assert.Equal("court-order.hold", Code(() => order.Hold(CourtOrders.LitigationHold, null, Clerk, Now)));

        order.ReleaseHold();
        order.Confirm(order.ScopeVersion, Supervisor, true, Now, undecidedCandidates: 0);
        Assert.Equal("court-order.hold", Code(order.ReleaseHold));
    }

    /// <summary>The texts of the records that stay are read once it is settled which records go, and not once they are gone (1.20 PR 5a).</summary>
    [Fact]
    public void Texts_are_read_for_the_confirmed_scope_only()
    {
        var order = Scoped();
        Assert.Equal("court-order.status", Code(() => order.EnsureTextsCanBeReviewed()));

        order.Confirm(order.ScopeVersion, Supervisor, true, Now, undecidedCandidates: 0);
        order.EnsureTextsCanBeReviewed(); // not final yet: the reading can begin
        order.EnsureTextsCanBeReviewed(order.ScopeVersion);
        Assert.Equal("court-order.scope.stale", Code(() => order.EnsureTextsCanBeReviewed(Guid.NewGuid())));

        order.Hold(CourtOrders.AppealPending, null, Clerk, Now);
        order.EnsureTextsCanBeReviewed(order.ScopeVersion); // reading changes no record

        order.ReleaseHold();
        order.AwaitRemovalAgain(order.ScopeLines.Select(l => l.Id).ToList(), Now);
        Assert.Equal("court-order.status", Code(() => order.EnsureTextsCanBeReviewed()));
    }

    [Fact]
    public void An_order_is_carried_out_only_once_confirmed_final_and_off_hold()
    {
        var final = new DateOnly(2026, 11, 20);
        var order = Scoped();
        Assert.Equal("court-order.status", Code(() => order.EnsureReadyToCarryOut(Today)));

        order.Confirm(order.ScopeVersion, Supervisor, true, Now, undecidedCandidates: 0);
        Assert.Equal("court-order.date", Code(() => order.EnsureReadyToCarryOut(Today))); // no date it became final
        order.Update(Details() with { FinalOn = final }, null, Today);
        order.EnsureReadyToCarryOut(Today);
        order.EnsureReadyToCarryOut(final); // on the day itself
        Assert.Equal("court-order.date", Code(() => order.EnsureReadyToCarryOut(final.AddDays(-1))));

        order.Hold(CourtOrders.AppealPending, null, Clerk, Now);
        Assert.Equal("court-order.hold", Code(() => order.EnsureReadyToCarryOut(Today)));
        order.ReleaseHold();
        order.EnsureReadyToCarryOut(Today);
    }

    /// <summary>A confirmed, final order with one arrest to remove, and that line.</summary>
    private static (CourtOrder Order, CourtOrderScopeLine Line) Ready()
    {
        var order = Ready(Scoped());
        return (order, Assert.Single(order.ScopeLines));
    }

    private static CourtOrder Ready(CourtOrder order)
    {
        order.Update(Details() with { FinalOn = new DateOnly(2026, 11, 20) }, null, Today);
        if (order.Status != CourtOrders.Scoped)
            order.DeclareScopeComplete(Clerk, Now, undecidedCandidates: 0);
        order.Confirm(order.ScopeVersion, Supervisor, true, Now, undecidedCandidates: 0);
        return order;
    }

    private static Dictionary<Guid, CourtOrderLineRemoval> Removed(CourtOrderScopeLine line, bool wasRestricted = false) =>
        new() { [line.Id] = new CourtOrderLineRemoval(Guid.NewGuid(), wasRestricted) };

    [Fact]
    public void Carrying_out_marks_every_line_done_with_its_journal_entry_and_raises_one_event_that_names_no_record()
    {
        var (order, line) = Ready();
        order.ClearDomainEvents();
        var removals = Removed(line, wasRestricted: true);

        order.CarryOut(order.ScopeVersion, Today, removals, filesToDelete: false, Supervisor, Now);

        Assert.Equal(CourtOrders.CarriedOut, order.Status);
        Assert.Equal((Now, Supervisor), (order.CarriedOutAtUtc, order.CarriedOutByUserId));
        Assert.Equal(((DateTime?)Now, (Guid?)removals[line.Id].JournalEntryId, true), (line.DoneAtUtc, line.JournalEntryId, line.WasRestricted));
        var said = Assert.IsType<CourtOrderCarriedOutDomainEvent>(Assert.Single(order.DomainEvents));
        Assert.Equal((order.Id, order.Year, order.Number, CourtOrders.Remove, 1), (said.OrderId, said.Year, said.Number, said.Effect, said.LineCount));
    }

    [Fact]
    public void An_order_a_restored_backup_brought_back_is_carried_out_again_on_the_day_the_journal_says_by_nobody_known()
    {
        var (order, line) = Ready();
        order.ClearDomainEvents();
        var removals = Removed(line);
        Assert.True(order.WasCarriedOutAs([line.Id]));

        order.CarryOutAgain([line.Id], removals, None, Now);

        Assert.Equal((CourtOrders.CarriedOut, (DateTime?)Now, (Guid?)null), (order.Status, order.CarriedOutAtUtc, order.CarriedOutByUserId));
        Assert.Equal(((DateTime?)Now, (Guid?)removals[line.Id].JournalEntryId), (line.DoneAtUtc, line.JournalEntryId));
        Assert.IsType<CourtOrderChangedDomainEvent>(Assert.Single(order.DomainEvents));
        // Once is enough: neither another check nor a person carries it out after that.
        Assert.False(order.WasCarriedOutAs([line.Id]));
        Assert.Throws<InvalidOperationException>(() => order.CarryOutAgain([line.Id], Removed(line), None, Now));
        Assert.Throws<DomainException>(() => order.CarryOut(order.ScopeVersion, Today, Removed(line), filesToDelete: false, Supervisor, Now));
    }

    private static readonly IReadOnlySet<Guid> None = new HashSet<Guid>();

    [Fact]
    public void An_order_removed_again_a_part_at_a_time_keeps_what_the_first_part_found_and_is_carried_out_with_the_last()
    {
        var order = Scoped();
        order.AddScopeLine(CourtOrders.CitationRecord, Guid.NewGuid(), 43, CourtOrders.Remove, null, null, null, Clerk, Now);
        Ready(order);
        var line = order.ScopeLines.Single(l => l.RecordType == CourtOrders.ArrestRecord);
        var second = order.ScopeLines.Single(l => l.RecordType == CourtOrders.CitationRecord);
        Guid[] all = [line.Id, second.Id];

        order.CarryOutAgain(all, Removed(line, wasRestricted: true), new HashSet<Guid>(all), Now);

        Assert.Equal((CourtOrders.Confirmed, (DateTime?)null, true), (order.Status, order.CarriedOutAtUtc, order.IsFinishedBySystem));
        Assert.Equal((true, true), (line.DoneAtUtc is not null, line.WasRestricted));
        Assert.Equal((false, true), (second.DoneAtUtc is not null, second.WasRestricted));
        Assert.True(order.WasCarriedOutAs(all));

        // By then the first record is gone, and says nothing about itself any more.
        order.CarryOutAgain(all, Removed(line).Concat(Removed(second)).ToDictionary(), None, Now);

        Assert.Equal((CourtOrders.CarriedOut, (DateTime?)Now, false), (order.Status, order.CarriedOutAtUtc, order.IsFinishedBySystem));
        Assert.All(order.ScopeLines, l => Assert.True(l.WasRestricted && l.JournalEntryId is not null));
    }

    /// <summary>A confirmed, final order that removes an arrest and a citation, with one candidate set aside.</summary>
    private static CourtOrder ReadyWithTwoLines()
    {
        var order = Scoped();
        order.AddScopeLine(CourtOrders.CitationRecord, Guid.NewGuid(), 43, CourtOrders.Remove, null, null, null, Clerk, Now);
        order.SetAside([Ref(number: 44)], CourtOrders.DifferentPerson, null, Clerk, Now);
        return Ready(order);
    }

    private static CourtOrderScopeLine LineOf(CourtOrder order, string recordType) => order.ScopeLines.Single(l => l.RecordType == recordType);

    /// <summary>The check after a restore removes the arrest again; something stands in the way of the citation.</summary>
    private static void RemoveArrestAgain(CourtOrder order)
    {
        order.CarryOutAgain(order.ScopeLines.Select(l => l.Id).ToList(), Removed(LineOf(order, CourtOrders.ArrestRecord)), None, Now);
    }

    /// <summary>What a person can do to a confirmed order, by what they would call it.</summary>
    private static readonly Dictionary<string, Action<CourtOrder>> StepsOfAPerson = new()
    {
        ["correct the details"] = o => o.Update(Details() with { FinalOn = new DateOnly(2026, 11, 20), County = "Hays" }, null, Today),
        ["correct the receipt"] = o => o.CorrectReceipt(Receipt(new DateOnly(2026, 11, 17)), 30, Today),
        ["say what it says of evidence"] = o => o.AnswerEvidence(CourtOrders.EvidenceToDo, Clerk, Now),
        ["set the date"] = o => o.SetDueOn(new DateOnly(2026, 12, 1), "Sooner."),
        ["add a matter"] = o => o.AddMatter(new CourtOrderMatterDetails("Trespass", null, null, null, null, null), Today),
        ["remove a matter"] = o => o.RemoveMatter(o.Matters[0].Id),
        ["add a line"] = o => o.AddScopeLine(CourtOrders.ArrestRecord, Guid.NewGuid(), 45, CourtOrders.Remove, null, null, null, Clerk, Now),
        ["keep the record that waits"] = o => o.ChangeScopeLine(LineOf(o, CourtOrders.CitationRecord).Id, CourtOrders.Retain, null, "Kept.", retainClosed: false),
        ["take off the line that waits"] = o => o.RemoveScopeLine(LineOf(o, CourtOrders.CitationRecord).Id),
        ["take off the line that went"] = o => o.RemoveScopeLine(LineOf(o, CourtOrders.ArrestRecord).Id),
        ["set a candidate aside"] = o => o.SetAside([Ref(number: 46)], CourtOrders.DifferentPerson, null, Clerk, Now),
        ["take a set-aside back"] = o => o.RemoveSetAside(o.SetAsides[0].Id),
        ["open the scope"] = o => o.ReopenScope(),
        ["put it on hold"] = o => o.Hold(CourtOrders.AppealPending, null, Clerk, Now),
        ["withdraw it"] = o => o.ProposeClose(CourtOrders.Withdrawn, "Reversed.", Clerk, Now, undecidedCandidates: 0),
        ["print the return package"] = o => o.EnsureReadyToCarryOut(Today),
        ["carry it out"] = o => o.CarryOut(
            o.ScopeVersion, Today, o.ScopeLines.ToDictionary(l => l.Id, _ => new CourtOrderLineRemoval(Guid.NewGuid(), false)), filesToDelete: false, Supervisor, Now),
    };

    /// <summary>Each step, on an order of which a part was removed again and on one of which nothing could be yet.</summary>
    public static TheoryData<string, bool> Steps()
    {
        var steps = new TheoryData<string, bool>();
        foreach (var step in StepsOfAPerson.Keys)
        {
            steps.Add(step, true);
            steps.Add(step, false);
        }
        return steps;
    }

    /// <summary>
    /// The order was carried out once, so nothing a person decides now can be true of it: taking a line off the scope lost the
    /// copies that left, a withdrawal said that nothing was done, and an order on hold was never finished.
    /// </summary>
    [Theory]
    [MemberData(nameof(Steps))]
    public void While_the_system_finishes_an_order_after_a_restore_nobody_changes_holds_closes_or_carries_it_out(string step, bool partGone)
    {
        StepsOfAPerson[step](ReadyWithTwoLines()); // but for the restore, it is theirs to do
        var order = ReadyWithTwoLines();
        var lines = order.ScopeLines.Select(l => l.Id).ToList();
        if (partGone)
            RemoveArrestAgain(order);
        else
            order.AwaitRemovalAgain(lines, Now);
        order.ClearDomainEvents();
        var (version, scope) = (order.ContentVersion, order.ScopeVersion);

        var refused = Assert.Throws<DomainException>(() => StepsOfAPerson[step](order));

        Assert.Equal("court-order.status", refused.Code);
        Assert.Contains("finishes the order by itself", refused.Message, StringComparison.Ordinal);
        Assert.Equal((version, scope, CourtOrders.Confirmed), (order.ContentVersion, order.ScopeVersion, order.Status));
        Assert.Empty(order.DomainEvents);

        // What is left is still the system's to do, and it can.
        order.CarryOutAgain(lines, order.ScopeLines.SelectMany(l => Removed(l)).ToDictionary(), None, Now);
        Assert.Equal((CourtOrders.CarriedOut, false, (DateTime?)null), (order.Status, order.IsFinishedBySystem, order.RemovalAwaitedSinceUtc));
    }

    [Fact]
    public void Only_an_order_as_it_was_carried_out_is_left_to_the_system_and_once()
    {
        var (order, line) = Ready();
        Assert.Throws<InvalidOperationException>(() => order.AwaitRemovalAgain([line.Id, Guid.NewGuid()], Now));
        Assert.False(order.IsFinishedBySystem);

        order.AwaitRemovalAgain([line.Id], Now);

        Assert.Equal((CourtOrders.Confirmed, (DateTime?)Now, true), (order.Status, order.RemovalAwaitedSinceUtc, order.IsFinishedBySystem));
        Assert.Throws<InvalidOperationException>(() => order.AwaitRemovalAgain([line.Id], Now));
    }

    /// <summary>The backup can have a hold that was released, or a withdrawal that was taken back, before the order was carried out.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_hold_and_a_proposed_close_in_the_backup_end_when_the_order_is_left_to_the_system(bool partGone)
    {
        var order = ReadyWithTwoLines();
        order.Hold(CourtOrders.OtherHold, "Waiting for the clerk.", Clerk, Now);
        order.ProposeClose(CourtOrders.Withdrawn, "Reversed.", Clerk, Now, undecidedCandidates: 0);

        if (partGone)
            RemoveArrestAgain(order);
        else
            order.AwaitRemovalAgain(order.ScopeLines.Select(l => l.Id).ToList(), Now);

        Assert.Null(order.ProposedOutcome);
        Assert.Equal((false, null, null, null), (order.IsOnHold, order.HoldNote, order.HeldAtUtc, order.HeldByUserId));
        Assert.Equal("court-order.status", Code(() => order.ConfirmClose(CourtOrders.Withdrawn, Supervisor, true, Now, undecidedCandidates: 0)));
        Assert.Equal("court-order.status", Code(() => order.ProposeClose(CourtOrders.NoRecords, null, Clerk, Now, undecidedCandidates: 0)));
        Assert.Equal(CourtOrders.Confirmed, order.Status);
    }

    [Theory]
    [InlineData("nothing removed")]
    [InlineData("a line it does not have")]
    [InlineData("a line nobody removed")]
    [InlineData("its scope open again")]
    public void An_order_that_is_not_as_it_was_carried_out_is_left_to_a_person(string how)
    {
        var (order, line) = Ready();
        Guid[] removed = [line.Id];
        switch (how)
        {
            case "nothing removed": removed = []; break;
            case "a line it does not have": removed = [line.Id, Guid.NewGuid()]; break;
            case "a line nobody removed": removed = [Guid.NewGuid()]; break;
            default: order.AddScopeLine(CourtOrders.ArrestRecord, Guid.NewGuid(), 42, CourtOrders.Remove, null, null, null, Clerk, Now); break;
        }

        Assert.False(order.WasCarriedOutAs(removed));
        Assert.Throws<InvalidOperationException>(() =>
            order.CarryOutAgain(removed, removed.ToDictionary(id => id, _ => new CourtOrderLineRemoval(Guid.NewGuid(), false)), None, Now));
        Assert.Null(order.CarriedOutAtUtc);
    }

    [Fact]
    public void An_order_with_files_left_to_delete_is_carried_out_only_when_the_last_is_gone_and_never_twice()
    {
        var (order, line) = Ready();
        Assert.Equal("court-order.status", Code(order.FilesDeleted));
        order.CarryOut(order.ScopeVersion, Today, Removed(line), filesToDelete: true, Supervisor, Now);
        Assert.Equal(CourtOrders.Confirmed, order.Status);

        // The records are gone: nothing about the order can be changed, held, taken back or done again meanwhile.
        Assert.Equal("court-order.status", Code(() => order.CarryOut(order.ScopeVersion, Today, Removed(line), false, Supervisor, Now)));
        Assert.Equal("court-order.status", Code(() => order.EnsureReadyToCarryOut(Today)));
        Assert.Equal("court-order.status", Code(() => order.Hold(CourtOrders.AppealPending, null, Clerk, Now)));
        Assert.Equal("court-order.status", Code(() => order.RemoveScopeLine(line.Id)));
        Assert.Equal("court-order.status", Code(order.ReopenScope));
        Assert.Equal("court-order.status", Code(() => order.ProposeClose(CourtOrders.Withdrawn, "Reversed.", Clerk, Now, undecidedCandidates: 0)));

        order.FilesDeleted();
        Assert.Equal(CourtOrders.CarriedOut, order.Status);
        Assert.Equal("court-order.status", Code(order.FilesDeleted));
    }

    [Fact]
    public void Nothing_is_carried_out_on_a_scope_that_changed_or_without_a_journal_entry_for_each_removed_record()
    {
        var (order, line) = Ready();
        Assert.Equal("court-order.scope.stale", Code(() => order.CarryOut(Guid.NewGuid(), Today, Removed(line), false, Supervisor, Now)));
        Assert.Throws<InvalidOperationException>(() =>
            order.CarryOut(order.ScopeVersion, Today, new Dictionary<Guid, CourtOrderLineRemoval>(), false, Supervisor, Now));
        order.Hold(CourtOrders.AppealPending, null, Clerk, Now);
        Assert.Equal("court-order.hold", Code(() => order.CarryOut(order.ScopeVersion, Today, Removed(line), false, Supervisor, Now)));
        order.ReleaseHold();
        Assert.Equal("court-order.date",
            Code(() => order.CarryOut(order.ScopeVersion, new DateOnly(2026, 11, 19), Removed(line), false, Supervisor, Now)));

        Assert.Equal((CourtOrders.Confirmed, null, null), (order.Status, order.CarriedOutAtUtc, line.DoneAtUtc));
        Assert.DoesNotContain(order.DomainEvents, e => e is CourtOrderCarriedOutDomainEvent);
    }

    [Fact]
    public void A_record_retained_in_ordinary_use_is_done_with_no_journal_entry()
    {
        var order = Log();
        order.Update(Details() with { FinalOn = new DateOnly(2026, 11, 20) }, null, Today);
        order.AddScopeLine(CourtOrders.ArrestRecord, Guid.NewGuid(), 41, CourtOrders.Retain, null, "The order keeps it: paragraph 4.", false, Clerk, Now);
        order.DeclareScopeComplete(Clerk, Now, undecidedCandidates: 0);
        order.Confirm(order.ScopeVersion, Supervisor, true, Now, undecidedCandidates: 0);

        order.CarryOut(order.ScopeVersion, Today, new Dictionary<Guid, CourtOrderLineRemoval>(), false, Supervisor, Now);

        var line = Assert.Single(order.ScopeLines);
        Assert.Equal((Now, null, false), (line.DoneAtUtc, line.JournalEntryId, line.WasRestricted));
        Assert.Equal(CourtOrders.CarriedOut, order.Status);
    }

    [Theory]
    [InlineData(CourtOrders.Remove, true)]
    [InlineData(CourtOrders.ReIdentify, true)]
    [InlineData(CourtOrders.Restrict, false)]
    [InlineData(CourtOrders.Seal, false)]
    public void Only_an_effect_that_cannot_be_undone_waits_for_the_order_to_be_final(string effect, bool waits) =>
        Assert.Equal(waits, CourtOrders.NeedsFinalDate(effect));

    [Fact]
    public void Every_kind_of_copy_that_left_has_its_own_words()
    {
        var labels = CourtOrders.CopyKinds.Select(CourtOrders.CopyKindLabel).ToList();
        Assert.Equal(CourtOrders.CopyKinds.Count, labels.Distinct().Count());
        Assert.All(CourtOrders.CopyKinds.Where(k => k != CourtOrders.PrintedCopy), k => Assert.NotEqual(k, CourtOrders.CopyKindLabel(k)));
    }

    [Fact]
    public void One_person_cannot_close_an_order_as_no_records()
    {
        var order = Log();

        order.ProposeClose(CourtOrders.NoRecords, "Searched by name, date of birth and arrest date.", Clerk, Now, undecidedCandidates: 0);
        Assert.Equal(CourtOrders.Received, order.Status); // nothing has happened yet
        Assert.Equal(CourtOrders.NoRecords, order.ProposedOutcome);
        Assert.Equal("court-order.second-person", Code(() => order.ConfirmClose(CourtOrders.NoRecords, Clerk, anotherUserRequired: true, Now, undecidedCandidates: 0)));
        Assert.Equal("court-order.scope.stale", Code(() => order.ConfirmClose(CourtOrders.Withdrawn, Supervisor, true, Now, undecidedCandidates: 0)));

        order.ConfirmClose(CourtOrders.NoRecords, Supervisor, true, Now, undecidedCandidates: 0);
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
        order.ProposeClose(CourtOrders.CannotIdentify, "No arrest on that date.", Clerk, Now, undecidedCandidates: 0);
        order.AddScopeLine(CourtOrders.ArrestRecord, Guid.NewGuid(), 41, CourtOrders.Remove, null, null, null, Clerk, Now);
        Assert.Null(order.ProposedOutcome);
        Assert.Equal("court-order.status", Code(() => order.ConfirmClose(CourtOrders.CannotIdentify, Supervisor, true, Now, undecidedCandidates: 0)));

        // With a record in scope the order cannot be closed as holding none.
        Assert.Equal("court-order.scope", Code(() => order.ProposeClose(CourtOrders.NoRecords, null, Clerk, Now, undecidedCandidates: 0)));

        order.ProposeClose(CourtOrders.Withdrawn, "Logged twice.", Clerk, Now, undecidedCandidates: 0);
        order.CancelProposedClose();
        Assert.Null(order.ProposedOutcome);
        Assert.Equal("court-order.status", Code(order.CancelProposedClose));
    }

    [Fact]
    public void Withdrawing_needs_a_reason_and_a_second_person_except_for_a_petition_that_never_became_an_order()
    {
        var order = Scoped();
        Assert.Equal("court-order.note", Code(() => order.ProposeClose(CourtOrders.Withdrawn, null, Clerk, Now, undecidedCandidates: 0)));
        order.ProposeClose(CourtOrders.Withdrawn, "Reversed on appeal.", Clerk, Now, undecidedCandidates: 0);
        Assert.Equal(CourtOrders.Scoped, order.Status);
        order.ConfirmClose(CourtOrders.Withdrawn, Supervisor, true, Now, undecidedCandidates: 0);
        Assert.Equal(CourtOrders.Withdrawn, order.Status);

        var petition = Log(noticeOnly: true);
        petition.ProposeClose(CourtOrders.Withdrawn, "Petition denied at the hearing.", Clerk, Now, undecidedCandidates: 0);
        Assert.Equal(CourtOrders.Withdrawn, petition.Status);
    }

    [Fact]
    public void A_corrected_order_reopens_one_the_court_was_told_could_not_be_matched_and_restarts_its_clock()
    {
        var order = Log(CourtOrderKinds.TexasJuvenileSealing);
        order.ProposeClose(CourtOrders.CannotIdentify, null, Clerk, Now, undecidedCandidates: 0);
        order.ConfirmClose(CourtOrders.CannotIdentify, Supervisor, true, Now, undecidedCandidates: 0);
        Assert.Equal(CourtOrders.CannotIdentify, order.Status);

        order.ReceiveOrder(Receipt(new DateOnly(2026, 11, 27)), 30, Today, Clerk, Now);

        Assert.Equal(CourtOrders.Received, order.Status);
        Assert.Equal(new DateOnly(2027, 1, 27), order.StatutoryDueOn);
        Assert.Null(order.ClosedAtUtc);
    }

    // ---- Candidates and set-asides (D8, PR 3) ----

    private static CourtOrderRecordRef Ref(string type = CourtOrders.ArrestRecord, Guid? id = null, long? number = 52) =>
        new(type, id ?? Guid.NewGuid(), number);

    [Fact]
    public void A_scope_cannot_be_declared_confirmed_or_closed_as_no_records_while_a_candidate_is_undecided()
    {
        var order = Log();
        order.AddScopeLine(CourtOrders.ArrestRecord, Guid.NewGuid(), 41, CourtOrders.Remove, null, null, null, Clerk, Now);
        var refused = Assert.Throws<DomainException>(() => order.DeclareScopeComplete(Clerk, Now, undecidedCandidates: 2));
        Assert.Equal("court-order.candidates-undecided", refused.Code);
        // The refusal gives a count and nothing that names a person, a number or a record type (D25).
        Assert.DoesNotContain("41", refused.Message);
        Assert.DoesNotContain("arrest", refused.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(CourtOrders.Received, order.Status);

        order.DeclareScopeComplete(Clerk, Now, undecidedCandidates: 0);
        // A record entered between the declaration and the confirmation is decided before the scope is confirmed.
        Assert.Equal("court-order.candidates-undecided", Code(() => order.Confirm(order.ScopeVersion, Supervisor, true, Now, undecidedCandidates: 1)));
        order.Confirm(order.ScopeVersion, Supervisor, true, Now, undecidedCandidates: 0);
        Assert.Equal(CourtOrders.Confirmed, order.Status);

        var empty = Log();
        Assert.Equal("court-order.candidates-undecided", Code(() => empty.ProposeClose(CourtOrders.NoRecords, null, Clerk, Now, undecidedCandidates: 1)));
        Assert.Equal("court-order.candidates-undecided", Code(() => empty.ProposeClose(CourtOrders.CannotIdentify, null, Clerk, Now, undecidedCandidates: 1)));
        empty.ProposeClose(CourtOrders.NoRecords, null, Clerk, Now, undecidedCandidates: 0);
        // Counted again when the second person confirms: a record entered since the proposal holds the close.
        Assert.Equal("court-order.candidates-undecided", Code(() => empty.ConfirmClose(CourtOrders.NoRecords, Supervisor, true, Now, undecidedCandidates: 1)));
        Assert.Equal(CourtOrders.Received, empty.Status);
        empty.ConfirmClose(CourtOrders.NoRecords, Supervisor, true, Now, undecidedCandidates: 0);
        Assert.Equal(CourtOrders.NoRecords, empty.Status);

        // A withdrawal does not look at candidates.
        var withdrawn = Log();
        withdrawn.ProposeClose(CourtOrders.Withdrawn, "Logged twice.", Clerk, Now, undecidedCandidates: 5);
        withdrawn.ConfirmClose(CourtOrders.Withdrawn, Supervisor, true, Now, undecidedCandidates: 5);
        Assert.Equal(CourtOrders.Withdrawn, withdrawn.Status);
    }

    [Fact]
    public void A_set_aside_says_why_replaces_an_earlier_one_and_is_refused_for_a_record_in_the_scope()
    {
        var order = Log();
        var arrest = Ref();
        Assert.Equal("court-order.set-aside", Code(() => order.SetAside([arrest], "Unrelated", null, Clerk, Now)));
        Assert.Equal("court-order.note", Code(() => order.SetAside([arrest], CourtOrders.NotCoveredByOrder, " ", Clerk, Now)));
        Assert.Equal("court-order.note", Code(() => order.SetAside([arrest], CourtOrders.OtherSetAside, null, Clerk, Now)));
        Assert.Equal("court-order.record", Code(() => order.SetAside([], CourtOrders.DifferentPerson, null, Clerk, Now)));
        // A name record is never a candidate; it is a line of its own or nothing.
        Assert.Equal("court-order.record", Code(() => order.SetAside([Ref(CourtOrders.NameRecord)], CourtOrders.DifferentPerson, null, Clerk, Now)));

        var version = order.ScopeVersion;
        order.SetAside([arrest, arrest], CourtOrders.DifferentPerson, null, Clerk, Now);
        var setAside = Assert.Single(order.SetAsides);
        Assert.Equal(CourtOrders.DifferentPerson, setAside.Reason);
        Assert.Null(setAside.Note);
        Assert.NotEqual(version, order.ScopeVersion);

        order.SetAside([arrest], CourtOrders.NotCoveredByOrder, "Another arrest of the same person, not on the order.", Supervisor, Now);
        setAside = Assert.Single(order.SetAsides);
        Assert.Equal(CourtOrders.NotCoveredByOrder, setAside.Reason);
        Assert.Equal(Supervisor, setAside.SetAsideByUserId);

        var inScope = Guid.NewGuid();
        order.AddScopeLine(CourtOrders.ArrestRecord, inScope, 41, CourtOrders.Remove, null, null, null, Clerk, Now);
        Assert.Equal("court-order.record", Code(() => order.SetAside([Ref(id: inScope)], CourtOrders.DifferentPerson, null, Clerk, Now)));

        // Putting a set-aside record in the scope decides it the second way.
        order.AddScopeLine(CourtOrders.ArrestRecord, arrest.RecordId, 52, CourtOrders.Remove, null, null, null, Clerk, Now);
        Assert.Empty(order.SetAsides);
    }

    [Fact]
    public void The_persons_other_records_are_set_aside_or_handled_by_hand_and_only_they_are_handled_by_hand()
    {
        var order = Log();
        var warrant = Ref(CourtOrders.WarrantRecord, number: 7);
        var protectionOrder = Ref(CourtOrders.ProtectionOrderRecord, number: 8);
        var contact = Ref(CourtOrders.FieldContactRecord, number: 70000);

        // Handled by hand is for a record no scope line can carry, and it says how and by whom.
        Assert.Equal("court-order.set-aside", Code(() => order.SetAside([Ref()], CourtOrders.HandledByHand, "Recalled by the court.", Clerk, Now)));
        Assert.Equal("court-order.set-aside", Code(() =>
            order.SetAside([warrant, Ref(CourtOrders.IncidentRecord)], CourtOrders.HandledByHand, "Recalled by the court.", Clerk, Now)));
        var unsaid = Assert.Throws<DomainException>(() => order.SetAside([warrant], CourtOrders.HandledByHand, " ", Clerk, Now));
        Assert.Equal("court-order.note", unsaid.Code);
        Assert.Contains("by whom", unsaid.Message);
        Assert.Empty(order.SetAsides);

        order.SetAside([warrant], CourtOrders.HandledByHand, "The records supervisor asks the court to recall it.", Clerk, Now);
        order.SetAside([protectionOrder], CourtOrders.DifferentPerson, null, Clerk, Now);
        order.SetAside([contact], CourtOrders.NotCoveredByOrder, "The order lists the theft arrest only.", Clerk, Now);
        Assert.Equal(
            [
                (CourtOrders.WarrantRecord, CourtOrders.HandledByHand), (CourtOrders.ProtectionOrderRecord, CourtOrders.DifferentPerson),
                (CourtOrders.FieldContactRecord, CourtOrders.NotCoveredByOrder),
            ],
            order.SetAsides.Select(a => (a.RecordType, a.Reason)));

        // None is ever a scope line: a field contact is one under an order to seal alone.
        Assert.Equal("court-order.disposition", Code(() =>
            order.AddScopeLine(CourtOrders.FieldContactRecord, contact.RecordId, 70000, CourtOrders.Remove, null, null, null, Clerk, Now)));
        Assert.Equal("court-order.record", Code(() =>
            order.AddScopeLine(CourtOrders.WarrantRecord, warrant.RecordId, 7, CourtOrders.Remove, null, null, null, Clerk, Now)));
        Assert.Equal("court-order.record", Code(() =>
            order.AddScopeLine(CourtOrders.ProtectionOrderRecord, Guid.NewGuid(), 9, CourtOrders.Remove, null, null, null, Clerk, Now)));

        // A record handled by hand is one the order reaches, so the order is not closed as no records or cannot identify;
        // its scope can be declared on that record alone instead.
        Assert.Equal("court-order.scope", Code(() => order.ProposeClose(CourtOrders.NoRecords, null, Clerk, Now, undecidedCandidates: 0)));
        Assert.Equal("court-order.scope", Code(() => order.ProposeClose(CourtOrders.CannotIdentify, "No match.", Clerk, Now, undecidedCandidates: 0)));
        order.DeclareScopeComplete(Clerk, Now, undecidedCandidates: 0);
        Assert.Equal(CourtOrders.Scoped, order.Status);
        order.ReopenScope();
        order.SetAside([warrant], CourtOrders.NotCoveredByOrder, "The order lists another matter only.", Clerk, Now);
        Assert.Equal("court-order.scope", Code(() => order.DeclareScopeComplete(Clerk, Now, undecidedCandidates: 0)));
        order.ProposeClose(CourtOrders.NoRecords, null, Clerk, Now, undecidedCandidates: 0);
        Assert.Equal(CourtOrders.NoRecords, order.ProposedOutcome);
    }

    [Fact]
    public void A_field_contact_is_sealed_or_exempt_by_a_line_under_an_order_to_seal_and_so_never_handled_by_hand()
    {
        var order = Log(CourtOrderKinds.TexasJuvenileSealing);
        var contact = Ref(CourtOrders.FieldContactRecord, number: 70000);
        var refused = Assert.Throws<DomainException>(() => order.SetAside([contact], CourtOrders.HandledByHand, "By the records supervisor.", Clerk, Now));
        Assert.Equal("court-order.set-aside", refused.Code);
        Assert.DoesNotContain("field contact", refused.Message);
        order.SetAside([contact], CourtOrders.DifferentPerson, null, Clerk, Now);
        order.AddScopeLine(CourtOrders.FieldContactRecord, contact.RecordId, 70000, CourtOrders.Seal, null, null, null, Clerk, Now);
        Assert.Empty(order.SetAsides);
        Assert.Equal("court-order.note", Code(() => order.AddScopeLine(
            CourtOrders.FieldContactRecord, Guid.NewGuid(), 70001, CourtOrders.Exempt, null, null, null, Clerk, Now)));

        Assert.True(CourtOrders.IsOtherRecord(CourtOrders.Remove, CourtOrders.FieldContactRecord));
        Assert.False(CourtOrders.IsOtherRecord(CourtOrders.Seal, CourtOrders.FieldContactRecord));
        Assert.True(CourtOrders.IsOtherRecord(CourtOrders.Seal, CourtOrders.WarrantRecord));
        Assert.False(CourtOrders.IsOtherRecord(CourtOrders.Seal, CourtOrders.ArrestRecord));
    }

    [Fact]
    public void Setting_a_candidate_aside_or_taking_it_back_opens_a_declared_scope_like_any_change_to_it()
    {
        var order = Scoped();
        var events = order.DomainEvents.Count;
        order.SetAside([Ref(CourtOrders.IncidentRecord)], CourtOrders.DifferentPerson, null, Clerk, Now);
        Assert.Equal(CourtOrders.Received, order.Status);
        Assert.Null(order.ScopedByUserId);
        // The events name what changed in a fixed phrase, never the record or the note.
        Assert.Contains(order.DomainEvents.Skip(events), e => e is CourtOrderChangedDomainEvent { What: "candidates set aside" });

        order.DeclareScopeComplete(Clerk, Now, undecidedCandidates: 0);
        order.Confirm(order.ScopeVersion, Supervisor, true, Now, undecidedCandidates: 0);
        order.RemoveSetAside(order.SetAsides[0].Id);
        Assert.Equal(CourtOrders.Received, order.Status);
        Assert.Null(order.ConfirmedByUserId);
        Assert.Equal("court-order.record", Code(() => order.RemoveSetAside(Guid.NewGuid())));
    }

    [Fact]
    public void An_order_holds_a_bounded_number_of_set_asides_and_none_once_anything_is_carried_out()
    {
        var order = Log();
        var many = Enumerable.Range(0, CourtOrders.MaxSetAsides).Select(_ => Ref()).ToList();
        foreach (var chunk in many.Chunk(CourtOrders.MaxSetAsidesPerRequest))
            order.SetAside(chunk, CourtOrders.DifferentPerson, null, Clerk, Now);
        Assert.Equal(CourtOrders.MaxSetAsides, order.SetAsides.Count);
        Assert.Equal("court-order.record", Code(() => order.SetAside([Ref()], CourtOrders.DifferentPerson, null, Clerk, Now)));
        // Replacing one already there is not a new one.
        order.SetAside([many[0]], CourtOrders.OtherSetAside, "Checked against the booking photo.", Clerk, Now);
        Assert.Equal(CourtOrders.MaxSetAsides, order.SetAsides.Count);

        var withdrawn = Log();
        withdrawn.ProposeClose(CourtOrders.Withdrawn, "Logged twice.", Clerk, Now, undecidedCandidates: 0);
        withdrawn.ConfirmClose(CourtOrders.Withdrawn, Supervisor, true, Now, undecidedCandidates: 0);
        Assert.Equal("court-order.status", Code(() => withdrawn.SetAside([Ref()], CourtOrders.DifferentPerson, null, Clerk, Now)));
    }

    [Fact]
    public void A_corrected_subject_clears_every_set_aside_and_a_new_matter_those_not_about_another_person()
    {
        var order = Log();
        var otherPerson = Ref();
        var notCovered = Ref(CourtOrders.CitationRecord);
        order.SetAside([otherPerson], CourtOrders.DifferentPerson, null, Clerk, Now);
        order.SetAside([notCovered], CourtOrders.NotCoveredByOrder, "A later citation.", Clerk, Now);

        order.AddMatter(new CourtOrderMatterDetails("Criminal mischief", new DateOnly(2025, 5, 1), null, null, null, null), Today);
        Assert.Equal([otherPerson.RecordId], order.SetAsides.Select(a => a.RecordId));

        // A correction that leaves the person as they were keeps the set-asides.
        order.Update(Details(court: "County Court at Law No. 3"), null, Today);
        Assert.Single(order.SetAsides);
        order.Update(Details() with { SubjectName = "Gale Smithers" }, null, Today);
        Assert.Empty(order.SetAsides);
    }

    [Fact]
    public void A_scope_with_no_line_outlives_its_record_handled_by_hand_only_while_that_set_aside_stands()
    {
        var warrant = Ref(CourtOrders.WarrantRecord, number: 7);
        CourtOrder Declared()
        {
            var order = Log();
            order.SetAside([warrant], CourtOrders.HandledByHand, "The records supervisor asks the court to recall it.", Clerk, Now);
            order.DeclareScopeComplete(Clerk, Now, undecidedCandidates: 0);
            return order;
        }
        void Undeclarable(CourtOrder order)
        {
            Assert.Equal(CourtOrders.Received, order.Status);
            Assert.Equal("court-order.scope", Code(() => order.DeclareScopeComplete(Clerk, Now, undecidedCandidates: 0)));
        }

        // Replaced by another reason, while declared or confirmed.
        var replaced = Declared();
        replaced.Confirm(replaced.ScopeVersion, Supervisor, true, Now, undecidedCandidates: 0);
        replaced.SetAside([warrant], CourtOrders.NotCoveredByOrder, "The order lists another matter only.", Clerk, Now);
        Undeclarable(replaced);

        // Taken back.
        var takenBack = Declared();
        takenBack.RemoveSetAside(Assert.Single(takenBack.SetAsides).Id);
        Undeclarable(takenBack);

        // Cleared by a matter added, or by the subject corrected.
        var matterAdded = Declared();
        matterAdded.AddMatter(new CourtOrderMatterDetails("Criminal mischief", new DateOnly(2025, 5, 1), null, null, null, null), Today);
        Assert.Empty(matterAdded.SetAsides);
        Undeclarable(matterAdded);
        var corrected = Declared();
        corrected.Update(Details() with { SubjectName = "Gale Smithers" }, null, Today);
        Assert.Empty(corrected.SetAsides);
        Undeclarable(corrected);
    }

    [Fact]
    public void A_line_the_application_says_needs_the_advisers_instruction_is_refused_without_one_and_a_note_does_not_stand_for_it()
    {
        var order = Log();
        var arrest = Guid.NewGuid();
        var refused = Assert.Throws<DomainException>(() => order.AddScopeLine(
            CourtOrders.ArrestRecord, arrest, 41, CourtOrders.Remove, null, "Adviser: the order was entered under art. 45A.463.",
            null, Clerk, Now, CourtOrderKinds.TexasExpunctionJuvenileNote));
        Assert.Equal("court-order.instruction", refused.Code);
        Assert.Equal(CourtOrderKinds.TexasExpunctionJuvenileNote, refused.Message);
        Assert.Equal("court-order.instruction", Code(() => order.AddScopeLine(
            CourtOrders.ArrestRecord, arrest, 41, CourtOrders.Remove, null, null, null, Clerk, Now,
            CourtOrderKinds.TexasExpunctionJuvenileNote, instruction: new string('x', CourtOrders.InstructionMaxLength + 1))));

        var line = order.AddScopeLine(CourtOrders.ArrestRecord, arrest, 41, CourtOrders.Remove, null, null, null, Clerk, Now,
            CourtOrderKinds.TexasExpunctionJuvenileNote, instruction: " Adviser: the order was entered under art. 45A.463; proceed. ");
        Assert.Equal("Adviser: the order was entered under art. 45A.463; proceed.", order.ScopeLines[0].Instruction);
        Assert.Null(order.ScopeLines[0].Note);

        // D12 (the owner, 6 December 2026): a retained line's clause is the court's and does not stand for the adviser's
        // instruction, so the line still needs one.
        var retained = Assert.Throws<DomainException>(() => order.ChangeScopeLine(
            line, CourtOrders.Retain, null, "The agency may retain the record for the civil suit.", true, CourtOrderKinds.TexasExpunctionJuvenileNote));
        Assert.Equal("court-order.instruction", retained.Code);
        order.ChangeScopeLine(line, CourtOrders.Retain, null, "The agency may retain the record for the civil suit.", true,
            CourtOrderKinds.TexasExpunctionJuvenileNote, "Adviser: retain as the order says.");
        Assert.Equal("The agency may retain the record for the civil suit.", order.ScopeLines[0].Note);
        Assert.Equal("Adviser: retain as the order says.", order.ScopeLines[0].Instruction);

        // The line's decision is replaced whole: a change that needs no instruction and gives none clears it.
        order.ChangeScopeLine(line, CourtOrders.Remove, null, null, null);
        Assert.Null(order.ScopeLines[0].Note);
        Assert.Null(order.ScopeLines[0].Instruction);
    }

    [Fact]
    public void An_obliterated_line_on_a_juveniles_report_needs_the_advisers_instruction_beside_its_reason()
    {
        var order = Log();
        const string why = "The report is also the victim's; removing it whole is impracticable.";
        var refused = Assert.Throws<DomainException>(() => order.AddScopeLine(
            CourtOrders.IncidentRecord, Guid.NewGuid(), 17, CourtOrders.Obliterate, Guid.NewGuid(), why, null, Clerk, Now,
            CourtOrderKinds.TexasExpunctionJuvenileNote, involvementIds: [Guid.NewGuid()]));
        Assert.Equal("court-order.instruction", refused.Code);
        Assert.Equal(CourtOrderKinds.TexasExpunctionJuvenileNote, refused.Message);
        // The disposition's own note is still asked first, and separately.
        Assert.Equal("court-order.note", Code(() => order.AddScopeLine(
            CourtOrders.IncidentRecord, Guid.NewGuid(), 17, CourtOrders.Obliterate, Guid.NewGuid(), null, null, Clerk, Now,
            CourtOrderKinds.TexasExpunctionJuvenileNote, "Adviser: proceed.", [Guid.NewGuid()])));

        order.AddScopeLine(CourtOrders.IncidentRecord, Guid.NewGuid(), 17, CourtOrders.Obliterate, Guid.NewGuid(), why, null, Clerk, Now,
            CourtOrderKinds.TexasExpunctionJuvenileNote, "Adviser: the person was certified as an adult; proceed.", [Guid.NewGuid()]);
        Assert.Equal(why, order.ScopeLines[0].Note);
        Assert.Equal("Adviser: the person was certified as an adult; proceed.", order.ScopeLines[0].Instruction);
    }

    [Fact]
    public void Only_a_texas_expunction_warns_about_juveniles_and_only_juvenile_sealing_reaches_the_whole_person()
    {
        foreach (var kind in StateProfile.Texas.CourtOrderKinds)
        {
            Assert.Equal(kind.Code == CourtOrderKinds.TexasExpunction, kind.JuvenileNote is not null);
            Assert.Equal(kind.Code == CourtOrderKinds.TexasJuvenileSealing, kind.ReachesPersonNote is not null);
            Assert.Equal(kind.Code == CourtOrderKinds.TexasJuvenileSealing, kind.ExemptHelp is not null);
        }
        // An agency outside Texas is never shown a Texas statute: no juvenile warning, no note citing Family Code.
        Assert.All(new StateProfile("OK").CourtOrderKinds, k =>
        {
            Assert.Null(k.JuvenileNote);
            Assert.Null(k.ReachesPersonNote);
            Assert.Null(k.ExemptHelp);
        });
        Assert.DoesNotContain("Code", CourtOrders.OthersMatterNote);
        Assert.DoesNotContain("Code", CourtOrders.SharedReportNote);
        Assert.DoesNotContain("art.", CourtOrders.SharedReportNote);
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
