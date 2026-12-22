using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Arrests.Commands.AcquireArrestLock;
using Modules.Records.Application.Arrests.Commands.SoftDeleteArrest;
using Modules.Records.Application.Arrests.Commands.UnlinkArrestFromIncident;
using Modules.Records.Application.Citations.Commands.AcquireCitationLock;
using Modules.Records.Application.Citations.Commands.SoftDeleteCitation;
using Modules.Records.Application.Citations.Commands.UnlinkCitationFromIncident;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Evidence.Holds;
using Modules.Records.Application.Evidence.Items;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Evidence;
using Modules.Records.Domain.Evidence;

namespace Infrastructure.IntegrationTests.Evidence;

/// <summary>
/// Roadmap 1.11 PR 4b (D12, D13, D18) through the real pipeline: from when an item's days count, that an item on hold or out of the room
/// is never eligible, the law's floors by state, and who is shown what. The date an item shows, the queue and the list's filter are the
/// same rule in two forms, so each reading here asserts that they agree.
/// </summary>
public sealed partial class EvidenceHoldFlowTests
{
    /// <summary>Noon, on the agency's calendar, the given number of days before its today.</summary>
    private DateTime DaysAgo(int days)
    {
        using var scope = Provider.CreateScope();
        var zones = scope.ServiceProvider.GetRequiredService<IAgencyTimeZoneProvider>();
        return TimeZoneInfo.ConvertTimeToUtc(Today().AddDays(-days).ToDateTime(new TimeOnly(12, 0)), zones.GetTimeZone(AgencyA));
    }

    private DateOnly Today()
    {
        using var scope = Provider.CreateScope();
        return EvidenceItemRules.AgencyDate(scope.ServiceProvider.GetRequiredService<IAgencyTimeZoneProvider>(), AgencyA, DateTime.UtcNow);
    }

    private async Task AlterItemAsync(Guid item, Action<UpdateSettersBuilder<EvidenceItem>> change)
    {
        await using var db = CreateDb();
        Assert.Equal(1, await db.EvidenceItems.Where(i => i.Id == item).ExecuteUpdateAsync(change));
    }

    /// <summary>An item in storage, taken in that long ago from an incident closed that long ago (null: closed before the time was kept).</summary>
    private async Task<Held> StoredItemAsync(Guid drop, int takenInDaysAgo, int? closedDaysAgo, string retentionClass = EvidenceRetentionClasses.General,
        EvidenceCustodyReason reason = EvidenceCustodyReason.Evidence)
    {
        var held = await FreeItemAsync(drop);
        var takenIn = DaysAgo(takenInDaysAgo);
        await AlterItemAsync(held.Item, s => s.SetProperty(i => i.SubmittedAtUtc, takenIn).SetProperty(i => i.RetentionClass, retentionClass)
            .SetProperty(i => i.CustodyReason, reason).SetProperty(i => i.Status, EvidenceStatus.InStorage));
        await ClosedAsync(held.Incident, closedDaysAgo);
        return held;
    }

    private async Task ClosedAsync(Guid incident, int? daysAgo)
    {
        DateTime? at = daysAgo is { } days ? DaysAgo(days) : null;
        await using var db = CreateDb();
        await db.Incidents.Where(i => i.Id == incident).ExecuteUpdateAsync(s => s.SetProperty(i => i.Status, RecordStatus.Closed).SetProperty(i => i.ClosedAtUtc, at));
    }

    /// <summary>
    /// In how many days the item may be looked at (0 or less: it may be now), or null for no day at all; <paramref name="free"/> says whether
    /// it is in storage under no hold, which the queue asks besides.
    /// </summary>
    private async Task<int?> EligibleInAsync(Held held, bool free = true)
    {
        var retention = (await Send(new GetEvidenceHoldsQuery(held.Item)))!.Retention!;
        var queue = await Send(new GetEligibleEvidenceQuery(PageSize: 100));
        var listed = (await Send(new GetEvidenceItemsPageQuery(Eligible: true, PageSize: 100))).Items.Select(i => i.Id).ToList();
        Assert.Equal(queue.Items.Select(i => i.Item.Id).Order(), listed.Order());
        var today = Today();
        Assert.Equal(free && retention.EligibleOn <= today, listed.Contains(held.Item));
        if (queue.Items.SingleOrDefault(i => i.Item.Id == held.Item) is { } queued)
            Assert.Equal((retention.EligibleOn, string.Join(",", retention.Rules)), (queued.Retention.EligibleOn, string.Join(",", queued.Retention.Rules)));
        return retention.EligibleOn is { } on ? on.DayNumber - today.DayNumber : null;
    }

