using Infrastructure.IntegrationTests.MasterIndices;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Admin.Queries.GetAuditLogs;
using Modules.Records.Application.Arrests;
using Modules.Records.Application.Arrests.Commands.AcquireArrestLock;
using Modules.Records.Application.Arrests.Commands.UnlinkArrestFromIncident;
using Modules.Records.Application.Cases.Commands.OpenCase;
using Modules.Records.Application.Citations;
using Modules.Records.Application.Citations.Commands.AcquireCitationLock;
using Modules.Records.Application.Citations.Commands.UnlinkCitationFromIncident;
using Modules.Records.Application.Common.Locks.GetLockTakeoverNotice;
using Modules.Records.Application.Incidents.Commands.AcquireIncidentLock;
using Modules.Records.Application.Names.Merging.Commands.RelinkNameRecord;
using Modules.Records.Application.ProtectionOrders;
using Modules.Records.Application.ProtectionOrders.Commands;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Application.Warrants;
using Modules.Records.Application.Warrants.Commands;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.ProtectionOrders;
using Modules.Records.Domain.Warrants;

namespace Infrastructure.IntegrationTests.Printing;

/// <summary>
/// What somebody a victim's name is hidden from may change on a warrant and an order: what they were shown replaced is saved as it is stored or not at
/// all, and no link, name or text that they try is answered differently for the right name.
/// </summary>
public sealed partial class WarrantAndOrderPseudonymTests
{
    /// <summary>What the warrant's form sends where nothing was changed on it.</summary>
    private static WarrantDetails SentBack(WarrantDto w) => new()
    {
        TypeId = w.TypeId, WarrantNumber = w.WarrantNumber, CourtCaseNumber = w.CourtCaseNumber, IssuingCourtName = w.IssuingCourtName,
        IssuingCourtOri = w.IssuingCourtOri, IssuingState = w.IssuingState, JudgeName = w.JudgeName, IssuedOn = w.IssuedOn, ReceivedOn = w.ReceivedOn,
        ExpiresOn = w.ExpiresOn, SubjectNameId = w.Subject.NameId, SubjectNameAsOnWarrant = w.Subject.NameAsOnWarrant,
        SubjectDateOfBirthOnWarrant = w.Subject.DateOfBirthOnWarrant, Level = w.Level,
        Charges = w.Charges.Select(c => new WarrantChargeInput(c.ChargeId, c.OffenseText, c.Counts, c.NcicOffenseCode, c.OriginalCaseNumber)).ToList(),
        BondKind = w.Bond.Kind, BondAmount = w.Bond.Amount, BondTypeId = w.Bond.BondTypeId, BondNote = w.Bond.Note,
        CautionIds = w.Cautions.Select(c => c.CautionId).ToList(), CautionNote = w.CautionNote, Extradition = w.Extradition,
        ExtraditionLimits = w.ExtraditionLimits, StateFileOwner = w.StateFileOwner, OwnerAgencyName = w.OwnerAgencyName, OwnerAgencyOri = w.OwnerAgencyOri,
        NotEnteredReason = w.NotEnteredReason, PaperLocation = w.PaperLocation, Notes = w.Notes,
    };

    private async Task<Warrant> StoredWarrantAsync(Guid id)
    {
        await using var db = CreateDb();
        return await db.Warrants.AsNoTracking().SingleAsync(w => w.Id == id);
    }

    private async Task<ProtectionOrder> StoredOrderAsync(Guid id)
    {
        await using var db = CreateDb();
        return await db.ProtectionOrders.AsNoTracking().SingleAsync(o => o.Id == id);
    }

    private static async Task<(string, string)> AnswerAsync(Func<Task> act)
    {
        var refused = await Record.ExceptionAsync(act);
        return (refused is DomainException domain ? domain.Code : refused?.GetType().Name ?? "saved", refused?.Message ?? "saved");
    }

