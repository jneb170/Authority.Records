using FluentValidation;
using Infrastructure.IntegrationTests.MasterIndices;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Cases.Commands.OpenCase;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Evidence.Items;
using Modules.Records.Application.Evidence.Locations;
using Modules.Records.Application.Involvements.Commands.LinkPropertyInvolvement;
using Modules.Records.Application.PropertyItems;
using Modules.Records.Application.PropertyItems.Commands.CreatePropertyItem;
using Modules.Records.Application.Retention;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Evidence;
using Modules.Records.Domain.Evidence;
using Modules.Records.Domain.Retention;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Retention;

/// <summary>
/// Roadmap 1.20R, D1, D4, D9 and D25 through the real pipeline: which records count as one with a report, what keeps them, from which day
/// the period counts, and that nobody learns from the answer of a record they may not see. The agency is in Oklahoma, where no state
/// schedule is on file, and lets everything in bands B to N go: B to D after 8 years, E and N after 3. Each test has a database of its own.
/// </summary>
public sealed class RetentionStatusFlowTests : MasterIndexHarness, IDisposable
{
    private const string Rules = "B=8y|PS-1,C=8y|PS-1,D=8y|PS-1,E=3y|PS-2,N=3y|PS-3";
    private static readonly RecordRetentionStatusDto NoAnswer = new("", Guid.Empty, nameof(RetentionStanding.Kept), null, null, null, null, null, null, null);
    private static readonly IReadOnlySet<string> Clerk = RolePermissions.For(RoleNames.Records);
    private static readonly IReadOnlySet<string> Custodian =
        new HashSet<string>([.. RolePermissions.For(RoleNames.Records), .. RolePermissions.For(RoleNames.CustodianOfRecords)]);

    /// <summary>A clerk who also places evidence holds, and so records and reads the conclusions of prosecutions.</summary>
    private static readonly IReadOnlySet<string> WithHolds = new HashSet<string>([.. RolePermissions.For(RoleNames.Records), Permissions.EvidenceHold]);

    private readonly TestCustodyKeys _keys = new();
    private int _serials;

    public RetentionStatusFlowTests()
    {
        ActAs(UserA, AgencyA);
        ActWith(Clerk);
    }

    void IDisposable.Dispose()
    {
        Dispose();
        _keys.Dispose();
    }

    protected override void ConfigureServices(IServiceCollection services) => _keys.AddTo(services);

    // ---- Arrangement ----

    private async Task ScheduleAsync(string rules = Rules, string bands = "D=13B,E=23C", string state = "OK")
    {
        await using var db = CreateDb();
        void Store(string key, string value) => db.AgencyConfigurations.Add(new AgencyConfiguration(JurisdictionId, AgencyA, key, value));
        Store(ConfigurationKeys.AgencyState, state);
        Store(ConfigurationKeys.RecordsRetentionRulesIncidents, rules);
        Store(ConfigurationKeys.RecordsRetentionRulesArrests, rules);
        Store(ConfigurationKeys.RecordsRetentionRulesCitations, rules);
        Store(ConfigurationKeys.RetentionOffenseBands, bands);
        await db.SaveChangesAsync();
    }

    private DateOnly Today()
    {
        using var scope = Provider.CreateScope();
        return EvidenceItemRules.AgencyDate(scope.ServiceProvider.GetRequiredService<IAgencyTimeZoneProvider>(), AgencyA, DateTime.UtcNow);
    }

    /// <summary>Noon on the agency's calendar, that many days before its today.</summary>
    private DateTime DaysAgo(int days)
    {
        using var scope = Provider.CreateScope();
        return TimeZoneInfo.ConvertTimeToUtc(Today().AddDays(-days).ToDateTime(new TimeOnly(12, 0)),
            scope.ServiceProvider.GetRequiredService<IAgencyTimeZoneProvider>().GetTimeZone(AgencyA));
    }

