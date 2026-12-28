using Infrastructure.IntegrationTests.MasterIndices;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Arrests.Commands.CreateArrest;
using Modules.Records.Application.Configurations.Commands.ResetAgencySetting;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Incidents.Commands.AcquireIncidentLock;
using Modules.Records.Application.Incidents.Nibrs;
using Modules.Records.Application.Incidents.Nibrs.Commands;
using Modules.Records.Application.Incidents.Nibrs.Queries;
using Modules.Records.Application.Involvements.Commands.LinkPropertyInvolvement;
using Modules.Records.Application.Involvements.Commands.UnlinkInvolvement;
using Modules.Records.Application.Involvements.Commands.UpdateInvolvement;
using Modules.Records.Application.Involvements.Commands.UpdatePropertyInvolvement;
using Modules.Records.Application.Involvements.ReportProperty;
using Modules.Records.Application.Nibrs.Reports;
using Modules.Records.Application.PropertyItems;
using Modules.Records.Application.PropertyItems.Commands.CreatePropertyItem;
using Modules.Records.Application.Restrictions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Common.Policies;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.Nibrs;

/// <summary>
/// Roadmap 1.10N PR 3 through the real pipeline on SQLite: the loader of an incident's property (D12), the tracker marking
/// an accepted report changed in its Property segment on each property event and on a change of the agency's drug order or
/// state (D14), the re-check command, and the view's property part (D15).
/// </summary>
public sealed class NibrsPropertyFlowTests : MasterIndexHarness
{
    private static readonly DateOnly AcceptedOn = new(2026, 7, 1);

    private static IncidentOffenseDetails Completed => new()
    {
        AttemptedCompleted = "C",
        OffenderSuspectedOfUsing = ["N"],
        BiasMotivations = ["88"],
        LocationType = "13",
        Weapons = [new NibrsWeapon("12")],
    };

    private Task<Guid> Role(string value) => RoleAsync(PicklistTypes.PropertyInvolvementRole, value);

    private static PropertyItemDetailsInput Laptop(string serial) => new()
    {
        PropertyDescriptionCode = "07", IsIdentifiable = true, Make = "Apple",
        SerialNumberState = PropertySerialStates.Known, SerialNumber = serial,
    };

    private static PropertyItemDetailsInput Cash() => new()
    {
        PropertyDescriptionCode = "20", IsIdentifiable = false, SerialNumberState = PropertySerialStates.None,
    };

    private static PropertyItemDetailsInput CreditCard() => new()
    {
        PropertyDescriptionCode = "09", IsIdentifiable = false, SerialNumberState = PropertySerialStates.None,
    };

    private static PropertyItemDetailsInput Drugs() => new()
    {
        PropertyDescriptionCode = "10", IsIdentifiable = false, SerialNumberState = PropertySerialStates.None,
    };

    private async Task<Guid> ItemAsync(PropertyItemDetailsInput details) => (await Send(new CreatePropertyItemCommand(details))).Id;