    // ---- From when the days count ----

    [Fact]
    public async Task Evidence_may_be_looked_at_ninety_days_after_its_report_closed()
    {
        var held = await StoredItemAsync(await DropLockerAsync(), takenInDaysAgo: 400, closedDaysAgo: 88);
        Assert.Equal(2, await EligibleInAsync(held));
        await ClosedAsync(held.Incident, 90);
        Assert.Equal(0, await EligibleInAsync(held));
        await ClosedAsync(held.Incident, 200);
        Assert.Equal(-110, await EligibleInAsync(held));

        // Archived, it is still closed; reopened by an image that does not know the time, it is not, whatever the time says.
        await SetStatusAsync<Incident>(held.Incident, RecordStatus.Archived);
        Assert.Equal(-110, await EligibleInAsync(held));
        await SetStatusAsync<Incident>(held.Incident, RecordStatus.Open);
        Assert.Null(await EligibleInAsync(held, free: false));
        // Closed before the time was kept: nobody knows how long ago.
        await ClosedAsync(held.Incident, null);
        Assert.Null(await EligibleInAsync(held));
    }

    [Fact]
    public async Task The_last_of_its_reports_their_cases_and_their_prosecutions_to_end_counts()
    {
        var held = await StoredItemAsync(await DropLockerAsync(), takenInDaysAgo: 900, closedDaysAgo: 800);
        Assert.Equal(-710, await EligibleInAsync(held));

        // A second incident that lists the item too.
        var second = await SecondReportAsync(held);
        Assert.Null(await EligibleInAsync(held));
        await ClosedAsync(second, 700);
        Assert.Equal(-610, await EligibleInAsync(held));

        // A case on it, closed later than its report.
        var closed = DaysAgo(600);
        var caseId = await CaseAsync(second, CaseStatus.Closed);
        Assert.Null(await EligibleInAsync(held));
        await using (var db = CreateDb())
            await db.Cases.Where(c => c.Id == caseId).ExecuteUpdateAsync(s => s.SetProperty(c => c.ClosedAtUtc, closed));
        Assert.Equal(-510, await EligibleInAsync(held));

        // An arrest that lists it: open, it gives no day; closed, its prosecution is still to be recorded as concluded.
        var arrest = await ArrestAsync();
        await EntryAsync(InvolvementOwnerTypes.Arrest, arrest, held.Property);
        await BackdateArrestAsync(arrest);
        await ConcludeAsync(InvolvementOwnerTypes.Arrest, arrest, Today().AddDays(-300));
        Assert.Null(await EligibleInAsync(held));
        closed = DaysAgo(500);
        await using (var db = CreateDb())
            await db.Arrests.Where(a => a.Id == arrest).ExecuteUpdateAsync(s => s.SetProperty(a => a.Status, RecordStatus.Closed).SetProperty(a => a.ClosedAtUtc, closed));
        // The prosecution ended after every report closed: the days count from its end.
        Assert.Equal(-210, await EligibleInAsync(held));
        // Recorded again, the last record stands.
        await ConcludeAsync(InvolvementOwnerTypes.Arrest, arrest, Today().AddDays(-20));
        Assert.Equal(70, await EligibleInAsync(held));
    }

    private async Task BackdateArrestAsync(Guid arrest)
    {
        var at = DaysAgo(850);
        await using var db = CreateDb();
        await db.Arrests.Where(a => a.Id == arrest).ExecuteUpdateAsync(s => s.SetProperty(a => a.ArrestedAt, at));
    }