    [Fact]
    public async Task A_warrant_sent_back_as_shown_keeps_what_is_stored_and_saves_the_rest()
    {
        var report = await ReportAsync();
        var warrant = await LinkedWarrantAsync(report);
        ActWith(NonHolder);
        var sent = SentBack(await WarrantShownAsync(warrant));

        // The charges in another order, one more of them, and a field that hides nothing.
        await Send(new UpdateWarrantCommand(warrant, sent with
        {
            Charges = [new(null, "Contempt of court"), .. sent.Charges.Reverse()], PaperLocation = "Records, drawer 4"
        }));

        var stored = await StoredWarrantAsync(warrant);
        Assert.Equal(["Contempt of court", "Failure to appear", "Violation of an order protecting Alma Pseudovictim"],
            stored.Charges.OrderBy(c => c.Sequence).Select(c => c.OffenseText));
        Assert.Equal($"No contact with Alma Pseudovictim, nor to go to {Street}", stored.BondNote);
        Assert.Equal($"Alma Pseudovictim says he is armed. Often at {Street}", stored.CautionNote);
        Assert.Equal($"Alma Pseudovictim, {Street}, will call if he returns", stored.Notes);
        Assert.Equal("Records, drawer 4", stored.PaperLocation);
    }

    [Fact]
    public async Task A_text_that_was_shown_in_part_is_not_changed_by_who_was_shown_the_part()
    {
        var report = await ReportAsync();
        var warrant = await LinkedWarrantAsync(report);
        ActWith(NonHolder);
        var sent = SentBack(await WarrantShownAsync(warrant));

        async Task RefusedAsync(WarrantDetails changed, string field, string message)
        {
            var refused = await Assert.ThrowsAsync<FluentValidation.ValidationException>(() => Send(new UpdateWarrantCommand(warrant, changed)));
            var error = Assert.Single(refused.Errors);
            Assert.Equal(($"Details.{field}", message), (error.PropertyName, error.ErrorMessage));
        }
        await RefusedAsync(sent with { BondNote = sent.BondNote + " or her family" }, nameof(WarrantDetails.BondNote), WarrantPseudonyms.TextMessage);
        await RefusedAsync(sent with { Notes = null }, nameof(WarrantDetails.Notes), WarrantPseudonyms.TextMessage);
        await RefusedAsync(sent with { CautionNote = "Armed" }, nameof(WarrantDetails.CautionNote), WarrantPseudonyms.TextMessage);
        await RefusedAsync(sent with { Charges = [sent.Charges[1]] }, nameof(WarrantDetails.Charges), WarrantPseudonyms.ChargeMessage);

        // Why it was not entered is kept with "not entered" alone: whoever enters it sends no reason, and is not told of one.
        ActWith(Holder);
        await Send(new UpdateWarrantCommand(warrant, SentBack(await WarrantShownAsync(warrant)) with
        {
            StateFileOwner = WarrantStateFileOwner.NotEntered, NotEnteredReason = "Alma Pseudovictim asked to wait",
        }));
        ActWith(NonHolder);
        sent = SentBack(await WarrantShownAsync(warrant));
        Assert.Equal("[A.B.] asked to wait", sent.NotEnteredReason);
        await RefusedAsync(sent with { NotEnteredReason = "Not extraditable" }, nameof(WarrantDetails.NotEnteredReason), WarrantPseudonyms.TextMessage);
        await Send(new UpdateWarrantCommand(warrant, sent with { StateFileOwner = WarrantStateFileOwner.ThisAgency, NotEnteredReason = null }));
        Assert.Equal((WarrantStateFileOwner.ThisAgency, null), ((await StoredWarrantAsync(warrant)).StateFileOwner, (await StoredWarrantAsync(warrant)).NotEnteredReason));

        // Whoever may see the name changes any of them.
        ActWith(Holder);
        await Send(new UpdateWarrantCommand(warrant, SentBack(await WarrantShownAsync(warrant)) with { BondNote = "None", Charges = [new(null, "Failure to appear")] }));
        Assert.Equal("None", (await StoredWarrantAsync(warrant)).BondNote);
    }

