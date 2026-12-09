using Infrastructure.IntegrationTests.MasterIndices;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Incidents.Nibrs.Commands;
using Modules.Records.Application.Incidents.Nibrs.Queries;
using Modules.Records.Application.Involvements.Commands.LinkPropertyInvolvement;
using Modules.Records.Application.Involvements.ReportProperty;
using Modules.Records.Application.PropertyItems;
using Modules.Records.Application.PropertyItems.Commands.CreatePropertyItem;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.Nibrs;

/// <summary>
/// Texas Segment 8's drug seizure end to end (roadmap 1.10N PR 5a, D17 and D19): the save behind the Texas gate, the
/// view, the incident's version and the audit trail, and the drug overflow of a seizure of four drugs, through the
/// MediatR pipeline on SQLite; and a Texas drug seizure edit (PR 5b, T-843) in the view, in full and reduced (D15).
/// </summary>
public sealed class TexasDrugSeizureFlowTests : MasterIndexHarness
{
    private static readonly TexasDrugSeizure Seizure = new()
    {
        MarijuanaFieldType = 4,
        MarijuanaFieldCount = 2,
        MethamphetamineLabs = 1,
        Precursors = [new TexasPrecursorChemical(12, "LB"), new TexasPrecursorChemical(500, "GM")],
    };