    [Fact]
    public async Task An_incident_its_arrest_is_linked_to_counts_and_one_voided_that_does_not_list_it_does_not()
    {
        var held = await StoredItemAsync(await DropLockerAsync(), takenInDaysAgo: 900, closedDaysAgo: 800);
        var linked = await CreateIncidentAsync();
        var arrest = await ArrestAsync(linked);
        await EntryAsync(InvolvementOwnerTypes.Arrest, arrest, held.Property);
        await BackdateArrestAsync(arrest);
        await ConcludeAsync(InvolvementOwnerTypes.Arrest, arrest, Today().AddDays(-790));
        var closed = DaysAgo(780);
        await using (var db = CreateDb())
            await db.Arrests.Where(a => a.Id == arrest).ExecuteUpdateAsync(s => s.SetProperty(a => a.Status, RecordStatus.Closed).SetProperty(a => a.ClosedAtUtc, closed));
        Assert.Null(await EligibleInAsync(held, free: false)); // the linked incident is open
        await ClosedAsync(linked, 300);
        Assert.Equal(-210, await EligibleInAsync(held));
        await SetStatusAsync<Incident>(linked, RecordStatus.Voided);
        Assert.Equal(-690, await EligibleInAsync(held));
    }

    [Theory]
    [InlineData("an arrest unlinked")]
    [InlineData("an arrest deleted")]
    [InlineData("a citation unlinked")]
    [InlineData("a citation deleted")]
    public async Task A_link_the_days_count_from_is_ended_only_by_who_may_release_a_hold_and_is_recorded(string how)
    {
        var held = await StoredItemAsync(await DropLockerAsync(), takenInDaysAgo: 900, closedDaysAgo: 800);
        var isArrest = how.Contains("arrest", StringComparison.Ordinal);
        var report = isArrest ? await ArrestAsync(held.Incident) : await CitationAsync(held.Incident);
        if (isArrest)
            await BackdateArrestAsync(report);
        else
            await using (var db = CreateDb())
            {
                var issued = DaysAgo(850);
                await db.Citations.Where(c => c.Id == report).ExecuteUpdateAsync(s => s.SetProperty(c => c.IssueDate, issued));
            }
        await ConcludeAsync(isArrest ? InvolvementOwnerTypes.Arrest : InvolvementOwnerTypes.Citation, report, Today().AddDays(-1));
        Assert.Equal(89, await EligibleInAsync(held)); // nothing holds it any more, and its days run from yesterday
        await (isArrest ? Send(new AcquireArrestLockCommand(report)) : (Task)Send(new AcquireCitationLockCommand(report)));
        Func<Task> end = how switch
        {
            "an arrest unlinked" => () => Send(new UnlinkArrestFromIncidentCommand(report, held.Incident)),
            "an arrest deleted" => () => Send(new SoftDeleteArrestCommand(report)),
            "a citation unlinked" => () => Send(new UnlinkCitationFromIncidentCommand(report, held.Incident)),
            _ => () => Send(new SoftDeleteCitationCommand(report)),
        };

        AsCommander(Permissions.EvidenceHold);
        Assert.Equal(EvidenceReportGuard.Code, (await Assert.ThrowsAsync<DomainException>(end)).Code);
        AsCommander();
        Assert.Equal(89, await EligibleInAsync(held));

        await end();
        Assert.Equal(-710, await EligibleInAsync(held));
        await using var read = CreateDb();
        var ended = Assert.Single(await read.EvidenceHoldReleases.Where(r => r.Kind == EvidenceHoldReleaseKind.LinkEnded).ToListAsync());
        Assert.Equal((held.Item, report, Commander), (ended.EvidenceItemId!.Value, ended.OwnerId!.Value, ended.RecordedByUserId));
    }

