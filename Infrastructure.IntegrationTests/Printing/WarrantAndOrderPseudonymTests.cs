using Infrastructure.IntegrationTests.MasterIndices;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Arrests.Commands.CreateArrest;
using Modules.Records.Application.Arrests.Commands.FinalizeArrest;
using Modules.Records.Application.Arrests.Commands.OpenArrest;
using Modules.Records.Application.Cases.Commands.OpenCase;
using Modules.Records.Application.Citations.Commands.CreateCitation;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Names.Commands.SaveNameAddress;
using Modules.Records.Application.ProtectionOrders;
using Modules.Records.Application.ProtectionOrders.Commands;
using Modules.Records.Application.ProtectionOrders.Queries;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Application.Warrants;
using Modules.Records.Application.Warrants.Commands;
using Modules.Records.Application.Warrants.Queries;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Policies;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.ProtectionOrders;
using Modules.Records.Domain.Warrants;
using Permissions = Modules.Records.Application.Abstractions.Permissions;

namespace Infrastructure.IntegrationTests.Printing;

/// <summary>
/// A protected victim (roadmap 1.27) on warrants and protection orders. An order names whom it protects to every reader of orders (Family Code
/// 86.001) and a warrant names the person wanted, so what is hidden there is which report either came from; and what somebody typed on a warrant
/// about the victim of the report it came from is shown under that report's pseudonyms. What a save, a link or a move answers is in the other part.
/// </summary>
public sealed partial class WarrantAndOrderPseudonymTests : FieldContactHarness
{
    private static readonly DateTime Adult = new(1980, 6, 1);
    private const string Street = "100 Larkspur Ln";

    private static readonly IReadOnlySet<string> Holder = new HashSet<string>(Permissions.Agency);
    private static readonly IReadOnlySet<string> NonHolder = Permissions.Agency.Where(p => p != Permissions.RecordsPseudonym).ToHashSet();

    private readonly CapturingAuditWriter _audit = new();

    public WarrantAndOrderPseudonymTests() => ActWith(Holder);

    protected override void ConfigureServices(IServiceCollection services)
    {
        base.ConfigureServices(services);
        services.AddSingleton<IAuditWriter>(_audit);
        services.AddScoped<ILifecyclePolicy<Arrest>>(_ => new DefaultLifecyclePolicy<Arrest>(new DefaultClosePolicy<Arrest>()));
    }

    /// <summary>The report's id and number, the people on it, and Alma's pseudonym.</summary>
    private sealed record Report(Guid Incident, long Number, Guid Victim, Guid Suspect, Guid Pseudonym);