    private async Task<Guid> LinkAsync(Guid incidentId, Guid itemId, string role, long? value = null, DateTime? on = null,
        IReadOnlyList<ReportPropertyDrugLineInput>? drugs = null) =>
        await Send(new LinkPropertyInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, itemId, await Role(role), on,
            new ReportPropertyFactsInput { Value = value, DrugLines = drugs }));

    /// <summary>An opened incident with one offense of <paramref name="code"/>, its lock held by the acting user.</summary>
    private async Task<Guid> OpenIncidentAsync(string code, IncidentOffenseDetails details)
    {
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.AgencyOri, "TX0000000"));
        var incidentId = await CreateIncidentAsync(open: false);
        await Send(new SaveIncidentOffenseCommand(incidentId, null, code, details));
        await using (var db = CreateDb())
        {
            var incident = await db.Incidents.SingleAsync(i => i.Id == incidentId);
            incident.UpdateDetails(incident.Details, new DateTime(2026, 6, 15, 22, 30, 0), new UserModificationContext(Acting.UserId));
            incident.Open(new UserModificationContext(Acting.UserId), new DefaultLifecyclePolicy<Incident>(new DefaultClosePolicy<Incident>()));
            await db.SaveChangesAsync();
        }

        await Send(new AcquireIncidentLockCommand(incidentId));
        return incidentId;
    }

    private Task<Guid> OpenRobberyAsync() => OpenIncidentAsync("120", Completed);

    private Task<Guid> OpenDrugCaseAsync() => OpenIncidentAsync("35A", new IncidentOffenseDetails
    {
        AttemptedCompleted = "C", OffenderSuspectedOfUsing = ["N"], BiasMotivations = ["88"], LocationType = "13", CriminalActivities = ["P"],
    });

    /// <summary>The User Manual's four drugs, seized on one item: crack, marijuana, morphine and Valium.</summary>
    private async Task<Guid> SeizeFourDrugsAsync(Guid incidentId)
    {
        async Task<ReportPropertyDrugLineInput> Line(string type, decimal quantity, string measurement) =>
            new(await RoleAsync(PicklistTypes.DrugType, type), quantity, await RoleAsync(PicklistTypes.DrugMeasurement, measurement));
        return await LinkAsync(incidentId, await ItemAsync(Drugs()), "6", drugs:
        [
            await Line("A", 1.5m, "KG"), await Line("E", 2.125m, "LB"), await Line("F", 2m, "FO"), await Line("P", 500m, "DU"),
        ]);
    }

    private async Task<NibrsReportStatusDto> StatusAsync(Guid incidentId) => (await Send(new GetIncidentNibrsQuery(incidentId))).ReportStatus!;

    private async Task AcceptAsync(Guid incidentId)
    {
        var shown = await StatusAsync(incidentId);
        await Send(new RecordNibrsAcceptanceCommand(NibrsReportSourceKind.Incident, incidentId, shown.CurrentFingerprint!, AcceptedOn, null));
    }

    private async Task<NibrsReportState> StoredAsync(Guid incidentId)
    {
        await using var db = CreateDb();
        return await db.NibrsReportStates.AsNoTracking().IgnoreQueryFilters([QueryFilterNames.Agency])
            .SingleAsync(s => s.SourceKind == NibrsReportSourceKind.Incident && s.SourceId == incidentId);
    }

    private async Task<NibrsCheckContext> ContextAsync(Guid incidentId)
    {
        await using var db = CreateDb();
        var incident = await db.Incidents.AsNoTracking().IgnoreQueryFilters([QueryFilterNames.Agency]).SingleAsync(i => i.Id == incidentId);
        return await IncidentNibrsContext.BuildAsync(db, incident, CancellationToken.None);
    }

    /// <summary>The context as background work builds it: no signed-in user, jurisdiction-wide filters, system mode.</summary>
    private async Task<NibrsCheckContext> BackgroundContextAsync(Guid incidentId)
    {
        var (userId, agencyId, _) = Acting;
        ActAs(Guid.Empty, Guid.Empty);
        try
        {
            using var system = SystemAccess.Begin();
            return await ContextAsync(incidentId);
        }
        finally
        {
            ActAs(userId, agencyId);
        }
    }

    private static void AssertChangedInProperty(NibrsReportState state)
    {
        Assert.Equal(NibrsReportStatus.ChangedSinceAcceptance, state.Status);
        Assert.Equal("Changed since the state accepted it: Property.", state.ChangeSummary);
    }

    /// <summary>
    /// Past three seized drugs in Texas the drug order also decides what Segment 8's drug overflow carries (D19, 1.10N
    /// PR 5a), so a change of it, or of the state, marks that group changed beside Property.
    /// </summary>
    private static void AssertChangedInPropertyAndDrugOverflow(NibrsReportState state)
    {
        Assert.Equal(NibrsReportStatus.ChangedSinceAcceptance, state.Status);
        Assert.Equal("Changed since the state accepted it: Property, Texas drug seizure (Segment 8).", state.ChangeSummary);
    }

    // ---------------------------------------------------------------------
    // The loader (D12)
    // ---------------------------------------------------------------------

    [Fact]
    public async Task The_loader_reads_the_incidents_own_entries_in_official_roles_and_counts_its_arrests_property()
    {
        var incidentId = await OpenRobberyAsync();
        var laptop = await ItemAsync(Laptop("C02XK0001"));
        var stolen = await LinkAsync(incidentId, laptop, "7", value: 1_200);
        var evidence = await LinkAsync(incidentId, await ItemAsync(Laptop("C02XK0002")), "EVIDENCE", value: 50);
        var unlinked = await LinkAsync(incidentId, await ItemAsync(Laptop("C02XK0003")), "7", value: 900);
        await Send(new UnlinkInvolvementCommand(MasterIndexTypes.Property, unlinked));

        // Another incident's property, and an arrest's: never this incident's entries.
        var other = await OpenRobberyAsync();
        await LinkAsync(other, await ItemAsync(Laptop("C02XK0004")), "7", value: 10);
        var person = await CreateNameAsync("Diaz", "Rosa", new DateTime(1990, 1, 1));
        var arrestNumber = await Send(new CreateArrestCommand(person, new DateTime(2026, 6, 16, 10, 0, 0), [], "AR-26-PR3"));
        Guid arrestId;
        await using (var db = CreateDb())
            arrestId = (await db.Arrests.AsNoTracking().SingleAsync(a => a.RecordNumber == arrestNumber)).Id;
        await Send(new LinkPropertyInvolvementCommand(InvolvementOwnerTypes.Arrest, arrestId, await ItemAsync(Cash()), await Role("6"), null,
            new ReportPropertyFactsInput { Value = 40 }));
        await Send(new LinkPropertyInvolvementCommand(InvolvementOwnerTypes.Arrest, arrestId, await ItemAsync(Cash()), await Role("EVIDENCE"), null));

        var context = await ContextAsync(incidentId);
        var entry = Assert.Single(context.Property!);
        Assert.Equal((stolen, "7", "07", "07", 1_200L, false), (entry.InvolvementId, entry.LossType, entry.DescriptionCode, entry.ItemDescriptionCode, entry.Value!.Value, entry.IsValueUnknown));
        Assert.Equal(0, context.LinkedRecordPropertyCount);

        // The evidence is never reported, but 074's and 078's messages name it by its role's label (D18).
        var local = Assert.Single(context.LocalProperty!);
        Assert.Equal((evidence, "Evidence"), (local.InvolvementId, local.Role));

        // Linked to the incident, the arrest's seized cash is counted for RMS-019, its evidence is not, and neither is reported.
        await using (var db = CreateDb())
        {
            db.IncidentArrestLinks.Add(new IncidentArrestLink(JurisdictionId, incidentId, arrestId, UserA));
            await db.SaveChangesAsync();
        }
        context = await ContextAsync(incidentId);
        Assert.Equal(stolen, Assert.Single(context.Property!).InvolvementId);
        Assert.Equal(1, context.LinkedRecordPropertyCount);

        // An item the incident reports itself is not counted again: the laptop, stolen on the incident, seized at the arrest.
        await Send(new LinkPropertyInvolvementCommand(InvolvementOwnerTypes.Arrest, arrestId, laptop, await Role("6"), null,
            new ReportPropertyFactsInput { Value = 1_000 }));
        Assert.Equal(1, (await ContextAsync(incidentId)).LinkedRecordPropertyCount);

        // The same for a reader the arrest is hidden from (restricted Sensitive, which they do not qualify for), and for the
        // outbox processor (D12): counted from the links, past the arrests' Visibility filter.
        ActWith(new HashSet<string> { Permissions.ArrestRead, Permissions.RecordRestrict, Permissions.RestrictedSensitive });
        await Send(new RestrictRecordCommand(RestrictableRecordTypes.Arrest, arrestId, RestrictionCategories.Sensitive, "Informant."));
        ActAs(Guid.NewGuid(), AgencyA);
        ActWith(new HashSet<string> { Permissions.IncidentRead, Permissions.ArrestRead });
        await using (var db = CreateDb())
            Assert.False(await db.Arrests.AnyAsync(a => a.Id == arrestId));
        Assert.Equal(1, (await ContextAsync(incidentId)).LinkedRecordPropertyCount);
        ActWith(null);
        ActAs(UserA, AgencyA);
        Assert.Equal(1, (await BackgroundContextAsync(incidentId)).LinkedRecordPropertyCount);

        // A sealed arrest's is not, for anybody (3.3 D25): the finding would say that there is one. With the seal lifted it is again.
        await SealAsync(RestrictableRecordTypes.Arrest, arrestId);
        Assert.Equal(0, (await ContextAsync(incidentId)).LinkedRecordPropertyCount);
        Assert.Equal(0, (await BackgroundContextAsync(incidentId)).LinkedRecordPropertyCount);
        await SealAsync(RestrictableRecordTypes.Arrest, arrestId, sealedNow: false);
        Assert.Equal(1, (await ContextAsync(incidentId)).LinkedRecordPropertyCount);

        // A deleted arrest's property is not counted.
        await using (var db = CreateDb())
            Assert.Equal(1, await db.Database.ExecuteSqlRawAsync("UPDATE Arrests SET IsDeleted = 1 WHERE Id = {0}", arrestId));
        Assert.Equal(0, (await ContextAsync(incidentId)).LinkedRecordPropertyCount);

        // DE 15 is the report's copy; the live item's code is read beside it, for RMS-012.
        await using (var db = CreateDb())
            Assert.Equal(1, await db.Database.ExecuteSqlRawAsync("UPDATE PropertyItems SET PropertyDescriptionCode = '13' WHERE Id = {0}", laptop));
        entry = Assert.Single((await ContextAsync(incidentId)).Property!);
        Assert.Equal(("07", "13"), (entry.DescriptionCode, entry.ItemDescriptionCode));
    }

    [Fact]
    public async Task The_loader_reads_the_same_with_no_user_and_never_another_agencys_entry_of_a_shared_item()
    {
        var incidentId = await OpenRobberyAsync();
        var laptop = await ItemAsync(Laptop("C02XK0101"));
        await LinkAsync(incidentId, laptop, "7", value: 1_200);
        await LinkAsync(incidentId, await ItemAsync(Cash()), "7", value: 85);

        // Agency B reports the same identifiable laptop recovered on its own incident.
        ActAs(UserB, AgencyB);
        var theirs = await OpenRobberyAsync();
        await LinkAsync(theirs, laptop, "5", value: 1_200, on: new DateTime(2026, 6, 20));
        ActAs(UserA, AgencyA);

        var inRequest = await ContextAsync(incidentId);
        var background = await BackgroundContextAsync(incidentId);

        Assert.Equal(2, inRequest.Property!.Count);
        Assert.All(inRequest.Property!, e => Assert.Equal("7", e.LossType));
        // Records compare their drug lists by reference; neither entry has drug lines.
        Assert.Equal(inRequest.Property!.Select(e => e with { DrugLines = null }), background.Property!.Select(e => e with { DrugLines = null }));
        Assert.Equal(inRequest.LinkedRecordPropertyCount, background.LinkedRecordPropertyCount);
        Assert.Equal(NibrsReportFingerprint.Of(NibrsIncidentReportOf(inRequest)), NibrsReportFingerprint.Of(NibrsIncidentReportOf(background)));
        Assert.Equal("5", Assert.Single((await BackgroundContextAsync(theirs)).Property!).LossType);

        INibrsReport NibrsIncidentReportOf(NibrsCheckContext context)
        {
            using var db = CreateDb();
            var incident = db.Incidents.AsNoTracking().IgnoreQueryFilters([QueryFilterNames.Agency]).Single(i => i.Id == incidentId);
            return NibrsIncidentReport.Build(incident, context);
        }
    }

    // ---------------------------------------------------------------------
    // The tracker (D14)
    // ---------------------------------------------------------------------

    [Fact]
    public async Task Each_property_event_marks_the_accepted_report_changed_in_property_and_undoing_it_clears_the_mark()
    {
        var incidentId = await OpenRobberyAsync();
        var cash = await LinkAsync(incidentId, await ItemAsync(Cash()), "7", value: 200);
        var laptop = await ItemAsync(Laptop("C02XK0201"));
        var recovered = await LinkAsync(incidentId, laptop, "5", value: 800, on: new DateTime(2026, 6, 16));
        await LinkAsync(incidentId, laptop, "7", value: 800);
        await AcceptAsync(incidentId);
        Assert.Equal(NibrsReportStatus.Accepted, (await StoredAsync(incidentId)).Status);

        // What the report says about an item.
        await Send(new UpdatePropertyInvolvementCommand(cash, new ReportPropertyFactsInput { Value = 300 }));
        AssertChangedInProperty(await StoredAsync(incidentId));
        await Send(new UpdatePropertyInvolvementCommand(cash, new ReportPropertyFactsInput { Value = 200 }));
        Assert.Equal(NibrsReportStatus.Accepted, (await StoredAsync(incidentId)).Status);

        // An item linked, then unlinked.
        var more = await LinkAsync(incidentId, await ItemAsync(Laptop("C02XK0202")), "7", value: 50);
        AssertChangedInProperty(await StoredAsync(incidentId));
        await Send(new UnlinkInvolvementCommand(MasterIndexTypes.Property, more));
        Assert.Equal(NibrsReportStatus.Accepted, (await StoredAsync(incidentId)).Status);

        // The date of a recovery (DE 17): InvolvementUpdatedDomainEvent names no report, so the tracker finds it.
        await Send(new UpdateInvolvementCommand(MasterIndexTypes.Property, recovered, await Role("5"), new DateTime(2026, 6, 17)));
        AssertChangedInProperty(await StoredAsync(incidentId));
        await Send(new UpdateInvolvementCommand(MasterIndexTypes.Property, recovered, await Role("5"), new DateTime(2026, 6, 16)));
        Assert.Equal(NibrsReportStatus.Accepted, (await StoredAsync(incidentId)).Status);

        // A role moved from Stolen to Seized: a new involvement linked, with what the report said, and the old one unlinked.
        var seized = await Send(new UpdateInvolvementCommand(MasterIndexTypes.Property, cash, await Role("6"), null));
        AssertChangedInProperty(await StoredAsync(incidentId));
        await Send(new UpdateInvolvementCommand(MasterIndexTypes.Property, seized, await Role("7"), null));
        Assert.Equal(NibrsReportStatus.Accepted, (await StoredAsync(incidentId)).Status);

        // The report's copy refreshed: the event re-evaluates whatever the copy now says (here its code, changed in the store).
        await using (var db = CreateDb())
            Assert.Equal(1, await db.Database.ExecuteSqlRawAsync("UPDATE PropertyInvolvements SET Snapshot_PropertyDescriptionCode = '13' WHERE Id = {0}", recovered));
        Assert.Equal(NibrsReportStatus.Accepted, (await StoredAsync(incidentId)).Status);
        await Publish(new ReportPropertySnapshotRefreshedDomainEvent(recovered, laptop, InvolvementOwnerTypes.Incident, incidentId, UserA));
        AssertChangedInProperty(await StoredAsync(incidentId));
    }

    [Fact]
    public async Task An_event_about_an_arrests_property_marks_nothing()
    {
        var incidentId = await OpenRobberyAsync();
        var cash = await LinkAsync(incidentId, await ItemAsync(Cash()), "7", value: 200);
        await AcceptAsync(incidentId);

        // An arrest with property, linked to the incident afterwards (with no event of its own), so a tracker that followed
        // an arrest's property would reach the incident's report.
        var person = await CreateNameAsync("Diaz", "Rosa", new DateTime(1990, 1, 1));
        var arrestNumber = await Send(new CreateArrestCommand(person, new DateTime(2026, 6, 16, 10, 0, 0), [], "AR-26-PR3B"));
        Guid arrestId;
        await using (var db = CreateDb())
            arrestId = (await db.Arrests.AsNoTracking().SingleAsync(a => a.RecordNumber == arrestNumber)).Id;
        var item = await ItemAsync(Cash());
        var seized = await Role("6");
        var onArrest = await Send(new LinkPropertyInvolvementCommand(InvolvementOwnerTypes.Arrest, arrestId, item, seized, null));
        await using (var db = CreateDb())
        {
            db.IncidentArrestLinks.Add(new IncidentArrestLink(JurisdictionId, incidentId, arrestId, UserA));
            await db.SaveChangesAsync();
        }

        // The incident's value moves in the store with no event: only a re-evaluation of its report would find it.
        await using (var db = CreateDb())
            Assert.Equal(1, await db.Database.ExecuteSqlRawAsync("UPDATE PropertyInvolvements SET Value = 999 WHERE Id = {0}", cash));

        // Each property event about the arrest's entry, as the tracker receives it.
        await Publish(new InvolvementLinkedDomainEvent(onArrest, MasterIndexTypes.Property, item, JurisdictionId, AgencyA,
            InvolvementOwnerTypes.Arrest, arrestId, seized, null, 1, DateTime.UtcNow, UserA));
        await Publish(new InvolvementUpdatedDomainEvent(onArrest, MasterIndexTypes.Property, seized, null, 1, UserA));
        await Publish(new PropertyInvolvementDetailsUpdatedDomainEvent(onArrest, item, InvolvementOwnerTypes.Arrest, arrestId, ["Value"], UserA));
        await Publish(new ReportPropertySnapshotRefreshedDomainEvent(onArrest, item, InvolvementOwnerTypes.Arrest, arrestId, UserA));
        await Publish(new InvolvementUnlinkedDomainEvent(onArrest, MasterIndexTypes.Property, item, InvolvementOwnerTypes.Arrest, arrestId, UserA));
        Assert.Equal(NibrsReportStatus.Accepted, (await StoredAsync(incidentId)).Status);

        // The incident's own event does.
        await Publish(new PropertyInvolvementDetailsUpdatedDomainEvent(cash, Guid.NewGuid(), InvolvementOwnerTypes.Incident, incidentId, ["Value"], UserA));
        AssertChangedInProperty(await StoredAsync(incidentId));
    }

    [Fact]
    public async Task The_offense_answer_and_the_drug_choice_mark_the_report_changed()
    {
        var incidentId = await OpenDrugCaseAsync();
        await SeizeFourDrugsAsync(incidentId);
        await AcceptAsync(incidentId);

        // Texas ranks P third: P and A are reported first. Choosing E first reports E and P.
        await Send(new SetIncidentDrugPriorityCommand(incidentId, ["E"]));
        AssertChangedInPropertyAndDrugOverflow(await StoredAsync(incidentId));
        await Send(new SetIncidentDrugPriorityCommand(incidentId, []));
        Assert.Equal(NibrsReportStatus.Accepted, (await StoredAsync(incidentId)).Status);

        // A second offense answered Unknown adds an Unknown segment.
        var burglary = await Send(new SaveIncidentOffenseCommand(incidentId, null, "220", Completed with { Weapons = [], MethodOfEntry = "F" }));
        var afterOffense = await StoredAsync(incidentId);
        await Send(new SetOffensePropertyLossCommand(incidentId, burglary, "8", null));
        var answered = await StoredAsync(incidentId);
        Assert.Contains("Property", answered.ChangeSummary);
        Assert.NotEqual(afterOffense.CurrentFingerprint, answered.CurrentFingerprint);
    }

    [Fact]
    public async Task A_change_of_the_agencys_drug_order_re_evaluates_its_reports_in_the_background_and_no_other_agencys()
    {
        var incidentId = await OpenDrugCaseAsync();
        await SeizeFourDrugsAsync(incidentId);
        await AcceptAsync(incidentId);

        ActAs(UserB, AgencyB);
        var theirs = await OpenDrugCaseAsync();
        await SeizeFourDrugsAsync(theirs);
        await AcceptAsync(theirs);
        ActAs(UserA, AgencyA);

        // Agency B's stored row is made stale, so a re-check that reached it would put it back to Accepted.
        await using (var db = CreateDb())
            Assert.Equal(1, await db.NibrsReportStates.IgnoreQueryFilters([QueryFilterNames.Agency]).Where(s => s.SourceId == theirs)
                .ExecuteUpdateAsync(u => u.SetProperty(s => s.Status, NibrsReportStatus.ChangedSinceAcceptance)
                    .SetProperty(s => s.ChangeSummary, "Stale on purpose.")));

        // E first: E and P are reported instead of P and A. The save queues the agency's re-check for the worker (1.15 PR 5a)
        // and its own delivery finishes the event, so the outbox processor has nothing left of it.
        var order = "E," + string.Join(',', NibrsDrugPriorities.Texas.Where(c => c != "E"));
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.NibrsDrugPriority, order));
        Assert.Equal(NibrsReportStatus.Accepted, (await StoredAsync(incidentId)).Status);
        await using (var db = CreateDb())
            Assert.All(await db.OutboxMessages.AsNoTracking().Where(m => m.Type.Contains(nameof(AgencyConfigurationSetDomainEvent))).ToListAsync(),
                m => Assert.NotNull(m.ProcessedOnUtc));
        await DeliverOutboxAsync();
        Assert.Equal(NibrsReportStatus.Accepted, (await StoredAsync(incidentId)).Status);
        Assert.Equal(1, await RunNibrsRecheckQueueAsync());
        AssertChangedInPropertyAndDrugOverflow(await StoredAsync(incidentId));
        var untouched = await StoredAsync(theirs);
        Assert.Equal((NibrsReportStatus.ChangedSinceAcceptance, "Stale on purpose."), (untouched.Status, untouched.ChangeSummary));

        // Reset to the state's default (the setting's row removed): accepted again.
        await Send(new ResetAgencySettingCommand(ConfigurationKeys.NibrsDrugPriority));
        await DeliverOutboxAsync();
        await RunNibrsRecheckQueueAsync();
        Assert.Equal(NibrsReportStatus.Accepted, (await StoredAsync(incidentId)).Status);
    }

    [Fact]
    public async Task A_change_of_the_agencys_drug_order_around_the_incidents_choice_keeps_its_texas_report_accepted()
    {
        // The owner's ruling of 9 December 2026 (on #619): Segment 8 writes its overflow in code order, as Segment 3 writes the
        // two reported first, so with A and E chosen, moving F before P (the national order) re-checks the report and finds
        // the same Segment 8: F and P, in that order, before and after.
        var incidentId = await OpenDrugCaseAsync();
        await SeizeFourDrugsAsync(incidentId);
        await Send(new SetIncidentDrugPriorityCommand(incidentId, ["A", "E"]));
        await AcceptAsync(incidentId);
        var accepted = await StoredAsync(incidentId);
        Assert.Equal(["F", "P"], (await Send(new GetIncidentNibrsQuery(incidentId))).Property!.DrugPriority!.TexasOverflow.Select(d => d.DrugType));

        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.NibrsDrugPriority, string.Join(',', NibrsDrugPriorities.National)));
        await DeliverOutboxAsync();

        // The re-check ran: the worker re-checked the agency and let go of its queue row.
        Assert.Equal(1, await RunNibrsRecheckQueueAsync());
        await using (var db = CreateDb())
            Assert.Empty(await db.NibrsRecheckQueue.IgnoreQueryFilters().ToListAsync());
        var stored = await StoredAsync(incidentId);
        Assert.Equal((NibrsReportStatus.Accepted, accepted.CurrentFingerprint), (stored.Status, stored.CurrentFingerprint));
        var view = (await Send(new GetIncidentNibrsQuery(incidentId))).Property!.DrugPriority!;
        Assert.False(view.AgencyOrderIsStateDefault);
        Assert.Equal(["F", "P"], view.TexasOverflow.Select(d => d.DrugType));
    }

    [Fact]
    public async Task A_change_of_state_re_evaluates_the_reports_of_an_agency_that_sets_no_drug_order()
    {
        var incidentId = await OpenDrugCaseAsync();
        await SeizeFourDrugsAsync(incidentId);
        await AcceptAsync(incidentId);

        // Oklahoma's default ranks P fourteenth, so A and F are reported first instead of P and A.
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.AgencyState, "OK"));
        await DeliverOutboxAsync();
        await RunNibrsRecheckQueueAsync();
        // Outside Texas the report has no Segment 8 at all, which names that group as well.
        AssertChangedInPropertyAndDrugOverflow(await StoredAsync(incidentId));

        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.AgencyState, "TX"));
        await DeliverOutboxAsync();
        await RunNibrsRecheckQueueAsync();
        Assert.Equal(NibrsReportStatus.Accepted, (await StoredAsync(incidentId)).Status);
    }

    [Fact]
    public async Task A_change_of_another_setting_the_projection_reads_re_evaluates_the_agencys_reports()
    {
        var incidentId = await OpenRobberyAsync();
        await Send(new SetIncidentCargoTheftCommand(incidentId, false));
        await AcceptAsync(incidentId);

        // DE 2A is reported only while the agency reports cargo theft: turning it off changes the Administrative Segment.
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.NibrsReportsCargoTheft, "No"));
        await DeliverOutboxAsync();
        await RunNibrsRecheckQueueAsync();
        Assert.Equal(NibrsReportStatus.ChangedSinceAcceptance, (await StoredAsync(incidentId)).Status);

        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.NibrsReportsCargoTheft, "Yes"));
        await DeliverOutboxAsync();
        await RunNibrsRecheckQueueAsync();
        Assert.Equal(NibrsReportStatus.Accepted, (await StoredAsync(incidentId)).Status);
    }

    // ---------------------------------------------------------------------
    // The re-check (D14)
    // ---------------------------------------------------------------------

    [Fact]
    public async Task The_recheck_brings_a_report_accepted_before_its_property_was_read_up_to_date_and_a_second_run_changes_nothing()
    {
        var incidentId = await OpenRobberyAsync();
        await AcceptAsync(incidentId);
        var untouched = await OpenRobberyAsync();
        await AcceptAsync(untouched);

        // Property added with no event, as reports accepted before this item's deploy gained it.
        var cash = await LinkAsync(incidentId, await ItemAsync(Cash()), "7", value: 200);
        await using (var db = CreateDb())
            Assert.Equal(1, await db.NibrsReportStates.Where(s => s.SourceId == incidentId)
                .ExecuteUpdateAsync(u => u.SetProperty(s => s.Status, NibrsReportStatus.Accepted).SetProperty(s => s.ChangeSummary, (string?)null)
                    .SetProperty(s => s.CurrentFingerprint, (string?)null).SetProperty(s => s.ChangedAtUtc, (DateTime?)null)));
        Assert.Equal(NibrsReportStatus.Accepted, (await StoredAsync(incidentId)).Status);

        var first = await Send(new RecheckNibrsReportsCommand());
        Assert.Equal(2, first.Checked);
        Assert.Equal(1, first.Changed);
        AssertChangedInProperty(await StoredAsync(incidentId));
        Assert.Equal(NibrsReportStatus.Accepted, (await StoredAsync(untouched)).Status);
        Assert.Contains((await Send(new GetNibrsWorkQueueQuery())).Items, i => i.SourceId == incidentId);

        var second = await Send(new RecheckNibrsReportsCommand());
        Assert.Equal(new NibrsReportsRecheckedDto(2, 0), second);
        Assert.NotEqual(Guid.Empty, cash);
    }

    [Fact]
    public async Task The_recheck_reaches_only_the_reports_the_callers_queue_does()
    {
        var incidentId = await OpenRobberyAsync();
        await AcceptAsync(incidentId);
        ActAs(UserB, AgencyB);
        var theirs = await OpenRobberyAsync();
        await AcceptAsync(theirs);
        ActAs(UserA, AgencyA);

        // Without incident.read the incident's report is neither listed nor re-checked.
        ActWith(new HashSet<string> { Permissions.NibrsReport, Permissions.ArrestRead, Permissions.CitationRead });
        Assert.Equal(new NibrsReportsRecheckedDto(0, 0), await Send(new RecheckNibrsReportsCommand()));
        ActWith(null);

        // Agency A's re-check counts its own report only.
        Assert.Equal(1, (await Send(new RecheckNibrsReportsCommand())).Checked);
    }

    [Fact]
    public async Task The_recheck_reaches_only_reports_the_callers_nibrs_report_scope_covers()
    {
        var incidentId = await OpenRobberyAsync();
        await AcceptAsync(incidentId);

        // Another user of the agency holding nibrs.report for their own records only: this report is not theirs.
        ActAs(Guid.NewGuid(), AgencyA);
        ActWith(new HashSet<string> { Permissions.IncidentRead, Permissions.ArrestRead, Permissions.CitationRead, Permissions.NibrsReport },
            new Dictionary<string, PermissionScope> { [Permissions.NibrsReport] = PermissionScope.Own });
        Assert.Equal(new NibrsReportsRecheckedDto(0, 0), await Send(new RecheckNibrsReportsCommand()));
        ActWith(null);
        ActAs(UserA, AgencyA);

        Assert.Equal(1, (await Send(new RecheckNibrsReportsCommand())).Checked);
    }

    [Fact]
    public async Task A_report_the_recheck_cannot_rebuild_is_counted_failed_the_rest_are_rechecked_and_the_settings_path_retries()
    {
        var broken = await OpenRobberyAsync();
        await AcceptAsync(broken);
        var good = await OpenRobberyAsync();
        await AcceptAsync(good);

        // The good report's stored row is stale; the broken incident's row in the store can no longer be read.
        await using (var db = CreateDb())
        {
            Assert.Equal(1, await db.NibrsReportStates.Where(s => s.SourceId == good)
                .ExecuteUpdateAsync(u => u.SetProperty(s => s.Status, NibrsReportStatus.ChangedSinceAcceptance).SetProperty(s => s.ChangeSummary, "Stale on purpose.")));
            Assert.Equal(1, await db.Database.ExecuteSqlRawAsync("UPDATE Incidents SET LocationId = 'not-a-guid' WHERE Id = {0}", broken));
        }

        var result = await Send(new RecheckNibrsReportsCommand());
        Assert.Equal(new NibrsReportsRecheckedDto(2, 1, 1), result);
        Assert.Equal(NibrsReportStatus.Accepted, (await StoredAsync(good)).Status);

        // A setting change re-checks in the worker (1.15 PR 5a); with a report it cannot rebuild, the agency's queue row stays,
        // counted and to be tried again later, rather than being let go with a report left stale.
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.NibrsReportsCargoTheft, "No"));
        await DeliverOutboxAsync();
        Assert.Equal(0, await RunNibrsRecheckQueueAsync());
        await using (var db = CreateDb())
        {
            var row = await db.NibrsRecheckQueue.IgnoreQueryFilters().SingleAsync();
            Assert.Equal((AgencyA, 1), (row.AgencyId, row.Attempts));
            Assert.True(row.RetryAtUtc > row.QueuedAtUtc);
        }
    }

    [Fact]
    public void Every_setting_the_projection_reads_but_the_ori_re_checks_the_agencys_reports()
    {
        // AgencyNibrsSettings reads these for the projection; the ORI is kept beside the report, never in its fingerprint.
        Assert.Equal(
            new[] { ConfigurationKeys.AgencyState, ConfigurationKeys.NibrsArrestTypeMap, ConfigurationKeys.NibrsDrugPriority,
                ConfigurationKeys.NibrsReportsCargoTheft, ConfigurationKeys.TimeZoneId }.Order(),
            NibrsReportTracker.SettingsEveryReportFollows.Order());
    }

    // ---------------------------------------------------------------------
    // The view (D15)
    // ---------------------------------------------------------------------

    [Fact]
    public async Task The_view_gives_the_segments_with_their_items_and_withholds_them_without_property_read()
    {
        var incidentId = await OpenDrugCaseAsync();
        await SeizeFourDrugsAsync(incidentId);
        var burglary = await Send(new SaveIncidentOffenseCommand(incidentId, null, "220", Completed with { Weapons = [], MethodOfEntry = "F" }));
        await LinkAsync(incidentId, await ItemAsync(Laptop("C02XK0301")), "7", value: 1_200);
        await LinkAsync(incidentId, await ItemAsync(Laptop("C02XK0302")), "7", value: 300);
        await LinkAsync(incidentId, await ItemAsync(CreditCard()), "7", value: 50);
        await Send(new SetIncidentDrugPriorityCommand(incidentId, ["E"]));
        await AcceptAsync(incidentId);

        var view = await Send(new GetIncidentNibrsQuery(incidentId));
        var property = view.Property!;
        Assert.False(property.Withheld);
        Assert.Equal(["6", "7"], property.Segments!.Select(s => s.LossType));
        var stolen = Assert.Single(property.Segments!, s => s.LossType == "7");
        Assert.Equal(["07", "09"], stolen.Descriptions.Select(d => d.Code));
        var computers = stolen.Descriptions[0];
        Assert.Equal(("07", 1_500L, false), (computers.Code, computers.Value!.Value, computers.ValueFixed));
        Assert.Equal(2, computers.ItemNumbers.Count);
        // D3: the FBI fixes $0 for 09 whatever was recorded, and the view says so (1.10N PR 7, for the React panel).
        var card = stolen.Descriptions[1];
        Assert.Equal((0L, true), (card.Value!.Value, card.ValueFixed));
        var seized = Assert.Single(property.Segments!, s => s.LossType == "6");
        Assert.Null(Assert.Single(seized.Descriptions).Value);
        Assert.Equal(["E", "P", "X"], seized.Drugs.Select(d => d.DrugType));
        Assert.Equal(["E"], property.DrugPriority!.IncidentChoice);
        Assert.True(property.DrugPriority.AgencyOrderIsStateDefault);
        Assert.Equal(["E", "P"], property.DrugPriority.ReportedFirst.Select(d => d.DrugType));
        Assert.Equal(4, property.DrugPriority.SeizedEntries.Count);
        Assert.NotNull(view.ReportStatus!.CurrentFingerprint);
        Assert.Null(Assert.Single(view.Offenses, o => o.Id == burglary).PropertyLoss);

        // Without property.read: withheld, never empty; the answers stay, the fingerprint and acceptance do not.
        await Send(new SetOffensePropertyLossCommand(incidentId, burglary, "8", null));
        ActWith(new HashSet<string> { Permissions.IncidentRead, Permissions.NibrsReport, Permissions.ArrestRead, Permissions.CitationRead });
        var narrowed = await Send(new GetIncidentNibrsQuery(incidentId));
        var accept = await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new RecordNibrsAcceptanceCommand(
            NibrsReportSourceKind.Incident, incidentId, view.ReportStatus.CurrentFingerprint!, AcceptedOn, null)));
        ActWith(null);

        Assert.True(narrowed.Property!.Withheld);
        Assert.Null(narrowed.Property.Segments);
        Assert.Null(narrowed.Property.DrugPriority);
        Assert.Equal("8", Assert.Single(narrowed.Offenses, o => o.Id == burglary).PropertyLoss);
        Assert.Null(narrowed.ReportStatus!.CurrentFingerprint);
        Assert.Equal(NibrsReportStatus.ChangedSinceAcceptance, narrowed.ReportStatus.Status);
        Assert.Contains("property", accept.Message);

        // D15 and D18: a property finding names the items for a reader of property; anyone else keeps its number, severity
        // and segment, with the rule's summary for its message, and the same counts.
        var cash = await LinkAsync(incidentId, await ItemAsync(Cash()), "5", value: 40, on: new DateTime(2026, 6, 16));
        var full = await Send(new GetIncidentNibrsQuery(incidentId));
        var named = Assert.Single(full.Findings, f => f.ErrorNumber == "072");
        Assert.Equal(cash, named.ItemId);
        Assert.StartsWith("Recovered, 20 Money: item ", named.ItemLabel);
        ActWith(new HashSet<string> { Permissions.IncidentRead, Permissions.NibrsReport, Permissions.ArrestRead, Permissions.CitationRead });
        var reduced = await Send(new GetIncidentNibrsQuery(incidentId));
        ActWith(null);
        var withheld = Assert.Single(reduced.Findings, f => f.ErrorNumber == "072");
        Assert.Equal((null, NibrsIncidentCheck.PropertySegment, NibrsRules.Get("072").Summary, NibrsFindingSeverity.Error),
            (withheld.ItemId, withheld.ItemLabel, withheld.Message, withheld.Severity));
        Assert.Equal((full.ErrorCount, full.WarningCount), (reduced.ErrorCount, reduced.WarningCount));

        // An RMS check is reduced the same way (1.10N PR 4c): the burglary answered Unknown beside the recovered cash (RMS-020)
        // names the items for a reader of property only.
        Assert.Contains("(item", Assert.Single(full.Findings, f => f.ErrorNumber == "RMS-020").Message);
        var rms = Assert.Single(reduced.Findings, f => f.ErrorNumber == "RMS-020");
        Assert.Equal((null, NibrsIncidentCheck.PropertySegment, NibrsRules.Get("RMS-020").Summary),
            (rms.ItemId, rms.ItemLabel, rms.Message));
    }

    [Fact]
    public async Task The_view_says_which_none_is_derived_and_gives_it_only_to_a_reader_of_property()
    {
        var incidentId = await OpenIncidentAsync("220", Completed with { AttemptedCompleted = "A", Weapons = [], MethodOfEntry = "F" });

        var view = await Send(new GetIncidentNibrsQuery(incidentId));
        var none = Assert.Single(view.Property!.Segments!);
        Assert.Equal(("1", true), (none.LossType, none.Derived));
        var offense = Assert.Single(view.Offenses);
        Assert.Equal(("1", (string?)null), (offense.PropertyLossDerived, offense.PropertyLoss));

        // Without property.read: the derived None is not said, and, as no item is reported, the fingerprint is still given
        // to a holder of nibrs.report: it hashes nothing of the property (only the offense's answer, incident data).
        ActWith(new HashSet<string> { Permissions.IncidentRead, Permissions.NibrsReport, Permissions.ArrestRead, Permissions.CitationRead });
        var narrowed = await Send(new GetIncidentNibrsQuery(incidentId));
        ActWith(null);
        Assert.Null(Assert.Single(narrowed.Offenses).PropertyLossDerived);
        Assert.True(narrowed.Property!.Withheld);
        Assert.Equal(view.ReportStatus!.CurrentFingerprint, narrowed.ReportStatus!.CurrentFingerprint);
        Assert.NotNull(narrowed.ReportStatus.CurrentFingerprint);
    }
}