    [Fact]
    public async Task A_link_to_a_report_closed_before_the_time_was_kept_is_ended_only_by_who_may_release_a_hold_too()
    {
        var held = await StoredItemAsync(await DropLockerAsync(), takenInDaysAgo: 900, closedDaysAgo: 800);
        var linked = await CreateIncidentAsync();
        var arrest = await ArrestAsync(linked);
        await EntryAsync(InvolvementOwnerTypes.Arrest, arrest, held.Property);
        await BackdateArrestAsync(arrest);
        await ConcludeAsync(InvolvementOwnerTypes.Arrest, arrest, Today().AddDays(-790));
        await Send(new AcquireArrestLockCommand(arrest));
        await ClosedAsync(linked, null);
        Assert.Null(await EligibleInAsync(held)); // no hold, and no day

        AsCommander(Permissions.EvidenceHold);
        Assert.Equal(EvidenceReportGuard.Code, (await Assert.ThrowsAsync<DomainException>(
            () => Send(new UnlinkArrestFromIncidentCommand(arrest, linked)))).Code);
        AsCommander();
        await Send(new UnlinkArrestFromIncidentCommand(arrest, linked));
        // Once the arrest is closed too, the day is there: the link was what kept it away.
        var closed = DaysAgo(780);
        await using (var db = CreateDb())
            await db.Arrests.Where(a => a.Id == arrest).ExecuteUpdateAsync(s => s.SetProperty(a => a.Status, RecordStatus.Closed).SetProperty(a => a.ClosedAtUtc, closed));
        Assert.Equal(-690, await EligibleInAsync(held));
        await using var read = CreateDb();
        var ended = Assert.Single(await read.EvidenceHoldReleases.Where(r => r.Kind == EvidenceHoldReleaseKind.LinkEnded).ToListAsync());
        Assert.Equal((held.Item, linked, Commander), (ended.EvidenceItemId!.Value, ended.OwnerId!.Value, ended.RecordedByUserId));
    }

    [Fact]
    public async Task The_day_a_report_closed_on_is_the_agencys_not_the_servers()
    {
        var held = await StoredItemAsync(await DropLockerAsync(), takenInDaysAgo: 400, closedDaysAgo: 90);
        using var scope = Provider.CreateScope();
        var zone = scope.ServiceProvider.GetRequiredService<IAgencyTimeZoneProvider>().GetTimeZone(AgencyA);
        Assert.NotEqual(TimeSpan.Zero, zone.BaseUtcOffset);
        foreach (var (daysAgo, hour, minute, left) in new[] { (90, 0, 0, 0), (90, 23, 59, 0), (89, 0, 0, 1), (89, 23, 59, 1) })
        {
            var at = TimeZoneInfo.ConvertTimeToUtc(Today().AddDays(-daysAgo).ToDateTime(new TimeOnly(hour, minute)), zone);
            await using (var db = CreateDb())
                await db.Incidents.Where(i => i.Id == held.Incident).ExecuteUpdateAsync(s => s.SetProperty(i => i.ClosedAtUtc, at));
            Assert.Equal(left, await EligibleInAsync(held)); // the queue and the date agree on it (EligibleInAsync)
        }
    }

    [Fact]
    public async Task A_voided_reports_evidence_counts_from_its_release()
    {
        var held = await StoredItemAsync(await DropLockerAsync(), takenInDaysAgo: 900, closedDaysAgo: 800);
        await SetStatusAsync<Incident>(held.Incident, RecordStatus.Voided);
        Assert.Null(await EligibleInAsync(held, free: false));
        await Send(new ReleaseDerivedHoldCommand(EvidenceHoldReleaseKind.VoidedReport, InvolvementOwnerTypes.Incident, held.Incident, "Entered twice."));
        Assert.Equal(90, await EligibleInAsync(held));
    }

    [Theory]
    [InlineData(EvidenceCustodyReason.FoundProperty, 30, 0)]
    [InlineData(EvidenceCustodyReason.FoundProperty, 28, 2)]
    [InlineData(EvidenceCustodyReason.Safekeeping, 45, -15)]
    [InlineData(EvidenceCustodyReason.ForDestruction, 0, 0)]
    public async Task What_is_not_held_as_evidence_counts_from_its_intake(EvidenceCustodyReason reason, int takenInDaysAgo, int days)
        // Its report closed today and nobody kept the time: neither matters.
        => Assert.Equal(days, await EligibleInAsync(await StoredItemAsync(await DropLockerAsync(), takenInDaysAgo, null, reason: reason)));