    /// <summary>A report on which Alma Pseudovictim, who lives at <see cref="Street"/>, is "A.B." and Dale Suspectson is somebody else.</summary>
    private async Task<Report> ReportAsync()
    {
        var incident = await CreateIncidentAsync(number: NextIncidentNumber("26-PWO"));
        var victim = await CreateNameAsync("Pseudovictim", "Alma", Adult);
        await Send(new SaveNameAddressCommand(victim, null, await CreateLocationAsync("Larkspur Ln"), null, null, null));
        var suspect = await CreateNameAsync("Suspectson", "Dale", Adult);
        var pseudonym = await ProtectAsync(incident, victim, "A.B.");
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incident, suspect, await RoleAsync(PicklistTypes.NameInvolvementRole, "Suspect")));
        await using var db = CreateDb();
        return new Report(incident, await db.Incidents.Where(i => i.Id == incident).Select(i => i.RecordNumber).SingleAsync(), victim, suspect, pseudonym);
    }

    /// <summary>The person is a victim on the incident, with a pseudonym there.</summary>
    private async Task<Guid> ProtectAsync(Guid incident, Guid name, string pseudonym)
    {
        var involvement = await Send(new LinkNameInvolvementCommand(
            InvolvementOwnerTypes.Incident, incident, name, await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim")));
        return await Send(new RecordVictimPseudonymCommand(involvement, pseudonym, VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 20)));
    }

    private static DateOnly DaysAgo(int days) => DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-days);

    private async Task<ProtectionOrderDetails> OrderDetailsAsync(Guid restrained, Guid @protected, string? terms = null)
    {
        var options = await Send(new GetProtectionOrderOptionsQuery());
        var issued = DaysAgo(5);
        return new ProtectionOrderDetails
        {
            TypeId = options.Types.Single(t => t.Value == TexasProtectionOrderTypes.EmergencyProtection).Id,
            IssuingCourtName = "Magistrate, Precinct 2",
            IssuedOn = issued,
            ReceivedOn = issued,
            ReceivedFrom = ProtectionOrderSource.Magistrate,
            OtherTerms = terms,
            Parties =
            [
                new(null, ProtectionOrderPartyRole.Restrained, restrained),
                new(null, ProtectionOrderPartyRole.Protected, @protected),
            ],
        };
    }

    private async Task<Guid> OrderAsync(Guid restrained, Guid @protected, string? terms = null)
    {
        var details = await OrderDetailsAsync(restrained, @protected, terms);
        return (await Send(new CreateProtectionOrderCommand(details, new ProtectionOrderExpiry(ProtectionOrderExpiryKind.Date, details.IssuedOn.AddDays(75))))).Id;
    }

    private async Task<WarrantDetails> WarrantDetailsAsync(Guid subject)
    {
        var options = await Send(new GetWarrantOptionsQuery());
        return new WarrantDetails
        {
            TypeId = options.Types.Single(t => t.Value == TexasWarrantTypes.CapiasProFine).Id,
            WarrantNumber = "MC-2026-07731",
            IssuingCourtName = "Springfield Municipal Court",
            IssuedOn = DaysAgo(10),
            ReceivedOn = DaysAgo(9),
            SubjectNameId = subject,
            SubjectNameAsOnWarrant = "SUSPECTSON, DALE",
            Level = WarrantLevel.Misdemeanor,
            Charges = [new(null, "Violation of an order protecting Alma Pseudovictim"), new(null, "Failure to appear")],
            BondKind = WarrantBondKind.NoBond,
            BondNote = $"No contact with Alma Pseudovictim, nor to go to {Street}",
            CautionNote = $"Alma Pseudovictim says he is armed. Often at {Street}",
            Notes = $"Alma Pseudovictim, {Street}, will call if he returns",
            Extradition = ExtraditionLimit.InStatePickupOnly,
            ExtraditionLimits = "Within the county only",
        };
    }

    private async Task<Guid> WarrantAsync(Guid subject) => (await Send(new CreateWarrantCommand(await WarrantDetailsAsync(subject)))).Id;

    /// <summary>A warrant for the report's suspect, with what <see cref="WarrantDetailsAsync"/> types about its victim, linked to the report.</summary>
    private async Task<Guid> LinkedWarrantAsync(Report report)
    {
        var warrant = await WarrantAsync(report.Suspect);
        await Send(new LinkWarrantRecordsCommand(warrant, report.Incident, null, null));
        return warrant;
    }

    private async Task<Guid> ArrestOfAsync(Guid name, Report report)
    {
        await Send(new CreateArrestCommand(name, DateTime.UtcNow.Date.AddDays(-3).AddHours(9), [report.Number], NextIncidentNumber("AR-PWO")));
        await using var db = CreateDb();
        return await db.Arrests.Where(a => a.NameId == name).Select(a => a.Id).SingleAsync();
    }

    private async Task<Guid> CitationOfAsync(Guid name, Report report)
    {
        var number = await Send(new CreateCitationCommand(
            "Disorderly conduct", DateTime.UtcNow.Date.AddDays(-3).AddHours(9), [report.Number], NextIncidentNumber("CT-PWO"), DefendantNameId: name));
        await using var db = CreateDb();
        return await db.Citations.Where(c => c.RecordNumber == number).Select(c => c.Id).SingleAsync();
    }

    private async Task<WarrantDto> WarrantShownAsync(Guid id) => (await Send(new GetWarrantByIdQuery(id)))!;
    private async Task<ProtectionOrderDto> OrderShownAsync(Guid id) => (await Send(new GetProtectionOrderByIdQuery(id)))!;

    // ---- Protection orders ----

    [Fact]
    public async Task An_order_names_whom_it_protects_and_not_the_report_that_hides_them()
    {
        var report = await ReportAsync();
        var order = await OrderAsync(report.Suspect, report.Victim, "Stay away from Alma Pseudovictim");
        var arrest = await ArrestOfAsync(report.Suspect, report);
        await Send(new LinkProtectionOrderRecordsCommand(order, report.Incident, arrest));

        ActWith(NonHolder);
        var shown = await OrderShownAsync(order);
        Assert.Contains(shown.Parties, p => p.DisplayName == "Pseudovictim, Alma");
        Assert.Equal("Stay away from Alma Pseudovictim", shown.OtherTerms);
        Assert.Null(shown.LinkedIncident);
        Assert.Null(shown.LinkedArrest);
        Assert.Null((await Send(new GetProtectionOrderByRecordNumberQuery(shown.RecordNumber)))!.LinkedIncident);
        Assert.DoesNotContain(_audit.Entries, e => e.Subjects.Contains(AuditSubject.ById(AuditSubjects.VictimPseudonym, report.Pseudonym)));

        ActWith(Holder);
        shown = await OrderShownAsync(order);
        Assert.Equal(report.Incident, shown.LinkedIncident!.Id);
        Assert.Equal(arrest, shown.LinkedArrest!.Id);
        // That they read a name the report hides is on the row of what they read.
        Assert.Contains(AuditSubject.ById(AuditSubjects.VictimPseudonym, report.Pseudonym),
            _audit.Entries.Last(e => e.RequestName == nameof(GetProtectionOrderByIdQuery)).Subjects);
    }

    [Fact]
    public async Task An_order_that_names_the_victims_other_record_or_only_its_terms_do_hides_the_report_too()
    {
        var report = await ReportAsync();
        var duplicate = await CreateNameAsync("Pseudovictim", "Alma", Adult);
        var neighbor = await CreateNameAsync("Neighborly", "Nora", Adult);
        var byDuplicate = await OrderAsync(report.Suspect, duplicate);
        var byTerms = await OrderAsync(report.Suspect, neighbor, "Nor go near Alma Pseudovictim");
        var byOther = await OrderAsync(report.Suspect, neighbor, "Nor go near the school");
        foreach (var order in new[] { byDuplicate, byTerms, byOther })
            await Send(new LinkProtectionOrderRecordsCommand(order, report.Incident, null));

        ActWith(NonHolder);
        Assert.Null((await OrderShownAsync(byDuplicate)).LinkedIncident);
        Assert.Null((await OrderShownAsync(byTerms)).LinkedIncident);
        Assert.Equal("Nor go near Alma Pseudovictim", (await OrderShownAsync(byTerms)).OtherTerms);
        Assert.Equal(report.Incident, (await OrderShownAsync(byOther)).LinkedIncident!.Id);
    }

    [Fact]
    public async Task What_the_agency_typed_on_an_order_shows_the_pseudonym_and_keeps_where_he_must_not_go()
    {
        var report = await ReportAsync();
        var neighbor = await CreateNameAsync("Neighborly", "Nora", Adult);
        var order = await OrderAsync(report.Suspect, neighbor);
        await Send(new RecordProtectionOrderServiceCommand(order, new(
            null, ProtectionOrderServiceOutcome.NotServed, DaysAgo(4), ServedByText: "Ofc. Sample", Place: Street, Notes: $"Alma Pseudovictim of {Street} answered")));
        await Send(new RecordProtectionOrderModificationCommand(order, new(
            DaysAgo(3), DaysAgo(3), ProtectionOrderSource.CourtOrClerk, Summary: $"He must stay away from {Street}, Alma Pseudovictim asked")));
        await Send(new RecordProtectionOrderCustodyNoticeCommand(order, new(
            ProtectionOrderCustodyKind.Released, DaysAgo(2), DaysAgo(2), ProtectionOrderSource.OtherAgency, $"Alma Pseudovictim was told. He says he stays at {Street}")));
        await Send(new LinkProtectionOrderRecordsCommand(order, report.Incident, null));

        ActWith(NonHolder);
        var history = (await OrderShownAsync(order)).History;
        Assert.Equal((Street, $"[A.B.] of {Street} answered"), (history.Service.Single().Place, history.Service.Single().Notes));
        Assert.Equal($"He must stay away from {Street}, [A.B.] asked", history.Modifications.Single().Summary);
        Assert.Equal($"[A.B.] was told. He says he stays at {Street}", history.CustodyNotices.Single().Note);
        // On the name's own page as on the order.
        Assert.Equal($"[A.B.] was told. He says he stays at {Street}", Assert.Single((await Send(new GetProtectionOrdersForNameQuery(neighbor)))!).Custody!.Note);

        ActWith(Holder);
        Assert.Equal($"Alma Pseudovictim was told. He says he stays at {Street}", (await OrderShownAsync(order)).History.CustodyNotices.Single().Note);
    }

    [Fact]
    public async Task Where_the_report_is_hidden_another_victim_on_it_has_no_pseudonym_on_the_order()
    {
        var report = await ReportAsync();
        var other = await CreateNameAsync("Secondhurt", "Vera", new DateTime(1991, 2, 3));
        await ProtectAsync(report.Incident, other, "C.D.");
        var order = await OrderAsync(report.Suspect, report.Victim);
        await Send(new RecordProtectionOrderCustodyNoticeCommand(order, new(
            ProtectionOrderCustodyKind.Released, DaysAgo(2), DaysAgo(2), ProtectionOrderSource.OtherAgency, "Told Alma Pseudovictim and Vera Secondhurt")));
        await Send(new LinkProtectionOrderRecordsCommand(order, report.Incident, null));

        ActWith(NonHolder);
        var shown = await OrderShownAsync(order);
        // "C.D." would say which report it is, and with it who "A.B." is there.
        Assert.Equal("Told Alma Pseudovictim and [Name withheld]", shown.History.CustodyNotices.Single().Note);
        Assert.Null(shown.LinkedIncident);
    }

    [Theory]
    [InlineData("Stay 200 yards from 100 Larkspur Ln", "[Name withheld] was told at 100 Larkspur Ln, and [Name withheld]'s sister at [Withheld]")]
    [InlineData("Nor go near Alma or her school", "[Name withheld] was told at [Withheld], and Alma's sister at [Withheld]")]
    public async Task A_victim_whom_the_terms_tell_of_and_do_not_name_is_not_named_by_what_was_typed(string terms, string note)
    {
        var report = await ReportAsync();
        await Send(new SaveNameAddressCommand(report.Victim, null, await CreateLocationAsync("Birchgrove Rd"), null, null, null));
        var neighbor = await CreateNameAsync("Neighborly", "Nora", Adult);
        var order = await OrderAsync(report.Suspect, neighbor, terms);
        await Send(new LinkRelatedProtectionOrderCommand(order, new(await OrderAsync(report.Suspect, neighbor), ProtectionOrderRelationKind.Related,
            $"Alma Pseudovictim was told at {Street}, and Alma's sister at 100 Birchgrove Rd")));
        await Send(new LinkProtectionOrderRecordsCommand(order, report.Incident, null));

        ActWith(NonHolder);
        var shown = await OrderShownAsync(order);
        // The court's words are never changed, and would say who "A.B." is beside the link. What they tell of her stays, and her name does not.
        Assert.Equal((terms, null), (shown.OtherTerms, shown.LinkedIncident));
        Assert.Equal(note, shown.History.RelatedOrders.Single().Note);
    }

    [Fact]
    public async Task A_pseudonym_that_only_a_hidden_report_gives_is_not_said()
    {
        // Vera is protected on both reports, under another pseudonym and another first name on each, and Alma, whom the warrant is for, on the first.
        var hidden = await ReportAsync();
        var vera = await CreateNameAsync("Secondhurt", "Vera", new DateTime(1991, 2, 3));
        await ProtectAsync(hidden.Incident, vera, "C.D.");
        var other = await CreateIncidentAsync(number: NextIncidentNumber("26-PWO"));
        await ProtectAsync(other, vera, "E.F.");
        await using (var db = CreateDb())
        {
            var number = await db.Incidents.Where(i => i.Id == other).Select(i => i.RecordNumber).SingleAsync();
            var warrant = (await Send(new CreateWarrantCommand(await WarrantDetailsAsync(hidden.Victim) with
            {
                SubjectNameAsOnWarrant = "PSEUDOVICTIM, ALMA", Notes = "Vera Secondhurt will call",
            }))).Id;
            var citation = await CitationOfAsync(hidden.Victim, hidden with { Number = number });
            await Send(new LinkWarrantRecordsCommand(warrant, hidden.Incident, citation, null));

            ActWith(NonHolder);
            var shown = await WarrantShownAsync(warrant);
            Assert.Null(shown.LinkedIncident);
            // Not "C.D.", which would say which report the warrant came from.
            Assert.Equal("[E.F.] will call", shown.Notes);
        }
    }

    [Fact]
    public async Task What_another_order_says_of_its_link_is_shown_as_that_order_shows_it()
    {
        var report = await ReportAsync();
        var neighbor = await CreateNameAsync("Neighborly", "Nora", Adult);
        var from = await OrderAsync(report.Suspect, neighbor);
        var to = await OrderAsync(report.Suspect, neighbor);
        await Send(new LinkRelatedProtectionOrderCommand(from, new(to, ProtectionOrderRelationKind.Related, "Alma Pseudovictim is on both")));
        await Send(new LinkProtectionOrderRecordsCommand(from, report.Incident, null));

        ActWith(NonHolder);
        Assert.Equal("[A.B.] is on both", (await OrderShownAsync(from)).History.RelatedOrders.Single().Note);
        Assert.Equal("[A.B.] is on both", (await OrderShownAsync(to)).History.RelatedOrders.Single().Note);
        ActWith(Holder);
        Assert.Equal("Alma Pseudovictim is on both", (await OrderShownAsync(to)).History.RelatedOrders.Single().Note);
    }

    // ---- Warrants ----

    [Fact]
    public async Task What_was_typed_on_a_warrant_shows_the_pseudonym()
    {
        var report = await ReportAsync();
        var warrant = await LinkedWarrantAsync(report);

        ActWith(NonHolder);
        var shown = await WarrantShownAsync(warrant);
        Assert.Equal(("Suspectson, Dale", "SUSPECTSON, DALE"), (shown.Subject.DisplayName, shown.Subject.NameAsOnWarrant));
        Assert.Equal(report.Incident, shown.LinkedIncident!.Id);
        Assert.Equal($"No contact with [A.B.], nor to go to {Street}", shown.Bond.Note);
        Assert.Equal(["Violation of an order protecting [A.B.]", "Failure to appear"], shown.Charges.Select(c => c.OffenseText));
        Assert.Equal("[A.B.], [Withheld], will call if he returns", shown.Notes);
        // Where the person may be, or must not go on bond, is the officer's to know: only the name is replaced in a caution and in the bond's note.
        Assert.Equal($"[A.B.] says he is armed. Often at {Street}", shown.CautionNote);
        Assert.Equal($"No contact with [A.B.], nor to go to {Street}", (await Send(new GetWarrantByRecordNumberQuery(shown.RecordNumber)))!.Bond.Note);
        var onName = Assert.Single((await Send(new GetWarrantsForNameQuery(report.Suspect)))!);
        Assert.Equal("Violation of an order protecting [A.B.]", onName.Offenses[0]);
        Assert.Equal($"No contact with [A.B.], nor to go to {Street}", onName.Bond!.Note);

        ActWith(Holder);
        Assert.Equal($"No contact with Alma Pseudovictim, nor to go to {Street}", (await WarrantShownAsync(warrant)).Bond.Note);
        Assert.Contains(AuditSubject.ById(AuditSubjects.VictimPseudonym, report.Pseudonym),
            _audit.Entries.Last(e => e.RequestName == nameof(GetWarrantByIdQuery)).Subjects);
    }

    [Fact]
    public async Task What_was_typed_in_a_warrants_history_shows_the_pseudonym_and_keeps_where_service_was_tried()
    {
        var report = await ReportAsync();
        var warrant = await LinkedWarrantAsync(report);
        var result = (await Send(new GetWarrantOptionsQuery())).AttemptResults[0].Id;
        await Send(new RecordWarrantServiceAttemptCommand(warrant, new(
            DateTime.UtcNow.AddHours(-5), result, ByText: "Ofc. Sample", AddressTried: Street, Note: $"Alma Pseudovictim at {Street} had not seen him")));
        var confirmation = await Send(new RecordWarrantConfirmationCommand(warrant, new(
            DateTime.UtcNow.AddHours(-4), WarrantConfirmedWith.Clerk, WarrantConfirmationOutcome.Confirmed, "Court clerk", "Alma Pseudovictim had called")));
        await Send(new WithdrawWarrantEntryCommand(warrant, WarrantHistoryKind.Confirmation, confirmation, "It was about Alma Pseudovictim"));

        ActWith(NonHolder);
        var history = (await WarrantShownAsync(warrant)).History;
        var attempt = history.Attempts.Single();
        Assert.Equal((Street, $"[A.B.] at {Street} had not seen him"), (attempt.AddressTried, attempt.Note));
        Assert.Equal(("[A.B.] had called", "It was about [A.B.]"),
            (history.Confirmations.Single().Note, history.Confirmations.Single().Withdrawal!.Reason));
    }

    [Theory]
    [InlineData("Case")]
    [InlineData("Citation")]
    [InlineData("Arrest")]
    public async Task A_warrant_that_goes_with_the_reports_case_citation_or_arrest_shows_the_pseudonym_too(string by)
    {
        var report = await ReportAsync();
        var warrant = await WarrantAsync(report.Suspect);
        await TieAsync(warrant, report, report.Suspect, by);

        ActWith(NonHolder);
        var shown = await WarrantShownAsync(warrant);
        Assert.Equal($"No contact with [A.B.], nor to go to {Street}", shown.Bond.Note);
        Assert.True(shown.LinkedCase is not null || shown.LinkedCitation is not null || shown.History.Services.SingleOrDefault()?.Arrest is not null);
    }

    /// <summary>The warrant goes with the report by its case, by a citation of the person, or by the arrest of them that served it.</summary>
    private async Task TieAsync(Guid warrant, Report report, Guid person, string by)
    {
        switch (by)
        {
            case "Case":
                await Send(new LinkWarrantRecordsCommand(warrant, null, null, await Send(new OpenCaseCommand(report.Incident))));
                break;
            case "Citation":
                await Send(new LinkWarrantRecordsCommand(warrant, null, await CitationOfAsync(person, report), null));
                break;
            default:
                var arrest = await ArrestOfAsync(person, report);
                await Send(new OpenArrestCommand(arrest));
                await Send(new FinalizeArrestCommand(arrest));
                await Send(new RecordWarrantServiceCommand(warrant, new(WarrantServiceMethod.Arrested, DateTime.UtcNow.AddHours(-2), ArrestId: arrest, ByText: "Ofc. Sample")));
                break;
        }
    }

    [Fact]
    public async Task A_warrant_for_the_victim_names_them_and_not_the_report_that_hides_them()
    {
        var report = await ReportAsync();
        var warrant = await WarrantAsync(report.Victim);
        await Send(new LinkWarrantRecordsCommand(warrant, report.Incident, await CitationOfAsync(report.Victim, report), await Send(new OpenCaseCommand(report.Incident))));

        ActWith(NonHolder);
        var shown = await WarrantShownAsync(warrant);
        Assert.Equal("Pseudovictim, Alma", shown.Subject.DisplayName);
        Assert.Null(shown.LinkedIncident);
        Assert.Null(shown.LinkedCase);
        // The citation's own screen names whom it was written to (the owner's ruling of 6 December 2026).
        Assert.NotNull(shown.LinkedCitation);
        // It is the warrant's own person that these are about.
        Assert.Equal($"No contact with Alma Pseudovictim, nor to go to {Street}", shown.Bond.Note);

        ActWith(Holder);
        Assert.Equal(report.Incident, (await WarrantShownAsync(warrant)).LinkedIncident!.Id);
    }

    /// <summary>
    /// The person wanted was once typed on the victim's record by mistake (roadmap 1.29, D17). That a name of theirs is one the record had makes them nobody the warrant names as
    /// the victim: her name stays withheld, his stays as it was typed.
    /// </summary>
    [Theory]
    [InlineData(null, false)]
    [InlineData(null, true)]
    [InlineData("1985-01-09", false)]
    public async Task A_warrant_for_whoever_was_typed_on_the_victims_record_does_not_name_the_victim(string? born, bool inTheCourtsWords)
    {
        var incident = await CreateIncidentAsync(number: NextIncidentNumber("26-PWO"));
        var victim = await CreateNameAsync("Suspectson", "Dale");
        await EditNameAsync(victim, c => c with { LastOrBusinessName = "Pseudovictim", FirstName = "Alma" });
        await Send(new SaveNameAddressCommand(victim, null, await CreateLocationAsync("Larkspur Ln"), null, null, null));
        await ProtectAsync(incident, victim, "A.B.");
        var suspect = await CreateNameAsync("Suspectson", "Dale", born is null ? null : DateTime.Parse(born, System.Globalization.CultureInfo.InvariantCulture));
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incident, suspect, await RoleAsync(PicklistTypes.NameInvolvementRole, "Suspect")));
        var details = await WarrantDetailsAsync(suspect);
        var warrant = (await Send(new CreateWarrantCommand(details with
        {
            Charges = inTheCourtsWords ? [new(null, "Assault by Dale Suspectson")] : details.Charges,
            Notes = $"Dale Suspectson is armed. Alma Pseudovictim, {Street}, will call if he returns",
        }))).Id;
        await Send(new LinkWarrantRecordsCommand(warrant, incident, null, null));

        ActWith(NonHolder);
        var shown = await WarrantShownAsync(warrant);
        Assert.Equal("Suspectson, Dale", shown.Subject.DisplayName);
        Assert.StartsWith("Dale Suspectson is armed. [", shown.Notes, StringComparison.Ordinal);
        Assert.DoesNotContain("Pseudovictim", shown.Notes, StringComparison.Ordinal);
        Assert.DoesNotContain("Larkspur", shown.Notes, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task What_is_the_name_of_the_person_wanted_too_stays_as_typed(bool isOnTheReport)
    {
        var report = await ReportAsync();
        var brother = await CreateNameAsync("Pseudovictim", "Carl", Adult);
        if (isOnTheReport)
            await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, report.Incident, brother, await RoleAsync(PicklistTypes.NameInvolvementRole, "Suspect")));
        var details = await WarrantDetailsAsync(brother) with
        {
            SubjectNameAsOnWarrant = "PSEUDOVICTIM, CARL", CautionNote = "Pseudovictim is armed. Carl Pseudovictim will run. Alma, or Alma Pseudovictim, may be there",
        };
        var warrant = (await Send(new CreateWarrantCommand(details))).Id;
        await Send(new LinkWarrantRecordsCommand(warrant, report.Incident, null, null));

        ActWith(NonHolder);
        // The danger is his, and neither the pseudonym nor a mark in place of his name puts it on her.
        Assert.Equal("Pseudovictim is armed. Carl Pseudovictim will run. [A.B.], or [A.B.], may be there", (await WarrantShownAsync(warrant)).CautionNote);
    }

    [Fact]
    public async Task The_number_of_a_report_that_is_not_shown_is_not_told_by_what_was_typed()
    {
        var report = await ReportAsync();
        string number;
        await using (var db = CreateDb())
            number = await db.Incidents.Where(i => i.Id == report.Incident).Select(i => i.IncidentNum).SingleAsync();
        await using (var db = CreateDb())
            await db.Incidents.Where(i => i.Id == report.Incident)
                .ExecuteUpdateAsync(set => set.SetProperty(i => i.CFSNum, "CFS-2026-004417").SetProperty(i => i.LocalNum, "2207"));
        async Task<Guid> LinkedAsync(Guid subject, string asOnWarrant)
        {
            var id = (await Send(new CreateWarrantCommand(await WarrantDetailsAsync(subject) with
            {
                SubjectNameAsOnWarrant = asOnWarrant, Notes = $"See {number}, and call first", PaperLocation = "Filed by CFS 2026 004417, at 2207 Main", Charges = [new(null, "Failure to appear", OriginalCaseNumber: number)],
            }))).Id;
            await Send(new LinkWarrantRecordsCommand(id, report.Incident, null, null));
            return id;
        }
        var ofVictim = await LinkedAsync(report.Victim, "PSEUDOVICTIM, ALMA");
        var ofSuspect = await LinkedAsync(report.Suspect, "SUSPECTSON, DALE");
        var order = await OrderAsync(report.Suspect, report.Victim);
        await Send(new RecordProtectionOrderCustodyNoticeCommand(order, new(
            ProtectionOrderCustodyKind.Confined, DaysAgo(2), DaysAgo(2), ProtectionOrderSource.OtherAgency, $"Booked on {number}")));
        await Send(new LinkProtectionOrderRecordsCommand(order, report.Incident, null));

        ActWith(NonHolder);
        var shown = await WarrantShownAsync(ofVictim);
        Assert.Equal(("See [Withheld], and call first", "[Withheld]"), (shown.Notes, shown.Charges.Single().OriginalCaseNumber));
        Assert.Equal("Booked on [Withheld]", (await OrderShownAsync(order)).History.CustodyNotices.Single().Note);
        // Its call's number too, but not one so short that it can be a house's.
        Assert.Equal("Filed by [Withheld], at 2207 Main", shown.PaperLocation);
        // Shown where the report is.
        shown = await WarrantShownAsync(ofSuspect);
        Assert.Equal(($"See {number}, and call first", number), (shown.Notes, shown.Charges.Single().OriginalCaseNumber));

        // Sent back as shown, both are kept.
        var opened = await WarrantShownAsync(ofVictim);
        await Send(new UpdateWarrantCommand(ofVictim, SentBack(opened) with { BondNote = "None set" }, opened.Version));
        var stored = await StoredWarrantAsync(ofVictim);
        Assert.Equal(($"See {number}, and call first", number, "None set"), (stored.Notes, stored.Charges.Single().OriginalCaseNumber, stored.BondNote));
    }

    [Fact]
    public async Task An_agency_outside_Texas_shows_warrants_and_orders_as_typed_until_it_turns_the_pseudonyms_on()
    {
        var report = await ReportAsync();
        var warrant = await LinkedWarrantAsync(report);
        var order = await OrderAsync(report.Suspect, report.Victim);
        await Send(new LinkProtectionOrderRecordsCommand(order, report.Incident, null));
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.AgencyState, "OK"));

        ActWith(NonHolder);
        Assert.Equal($"No contact with Alma Pseudovictim, nor to go to {Street}", (await WarrantShownAsync(warrant)).Bond.Note);
        Assert.Equal(report.Incident, (await OrderShownAsync(order)).LinkedIncident!.Id);

        ActWith(Holder);
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.PseudonymOnScreens, "On"));
        ActWith(NonHolder);
        Assert.Equal($"No contact with [A.B.], nor to go to {Street}", (await WarrantShownAsync(warrant)).Bond.Note);
        Assert.Null((await OrderShownAsync(order)).LinkedIncident);
    }
}