    [Fact]
    public async Task Nobody_a_name_is_hidden_from_says_whom_a_warrant_or_an_order_is_for()
    {
        var report = await ReportAsync();
        var stranger = await CreateNameAsync("Wrong", "Guess", new DateTime(1970, 1, 1));
        var warrant = await LinkedWarrantAsync(report);
        var neighbor = await CreateNameAsync("Neighborly", "Nora", Adult);
        var order = await OrderAsync(report.Suspect, neighbor, "Nor go near the school,\r\nnor the bus stop");
        await Send(new LinkProtectionOrderRecordsCommand(order, report.Incident, null));
        ActWith(NonHolder);
        var sent = SentBack(await WarrantShownAsync(warrant));

        // The victim or anybody else, by the record or as written: with the right name the link would go, and only with it.
        var answers = new List<(string, string)>();
        foreach (var guess in new[] { sent with { SubjectNameId = report.Victim }, sent with { SubjectNameId = stranger },
                     sent with { SubjectNameAsOnWarrant = "PSEUDOVICTIM, ALMA" }, sent with { SubjectNameAsOnWarrant = "GUESS, WRONG" },
                     sent with { SubjectDateOfBirthOnWarrant = new DateOnly(1980, 6, 1) } })
            answers.Add(await AnswerAsync(() => Send(new UpdateWarrantCommand(warrant, guess))));
        Assert.Equal((WarrantPseudonyms.HeldCode, WarrantPseudonyms.SubjectMessage), Assert.Single(answers.Distinct()));

        answers.Clear();
        async Task<ProtectionOrderDetails> OrderNamingAsync(Guid @protected, string? terms = null)
        {
            var details = await OrderDetailsAsync(report.Suspect, @protected, terms);
            var parties = (await OrderShownAsync(order)).Parties;
            return details with
            {
                Parties = details.Parties.Select(p => p with { PartyId = parties.SingleOrDefault(x => x.NameId == p.NameId)?.Id }).ToList()
            };
        }
        foreach (var guess in new[] { await OrderNamingAsync(report.Victim), await OrderNamingAsync(stranger),
                     await OrderNamingAsync(neighbor, "Nor go near Alma Pseudovictim"), await OrderNamingAsync(neighbor, "Nor go near Wrong Guess") })
            answers.Add(await AnswerAsync(() => Send(new UpdateProtectionOrderCommand(order, guess))));
        Assert.Equal((ProtectionOrderPseudonyms.HeldCode, ProtectionOrderPseudonyms.PeopleMessage), Assert.Single(answers.Distinct()));

        // The rest of an order is theirs to correct (a form sends the terms back with its own line endings), and whoever may see the name corrects all of it.
        await Send(new UpdateProtectionOrderCommand(order,
            await OrderNamingAsync(neighbor, "Nor go near the school,\nnor the bus stop") with { JudgeName = "Hon. R. Sample" }));
        Assert.Equal("Hon. R. Sample", (await StoredOrderAsync(order)).JudgeName);
        ActWith(Holder);
        await Send(new UpdateProtectionOrderCommand(order, await OrderNamingAsync(neighbor, "Nor go near the school")));
        await Send(new UpdateWarrantCommand(warrant, SentBack(await WarrantShownAsync(warrant)) with { SubjectNameId = report.Victim }));
        Assert.Equal(report.Victim, (await StoredWarrantAsync(warrant)).SubjectNameId);
    }

    [Fact]
    public async Task A_link_to_a_report_that_hides_somebody_is_refused_alike_whoever_the_warrant_or_the_order_is_for()
    {
        var report = await ReportAsync();
        var onCase = await Send(new OpenCaseCommand(report.Incident));
        var citation = await CitationOfAsync(report.Suspect, report);
        var arrest = await ArrestOfAsync(report.Suspect, report);
        var neighbor = await CreateNameAsync("Neighborly", "Nora", Adult);
        // Of the victim, and of others; one linked to the report already, which its reader is not shown.
        var linked = await WarrantAsync(report.Victim);
        await Send(new LinkWarrantRecordsCommand(linked, report.Incident, null, null));
        Guid[] warrants = [await WarrantAsync(report.Victim), await WarrantAsync(report.Suspect), linked];
        var linkedOrder = await OrderAsync(report.Suspect, report.Victim);
        await Send(new LinkProtectionOrderRecordsCommand(linkedOrder, report.Incident, null));
        Guid[] orders = [await OrderAsync(report.Suspect, report.Victim), await OrderAsync(report.Suspect, neighbor), linkedOrder];

        ActWith(NonHolder);
        var answers = new List<(string, string)>();
        foreach (var warrant in warrants)
        {
            answers.Add(await AnswerAsync(() => Send(new LinkWarrantRecordsCommand(warrant, report.Incident, null, null))));
            answers.Add(await AnswerAsync(() => Send(new LinkWarrantRecordsCommand(warrant, null, citation, null))));
            answers.Add(await AnswerAsync(() => Send(new LinkWarrantRecordsCommand(warrant, null, null, onCase))));
        }
        Assert.Equal((WarrantPseudonyms.HeldCode, WarrantPseudonyms.LinkMessage), Assert.Single(answers.Distinct()));
        answers.Clear();
        foreach (var order in orders)
        {
            answers.Add(await AnswerAsync(() => Send(new LinkProtectionOrderRecordsCommand(order, report.Incident, null))));
            answers.Add(await AnswerAsync(() => Send(new LinkProtectionOrderRecordsCommand(order, null, arrest))));
        }
        Assert.Equal((ProtectionOrderPseudonyms.HeldCode, ProtectionOrderPseudonyms.LinkMessage), Assert.Single(answers.Distinct()));

        // One they cannot open is not found, as any other they cannot, so that nothing is said of who is on it.
        var otherAgencys = await OtherAgencysReportAsync();
        Assert.Equal(await AnswerAsync(() => Send(new LinkWarrantRecordsCommand(warrants[1], Guid.NewGuid(), null, null))),
            await AnswerAsync(() => Send(new LinkWarrantRecordsCommand(warrants[1], otherAgencys, null, null))));
    }