    /// <summary>A completed 35A, still a draft, in a Texas agency.</summary>
    private async Task<Guid> DrugCaseAsync()
    {
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.AgencyOri, "TX0000000"));
        var incidentId = await CreateIncidentAsync(open: false);
        await Send(new SaveIncidentOffenseCommand(incidentId, null, "35A", new IncidentOffenseDetails
        {
            AttemptedCompleted = "C", OffenderSuspectedOfUsing = ["N"], BiasMotivations = ["88"], LocationType = "13", CriminalActivities = ["P"],
        }));
        return incidentId;
    }

    /// <summary>Seizes one item of drugs (DE 15 = 10) with one drug line on the incident.</summary>
    private async Task SeizeAsync(Guid incidentId, string drugType, decimal quantity, string measurement)
    {
        var itemId = (await Send(new CreatePropertyItemCommand(new PropertyItemDetailsInput
        {
            PropertyDescriptionCode = NibrsCodes.PropertyDrugs,
            IsIdentifiable = false,
            SerialNumberState = PropertySerialStates.None,
        }))).Id;
        var line = new ReportPropertyDrugLineInput(
            await RoleAsync(PicklistTypes.DrugType, drugType), quantity, await RoleAsync(PicklistTypes.DrugMeasurement, measurement));
        await Send(new LinkPropertyInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, itemId,
            await RoleAsync(PicklistTypes.PropertyInvolvementRole, NibrsCodes.LossSeized), null,
            new ReportPropertyFactsInput { Quantity = 1, DrugLines = [line] }));
    }

    private async Task<Guid> ContentVersionAsync(Guid incidentId)
    {
        await using var db = CreateDb();
        return await db.Incidents.IgnoreQueryFilters().Where(i => i.Id == incidentId).Select(i => i.ContentVersion).SingleAsync();
    }

    [Fact]
    public async Task A_texas_agency_saves_a_drug_seizure_and_the_view_shows_it_as_entered()
    {
        var incidentId = await DrugCaseAsync();
        var version = await ContentVersionAsync(incidentId);

        await Send(new SetTexasDrugSeizureCommand(incidentId, Seizure));

        var shown = (await Send(new GetIncidentNibrsQuery(incidentId))).Texas!.DrugSeizure!;
        Assert.Equal((4, 2, 1), (shown.MarijuanaFieldType, shown.MarijuanaFieldCount, shown.MethamphetamineLabs));
        Assert.Equal([new TexasPrecursorChemical(500, "GM"), new TexasPrecursorChemical(12, "LB")], shown.Precursors);

        await using var db = CreateDb();
        var stored = await db.Incidents.IgnoreQueryFilters().AsNoTracking().SingleAsync(i => i.Id == incidentId);
        Assert.Equal([(1, "GM", 500), (2, "LB", 12)], stored.TexasPrecursors.Select(p => (p.LineNumber, p.Measurement, p.Quantity)));
        // The NIBRS section's own command: the incident's editor keeps the version it began from (1.25 PR 5).
        Assert.Equal(version, await ContentVersionAsync(incidentId));
        // The audit trail names the change, never what was seized.
        var audit = await db.AuditLogReadModels.IgnoreQueryFilters().SingleAsync(a => a.ActionType == "NibrsTexasDrugSeizureAdded");
        Assert.DoesNotContain("500", audit.Message);
        Assert.DoesNotContain("LB", audit.Message);
    }

    [Fact]
    public async Task A_changed_seizure_replaces_the_stored_one_and_nothing_entered_clears_it()
    {
        var incidentId = await DrugCaseAsync();
        await Send(new SetTexasDrugSeizureCommand(incidentId, Seizure));

        // GM kept with a new quantity, LB gone, KG added: one save that deletes, updates and inserts precursor rows.
        await Send(new SetTexasDrugSeizureCommand(incidentId, Seizure with
        {
            MarijuanaFieldType = null, MarijuanaFieldCount = null,
            Precursors = [new TexasPrecursorChemical(2, "KG"), new TexasPrecursorChemical(750, "GM")],
        }));

        await using (var db = CreateDb())
        {
            var stored = await db.Incidents.IgnoreQueryFilters().AsNoTracking().SingleAsync(i => i.Id == incidentId);
            Assert.Null(stored.TexasMarijuanaFieldType);
            Assert.Equal([(1, "GM", 750), (2, "KG", 2)], stored.TexasPrecursors.Select(p => (p.LineNumber, p.Measurement, p.Quantity)));
        }

        await Send(new SetTexasDrugSeizureCommand(incidentId, new TexasDrugSeizure()));

        Assert.Null((await Send(new GetIncidentNibrsQuery(incidentId))).Texas!.DrugSeizure);
        await using var after = CreateDb();
        Assert.Empty((await after.Incidents.IgnoreQueryFilters().AsNoTracking().SingleAsync(i => i.Id == incidentId)).TexasPrecursors);
    }

    [Fact]
    public async Task Past_three_seized_drugs_the_view_shows_what_segment_8_carries()
    {
        var incidentId = await DrugCaseAsync();
        await SeizeAsync(incidentId, "A", 1.5m, "KG");
        await SeizeAsync(incidentId, "E", 2.125m, "LB");
        await SeizeAsync(incidentId, "F", 2m, "FO");
        await SeizeAsync(incidentId, "P", 500m, "DU");

        var drugs = (await Send(new GetIncidentNibrsQuery(incidentId))).Property!.DrugPriority!;

        // Texas's default order ranks P, A, F, E: A and P beside X in Segment 3, F and E in Segment 8, in code order.
        Assert.Equal(["A", "P"], drugs.ReportedFirst.Select(d => d.DrugType));
        Assert.Equal([("E", 2.125m, "LB"), ("F", 2m, "FO")], drugs.TexasOverflow.Select(d => (d.DrugType, d.Quantity!.Value, d.Measurement!)));
    }

    [Fact]
    public async Task Marijuana_in_plants_without_fields_and_gardens_is_t843_named_for_a_reader_of_property_and_reduced_for_others()
    {
        var incidentId = await DrugCaseAsync();
        await SeizeAsync(incidentId, "E", 40m, "NP");

        var full = await Send(new GetIncidentNibrsQuery(incidentId));
        var named = Assert.Single(full.Findings, f => f.ErrorNumber == "T-843");
        Assert.Equal((NibrsIncidentCheck.PropertySegment, NibrsFindingSeverity.Error), (named.Segment, named.Severity));
        Assert.NotNull(named.ItemId);
        Assert.StartsWith("Seized, 10 Drugs/Narcotics: item ", named.ItemLabel);
        Assert.Contains("E Marijuana is reported in plants (NP)", named.Message);

        // D15: without property.read the finding keeps its number, severity and segment, with the rule's summary for its
        // message, and the counts stay the same.
        ActWith(new HashSet<string> { Permissions.IncidentRead, Permissions.NibrsReport, Permissions.ArrestRead, Permissions.CitationRead });
        var reduced = await Send(new GetIncidentNibrsQuery(incidentId));
        ActWith(null);
        var withheld = Assert.Single(reduced.Findings, f => f.ErrorNumber == "T-843");
        Assert.Equal((null, NibrsIncidentCheck.PropertySegment, NibrsRules.Get("T-843").Summary, NibrsFindingSeverity.Error),
            (withheld.ItemId, withheld.ItemLabel, withheld.Message, withheld.Severity));
        Assert.Equal((full.ErrorCount, full.WarningCount), (reduced.ErrorCount, reduced.WarningCount));

        // The type and number of the fields and gardens answer it, and T-842 has the marijuana it asks for.
        await Send(new SetTexasDrugSeizureCommand(incidentId, new TexasDrugSeizure { MarijuanaFieldType = 3, MarijuanaFieldCount = 1 }));
        Assert.DoesNotContain((await Send(new GetIncidentNibrsQuery(incidentId))).Findings, f => f.ErrorNumber is "T-842" or "T-843");
    }

    [Fact]
    public async Task An_agency_outside_texas_is_refused_sees_no_drug_seizure_and_keeps_what_was_stored()
    {
        var incidentId = await DrugCaseAsync();
        await Send(new SetTexasDrugSeizureCommand(incidentId, Seizure));
        await SeizeAsync(incidentId, "A", 1.5m, "KG");
        await SeizeAsync(incidentId, "E", 2.125m, "LB");
        await SeizeAsync(incidentId, "F", 2m, "FO");
        await SeizeAsync(incidentId, "P", 500m, "DU");
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.AgencyState, "OK"));
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.AgencyOri, "OK0000000"));

        var ex = await Assert.ThrowsAsync<DomainException>(() => Send(new SetTexasDrugSeizureCommand(incidentId, Seizure with { OtherLabs = 2 })));
        Assert.Equal(TexasNibrsAvailability.UnavailableCode, ex.Code);
        var cleared = await Assert.ThrowsAsync<DomainException>(() => Send(new SetTexasDrugSeizureCommand(incidentId, null)));
        Assert.Equal(TexasNibrsAvailability.UnavailableCode, cleared.Code);

        var dto = await Send(new GetIncidentNibrsQuery(incidentId));
        Assert.Null(dto.Texas);
        Assert.Empty(dto.Property!.DrugPriority!.TexasOverflow);

        await using var db = CreateDb();
        var stored = await db.Incidents.IgnoreQueryFilters().AsNoTracking().SingleAsync(i => i.Id == incidentId);
        Assert.Null(stored.TexasOtherLabs);
        Assert.Equal(2, stored.TexasPrecursors.Count);
    }

    [Fact]
    public async Task Another_agency_finds_no_incident_to_change()
    {
        var incidentId = await DrugCaseAsync();

        ActAs(UserB, AgencyB);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new SetTexasDrugSeizureCommand(incidentId, Seizure)));

        await using var db = CreateDb();
        Assert.Null((await db.Incidents.IgnoreQueryFilters().AsNoTracking().SingleAsync(i => i.Id == incidentId)).TexasDrugSeizure);
    }
}