    /// <summary>A report as it would be had it ended that long ago and nobody touched it since.</summary>
    private async Task EndedAsync<T>(Guid id, int daysAgo, RecordStatus status = RecordStatus.Closed) where T : StatefulAggregateRoot<T>
    {
        var at = DaysAgo(daysAgo);
        await using var db = CreateDb();
        Assert.Equal(1, await db.Set<T>().Where(r => r.Id == id).ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, status)));
        Assert.Equal(1, await db.Set<T>().Where(r => r.Id == id).ExecuteUpdateAsync(s => s.SetProperty(r => EF.Property<DateTime?>(r, "ModifiedAt"), at)));
        if (status is RecordStatus.Closed or RecordStatus.Archived)
            await db.Set<T>().Where(r => r.Id == id).ExecuteUpdateAsync(s => s.SetProperty(r => EF.Property<DateTime?>(r, "ClosedAtUtc"), at));
    }

    private async Task<Guid> IncidentAsync(int endedDaysAgo, params string[] offenses)
    {
        var id = await CreateIncidentAsync();
        if (offenses.Length > 0)
        {
            await using var db = CreateDb();
            var incident = await db.Incidents.Include(i => i.Offenses).SingleAsync(i => i.Id == id);
            var context = new UserModificationContext(UserA);
            incident.AcquireLock(context, TimeSpan.FromMinutes(5));
            foreach (var code in offenses)
                db.Add(incident.AddOffense(code, new IncidentOffenseDetails { AttemptedCompleted = "C", LocationType = "20", BiasMotivations = ["88"] }, context));
            incident.ReleaseLock(context);
            await db.SaveChangesAsync();
        }
        await EndedAsync<Incident>(id, endedDaysAgo);
        return id;
    }

    private Guid Charge(AppDbContext db, OffenseLevel level)
    {
        var charge = new Charge(JurisdictionId, AgencyA, "OK", $"Offense {++_serials}", "Test", "B", "Society", "90Z", level, isCitationEligible: true);
        db.Charges.Add(charge);
        return charge.Id;
    }

    /// <summary>An arrest that ended that long ago; <paramref name="concluded"/> records its prosecution as over, so that only its own dates and charge count.</summary>
    private async Task<Guid> ArrestAsync(int endedDaysAgo, OffenseLevel? level, Guid? onIncident = null, bool asArrestee = true, int? concluded = null)
    {
        Guid id;
        await using (var db = CreateDb())
        {
            var arrest = new Arrest(JurisdictionId, AgencyA, await CreateNameAsync("Arrestee", $"Sam{++_serials}"), new DateTime(2015, 12, 1, 9, 0, 0), NextIncidentNumber("AR-"), null);
            db.Arrests.Add(arrest);
            id = arrest.Id;
            if (level is { } of)
                db.ArrestChargeLinks.Add(new ArrestChargeLink(JurisdictionId, id, Charge(db, of), UserA));
            if (onIncident is { } incident)
            {
                var link = new IncidentArrestLink(JurisdictionId, incident, id, UserA);
                link.SetReportAsArrestee(asArrestee, UserA);
                db.IncidentArrestLinks.Add(link);
            }
            await db.SaveChangesAsync();
        }
        await EndedAsync<Arrest>(id, endedDaysAgo);
        if (concluded is { } days)
            await ConcludedAsync(InvolvementOwnerTypes.Arrest, id, days);
        return id;
    }

    private async Task<Guid> CitationAsync(int endedDaysAgo, OffenseLevel? level, Guid? onIncident = null, bool concluded = true)
    {
        Guid id;
        await using (var db = CreateDb())
        {
            var citation = new Citation(JurisdictionId, AgencyA, "Test citation", new DateTime(2015, 12, 1, 9, 0, 0), NextIncidentNumber("CT-"));
            db.Citations.Add(citation);
            id = citation.Id;
            if (level is { } of)
                db.CitationChargeLinks.Add(new CitationChargeLink(JurisdictionId, id, Charge(db, of), UserA));
            if (onIncident is { } incident)
                db.IncidentCitationLinks.Add(new IncidentCitationLink(JurisdictionId, incident, id, UserA));
            await db.SaveChangesAsync();
        }
        await EndedAsync<Citation>(id, endedDaysAgo);
        if (concluded)
            await ConcludedAsync(InvolvementOwnerTypes.Citation, id, endedDaysAgo);
        return id;
    }

    private async Task ConcludedAsync(string ownerType, Guid id, int daysAgo)
    {
        await using var db = CreateDb();
        db.EvidenceHoldReleases.Add(EvidenceHoldRelease.OfProsecution(JurisdictionId, AgencyA, ownerType, id, "Example court", "CR-1",
            Today().AddDays(-daysAgo), null, new EvidencePerson(UserA, "Clerk Ames", null), DateTime.UtcNow, Today(), DaysAgo(daysAgo).AddHours(12)));
        await db.SaveChangesAsync();
    }

    private Task<RecordRetentionStatusDto?> AskAsync(string type, Guid id) => Send(new GetRecordRetentionStatusQuery(type, id));

    private async Task<RecordRetentionStatusDto> OfIncidentAsync(Guid id)
    {
        var told = await AskAsync(InvolvementOwnerTypes.Incident, id);
        return Assert.IsType<RecordRetentionStatusDto>(told);
    }

    private static void AssertKept(RecordRetentionStatusDto? told) =>
        Assert.Equal(NoAnswer, Assert.IsType<RecordRetentionStatusDto>(told) with { RecordType = "", RecordId = Guid.Empty });

    private static readonly int EightYears = 8 * 366;
    private static readonly int ThreeYears = 3 * 366;

    // ---- The period ----

    [Fact]
    public async Task An_agency_that_set_no_schedule_keeps_every_record()
    {
        AssertKept(await OfIncidentAsync(await IncidentAsync(20 * 366)));
    }

    [Fact]
    public async Task A_closed_report_is_told_its_period_from_its_last_change_with_the_item_of_the_schedule()
    {
        await ScheduleAsync();
        var id = await IncidentAsync(100);
        var counts = Today().AddDays(-100);
        var expected = new RecordRetentionStatusDto(InvolvementOwnerTypes.Incident, id, "NotYet", RetentionSeries.IncidentFamily, "N", counts, "Incident", "Closed",
            counts.AddYears(3).AddDays(1), "PS-3");
        Assert.Equal(expected, await OfIncidentAsync(id));

        await EndedAsync<Incident>(id, ThreeYears + 1);
        Assert.Equal("PeriodEnded", (await OfIncidentAsync(id)).Standing);
        // A correction since starts it again.
        var corrected = DaysAgo(5);
        await using (var db = CreateDb())
            await db.Incidents.Where(i => i.Id == id).ExecuteUpdateAsync(s => s.SetProperty(i => EF.Property<DateTime?>(i, "ModifiedAt"), corrected));
        var told = await OfIncidentAsync(id);
        Assert.Equal(("NotYet", Today().AddDays(-5), "Changed"), (told.Standing, told.CountsFrom, told.CountsFromEvent));

        // Open again, it has no end.
        await EndedAsync<Incident>(id, ThreeYears + 1, RecordStatus.Open);
        AssertKept(await OfIncidentAsync(id));
    }

    [Fact]
    public async Task In_Texas_every_record_is_kept_whatever_was_stored_before_the_agency_came_there()
    {
        await ScheduleAsync(state: "TX");
        AssertKept(await OfIncidentAsync(await IncidentAsync(20 * 366)));
    }

    // ---- The family ----

    [Fact]
    public async Task A_report_counts_as_one_with_everything_linked_to_it_and_each_gives_the_same_answer()
    {
        await ScheduleAsync();
        var incident = await IncidentAsync(1000, "23C");
        var arrest = await ArrestAsync(900, OffenseLevel.MisdemeanorUnspecified, incident, concluded: 900);
        // A second incident the arrest was made on too, and a citation on that one: linked to the first only through the arrest.
        var second = await IncidentAsync(800);
        var citation = await CitationAsync(700, OffenseLevel.MisdemeanorUnspecified, second);
        await using (var db = CreateDb())
        {
            db.IncidentArrestLinks.Add(new IncidentArrestLink(JurisdictionId, second, arrest, UserA));
            await db.SaveChangesAsync();
        }

        var expected = await OfIncidentAsync(incident);
        // The gravest of them all, from the last of them all to end.
        Assert.Equal(("NotYet", RetentionSeries.IncidentFamily, "D", Today().AddDays(-700), "Citation"),
            (expected.Standing, expected.Series, expected.Band, expected.CountsFrom, expected.CountsFromRecord));
        foreach (var (type, id) in new[] { (InvolvementOwnerTypes.Arrest, arrest), (InvolvementOwnerTypes.Incident, second), (InvolvementOwnerTypes.Citation, citation) })
            Assert.Equal(expected with { RecordType = type, RecordId = id }, await AskAsync(type, id));

        // Unlinked, the citation is a series of its own.
        await using (var db = CreateDb())
            Assert.Equal(1, await db.IncidentCitationLinks.Where(l => l.CitationId == citation).ExecuteUpdateAsync(s => s.SetProperty(l => l.IsDeleted, true)));
        Assert.Equal((RetentionSeries.CitationAlone, Today().AddDays(-700)), ((await AskAsync(InvolvementOwnerTypes.Citation, citation))!.Series,
            (await AskAsync(InvolvementOwnerTypes.Citation, citation))!.CountsFrom));
        Assert.Equal(Today().AddDays(-800), (await OfIncidentAsync(incident)).CountsFrom);
    }

    [Fact]
    public async Task An_incident_an_arrest_only_names_as_its_own_counts_too()
    {
        await ScheduleAsync();
        var incident = await IncidentAsync(1000);
        var arrest = await ArrestAsync(900, OffenseLevel.MisdemeanorUnspecified, concluded: 900);
        Assert.Equal(RetentionSeries.ArrestAlone, (await AskAsync(InvolvementOwnerTypes.Arrest, arrest))!.Series);
        await using (var db = CreateDb())
            await db.Arrests.Where(a => a.Id == arrest).ExecuteUpdateAsync(s => s.SetProperty(a => a.PrimaryIncidentId, incident));
        var told = await OfIncidentAsync(incident);
        Assert.Equal(("D", Today().AddDays(-900)), (told.Band, told.CountsFrom));
        Assert.Equal(RetentionSeries.IncidentFamily, (await AskAsync(InvolvementOwnerTypes.Arrest, arrest))!.Series);
    }

    [Theory]
    [InlineData(OffenseLevel.MisdemeanorUnspecified, "D")]
    [InlineData(OffenseLevel.FelonyUnspecified, null)] // band A, which the agency keeps
    [InlineData(null, null)] // no charge: nobody knows what it is for
    public async Task An_arrest_is_banded_by_its_charge(OffenseLevel? level, string? band)
    {
        await ScheduleAsync();
        var told = await AskAsync(InvolvementOwnerTypes.Arrest, await ArrestAsync(100, level, concluded: 100));
        Assert.Equal(band, told!.Band);
        Assert.Equal(band is null ? "Kept" : "NotYet", told.Standing);
    }

    [Fact]
    public async Task An_incident_with_an_offense_the_agency_put_in_no_band_is_in_the_gravest()
    {
        await ScheduleAsync(bands: "E=23C");
        AssertKept(await OfIncidentAsync(await IncidentAsync(EightYears, "23C", "120")));
        var minor = await OfIncidentAsync(await IncidentAsync(EightYears, "23C"));
        Assert.Equal(("PeriodEnded", "E", "PS-2"), (minor.Standing, minor.Band, minor.ScheduleItem));
    }

    [Fact]
    public async Task A_deleted_report_still_counts()
    {
        await ScheduleAsync();
        var incident = await IncidentAsync(1000);
        var arrest = await ArrestAsync(100, OffenseLevel.MisdemeanorUnspecified, incident, concluded: 100);
        await using (var db = CreateDb())
            await db.Arrests.Where(a => a.Id == arrest).ExecuteUpdateAsync(s => s.SetProperty(a => a.IsDeleted, true));
        // It ended with the change that deleted it, 100 days ago; a clerk doesn't see it, so nothing of it is told.
        AssertKept(await OfIncidentAsync(incident));
        await using (var read = CreateDb())
        {
            var facts = await RetentionFacts.ReadAsync(read, AgencyRetention.Of(await SettingsAsync()), RetentionClockRecord.Incident, incident, true, default);
            Assert.Equal((RetentionStanding.NotYet, RetentionBand.D, Today().AddDays(-100)), (facts.Outcome().Standing, facts.Outcome().Band, facts.Outcome().Clock!.On));
        }
    }

    // ---- What keeps a report whose period has ended ----

    [Fact]
    public async Task An_open_case_keeps_a_report_and_a_closed_one_counts_from_its_end()
    {
        await ScheduleAsync();
        var incident = await IncidentAsync(ThreeYears + 10);
        ActWith(null);
        var caseId = await Send(new OpenCaseCommand(incident));
        ActWith(Clerk);
        await EndedAsync<Incident>(incident, ThreeYears + 10);
        AssertKept(await OfIncidentAsync(incident));

        var closed = DaysAgo(50);
        await using (var db = CreateDb())
            await db.Cases.Where(c => c.Id == caseId).ExecuteUpdateAsync(s => s.SetProperty(c => c.Status, CaseStatus.Closed)
                .SetProperty(c => c.ClosedAtUtc, closed).SetProperty(c => EF.Property<DateTime?>(c, "ModifiedAt"), closed));
        var told = await OfIncidentAsync(incident);
        Assert.Equal(("NotYet", Today().AddDays(-50), "Case", "Closed"), (told.Standing, told.CountsFrom, told.CountsFromRecord, told.CountsFromEvent));

        // Who reads no cases is not told of one: the report reads as kept, as any other.
        ActWith(Clerk.Except([Permissions.CaseRead]).ToHashSet());
        AssertKept(await OfIncidentAsync(incident));
    }

    [Fact]
    public async Task A_prosecution_nobody_recorded_as_over_keeps_a_report_and_its_end_is_a_day_the_period_counts_from()
    {
        await ScheduleAsync();
        var arrest = await ArrestAsync(EightYears + 10, OffenseLevel.MisdemeanorUnspecified);
        AssertKept(await AskAsync(InvolvementOwnerTypes.Arrest, arrest));
        await ConcludedAsync(InvolvementOwnerTypes.Arrest, arrest, 40);
        // The day of the conclusion is told where it is recorded, with evidence.hold: a clerk is not told that it is what the period counts from.
        Assert.DoesNotContain(Permissions.EvidenceHold, Clerk);
        AssertKept(await AskAsync(InvolvementOwnerTypes.Arrest, arrest));
        ActWith(WithHolds);
        var told = await AskAsync(InvolvementOwnerTypes.Arrest, arrest);
        Assert.Equal(("NotYet", Today().AddDays(-40), "Arrest", "ProsecutionConcluded"), (told!.Standing, told.CountsFrom, told.CountsFromRecord, told.CountsFromEvent));
    }

    [Fact]
    public async Task A_citation_whose_prosecution_nobody_recorded_as_over_is_kept()
    {
        await ScheduleAsync();
        var citation = await CitationAsync(EightYears + 10, OffenseLevel.MisdemeanorUnspecified, concluded: false);
        ActWith(WithHolds);
        AssertKept(await AskAsync(InvolvementOwnerTypes.Citation, citation));
        await ConcludedAsync(InvolvementOwnerTypes.Citation, citation, EightYears + 10);
        Assert.Equal("PeriodEnded", (await AskAsync(InvolvementOwnerTypes.Citation, citation))!.Standing);
    }

    /// <summary>
    /// A filing sent after the day its arrest's prosecution ended starts one again. It keeps the report also once the arrest is off it, when
    /// nothing but the filing says so.
    /// </summary>
    [Fact]
    public async Task A_filing_sent_after_its_prosecution_ended_keeps_the_report_with_or_without_the_arrest_on_it()
    {
        await ScheduleAsync();
        var incident = await IncidentAsync(1000);
        var arrest = await ArrestAsync(950, OffenseLevel.MisdemeanorUnspecified, incident, concluded: 945);
        await FiledAsync(incident, arrest, sentDaysAgo: 940, caseClosedDaysAgo: 930);
        ActWith(WithHolds);
        AssertKept(await OfIncidentAsync(incident));
        await using (var db = CreateDb())
            Assert.Equal(1, await db.IncidentArrestLinks.Where(l => l.ArrestId == arrest).ExecuteDeleteAsync());
        AssertKept(await OfIncidentAsync(incident));

        await ConcludedAsync(InvolvementOwnerTypes.Incident, incident, 100);
        var told = await OfIncidentAsync(incident);
        Assert.Equal(("NotYet", Today().AddDays(-100)), (told.Standing, told.CountsFrom));
    }

    /// <summary>
    /// A conclusion recorded on an incident may be that of a filing its reader may not see: for an arrest sealed since, still on the incident or
    /// taken off it before, or of a case they do not read.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_conclusion_of_a_filing_hidden_from_the_reader_is_not_told(bool stillLinked)
    {
        await ScheduleAsync();
        var incident = await IncidentAsync(1000);
        var arrest = await ArrestAsync(950, OffenseLevel.MisdemeanorUnspecified, incident, concluded: 900);
        await FiledAsync(incident, arrest, sentDaysAgo: 940, caseClosedDaysAgo: 930);
        await ConcludedAsync(InvolvementOwnerTypes.Incident, incident, 100);

        ActWith(WithHolds);
        var told = await OfIncidentAsync(incident);
        Assert.Equal((Today().AddDays(-100), "Incident", "ProsecutionConcluded"), (told.CountsFrom, told.CountsFromRecord, told.CountsFromEvent));
        // Without the case its filing is on, the day would tell of it.
        ActWith(WithHolds.Except([Permissions.CaseRead]).ToHashSet());
        AssertKept(await OfIncidentAsync(incident));

        ActWith(WithHolds);
        if (!stillLinked)
        {
            await using var db = CreateDb();
            Assert.Equal(1, await db.IncidentArrestLinks.Where(l => l.ArrestId == arrest).ExecuteUpdateAsync(s => s.SetProperty(l => l.IsDeleted, true)));
            Assert.Equal(Today().AddDays(-100), (await OfIncidentAsync(incident)).CountsFrom);
        }
        await SealAsync(RestrictableRecordTypes.Arrest, arrest);
        AssertKept(await OfIncidentAsync(incident));
        ActWith(new HashSet<string>([.. Custodian, .. WithHolds]));
        Assert.Equal("ProsecutionConcluded", (await OfIncidentAsync(incident)).CountsFromEvent);
    }

    /// <summary>
    /// The prosecution of a filing is over once that is recorded on the arrest it names. The day counts for the filing's report whether or not
    /// the arrest is still on it, or a report would be let go years before the end of its own prosecution.
    /// </summary>
    [Fact]
    public async Task The_end_of_a_prosecution_recorded_on_an_arrest_taken_off_a_report_still_counts_for_the_filing_on_it()
    {
        await ScheduleAsync();
        var incident = await IncidentAsync(1000);
        var arrest = await ArrestAsync(950, OffenseLevel.MisdemeanorUnspecified, incident, concluded: 100);
        await FiledAsync(incident, arrest, sentDaysAgo: 940, caseClosedDaysAgo: 930);
        ActWith(WithHolds);
        var linked = await OfIncidentAsync(incident);
        await using (var db = CreateDb())
            Assert.Equal(1, await db.IncidentArrestLinks.Where(l => l.ArrestId == arrest).ExecuteDeleteAsync());

        var told = await OfIncidentAsync(incident);
        // Its charge no longer bands the report, but its prosecution is the report's own.
        Assert.Equal(("D", "N"), (linked.Band, told.Band));
        Assert.All(new[] { linked, told }, t => Assert.Equal(("NotYet", Today().AddDays(-100), "Arrest", "ProsecutionConcluded"),
            (t.Standing, t.CountsFrom, t.CountsFromRecord, t.CountsFromEvent)));

        // It is told as any conclusion is: to nobody without evidence.hold, the case the filing is on, or sight of the arrest.
        foreach (var without in new[] { Permissions.EvidenceHold, Permissions.CaseRead, Permissions.ArrestRead })
        {
            ActWith(WithHolds.Except([without]).ToHashSet());
            AssertKept(await OfIncidentAsync(incident));
        }
        ActWith(WithHolds);
        await SealAsync(RestrictableRecordTypes.Arrest, arrest);
        AssertKept(await OfIncidentAsync(incident));
    }

    /// <summary>A case on the incident, closed since, with a filing for the arrest sent to the prosecutor.</summary>
    private async Task FiledAsync(Guid incident, Guid arrest, int sentDaysAgo, int caseClosedDaysAgo)
    {
        ActWith(null);
        var caseId = await Send(new OpenCaseCommand(incident));
        ActWith(Clerk);
        var (sent, closed) = (DaysAgo(sentDaysAgo), DaysAgo(caseClosedDaysAgo));
        await using (var db = CreateDb())
        {
            var c = await db.Cases.SingleAsync(x => x.Id == caseId);
            db.Entry(c).Property(x => x.Status).CurrentValue = CaseStatus.Unassigned;
            c.Assign(UserA, null, null, UserA, sent);
            db.Entry(c).Property(x => x.Status).CurrentValue = CaseStatus.Active;
            var filing = c.StartFiling(1, new CaseFilingDetails(Guid.NewGuid(), arrest, Guid.NewGuid(), CaseFilings.OnBond,
                [new CaseFilingChargeDetails(Guid.NewGuid(), 1, "Theft", null, null, null)]), UserA, sent);
            db.CaseFilings.Add(filing);
            c.File(filing, CaseFilings.Portal, null, true, [new CaseDisclosedItemRef(CaseFilings.NarrativeItem, Guid.NewGuid(), "f")], false, UserA, sent);
            await db.SaveChangesAsync();
        }
        await using (var db = CreateDb())
            await db.Cases.Where(c => c.Id == caseId).ExecuteUpdateAsync(s => s.SetProperty(c => c.Status, CaseStatus.Closed)
                .SetProperty(c => c.ClosedAtUtc, closed).SetProperty(c => EF.Property<DateTime?>(c, "ModifiedAt"), closed));
        await EndedAsync<Incident>(incident, 1000);
        await EndedAsync<Arrest>(arrest, 950);
    }

    [Fact]
    public async Task A_rule_can_go_without_a_recorded_conclusion()
    {
        await ScheduleAsync("D=8y|PS-1|WithoutConclusion,E=3y|PS-2|WithoutConclusion");
        var told = await AskAsync(InvolvementOwnerTypes.Arrest, await ArrestAsync(EightYears + 10, OffenseLevel.MisdemeanorUnspecified));
        Assert.Equal(("PeriodEnded", "Closed"), (told!.Standing, told.CountsFromEvent));
    }

    [Fact]
    public async Task An_uncleared_offense_keeps_a_report_where_the_rule_says_so()
    {
        await ScheduleAsync("D=8y|PS-1|KeepUncleared,E=3y|PS-2,N=3y|PS-3");
        var uncleared = await IncidentAsync(EightYears + 10, "13B");
        AssertKept(await OfIncidentAsync(uncleared));
        // Somebody arrested on the report but not for it clears nothing.
        var other = await ArrestAsync(EightYears + 10, OffenseLevel.MisdemeanorUnspecified, uncleared, asArrestee: false, concluded: EightYears + 10);
        AssertKept(await OfIncidentAsync(uncleared));
        await using (var db = CreateDb())
            await db.IncidentArrestLinks.Where(l => l.ArrestId == other).ExecuteUpdateAsync(s => s.SetProperty(l => l.ReportAsArrestee, true));
        Assert.Equal("PeriodEnded", (await OfIncidentAsync(uncleared)).Standing);

        // A citation clears only once it has been issued.
        var cited = await IncidentAsync(EightYears + 10, "13B");
        var citation = await CitationAsync(EightYears + 10, OffenseLevel.MisdemeanorUnspecified, cited);
        AssertKept(await OfIncidentAsync(cited));
        await using (var db = CreateDb())
            await db.Citations.Where(c => c.Id == citation).ExecuteUpdateAsync(s => s.SetProperty(c => c.IsIssued, true));
        Assert.Equal("PeriodEnded", (await OfIncidentAsync(cited)).Standing);

        var exceptional = await IncidentAsync(EightYears + 10, "13B");
        await using (var db = CreateDb())
            await db.Incidents.Where(i => i.Id == exceptional).ExecuteUpdateAsync(s => s.SetProperty(i => i.ExceptionalClearance, "A"));
        Assert.Equal("PeriodEnded", (await OfIncidentAsync(exceptional)).Standing);
    }

    [Fact]
    public async Task Evidence_taken_in_on_a_report_keeps_it_even_once_disposed_of()
    {
        await ScheduleAsync();
        ActWith(null);
        await Send(new SeedEvidenceDefaultsCommand());
        Guid drop;
        await using (var db = CreateDb())
            drop = await db.EvidenceStorageLocations.Where(l => l.AgencyId == AgencyA && l.Code == "MAIN-DROP").Select(l => l.Id).SingleAsync();
        var incident = await CreateIncidentAsync();
        var property = (await Send(new CreatePropertyItemCommand(new PropertyItemDetailsInput
        {
            PropertyDescriptionCode = "07", IsIdentifiable = true, SerialNumberState = PropertySerialStates.Known, SerialNumber = "KEEP000001",
        }))).Id;
        var role = await RoleAsync(PicklistTypes.PropertyInvolvementRole, NibrsCodes.LossSeized);
        var entry = await Send(new LinkPropertyInvolvementCommand(InvolvementOwnerTypes.Incident, incident, property, role, null));
        var item = (await Send(new TakeEvidenceInCommand(InvolvementOwnerTypes.Incident, incident, entry, EvidenceCustodyReason.Evidence,
            EvidenceCategories.GeneralEvidence, new EvidenceValuesInput(1, "PaperBag", "S-1"), DropOffLocationId: drop))).Id;
        await EndedAsync<Incident>(incident, EightYears + 10);

        // Another report that lists the item, and one that doesn't.
        var lists = await CreateIncidentAsync();
        await Send(new LinkPropertyInvolvementCommand(InvolvementOwnerTypes.Incident, lists, property, role, null));
        await EndedAsync<Incident>(lists, EightYears + 10);
        var none = await IncidentAsync(EightYears + 10);

        foreach (var status in new[] { EvidenceStatus.InStorage, EvidenceStatus.Disposed })
        {
            await using (var db = CreateDb())
                await db.EvidenceItems.Where(i => i.Id == item).ExecuteUpdateAsync(s => s.SetProperty(i => i.Status, status));
            AssertKept(await OfIncidentAsync(incident));
            AssertKept(await OfIncidentAsync(lists));
            Assert.Equal("PeriodEnded", (await OfIncidentAsync(none)).Standing);
        }
    }

    // ---- What the answer tells of others ----

    /// <summary>
    /// The packet's case: a report whose only grave offense is on a sealed arrest. Its clerk reads the same "kept" as of any other record, and
    /// nothing of a hidden member; the custodian, who sees the arrest, reads the family as it is.
    /// </summary>
    [Fact]
    public async Task A_sealed_arrest_keeps_a_report_and_a_reader_who_may_not_see_it_is_told_nothing_of_it()
    {
        await ScheduleAsync();
        var incident = await IncidentAsync(ThreeYears + 10);
        Assert.Equal("PeriodEnded", (await OfIncidentAsync(incident)).Standing);
        var felony = await ArrestAsync(ThreeYears + 10, OffenseLevel.FelonyUnspecified, incident, concluded: ThreeYears);
        await SealAsync(RestrictableRecordTypes.Arrest, felony);

        AssertKept(await OfIncidentAsync(incident));
        Assert.Null(await AskAsync(InvolvementOwnerTypes.Arrest, felony)); // as a record that does not exist
        ActWith(Custodian);
        AssertKept(await OfIncidentAsync(incident)); // band A, which the agency keeps
        Assert.NotNull(await AskAsync(InvolvementOwnerTypes.Arrest, felony));
    }

    [Fact]
    public async Task A_sealed_arrest_that_moves_the_day_or_the_band_is_told_to_its_custodian_alone()
    {
        await ScheduleAsync();
        var incident = await IncidentAsync(1000);
        var arrest = await ArrestAsync(900, OffenseLevel.MisdemeanorUnspecified, incident, concluded: 900);
        await SealAsync(RestrictableRecordTypes.Arrest, arrest);
        AssertKept(await OfIncidentAsync(incident));
        ActWith(Custodian);
        var told = await OfIncidentAsync(incident);
        Assert.Equal(("NotYet", "D", Today().AddDays(-900), "Arrest"), (told.Standing, told.Band, told.CountsFrom, told.CountsFromRecord));

        // Where it changes nothing, the clerk reads what the rest gives, resting on what they see.
        ActWith(Clerk);
        var plain = await IncidentAsync(800);
        await ArrestAsync(800, OffenseLevel.MisdemeanorUnspecified, plain, concluded: 800);
        var before = await OfIncidentAsync(plain);
        var hidden = await ArrestAsync(850, OffenseLevel.MisdemeanorUnspecified, plain, concluded: 850);
        await SealAsync(RestrictableRecordTypes.Arrest, hidden);
        Assert.Equal(before, await OfIncidentAsync(plain));
    }

    [Fact]
    public async Task A_record_the_caller_cannot_see_is_not_found_and_another_type_is_refused()
    {
        await ScheduleAsync();
        Assert.Null(await AskAsync(InvolvementOwnerTypes.Incident, Guid.NewGuid()));
        var incident = await IncidentAsync(100);
        // Of another type under the same id, and of another agency.
        Assert.Null(await AskAsync(InvolvementOwnerTypes.Arrest, incident));
        ActAs(UserA, AgencyB);
        Assert.Null(await AskAsync(InvolvementOwnerTypes.Incident, incident));
        ActAs(UserA, AgencyA);
        foreach (var type in new[] { "Case", "Name", "" })
            await Assert.ThrowsAsync<ValidationException>(() => AskAsync(type, incident));
        ActWith(Clerk.Except([Permissions.RetentionRead]).ToHashSet());
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => AskAsync(InvolvementOwnerTypes.Incident, incident));
    }

    private async Task<AgencySettings> SettingsAsync()
    {
        await using var db = CreateDb();
        return await AgencySettings.ReadAsync(db, AgencyA, CancellationToken.None);
    }
}