    private async Task<Guid> OtherAgencysReportAsync()
    {
        var (_, _, held) = Acting;
        ActAs(UserB, AgencyB);
        ActWith(Holder);
        var report = await CreateIncidentAsync(open: false, NextIncidentNumber("26-PWB"));
        ActAs(Officer, AgencyA);
        ActWith(held);
        return report;
    }

    [Fact]
    public async Task A_link_that_is_not_shown_stays_and_one_that_keeps_a_text_from_somebody_is_not_theirs_to_take_away()
    {
        var report = await ReportAsync();
        var ofVictim = await WarrantAsync(report.Victim);
        await Send(new LinkWarrantRecordsCommand(ofVictim, report.Incident, null, null));
        var forVictim = await OrderAsync(report.Suspect, report.Victim);
        await Send(new LinkProtectionOrderRecordsCommand(forVictim, report.Incident, null));
        var warrant = await LinkedWarrantAsync(report);
        var neighbor = await CreateNameAsync("Neighborly", "Nora", Adult);
        var order = await OrderAsync(report.Suspect, neighbor);
        await Send(new RecordProtectionOrderCustodyNoticeCommand(order, new(
            ProtectionOrderCustodyKind.Confined, DaysAgo(2), DaysAgo(2), ProtectionOrderSource.OtherAgency, "Alma Pseudovictim was told")));
        await Send(new LinkProtectionOrderRecordsCommand(order, report.Incident, null));
        var plain = await OrderAsync(report.Suspect, neighbor);
        await Send(new LinkProtectionOrderRecordsCommand(plain, report.Incident, null));

        ActWith(NonHolder);
        // Their form shows no link to save, so it is kept.
        await Send(new LinkWarrantRecordsCommand(ofVictim, null, null, null));
        Assert.Equal(report.Incident, (await StoredWarrantAsync(ofVictim)).IncidentId);
        await Send(new LinkProtectionOrderRecordsCommand(forVictim, null, null));
        Assert.Equal(report.Incident, (await StoredOrderAsync(forVictim)).IncidentId);
        // Sent as it is, a link that they were shown stays.
        await Send(new LinkWarrantRecordsCommand(warrant, report.Incident, null, null));

        var held = await RefusedAsync(WarrantPseudonyms.HeldCode, () => Send(new LinkWarrantRecordsCommand(warrant, null, null, null)));
        Assert.Equal(WarrantPseudonyms.UnlinkMessage, held.Message);
        held = await RefusedAsync(ProtectionOrderPseudonyms.HeldCode, () => Send(new LinkProtectionOrderRecordsCommand(order, null, null)));
        Assert.Equal(ProtectionOrderPseudonyms.UnlinkMessage, held.Message);
        // One that keeps nothing from them goes.
        await Send(new LinkProtectionOrderRecordsCommand(plain, null, null));
        Assert.Null((await StoredOrderAsync(plain)).IncidentId);

        ActWith(Holder);
        await Send(new LinkWarrantRecordsCommand(warrant, null, null, null));
        Assert.Null((await StoredWarrantAsync(warrant)).IncidentId);
    }