    [Fact]
    public async Task The_agencys_own_rules_decide_and_a_stricter_one_applies_at_once()
    {
        var held = await StoredItemAsync(await DropLockerAsync(), takenInDaysAgo: 400, closedDaysAgo: 100);
        Assert.Equal(-10, await EligibleInAsync(held));
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.EvidenceRetentionRules, "General=ReportClosed:365"));
        Assert.Equal(265, await EligibleInAsync(held));
        // Back to 90 is looser, so it waits.
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.EvidenceRetentionRules, "General=ReportClosed:90"));
        Assert.Equal(265, await EligibleInAsync(held));
        await DueAsync(ConfigurationKeys.EvidenceRetentionRulesPending);
        Assert.Equal(-10, await EligibleInAsync(held));
    }

    /// <summary>Lets the time of a waiting change, or of a former state, come.</summary>
    private async Task DueAsync(string key)
    {
        await using var db = CreateDb();
        var row = await db.AgencyConfigurations.SingleAsync(c => c.AgencyId == AgencyA && c.Key == key);
        var (code, rest) = key == ConfigurationKeys.EvidenceFormerStates ? (row.Value[..3], "") : ("", row.Value[20..]);
        await db.AgencyConfigurations.Where(c => c.Id == row.Id).ExecuteUpdateAsync(s => s.SetProperty(c => c.Value, $"{code}2026-01-01T00:00:00Z{rest}"));
    }

    // ---- What no passing of time lets go ----

    [Fact]
    public async Task An_item_on_hold_or_out_of_the_room_is_not_in_the_queue_however_long_ago_its_day_was()
    {
        var held = await StoredItemAsync(await DropLockerAsync(), takenInDaysAgo: 900, closedDaysAgo: 800);
        var hold = await Send(new PlaceEvidenceHoldCommand(EvidenceHoldReason.Prosecutor, held.Item, Note: "Asked by the DA."));
        Assert.Equal(-710, await EligibleInAsync(held, free: false));
        await Send(new LiftEvidenceHoldCommand(hold, "The DA is done."));
        Assert.Equal(-710, await EligibleInAsync(held));

        // A case's prosecution, recorded by nobody as concluded.
        var caseId = await CaseAsync(held.Incident, CaseStatus.Closed);
        await FilingAsync(caseId);
        var closed = DaysAgo(700);
        await using (var db = CreateDb())
            await db.Cases.Where(c => c.Id == caseId).ExecuteUpdateAsync(s => s.SetProperty(c => c.ClosedAtUtc, closed));
        Assert.Equal(-610, await EligibleInAsync(held, free: false));
        await ConcludeAsync(InvolvementOwnerTypes.Incident, held.Incident);
        Assert.NotNull(await EligibleInAsync(held));

        foreach (var status in new[] { EvidenceStatus.CheckedOut, EvidenceStatus.Missing })
        {
            await AlterItemAsync(held.Item, s => s.SetProperty(i => i.Status, status));
            Assert.NotNull(await EligibleInAsync(held, free: false));
        }
        // One custodian has reported it missing, and nobody has confirmed it yet.
        await AlterItemAsync(held.Item, s => s.SetProperty(i => i.Status, EvidenceStatus.InStorage).SetProperty(i => i.PendingMissingEventId, Guid.NewGuid()));
        Assert.NotNull(await EligibleInAsync(held, free: false));
        // Once it is gone there is no day to tell.
        await AlterItemAsync(held.Item, s => s.SetProperty(i => i.Status, EvidenceStatus.Disposed));
        Assert.Null((await Send(new GetEvidenceHoldsQuery(held.Item)))!.Retention);
        Assert.Empty((await Send(new GetEligibleEvidenceQuery())).Items);
    }

    [Fact]
    public async Task In_Texas_biological_evidence_waits_for_a_sign_off_and_a_kit_forty_years()
    {
        var drop = await DropLockerAsync();
        var (biological, kit) = (await StoredItemAsync(drop, 20_000, 19_000, EvidenceRetentionClasses.Biological),
            await StoredItemAsync(drop, 14_000, 13_000, EvidenceRetentionClasses.SexualAssaultKit));
        Assert.Null(await EligibleInAsync(biological));
        Assert.Contains("art. 38.43(c)", Assert.Single((await Send(new GetEvidenceHoldsQuery(biological.Item)))!.Retention!.Law));
        Assert.InRange((await EligibleInAsync(kit))!.Value, 600, 612); // 40 years and a day, or 14,610 days, whichever is later
        var found = await StoredItemAsync(drop, 14_000, 13_000, EvidenceRetentionClasses.SexualAssaultKit, EvidenceCustodyReason.ForDestruction);
        Assert.InRange((await EligibleInAsync(found))!.Value, 600, 612); // whatever it is held for
        await AlterItemAsync(kit.Item, s => s.SetProperty(i => i.SubmittedAtUtc, DaysAgo(14_700)));
        Assert.InRange((await EligibleInAsync(kit))!.Value, -100, -88);
    }

    [Fact]
    public async Task The_day_is_told_only_to_who_sees_every_report_that_decides_it()
    {
        var held = await StoredItemAsync(await DropLockerAsync(), takenInDaysAgo: 900, closedDaysAgo: 400);
        ActAs(UserA, AgencyA); // someone else's: its author sees a restricted report
        var secret = await SecondReportAsync(held);
        AsCommander();
        await RestrictAsync(secret);
        async Task<(int? Commander, int? Reader, bool Listed)> DaysAsync()
        {
            AsCommander();
            var all = await EligibleInAsync(held);
            AsCommander(Permissions.RestrictedInternal);
            var retention = (await Send(new GetEvidenceHoldsQuery(held.Item)))!.Retention!;
            Assert.Equal(["ReportClosed:90"], retention.Rules);
            var queued = (await Send(new GetEligibleEvidenceQuery())).Items.SingleOrDefault(i => i.Item.Id == held.Item);
            if (queued is not null)
                Assert.Equal(retention.EligibleOn, queued.Retention.EligibleOn);
            return (all, retention.EligibleOn is { } on ? on.DayNumber - Today().DayNumber : null, queued is not null);
        }

        // The report out of sight closed last: the day would tell when.
        await ClosedAsync(secret, 95); // as the commander, who sees it
        Assert.Equal((-5, null, true), await DaysAsync());
        // It closed before the one in sight, which alone decides.
        AsCommander();
        await ClosedAsync(secret, 500);
        Assert.Equal((-310, -310, true), await DaysAsync());
        // Still open, it gives no day to anyone, so nothing is told by there being none.
        AsCommander();
        await SetStatusAsync<Incident>(secret, RecordStatus.Open);
        Assert.Equal((null, null, false), await DaysAsync());
    }

    [Fact]
    public async Task A_kit_taken_in_after_a_move_to_Texas_is_kept_as_one_whatever_an_older_mapping_calls_it()
    {
        var drop = await DropLockerAsync();
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.AgencyState, "OK"));
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.EvidenceCategoryClasses, "Firearm=Firearm"));
        await DueAsync(ConfigurationKeys.EvidenceCategoryClassesPending);
        async Task<string> ClassAsync(string category)
        {
            var incident = await CreateIncidentAsync();
            var entry = await EntryAsync(InvolvementOwnerTypes.Incident, incident, await PropertyAsync());
            var taken = await Send(new TakeEvidenceInCommand(InvolvementOwnerTypes.Incident, incident, entry, EvidenceCustodyReason.Evidence,
                category, new EvidenceValuesInput(1, "PaperBag", "S-1"), DropOffLocationId: drop));
            await using var db = CreateDb();
            return await db.EvidenceItems.Where(i => i.Id == taken.Id).Select(i => i.RetentionClass).SingleAsync();
        }
        Assert.Equal(EvidenceRetentionClasses.General, await ClassAsync(EvidenceCategories.SexualAssaultKit));

        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.AgencyState, "TX"));
        Assert.Equal(EvidenceRetentionClasses.SexualAssaultKit, await ClassAsync(EvidenceCategories.SexualAssaultKit));
        Assert.Equal(EvidenceRetentionClasses.Biological, await ClassAsync(EvidenceCategories.BloodOrUrineKit));
        Assert.Equal(EvidenceRetentionClasses.General, await ClassAsync(EvidenceCategories.Currency)); // the agency's own choice
        var refused = await Assert.ThrowsAsync<FluentValidation.ValidationException>(() =>
            Send(new SetAgencyConfigurationCommand(ConfigurationKeys.EvidenceCategoryClasses, "Firearm=Firearm,SexualAssaultKit=General")));
        Assert.Contains("SexualAssaultKit stays in the class SexualAssaultKit", refused.Message);
        Assert.Contains("BiologicalSample and BloodOrUrineKit stay in the class Biological", refused.Message);
    }

    [Fact]
    public async Task An_agency_that_left_Texas_keeps_its_floors_for_thirty_days_and_another_state_has_none()
    {
        var kit = await StoredItemAsync(await DropLockerAsync(), 1000, 900, EvidenceRetentionClasses.SexualAssaultKit);
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.AgencyState, "OK"));
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.EvidenceRetentionRules, "SexualAssaultKit=Intake:365,Biological=Intake:365"));
        Assert.True(await EligibleInAsync(kit) > 13_000); // the looser rule waits as well
        await DueAsync(ConfigurationKeys.EvidenceRetentionRulesPending);
        Assert.True(await EligibleInAsync(kit) > 13_000);
        // The rule still counts, named as the state's that the agency left; its statute is no longer cited to it.
        var law = Assert.Single((await Send(new GetEvidenceHoldsQuery(kit.Item)))!.Retention!.Law);
        Assert.Contains("at least 40 years: the rule of Texas, which the agency left, until ", law);
        Assert.DoesNotContain("art.", law);

        await DueAsync(ConfigurationKeys.EvidenceFormerStates);
        Assert.Equal(-635, await EligibleInAsync(kit));
        Assert.Empty((await Send(new GetEvidenceHoldsQuery(kit.Item)))!.Retention!.Law);
    }

    // ---- Who is shown what ----

    [Fact]
    public async Task The_queue_shows_the_oldest_first_only_what_the_reader_sees_and_only_their_agencys()
    {
        var drop = await DropLockerAsync();
        var newer = await StoredItemAsync(drop, takenInDaysAgo: 300, closedDaysAgo: 200);
        var older = await StoredItemAsync(drop, takenInDaysAgo: 500, closedDaysAgo: 200);
        await StoredItemAsync(drop, takenInDaysAgo: 500, closedDaysAgo: 10);
        var queue = await Send(new GetEligibleEvidenceQuery());
        Assert.Equal([older.Item, newer.Item], queue.Items.Select(i => i.Item.Id));
        Assert.Equal(["ReportClosed:90"], queue.Items[0].Retention.Rules);
        Assert.Equal([newer.Item], (await Send(new GetEligibleEvidenceQuery(PageNumber: 2, PageSize: 1))).Items.Select(i => i.Item.Id));

        // A report the reader may not see: a custodian still works the item, and is told of no report.
        await RestrictAsync(older.Incident);
        ActAs(UserA, AgencyA);
        ActWith(Everything.Except([Permissions.RestrictedInternal]).ToHashSet());
        var seen = await Send(new GetEligibleEvidenceQuery());
        Assert.Null(seen.Items.Single(i => i.Item.Id == older.Item).Item.OwnerId);
        Assert.NotNull(seen.Items.Single(i => i.Item.Id == newer.Item).Item.OwnerId);
        // Without the room's permission the item goes with its report.
        ActWith(Everything.Except([Permissions.RestrictedInternal, Permissions.EvidenceManage, Permissions.EvidenceCustody]).ToHashSet());
        Assert.Equal([newer.Item], (await Send(new GetEligibleEvidenceQuery())).Items.Select(i => i.Item.Id));

        ActAs(Commander, AgencyB);
        ActWith(Everything);
        Assert.Empty((await Send(new GetEligibleEvidenceQuery())).Items);
        AsCommander(Permissions.EvidenceRead);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new GetEligibleEvidenceQuery()));
    }
}