    [Fact]
    public async Task An_arrest_or_a_citation_stays_on_the_report_while_a_warrant_or_an_order_keeps_something_by_it()
    {
        var report = await ReportAsync();
        var served = await WarrantAsync(report.Suspect);
        await TieAsync(served, report, report.Suspect, "Arrest");
        var cited = await WarrantAsync(report.Suspect);
        await TieAsync(cited, report, report.Suspect, "Citation");
        var arrest = (await StoredWarrantAsync(served)).Services.Single().ArrestId!.Value;
        var citation = (await StoredWarrantAsync(cited)).CitationId!.Value;
        await Send(new AcquireArrestLockCommand(arrest));
        await Send(new AcquireCitationLockCommand(citation));
        await Send(new AcquireIncidentLockCommand(report.Incident));
        ActWith(NonHolder);

        var held = await RefusedAsync(ArrestPseudonyms.HeldCode, () => Send(new UnlinkArrestFromIncidentCommand(arrest, report.Incident)));
        Assert.Equal(ArrestPseudonyms.WarrantHeldMessage, held.Message);
        held = await RefusedAsync(CitationPseudonyms.HeldCode, () => Send(new UnlinkCitationFromIncidentCommand(citation, report.Incident)));
        Assert.Equal(CitationPseudonyms.WarrantHeldMessage, held.Message);
        // Not told of a warrant that they may not read.
        ActWith(NonHolder.Where(p => p != Permissions.WarrantRead).ToHashSet());
        Assert.Equal(ArrestPseudonyms.UnseenHeldMessage,
            (await RefusedAsync(ArrestPseudonyms.HeldCode, () => Send(new UnlinkArrestFromIncidentCommand(arrest, report.Incident)))).Message);

        // Whoever may see the name takes them off, and a form loaded before shows a pseudonym that is gone.
        ActWith(Holder);
        var before = ((await WarrantShownAsync(served)).Version, (await WarrantShownAsync(cited)).Version);
        await Send(new UnlinkArrestFromIncidentCommand(arrest, report.Incident));
        await Send(new UnlinkCitationFromIncidentCommand(citation, report.Incident));
        Assert.NotEqual(before.Item1, (await WarrantShownAsync(served)).Version);
        Assert.NotEqual(before.Item2, (await WarrantShownAsync(cited)).Version);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_arrest_that_an_order_arose_from_stays_on_the_report_whomever_the_order_protects(bool isTheVictim)
    {
        var report = await ReportAsync();
        var arrest = await ArrestOfAsync(report.Suspect, report);
        var order = await OrderAsync(report.Suspect, isTheVictim ? report.Victim : await CreateNameAsync("Neighborly", "Nora", Adult));
        await Send(new LinkProtectionOrderRecordsCommand(order, null, arrest));

        ActWith(NonHolder);
        Assert.Equal(isTheVictim, (await OrderShownAsync(order)).LinkedArrest is null);
        // Off the report the arrest would be shown on the order again. The answer is the same for an order that shows it now, and says nothing of an order.
        var held = await RefusedAsync(ArrestPseudonyms.HeldCode, () => Send(new UnlinkArrestFromIncidentCommand(arrest, report.Incident)));
        Assert.Equal(ArrestPseudonyms.UnseenHeldMessage, held.Message);
        ActWith(Holder);
        await Send(new UnlinkArrestFromIncidentCommand(arrest, report.Incident));
        ActWith(NonHolder);
        Assert.Equal(arrest, (await OrderShownAsync(order)).LinkedArrest!.Id);
    }

    [Fact]
    public async Task Moving_whom_a_warrant_or_an_order_names_is_refused_alike_right_or_wrong()
    {
        var report = await ReportAsync();
        var stranger = await CreateNameAsync("Wrong", "Guess", new DateTime(1970, 1, 1));
        var warrant = await LinkedWarrantAsync(report);
        var order = await OrderAsync(report.Suspect, stranger);
        await Send(new LinkProtectionOrderRecordsCommand(order, report.Incident, null));
        var restrained = (await StoredOrderAsync(order)).Parties.Single(p => p.NameId == report.Suspect).Id;
        var other = await CreateNameAsync("Another", "Guess", new DateTime(1971, 1, 1));

        ActWith(NonHolder);
        var answers = new List<(string, string)>();
        foreach (var to in new[] { report.Victim, other })
        {
            answers.Add(await AnswerAsync(() => MoveAsync(NameLinkRecordTypes.WarrantSubject, warrant, report.Suspect, to)));
            answers.Add(await AnswerAsync(() => MoveAsync(NameLinkRecordTypes.ProtectionOrderParty, restrained, report.Suspect, to)));
        }
        Assert.Equal((RelinkNameRecordHandler.WithheldCode, RelinkNameRecordHandler.WithheldMessage), Assert.Single(answers.Distinct()));

        ActWith(Holder);
        await MoveAsync(NameLinkRecordTypes.WarrantSubject, warrant, report.Suspect, other);
        Assert.Equal(other, (await StoredWarrantAsync(warrant)).SubjectNameId);
        // Why it was moved is typed text too.
        ActWith(NonHolder);
        Assert.Equal("Not him, says [A.B.]", (await WarrantShownAsync(warrant)).History.Relinks.Single().Reason);
    }

    private Task<RelinkNameRecordResult> MoveAsync(string recordType, Guid record, Guid from, Guid to) =>
        Send(new RelinkNameRecordCommand(recordType, record, from, to, "Not him, says Alma Pseudovictim"));

    [Fact]
    public async Task A_form_opened_before_the_pseudonym_was_withdrawn_does_not_save_it_over_the_name()
    {
        var report = await ReportAsync();
        var warrant = await LinkedWarrantAsync(report);
        ActWith(NonHolder);
        var opened = await WarrantShownAsync(warrant);
        ActWith(Holder);
        await Send(new WithdrawVictimPseudonymCommand(report.Pseudonym, null, "Asked for by her"));

        ActWith(NonHolder);
        await Assert.ThrowsAnyAsync<Exception>(() => Send(new UpdateWarrantCommand(warrant, SentBack(opened), opened.Version)));
        Assert.Equal($"No contact with Alma Pseudovictim, nor to go to {Street}", (await StoredWarrantAsync(warrant)).BondNote);
    }

    [Fact]
    public async Task A_charge_shown_before_the_victims_street_was_corrected_is_not_saved_over_it()
    {
        var report = await ReportAsync();
        var warrant = (await Send(new CreateWarrantCommand(await WarrantDetailsAsync(report.Suspect) with
        {
            BondNote = null, CautionNote = null, Notes = null, Charges = [new(null, $"Burglary of {Street}"), new(null, "Failure to appear")],
        }))).Id;
        await Send(new LinkWarrantRecordsCommand(warrant, report.Incident, null, null));
        ActWith(NonHolder);
        var opened = await WarrantShownAsync(warrant);
        Assert.Equal("Burglary of [Withheld]", opened.Charges[0].OffenseText);

        // She never lived there: no version of the warrant moves, and nothing in the charge is replaced from here on.
        await using (var db = CreateDb())
            await db.Set<NameAddress>().Where(a => a.NameId == report.Victim).ExecuteDeleteAsync();
        Assert.Equal($"Burglary of {Street}", (await WarrantShownAsync(warrant)).Charges[0].OffenseText);
        var refused = await Assert.ThrowsAsync<FluentValidation.ValidationException>(
            () => Send(new UpdateWarrantCommand(warrant, SentBack(opened) with { PaperLocation = "Records, drawer 4" }, opened.Version)));
        Assert.Equal(("Details.Charges", PseudonymScreens.TextOutdatedMessage), (refused.Errors.Single().PropertyName, refused.Errors.Single().ErrorMessage));
        Assert.Equal($"Burglary of {Street}", (await StoredWarrantAsync(warrant)).Charges.OrderBy(c => c.Sequence).First().OffenseText);
    }

    [Theory]
    // As the form sends them: in the order shown, one with its counts changed, to those of the other as well.
    [InlineData(1, 1, 3, 1, false)]
    [InlineData(1, 1, 1, 3, false)]
    [InlineData(1, 2, 2, 2, false)]
    // The same two the other way round.
    [InlineData(1, 2, 2, 1, true)]
    public async Task Two_charges_shown_alike_each_keep_their_own_words(int first, int second, int firstSent, int secondSent, bool otherWayRound)
    {
        var report = await ReportAsync();
        var (one, two) = ($"Burglary of {Street}", $"Burglary of {Street.ToUpperInvariant()}");
        var warrant = (await Send(new CreateWarrantCommand(await WarrantDetailsAsync(report.Suspect) with
        {
            BondNote = null, CautionNote = null, Notes = null, Charges = [new(null, one, first), new(null, two, second)],
        }))).Id;
        await Send(new LinkWarrantRecordsCommand(warrant, report.Incident, null, null));
        ActWith(NonHolder);
        var sent = SentBack(await WarrantShownAsync(warrant));
        Assert.Equal(["Burglary of [Withheld]", "Burglary of [Withheld]"], sent.Charges.Select(c => c.OffenseText));

        await Send(new UpdateWarrantCommand(warrant, sent with { Charges = [sent.Charges[0] with { Counts = firstSent }, sent.Charges[1] with { Counts = secondSent }] }));

        Assert.Equal(otherWayRound ? [(two, firstSent), (one, secondSent)] : [(one, firstSent), (two, secondSent)],
            (await StoredWarrantAsync(warrant)).Charges.OrderBy(c => c.Sequence).Select(c => (c.OffenseText!, c.Counts)));
    }

    [Fact]
    public async Task Why_a_lock_was_taken_over_is_told_under_the_pseudonym_and_the_audit_log_withholds_it()
    {
        const string reason = "Alma Pseudovictim is waiting on it.";
        var report = await ReportAsync();
        var warrant = await LinkedWarrantAsync(report);
        var neighbor = await CreateNameAsync("Neighborly", "Nora", Adult);
        var order = await OrderAsync(report.Suspect, neighbor);
        var ofVictim = await OrderAsync(report.Suspect, report.Victim);
        foreach (var id in new[] { order, ofVictim })
            await Send(new LinkProtectionOrderRecordsCommand(id, report.Incident, null));
        await Send(new AcquireWarrantLockCommand(warrant));
        foreach (var id in new[] { order, ofVictim })
            await Send(new AcquireProtectionOrderLockCommand(id));

        ActAs(Supervisor, AgencyA);
        ActInRole(RoleNames.Supervisor, Holder);
        await Send(new TakeOverWarrantLockCommand(warrant, reason));
        foreach (var id in new[] { order, ofVictim })
            await Send(new TakeOverProtectionOrderLockCommand(id, reason));
        await MoveAsync(NameLinkRecordTypes.ProtectionOrderParty, (await StoredOrderAsync(order)).Parties.Single(p => p.NameId == neighbor).Id, neighbor,
            await CreateNameAsync("Neighborly", "Noreen", Adult));
        await MoveAsync(NameLinkRecordTypes.WarrantSubject, warrant, report.Suspect, await CreateNameAsync("Suspectson", "Dalton", Adult));

        ActAs(Officer, AgencyA);
        ActWith(NonHolder);
        Assert.Equal("[A.B.] is waiting on it.", (await Send(new GetLockTakeoverNoticeQuery(warrant)))!.Reason);
        Assert.Equal("[A.B.] is waiting on it.", (await Send(new GetLockTakeoverNoticeQuery(order)))!.Reason);
        // The order names her itself.
        Assert.Equal(reason, (await Send(new GetLockTakeoverNoticeQuery(ofVictim)))!.Reason);

        async Task<IReadOnlyList<AuditLogEntryDto>> TypedRowsAsync() =>
            (await Send(new GetJurisdictionAuditLogsQuery(new AuditLogSearchRequest(FromUtc: DateTime.UtcNow.AddDays(-15), ToUtc: DateTime.UtcNow.AddDays(15), PageSize: 200))))
            .Items.Where(r => (r.AggregateId == warrant || r.AggregateId == order || r.AggregateId == ofVictim)
                && (r.EventType.Contains("LockOverridden", StringComparison.Ordinal) || r.EventType.Contains("Moved", StringComparison.Ordinal))).ToList();
        var rows = await TypedRowsAsync();
        Assert.Equal(5, rows.Count);
        // With every row about a name record, so that none says that its report protects somebody.
        Assert.All(rows, r => Assert.True(r is { NameDetailsWithheld: true, VictimPseudonymWithheld: false }));
        Assert.All(rows, r => Assert.DoesNotContain("Pseudovictim", r.Message + r.Payload, StringComparison.OrdinalIgnoreCase));
        ActWith(Holder);
        Assert.All(await TypedRowsAsync(), r => Assert.False(r.NameDetailsWithheld));
    }
}
