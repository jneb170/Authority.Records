using FluentValidation;
using Infrastructure.IntegrationTests.MasterIndices;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Charges.Commands.DeleteCharge;
using Modules.Records.Application.Charges.Commands.ImportDpsOffenseCodes;
using Modules.Records.Application.Charges.Commands.UnlinkChargeFromIncident;
using Modules.Records.Application.Configurations;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Configurations.Transfer;
using Modules.Records.Application.Incidents.Commands.AcquireIncidentLock;
using Modules.Records.Application.Incidents.Commands.CreateIncident;
using Modules.Records.Application.Incidents.Commands.SaveIncidentPage;
using Modules.Records.Application.Incidents.EntryTypes;
using Modules.Records.Application.Incidents.Nibrs.Queries;
using Modules.Records.Application.Incidents.Queries.GetIncidentById;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.ValueObjects;
using Shared.Infrastructure.Charges;

namespace Infrastructure.IntegrationTests.Incidents;

/// <summary>
/// An agency's "What happened?" types through the real pipeline (roadmap 4.13, entry by type, PR 8a): the defaults by state, the
/// administrator's changes, the configuration file, the type a report begins from and the change of a draft's type.
/// </summary>
public sealed class ReportEntryTypeFlowTests : MasterIndexHarness
{
    private static readonly IReadOnlyDictionary<string, int> TexasChargesByPattern = new Dictionary<string, int>
    {
        [EntryPatterns.Theft] = 7, [EntryPatterns.VehicleBurglary] = 1, [EntryPatterns.Assault] = 4, [EntryPatterns.Vandalism] = 7,
        [EntryPatterns.Burglary] = 2, [EntryPatterns.StolenVehicle] = 1, [EntryPatterns.DrugsOrWeapon] = 0, [EntryPatterns.Fraud] = 4,
        [EntryPatterns.MissingPerson] = 0, [EntryPatterns.FoundProperty] = 0, [EntryPatterns.WelfareCheck] = 0, [EntryPatterns.Information] = 0,
    };

    // What the harness leaves out and these requests need: the report's factory, the reader of the state's list, and an agency's name
    // and who holds its roles for the configuration file.
    protected override void ConfigureServices(IServiceCollection services)
    {
        services.AddScoped<IncidentFactory>();
        services.AddSingleton<IDpsOffenseCodeFileReader, DpsOffenseCodeWorkbookReader>();
        services.AddScoped<IAgencyNameLookup, NoAgencyNames>();
        services.AddSingleton<IRoleAssignments, Infrastructure.IntegrationTests.TestInfrastructure.NoRoleAssignments>();
    }

    private sealed class NoAgencyNames : IAgencyNameLookup
    {
        public Task<string?> GetNameAsync(Guid agencyId, CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
    }

    private async Task<Guid> AddChargeAsync(
        string name, string ucrCode, Guid? agency = null, string state = "TX", bool active = true, string? dps = null, string? statute = null, string? citation = null)
    {
        await using var db = CreateDb();
        var charge = new Charge(JurisdictionId, agency ?? AgencyA, state, name, "Cat", "Group A", "Property", ucrCode,
            OffenseLevel.ClassBMisdemeanor, isCitationEligible: false, statute, citation, dps);
        if (!active)
            charge.Deactivate();
        db.Charges.Add(charge);
        await db.SaveChangesAsync();
        return charge.Id;
    }

    private async Task<EntryTypeDto> TypeAsync(string key) => (await Send(new GetEntryTypesQuery())).Types.Single(t => t.Key == key);

    private Task<EntryTypeDto> AddTypeAsync(string name, string pattern, params Guid[] charges) =>
        Send(new SaveEntryTypeCommand(null, name, null, null, pattern, null, null, true, charges));

    private static SaveEntryTypeCommand Change(EntryTypeDto type, string? name = null, IReadOnlyList<Guid>? charges = null, long? edition = null) =>
        new(type.Id, name ?? type.Name, type.Hint, type.Group, type.Pattern, type.Kind, type.OpenParts, type.SentencesStartNarrative, charges,
            edition ?? type.Edition);

    private async Task<Guid> DraftAsync(Guid? typeId = null)
    {
        var number = await Send(new CreateIncidentCommand(
            new IncidentDetails { IncidentNum = NextIncidentNumber("26-T"), LocalNum = "", Description = "Entry type test", CFSNum = "" },
            EntryTypeId: typeId));
        await using var db = CreateDb();
        var id = await db.Incidents.Where(i => i.RecordNumber == number).Select(i => i.Id).SingleAsync();
        await Send(new AcquireIncidentLockCommand(id));
        return id;
    }

    private async Task<Incident> ReportAsync(Guid id)
    {
        await using var db = CreateDb();
        return await db.Incidents.AsNoTracking().Include(i => i.Offenses).SingleAsync(i => i.Id == id);
    }

    private async Task<Guid> VersionAsync(Guid id) => (await ReportAsync(id)).ContentVersion;

    // ------------------------------------------------------------------ the defaults, by state

    [Fact]
    public async Task A_Texas_agency_gets_twelve_types_that_name_the_DPS_charges_once_the_list_is_loaded_with_nothing_run_between()
    {
        // No catalog yet, as on the day an agency is set up.
        var before = await Send(new GetEntryTypesQuery());

        Assert.Equal(EntryPatterns.All.Select(p => p.Name), before.Types.Select(t => t.Pattern));
        Assert.All(before.Types, t => Assert.True(t is { IsActive: true, FollowsStateCharges: true, SentencesStartNarrative: true }));
        Assert.Equal((12, ReportEntryTypes.MaxActive), (before.Patterns.Count, before.MaxActive));
        // The administrator is told which charges are waiting for the catalog; an officer is offered none of them.
        Assert.All(before.Types, t => Assert.Equal(TexasChargesByPattern[t.Pattern], t.Charges.Count));
        Assert.All(before.Types.SelectMany(t => t.Charges), c => Assert.Equal((EntryTypeChargeStatus.NotInCatalog, null), (c.Status, c.Id)));
        Assert.All((await Send(new GetEntryTypesForEntryQuery())).Types, t => Assert.Empty(t.Charges));

        var file = await File.ReadAllBytesAsync(FindAbove(Path.Combine("Documents", "dps", "v20offensecodes.xls")));
        await Send(new ImportDpsOffenseCodesCommand(file));

        var offered = await Send(new GetEntryTypesForEntryQuery());
        Assert.Equal(12, offered.Types.Count);
        // What a report of identity theft says by law, for the page's narrative hint.
        Assert.Equal("Code of Criminal Procedure art. 2A.201", offered.IdentityTheftReportLaw);
        // And the two hours for a missing person's entry, which the page of one shows as a reminder: the article goes by their age.
        var missing = offered.MissingPersonEntryLaw!;
        Assert.Equal(
            ("Code of Criminal Procedure art. 63.00905(a)", "Code of Criminal Procedure art. 63.009(a)", 18, 2),
            (missing.ChildArticle, missing.AdultArticle, missing.AdultAge, missing.WithinHours));
        // What shares the two hours: a child's entries in the state system and the national center, and the notice for one at high risk.
        Assert.Contains(missing.ChildAlso, line => line.Contains("(TLETS)") && line.Contains("art. 63.00905(a)(3)"));
        Assert.Contains(missing.ChildAlso, line => line.Contains("within 100 miles") && line.Contains("art. 63.0091(b)"));
        Assert.Contains(missing.AdultAlso, line => line.Contains("art. 63.009(a)(3)"));
        Assert.All(offered.Types, t => Assert.Equal(TexasChargesByPattern[t.Pattern], t.Charges.Count));
        // Each is a charge whose NIBRS codes hold one of its pattern's: choosing it fills in an offense of the type.
        Assert.All(offered.Types.SelectMany(t => t.Charges), c => Assert.False(c.OutsidePattern, c.Name));
        var listed = await Send(new GetEntryTypesQuery());
        Assert.All(listed.Types.SelectMany(t => t.Charges), c => Assert.Equal(EntryTypeChargeStatus.Offered, c.Status));
        // The same rows as before: nothing was written to the types when the catalog arrived.
        Assert.Equal(before.Types.Select(t => (t.Id, t.Edition)), listed.Types.Select(t => (t.Id, t.Edition)));
    }

    [Fact]
    public async Task Another_states_agency_gets_the_same_twelve_types_and_no_Texas_charge()
    {
        // Even with a Texas row in its catalog carrying a code a Texas default names.
        await AddChargeAsync("Theft of property", "23H", dps: "23999999");
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.AgencyState, "OK"));

        var listed = await Send(new GetEntryTypesQuery());
        var offered = await Send(new GetEntryTypesForEntryQuery());

        Assert.Equal(12, listed.Types.Count);
        Assert.All(listed.Types, t => Assert.Empty(t.Charges));
        Assert.All(offered.Types, t => Assert.Empty(t.Charges));
        Assert.Null(offered.IdentityTheftReportLaw);
        Assert.Null(offered.MissingPersonEntryLaw);

        // And none it chooses for itself: a charge that follows another state's law is not offered there.
        var texas = await AddChargeAsync("Graffiti", "290");
        var refused = await Assert.ThrowsAsync<ValidationException>(() => Send(Change(listed.Types.Single(t => t.Key == "vandalism"), charges: [texas])));
        Assert.Contains(refused.Errors, e => e.PropertyName == nameof(SaveEntryTypeCommand.ChargeIds));
    }

    [Fact]
    public async Task Each_agency_has_a_list_of_its_own()
    {
        var mine = await AddTypeAsync("Porch theft", EntryPatterns.Theft);

        ActAs(UserB, AgencyB);
        var theirs = await Send(new GetEntryTypesQuery());

        Assert.Equal(12, theirs.Types.Count);
        Assert.DoesNotContain(theirs.Types, t => t.Id == mine.Id);
        Assert.Equal("Entry type not found.", (await Assert.ThrowsAsync<InvalidOperationException>(() => Send(Change(mine, "Theirs now")))).Message);
        Assert.Equal("Entry type not found.",
            (await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new SetEntryTypeActiveCommand(mine.Id, false, mine.Edition)))).Message);
        // A report of theirs begins from no type of another agency, and none is made.
        await using var db = CreateDb();
        var reports = await db.Incidents.IgnoreQueryFilters().CountAsync();
        Assert.Equal("Entry type not found.", (await Assert.ThrowsAsync<InvalidOperationException>(() => DraftAsync(mine.Id))).Message);
        Assert.Equal(reports, await db.Incidents.IgnoreQueryFilters().CountAsync());
    }

    // ------------------------------------------------------------------ the administrator's changes

    [Fact]
    public async Task An_administrator_renames_a_default_chooses_its_charges_and_adds_a_type_and_each_change_is_recorded()
    {
        var graffiti = await AddChargeAsync("Graffiti", "290");
        var assault = await AddChargeAsync("Assault by contact", "13B");
        var vandalism = await TypeAsync("vandalism");

        Assert.All((await Send(new GetEntryTypesQuery())).Types, t => Assert.True(t.CanFollowStateCharges));

        // Renamed with no charges named: it still follows its state's.
        var renamed = await Send(Change(vandalism, "Criminal mischief"));
        Assert.True(renamed is { Name: "Criminal mischief", FollowsStateCharges: true });
        Assert.Equal(vandalism.Edition + 1, renamed.Edition);

        // Its own charges, in its order: one outside the pattern is taken and marked, never refused (E3).
        var chosen = await Send(Change(renamed, charges: [assault, graffiti]));
        Assert.False(chosen.FollowsStateCharges);
        Assert.Equal([(assault, true), (graffiti, false)], chosen.Charges.Select(c => (c.Id!.Value, c.OutsidePattern)));

        var added = await AddTypeAsync("  Tagging  ", EntryPatterns.Vandalism, graffiti);
        Assert.StartsWith("own-", added.Key);
        Assert.Equal(("Tagging", 12, true, false), (added.Name, added.SortOrder, added.IsActive, added.FollowsStateCharges));
        // Only a default can go back to its state's usual charges, and one that names its own can.
        Assert.False(added.CanFollowStateCharges);
        Assert.True(chosen.CanFollowStateCharges);
        // A type an agency adds names no charge until one is chosen, whatever its pattern's defaults name.
        Assert.Empty((await AddTypeAsync("Shop theft", EntryPatterns.Theft)).Charges);

        await using var db = CreateDb();
        var rows = await db.AuditLogReadModels.AsNoTracking().Where(a => a.RecordType == "ReportEntryType").Select(a => new { RecordId = a.AggregateId, Action = a.ActionType }).ToListAsync();
        Assert.Equal(2, rows.Count(r => r.RecordId == vandalism.Id && r.Action == "Updated"));
        Assert.Single(rows, r => r.RecordId == added.Id && r.Action == "Created");
    }

    [Fact]
    public async Task The_trail_says_what_of_a_type_changed_and_keeps_which_charges_it_named_before_and_after()
    {
        var graffiti = await AddChargeAsync("Graffiti", "290");
        var mischief = await AddChargeAsync("Criminal mischief", "290");
        var type = await AddTypeAsync("Tagging", EntryPatterns.Vandalism, graffiti);

        // One charge for another: the count is the same, and the type with one charge puts it on reports by itself.
        await Send(Change(type, "Graffiti tags", [mischief]));

        await using var db = CreateDb();
        var row = await db.AuditLogReadModels.AsNoTracking().SingleAsync(a => a.AggregateId == type.Id && a.ActionType == "Updated");
        Assert.Contains("renamed from \"Tagging\"", row.Message);
        Assert.Contains("charges (before: 1 charge chosen)", row.Message);
        Assert.Contains(graffiti.ToString(), row.Payload);
        Assert.Contains(mischief.ToString(), row.Payload);
    }

    [Fact]
    public async Task A_types_name_is_masked_on_the_trail_in_the_payload_as_in_the_message()
    {
        var type = await AddTypeAsync("Call 214-555-0100", EntryPatterns.Theft);
        type = await Send(Change(type, "SSN 123-45-6789", []));
        await Send(new SetEntryTypeActiveCommand(type.Id, false, type.Edition));

        await using var db = CreateDb();
        var rows = await db.AuditLogReadModels.AsNoTracking().Where(a => a.AggregateId == type.Id).ToListAsync();
        Assert.Equal(["Created", "Deactivated", "Updated"], rows.Select(r => r.ActionType).Order());
        Assert.All(rows, r =>
        {
            Assert.DoesNotContain("214-555-0100", r.Message + r.Payload);
            Assert.DoesNotContain("123-45-6789", r.Message + r.Payload);
        });
    }

    [Fact]
    public async Task A_change_made_from_an_older_copy_is_refused_and_nothing_of_it_is_kept()
    {
        var theft = await TypeAsync("theft");
        await Send(Change(theft, "Larceny"));

        await Assert.ThrowsAsync<RecordVersionConflictException>(() => Send(Change(theft, "Stealing")));
        await Assert.ThrowsAsync<RecordVersionConflictException>(() => Send(new SetEntryTypeActiveCommand(theft.Id, false, theft.Edition)));
        // A change always says which copy it was made from.
        await Assert.ThrowsAsync<ValidationException>(() => Send(Change(theft, "Stealing") with { Edition = null }));
        await Assert.ThrowsAsync<ValidationException>(() => Send(new SetEntryTypeActiveCommand(theft.Id, false, null)));

        Assert.True(await TypeAsync("theft") is { Name: "Larceny", IsActive: true });
    }

    [Fact]
    public async Task A_newly_chosen_charge_must_be_one_an_officer_is_offered_and_one_already_named_may_stay_after_it_goes_off()
    {
        var off = await AddChargeAsync("Repealed mischief", "290", active: false);
        var other = await AddChargeAsync("Their graffiti", "290", AgencyB);
        var graffiti = await AddChargeAsync("Graffiti", "290");
        var type = await AddTypeAsync("Tagging", EntryPatterns.Vandalism, graffiti);

        foreach (var charge in new[] { off, other, Guid.NewGuid() })
        {
            var refused = await Assert.ThrowsAsync<ValidationException>(() => Send(Change(type, charges: [graffiti, charge])));
            Assert.Contains(refused.Errors, e => e.PropertyName == nameof(SaveEntryTypeCommand.ChargeIds));
        }

        // The catalog switches the named charge off: the administrator sees why it is no longer offered, the officer is not offered it,
        // and the type can still be saved with it, so that renaming the type does not mean losing the choice.
        await using (var db = CreateDb())
        {
            var row = await db.Charges.SingleAsync(c => c.Id == graffiti);
            row.Deactivate();
            await db.SaveChangesAsync();
        }
        var listed = (await Send(new GetEntryTypesQuery())).Types.Single(t => t.Id == type.Id);
        Assert.Equal(EntryTypeChargeStatus.SwitchedOff, Assert.Single(listed.Charges).Status);
        Assert.Empty((await Send(new GetEntryTypesForEntryQuery())).Types.Single(t => t.Id == type.Id).Charges);
        Assert.Equal("Graffiti tags", (await Send(Change(listed, "Graffiti tags", [graffiti]))).Name);
    }

    [Fact]
    public async Task At_most_forty_types_are_on_and_a_type_switched_off_is_not_offered_for_entry()
    {
        for (var i = 12; i < ReportEntryTypes.MaxActive; i++)
            await AddTypeAsync($"Type {i}", EntryPatterns.Information);

        Assert.Equal("entry-type.too-many-active",
            (await Assert.ThrowsAsync<DomainException>(() => AddTypeAsync("One too many", EntryPatterns.Information))).Code);

        var theft = await TypeAsync("theft");
        var off = await Send(new SetEntryTypeActiveCommand(theft.Id, false, theft.Edition));
        Assert.False(off.IsActive);
        Assert.DoesNotContain((await Send(new GetEntryTypesForEntryQuery())).Types, t => t.Id == theft.Id);
        Assert.Equal(40, (await Send(new GetEntryTypesQuery())).Types.Count);

        // Room for one more now, and then none to switch theft back on.
        await AddTypeAsync("The fortieth", EntryPatterns.Information);
        Assert.Equal("entry-type.too-many-active",
            (await Assert.ThrowsAsync<DomainException>(() => Send(new SetEntryTypeActiveCommand(theft.Id, true, off.Edition)))).Code);
    }

    [Fact]
    public async Task A_reorder_names_the_list_it_was_made_from_and_leaves_each_types_edition()
    {
        var list = await Send(new GetEntryTypesQuery());
        var ids = list.Types.Select(t => t.Id).Reverse().ToList();

        var reordered = await Send(new ReorderEntryTypesCommand(ids, list.OrderEdition));

        Assert.Equal(ids, reordered.Types.Select(t => t.Id));
        Assert.Equal(Enumerable.Range(0, 12), reordered.Types.Select(t => t.SortOrder));
        Assert.NotEqual(list.OrderEdition, reordered.OrderEdition);
        // Whoever has a type open may still save it: its own words did not change.
        Assert.Equal(list.Types.ToDictionary(t => t.Id, t => t.Edition), reordered.Types.ToDictionary(t => t.Id, t => t.Edition));
        Assert.Equal(ids, (await Send(new GetEntryTypesForEntryQuery())).Types.Select(t => t.Id));

        // From the list as it was before: refused. And a list that leaves a type out, or names one twice.
        await Assert.ThrowsAsync<RecordVersionConflictException>(() => Send(new ReorderEntryTypesCommand(ids, list.OrderEdition)));
        await Assert.ThrowsAsync<ValidationException>(() => Send(new ReorderEntryTypesCommand([.. ids.Skip(1)], reordered.OrderEdition)));
        await Assert.ThrowsAsync<ValidationException>(() => Send(new ReorderEntryTypesCommand([.. ids.Skip(1), ids[1]], reordered.OrderEdition)));

        await using var db = CreateDb();
        Assert.Equal(1, await db.AuditLogReadModels.AsNoTracking().CountAsync(a => a.RecordType == "ReportEntryType"));
    }

    [Fact]
    public async Task The_list_is_the_administrators_and_the_choices_are_the_officers()
    {
        var theft = await TypeAsync("theft");

        ActWith(new HashSet<string> { Permissions.IncidentWrite, Permissions.IncidentRead });
        Assert.Equal(12, (await Send(new GetEntryTypesForEntryQuery())).Types.Count);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new GetEntryTypesQuery()));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(Change(theft, "Mine")));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new SetEntryTypeActiveCommand(theft.Id, false, theft.Edition)));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new ReorderEntryTypesCommand([theft.Id], "x")));

        ActWith(new HashSet<string> { Permissions.AdminPicklists });
        Assert.Equal(12, (await Send(new GetEntryTypesQuery())).Types.Count);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new GetEntryTypesForEntryQuery()));
    }

    // ------------------------------------------------------------------ the report's type

    [Fact]
    public async Task A_report_begins_from_a_type_that_is_on_and_says_so_only_while_it_is_a_draft()
    {
        var theft = await TypeAsync("theft");

        var id = await DraftAsync(theft.Id);

        var report = await ReportAsync(id);
        Assert.Equal((theft.Id, EntryPatterns.Theft), (report.EntryTypeId, report.EntryPattern));
        Assert.Equal(new IncidentEntryTypeDto(theft.Id, "Theft", EntryPatterns.Theft), (await Send(new GetIncidentByIdQuery(id)))!.EntryType);
        Assert.Null((await Send(new GetIncidentByIdQuery(await DraftAsync())))!.EntryType);

        // Past Draft the report keeps its columns, and nothing that reads it is told the type (E5).
        await using (var db = CreateDb())
        {
            var row = await db.Incidents.SingleAsync(i => i.Id == id);
            row.Open(new Modules.Records.Domain.Common.Implementations.UserModificationContext(UserA),
                new Modules.Records.Domain.Common.Policies.DefaultLifecyclePolicy<Incident>(new Modules.Records.Domain.Common.Policies.DefaultClosePolicy<Incident>()));
            await db.SaveChangesAsync();
        }
        Assert.Null((await Send(new GetIncidentByIdQuery(id)))!.EntryType);
        Assert.Equal(theft.Id, (await ReportAsync(id)).EntryTypeId);
    }

    [Fact]
    public async Task No_report_begins_from_a_type_that_is_off()
    {
        var theft = await TypeAsync("theft");
        await Send(new SetEntryTypeActiveCommand(theft.Id, false, theft.Edition));
        await using var db = CreateDb();
        var reports = await db.Incidents.CountAsync();

        var refused = await Assert.ThrowsAsync<DomainException>(() => DraftAsync(theft.Id));

        Assert.Equal(Incident.EntryTypeOffCode, refused.Code);
        Assert.Equal(reports, await db.Incidents.CountAsync());
    }

    [Fact]
    public async Task Changing_a_drafts_type_puts_on_the_types_one_charge_as_filled_in_and_takes_off_only_what_nobody_touched()
    {
        var graffiti = await AddChargeAsync("Graffiti", "290");
        var assault = await AddChargeAsync("Assault by contact", "13B");
        var tagging = await AddTypeAsync("Tagging", EntryPatterns.Vandalism, graffiti);
        var fight = await AddTypeAsync("Fight", EntryPatterns.Assault, assault);
        var id = await DraftAsync((await TypeAsync("theft")).Id);

        var first = await Send(new ChangeIncidentEntryTypeCommand(id, tagging.Id, await VersionAsync(id), AddOffenseCodes: ["290"], AddChargeIds: [graffiti]));

        Assert.Equal(new IncidentEntryTypeDto(tagging.Id, "Tagging", EntryPatterns.Vandalism), first.EntryType);
        Assert.Equal([graffiti], first.AddedChargeIds);
        var offense = Assert.Single(first.AddedOffenses);
        var report = await ReportAsync(id);
        Assert.Equal(first.Version, report.ContentVersion);
        // Both are on the list as filled in from the type: neither is the officer's answer.
        Assert.Equal([(IncidentFilledAnswer.Charge, graffiti.ToString("N")), (IncidentFilledAnswer.Offense, "290")],
            report.FilledAnswers.Select(a => (a.Answer, a.Value)).Order());
        Assert.All(report.FilledAnswers, a => Assert.Equal(FilledAnswerKind.FromType, a.Kind));
        Assert.Null(report.StateAnswersCheckedOnUtc);
        // The NIBRS view names the offense and not the charge, which is no answer of the state report; a print, an export and a
        // release copy, which read the report as recorded, name neither.
        var shown = await Send(new GetIncidentNibrsQuery(id));
        Assert.Equal([(IncidentFilledAnswer.Offense, (Guid?)offense.Id)], shown.FilledAnswers!.Answers.Select(a => (a.Answer, a.EntryId)));
        Assert.Equal([graffiti], shown.FilledChargeIds);
        var recorded = await Send(new GetIncidentNibrsQuery(id) { AsRecorded = true });
        Assert.Null(recorded.FilledAnswers);
        Assert.Empty(recorded.FilledChargeIds);

        // The same request again, from the page's old copy: refused, and nothing is put on twice.
        await Assert.ThrowsAsync<RecordVersionConflictException>(() =>
            Send(new ChangeIncidentEntryTypeCommand(id, tagging.Id, Guid.NewGuid(), AddOffenseCodes: ["290"], AddChargeIds: [graffiti])));

        // To the next type: what the old one put on goes, and the new one's comes.
        var second = await Send(new ChangeIncidentEntryTypeCommand(id, fight.Id, first.Version,
            RemoveOffenseIds: [offense.Id], RemoveChargeIds: [graffiti], AddOffenseCodes: ["13B"], AddChargeIds: [assault]));

        Assert.Equal([offense.Id], second.RemovedOffenseIds);
        Assert.Equal([graffiti], second.RemovedChargeIds);
        Assert.Empty(second.KeptOffenseIds);
        Assert.Empty(second.KeptChargeIds);
        report = await ReportAsync(id);
        Assert.Equal("13B", Assert.Single(report.Offenses).OffenseCode);
        await using var db = CreateDb();
        Assert.Equal([assault], await db.IncidentChargeLinks.Where(l => l.IncidentId == id).Select(l => l.ChargeId).ToListAsync());
        Assert.Equal(2, report.FilledAnswers.Count);
    }

    [Fact]
    public async Task A_change_of_type_is_on_the_reports_trail_as_one_with_what_it_put_on_and_took_off()
    {
        var tagging = await AddTypeAsync("Tagging Oakhurst", EntryPatterns.Vandalism);
        var id = await DraftAsync();

        var first = await Send(new ChangeIncidentEntryTypeCommand(id, tagging.Id, await VersionAsync(id), AddOffenseCodes: ["290"]));
        await Send(new ChangeIncidentEntryTypeCommand(id, (await TypeAsync("burglary")).Id, first.Version,
            RemoveOffenseIds: [Assert.Single(first.AddedOffenses).Id], AddOffenseCodes: ["220"]));

        await using var db = CreateDb();
        var rows = await db.AuditLogReadModels.AsNoTracking().Where(a => a.AggregateId == id && a.ActionType == "EntryTypeChanged").ToListAsync();
        Assert.Equal(2, rows.Count);
        Assert.All(rows, r => Assert.Equal(("Incident", (Guid?)UserA), (r.RecordType, r.UserId)));
        var blank = Assert.Single(rows, r => r.Message.Contains("a blank report"));
        Assert.Contains("to one on the Vandalism pattern. The type put on NIBRS offense 290.", blank.Message);
        var second = Assert.Single(rows, r => r.Id != blank.Id);
        Assert.Contains("from one on the Vandalism pattern to one on the Burglary pattern", second.Message);
        Assert.Contains("put on NIBRS offense 220.", second.Message);
        Assert.Contains("Taken off with the old type: 290.", second.Message);
        // The name is what an administrator typed: the report's rows name the pattern, never that.
        Assert.All(rows, r => Assert.DoesNotContain("Oakhurst", r.Message + r.Payload));
    }

    [Fact]
    public async Task What_the_officer_answered_on_an_offense_that_goes_is_carried_or_named_in_the_answer()
    {
        var id = await DraftAsync();
        var first = await Send(new ChangeIncidentEntryTypeCommand(id, (await TypeAsync("burglary")).Id, await VersionAsync(id), AddOffenseCodes: ["220"]));
        var burglary = Assert.Single(first.AddedOffenses).Id;
        await Send(new Modules.Records.Application.Incidents.Nibrs.Commands.SaveIncidentOffenseCommand(id, burglary, "220",
            new IncidentOffenseDetails { AttemptedCompleted = "C", LocationType = "20", MethodOfEntry = "F", BiasMotivations = ["88"] }));

        var second = await Send(new ChangeIncidentEntryTypeCommand(id, (await TypeAsync("vandalism")).Id, await VersionAsync(id),
            RemoveOffenseIds: [burglary], AddOffenseCodes: ["290"]));

        var left = Assert.Single(second.AnswersLeftBehind);
        Assert.Equal((burglary, "220"), (left.OffenseId, left.OffenseCode));
        Assert.Equal(["11"], left.Elements);
        // The rest is on the new offense, as it is read back from the database.
        var offense = Assert.Single((await ReportAsync(id)).Offenses);
        Assert.Equal(("290", "C", "20", "88"), (offense.OffenseCode, offense.AttemptedCompleted, offense.LocationType, offense.BiasMotivations));
    }

    [Fact]
    public async Task A_charge_taken_off_with_the_reports_own_save_leaves_the_list_of_filled_in_answers()
    {
        var graffiti = await AddChargeAsync("Graffiti", "290");
        var tagging = await AddTypeAsync("Tagging", EntryPatterns.Vandalism, graffiti);
        var id = await DraftAsync();
        await Send(new ChangeIncidentEntryTypeCommand(id, tagging.Id, await VersionAsync(id), AddOffenseCodes: ["290"], AddChargeIds: [graffiti]));
        var report = await ReportAsync(id);
        Assert.Equal(2, report.FilledAnswers.Count);

        await Send(new SaveIncidentPageCommand(id, report.Details, ChargeIdsToRemove: [graffiti], ExpectedVersion: report.ContentVersion));

        // The offense's row stays: only the charge's went.
        Assert.Equal(IncidentFilledAnswer.Offense, Assert.Single((await ReportAsync(id)).FilledAnswers).Answer);
    }

    [Fact]
    public async Task A_charge_the_officer_adds_that_a_type_put_on_meanwhile_is_theirs_and_stays_on_the_report_once()
    {
        var graffiti = await AddChargeAsync("Graffiti", "290");
        var tagging = await AddTypeAsync("Tagging", EntryPatterns.Vandalism, graffiti);
        var id = await DraftAsync();
        // Chosen on the report's screen and not saved yet, when the type is changed to one that puts the same charge on.
        await Send(new ChangeIncidentEntryTypeCommand(id, tagging.Id, await VersionAsync(id), AddOffenseCodes: ["290"], AddChargeIds: [graffiti]));
        var report = await ReportAsync(id);

        await Send(new SaveIncidentPageCommand(id, report.Details, ChargeIdsToAdd: [graffiti], ExpectedVersion: report.ContentVersion));

        Assert.Equal(IncidentFilledAnswer.Offense, Assert.Single((await ReportAsync(id)).FilledAnswers).Answer);
        Assert.Empty((await Send(new GetIncidentNibrsQuery(id))).FilledChargeIds);
        var next = await Send(new ChangeIncidentEntryTypeCommand(id, (await TypeAsync("theft")).Id, await VersionAsync(id), RemoveChargeIds: [graffiti]));
        Assert.Equal([graffiti], next.KeptChargeIds);
        await using var db = CreateDb();
        Assert.Equal([graffiti], await db.IncidentChargeLinks.Where(l => l.IncidentId == id).Select(l => l.ChargeId).ToListAsync());
    }

    [Fact]
    public async Task Past_draft_the_NIBRS_view_names_no_charge_as_the_types_own()
    {
        var graffiti = await AddChargeAsync("Graffiti", "290");
        var tagging = await AddTypeAsync("Tagging", EntryPatterns.Vandalism, graffiti);
        var id = await DraftAsync();
        await Send(new ChangeIncidentEntryTypeCommand(id, tagging.Id, await VersionAsync(id), AddChargeIds: [graffiti]));
        Assert.Equal([graffiti], (await Send(new GetIncidentNibrsQuery(id))).FilledChargeIds);

        await using (var db = CreateDb())
        {
            var row = await db.Incidents.SingleAsync(i => i.Id == id);
            row.Open(new Modules.Records.Domain.Common.Implementations.UserModificationContext(UserA),
                new Modules.Records.Domain.Common.Policies.DefaultLifecyclePolicy<Incident>(new Modules.Records.Domain.Common.Policies.DefaultClosePolicy<Incident>()));
            await db.SaveChangesAsync();
        }

        Assert.Single((await ReportAsync(id)).FilledAnswers);
        Assert.Empty((await Send(new GetIncidentNibrsQuery(id))).FilledChargeIds);
    }

    [Fact]
    public async Task A_charge_the_officer_took_off_and_put_back_is_theirs_and_a_change_of_type_leaves_it_on()
    {
        var graffiti = await AddChargeAsync("Graffiti", "290");
        var tagging = await AddTypeAsync("Tagging", EntryPatterns.Vandalism, graffiti);
        var id = await DraftAsync();
        var put = await Send(new ChangeIncidentEntryTypeCommand(id, tagging.Id, await VersionAsync(id), AddChargeIds: [graffiti]));

        // The officer takes the charge off: the list forgets it with its link.
        await Send(new UnlinkChargeFromIncidentCommand(id, graffiti));
        Assert.Empty((await ReportAsync(id)).FilledAnswers);

        // And puts it back themselves: a link of their own, listed nowhere.
        await using (var db = CreateDb())
        {
            db.IncidentChargeLinks.Add(new IncidentChargeLink(JurisdictionId, id, graffiti, UserA));
            await db.SaveChangesAsync();
        }
        var again = await Send(new ChangeIncidentEntryTypeCommand(id, (await TypeAsync("information")).Id, await VersionAsync(id),
            RemoveChargeIds: [graffiti]));

        Assert.Empty(again.RemovedChargeIds);
        Assert.Equal([graffiti], again.KeptChargeIds);
        await using var check = CreateDb();
        Assert.Equal(1, await check.IncidentChargeLinks.CountAsync(l => l.IncidentId == id && l.ChargeId == graffiti));
        Assert.NotEqual(put.Version, again.Version);
    }

    [Fact]
    public async Task A_type_with_two_charges_puts_none_on_by_itself_and_a_type_puts_on_no_charge_but_its_own()
    {
        var graffiti = await AddChargeAsync("Graffiti", "290");
        var mischief = await AddChargeAsync("Criminal mischief", "290");
        var stray = await AddChargeAsync("Assault by contact", "13B");
        var two = await AddTypeAsync("Damage", EntryPatterns.Vandalism, graffiti, mischief);
        var one = await AddTypeAsync("Tagging", EntryPatterns.Vandalism, graffiti);
        var id = await DraftAsync();
        var version = await VersionAsync(id);

        // Two or more are a list the officer chooses from (E3): what they choose is saved as theirs, with the report.
        Assert.Equal(ChangeIncidentEntryTypeCommand.ChargeNotOfTypeCode, (await Assert.ThrowsAsync<DomainException>(() =>
            Send(new ChangeIncidentEntryTypeCommand(id, two.Id, version, AddChargeIds: [graffiti])))).Code);
        Assert.Equal(ChangeIncidentEntryTypeCommand.ChargeNotOfTypeCode, (await Assert.ThrowsAsync<DomainException>(() =>
            Send(new ChangeIncidentEntryTypeCommand(id, one.Id, version, AddChargeIds: [stray])))).Code);
        Assert.Equal(Incident.EntryTypeOffenseCode, (await Assert.ThrowsAsync<DomainException>(() =>
            Send(new ChangeIncidentEntryTypeCommand(id, one.Id, version, AddOffenseCodes: ["13B"])))).Code);

        // Nothing of a refused change stays: no type, no charge, no version moved.
        var report = await ReportAsync(id);
        Assert.Equal((null, version), (report.EntryTypeId, report.ContentVersion));
        await using var db = CreateDb();
        Assert.False(await db.IncidentChargeLinks.AnyAsync(l => l.IncidentId == id));

        // The type alone, with nothing to put on, is a change too.
        Assert.Equal(two.Id, (await Send(new ChangeIncidentEntryTypeCommand(id, two.Id, version))).EntryType.Id);
    }

    [Fact]
    public async Task A_type_that_names_two_charges_puts_none_on_by_itself_while_only_one_of_them_is_offered()
    {
        var graffiti = await AddChargeAsync("Graffiti", "290");
        var mischief = await AddChargeAsync("Criminal mischief", "290");
        var two = await AddTypeAsync("Damage", EntryPatterns.Vandalism, graffiti, mischief);
        var one = await AddTypeAsync("Tagging", EntryPatterns.Vandalism, graffiti);
        await using (var db = CreateDb())
        {
            (await db.Charges.SingleAsync(c => c.Id == mischief)).Deactivate();
            await db.SaveChangesAsync();
        }

        // One is left on the officer's list, to choose: only the type that names no other says it puts its charge on.
        var offered = (await Send(new GetEntryTypesForEntryQuery())).Types;
        Assert.Equal([(two.Id, false, graffiti), (one.Id, true, graffiti)],
            offered.Where(t => t.Id == two.Id || t.Id == one.Id).Select(t => (t.Id, t.PutsChargeOn, Assert.Single(t.Charges).Id)));

        var id = await DraftAsync();
        var refused = await Assert.ThrowsAsync<DomainException>(async () =>
            await Send(new ChangeIncidentEntryTypeCommand(id, two.Id, await VersionAsync(id), AddChargeIds: [graffiti])));
        Assert.Equal(ChangeIncidentEntryTypeCommand.ChargeNotOfTypeCode, refused.Code);
        Assert.Contains("names 2 charges", refused.Message);
        Assert.Equal([graffiti], (await Send(new ChangeIncidentEntryTypeCommand(id, one.Id, await VersionAsync(id), AddChargeIds: [graffiti]))).AddedChargeIds);
    }

    [Fact]
    public async Task A_drafts_type_is_changed_under_its_lock_by_whoever_may_write_it_and_never_past_draft()
    {
        var tagging = await AddTypeAsync("Tagging", EntryPatterns.Vandalism);
        var id = await DraftAsync();
        var version = await VersionAsync(id);
        var change = new ChangeIncidentEntryTypeCommand(id, tagging.Id, version, AddOffenseCodes: ["290"]);

        // The version is always named.
        await Assert.ThrowsAsync<ValidationException>(() => Send(change with { ExpectedVersion = null }));
        ActWith(new HashSet<string> { Permissions.IncidentRead });
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(change));
        ActWith(null);
        // Somebody who does not hold the report's lock.
        ActAs(UserB, AgencyA);
        Assert.Equal("record.lock.ownership", (await Assert.ThrowsAsync<DomainException>(() => Send(change))).Code);
        ActAs(UserA, AgencyA);

        await using (var db = CreateDb())
        {
            var row = await db.Incidents.SingleAsync(i => i.Id == id);
            row.Open(new Modules.Records.Domain.Common.Implementations.UserModificationContext(UserA),
                new Modules.Records.Domain.Common.Policies.DefaultLifecyclePolicy<Incident>(new Modules.Records.Domain.Common.Policies.DefaultClosePolicy<Incident>()));
            await db.SaveChangesAsync();
        }
        Assert.Equal(Incident.EntryTypeNotDraftCode,
            (await Assert.ThrowsAsync<DomainException>(() => Send(change))).Code);
        Assert.Empty((await ReportAsync(id)).Offenses);
    }

    // ------------------------------------------------------------------ the configuration file

    [Fact]
    public async Task The_configuration_file_carries_the_list_to_another_agency_naming_each_charge_by_what_that_agency_can_find()
    {
        var graffiti = await AddChargeAsync("Graffiti", "290", dps: "29990042");
        var local = await AddChargeAsync("Curfew in the park", "90Z");
        var theft = await TypeAsync("theft");
        await Send(Change(theft, "Larceny"));
        var vandalism = await TypeAsync("vandalism");
        await Send(new SetEntryTypeActiveCommand(vandalism.Id, false, vandalism.Edition));
        await AddTypeAsync("Tagging", EntryPatterns.Vandalism, graffiti, local);

        var exported = await Send(new ExportAgencyConfigurationQuery());

        Assert.Equal(13, exported.EntryTypes!.Count);
        var tagging = exported.EntryTypes.Single(t => t.Name == "Tagging");
        Assert.Equal([new ExportedEntryTypeCharge("29990042", null, "Graffiti"), new ExportedEntryTypeCharge(null, null, "Curfew in the park")], tagging.Charges);
        // A default that follows its state's charges writes none.
        Assert.Null(exported.EntryTypes.Single(t => t.Key == "theft").Charges);

        // The other agency has the state's charge under an id of its own, and not the local one.
        ActAs(UserB, AgencyB);
        var theirs = await AddChargeAsync("Graffiti (DPS)", "290", AgencyB, dps: "29990042");
        var preview = await Send(new PreviewAgencyConfigurationImportQuery(exported, Sections: [ConfigurationSections.EntryTypes]));

        var rows = preview.Rows.Where(r => r.Section == ConfigurationSections.EntryTypes).ToDictionary(r => r.Key);
        Assert.Equal(13, rows.Count);
        Assert.Equal(ImportRowKind.Change, rows["theft"].Kind);
        Assert.Equal(ImportRowKind.Change, rows["vandalism"].Kind);
        Assert.Equal(ImportRowKind.Unchanged, rows["burglary"].Kind);
        Assert.Equal(ImportRowKind.Add, rows[tagging.Key].Kind);
        Assert.Contains("Curfew in the park", rows[tagging.Key].Reason);
        Assert.True(preview.CanImport);

        await Send(new ImportAgencyConfigurationCommand(exported, [ConfigurationSections.EntryTypes], preview.BaseFingerprint));

        var imported = await Send(new GetEntryTypesQuery());
        Assert.Equal(13, imported.Types.Count);
        Assert.True(imported.Types.Single(t => t.Key == "theft") is { Name: "Larceny", FollowsStateCharges: true });
        Assert.False(imported.Types.Single(t => t.Key == "vandalism").IsActive);
        Assert.Equal([theirs], imported.Types.Single(t => t.Key == tagging.Key).Charges.Select(c => c.Id!.Value));
        // The same file again changes nothing.
        var again = await Send(new PreviewAgencyConfigurationImportQuery(exported, Sections: [ConfigurationSections.EntryTypes]));
        Assert.All(again.Rows.Where(r => r.Section == ConfigurationSections.EntryTypes && r.Key != tagging.Key), r => Assert.Equal(ImportRowKind.Unchanged, r.Kind));
    }

    [Fact]
    public async Task An_import_refuses_a_type_outside_its_pattern_and_leaves_a_type_the_file_does_not_name()
    {
        var own = await AddTypeAsync("Tagging", EntryPatterns.Vandalism);
        var exported = await Send(new ExportAgencyConfigurationQuery());
        var file = exported with
        {
            EntryTypes =
            [
                // Its key is the agency's theft type, on another pattern; a kind of another pattern; a pattern that is not one.
                exported.EntryTypes!.Single(t => t.Key == "theft") with { Pattern = EntryPatterns.Fraud },
                exported.EntryTypes.Single(t => t.Key == "burglary") with { Kind = "Shoplifting" },
                new ExportedEntryType("own-new", "Robbery", null, null, "Robbery", null, null, true, true, 20, null),
                exported.EntryTypes.Single(t => t.Key == "assault") with { Name = "Assault" },
            ],
        };

        var preview = await Send(new PreviewAgencyConfigurationImportQuery(file, Sections: [ConfigurationSections.EntryTypes]));

        var rows = preview.Rows.Where(r => r.Section == ConfigurationSections.EntryTypes).ToDictionary(r => r.Key, r => r.Kind);
        Assert.Equal(ImportRowKind.Refused, rows["theft"]);
        Assert.Equal(ImportRowKind.Refused, rows["burglary"]);
        Assert.Equal(ImportRowKind.Refused, rows["own-new"]);
        Assert.Equal(ImportRowKind.Change, rows["assault"]);
        Assert.False(preview.CanImport);

        // Without the refused rows it imports, and the types the file left out are as they were: none is deleted or switched off.
        var good = file with { EntryTypes = [file.EntryTypes[3]] };
        var plan = await Send(new PreviewAgencyConfigurationImportQuery(good, Sections: [ConfigurationSections.EntryTypes]));
        await Send(new ImportAgencyConfigurationCommand(good, [ConfigurationSections.EntryTypes], plan.BaseFingerprint));

        var after = await Send(new GetEntryTypesQuery());
        Assert.Equal(13, after.Types.Count);
        Assert.All(after.Types, t => Assert.True(t.IsActive));
        Assert.Equal("Assault", after.Types.Single(t => t.Key == "assault").Name);
        Assert.Contains(after.Types, t => t.Id == own.Id);
    }

    private Task<ConfigurationImportPreview> PreviewAsync(AgencyConfigurationDocument file) =>
        Send(new PreviewAgencyConfigurationImportQuery(file, Sections: [ConfigurationSections.EntryTypes]));

    private static ImportRow RowOf(ConfigurationImportPreview preview, string key) =>
        Assert.Single(preview.Rows, r => r.Section == ConfigurationSections.EntryTypes && r.Key == key);

    [Fact]
    public async Task An_import_never_guesses_between_two_charges_and_its_row_names_each_charge_it_takes()
    {
        // The agency's file: a charge by name and statute, with no state code to find it by.
        var theirs = await AddChargeAsync("Criminal mischief", "290", statute: "PC", citation: "28.03(b)(2)");
        var type = await AddTypeAsync("Damage", EntryPatterns.Vandalism, theirs);
        var file = await Send(new ExportAgencyConfigurationQuery());
        var named = new ExportedEntryTypeCharge(null, "PC", "Criminal mischief", "28.03(b)(2)");
        Assert.Equal([named], file.EntryTypes!.Single(t => t.Key == type.Key).Charges);
        AgencyConfigurationDocument Naming(params ExportedEntryTypeCharge[] charges) =>
            file with { EntryTypes = [file.EntryTypes!.Single(t => t.Key == type.Key) with { Charges = charges }] };

        ActAs(UserB, AgencyB);
        // A catalog holds one charge of a name for each NIBRS code, so the two differ in that as well.
        await AddChargeAsync("Criminal mischief", "90Z", AgencyB, statute: "PC", citation: "28.03(b)(1)");
        var right = await AddChargeAsync("Criminal mischief", "290", AgencyB, statute: "PC", citation: "28.03(b)(2)");

        // Told apart by the section of the law.
        var row = RowOf(await PreviewAsync(Naming(named)), type.Key);
        Assert.Contains("1 charge: Criminal mischief (PC 28.03(b)(2))", row.IncomingValue);
        Assert.Null(row.Reason);

        // By the name alone two fit. Neither is taken, and the row says so.
        var unclear = await PreviewAsync(Naming(named with { StatuteCitation = null }));
        row = RowOf(unclear, type.Key);
        Assert.Contains("no charges", row.IncomingValue);
        Assert.Contains("More than one of this agency's charges fits", row.Reason);
        Assert.Contains("Criminal mischief", row.Reason);

        // Once the type has one of the two, the same file means that one.
        var plan = await PreviewAsync(Naming(named));
        await Send(new ImportAgencyConfigurationCommand(Naming(named), [ConfigurationSections.EntryTypes], plan.BaseFingerprint));
        Assert.Equal([right], (await TypeAsync(type.Key)).Charges.Select(c => c.Id!.Value));
        Assert.Equal(ImportRowKind.Unchanged, RowOf(await PreviewAsync(Naming(named with { StatuteCitation = null })), type.Key).Kind);

        // A charge named by its code of law alone names none, and the file is refused.
        await Assert.ThrowsAsync<ValidationException>(() => PreviewAsync(Naming(new ExportedEntryTypeCharge(null, "PC", ""))));
    }

    [Fact]
    public async Task An_import_takes_the_charge_in_effect_today_and_keeps_the_one_a_type_has()
    {
        // The state's next list is loaded ahead: one row of the code is in force and ends, the next has not begun. Years either side of
        // any day this runs.
        var begins = new DateOnly(2024, 1, 1);
        var changes = new DateOnly(DateTime.UtcNow.Year + 2, 1, 1);
        async Task<(Guid Now, Guid Next)> TwoRowsAsync(Guid agency)
        {
            var now = Charge.FromDpsList(JurisdictionId, agency, "29990042", "CRIMINAL MISCHIEF >=$100<$750", "PC", "28.03(b)(2)", OffenseLevel.ClassBMisdemeanor, 20, begins);
            now.EndEffectivePeriod(changes);
            var next = Charge.FromDpsList(JurisdictionId, agency, "29990042", "CRIMINAL MISCHIEF >=$100<$750", "PC", "28.03(b)(2)", OffenseLevel.ClassBMisdemeanor, 21, changes);
            await using var db = CreateDb();
            db.Charges.AddRange(now, next);
            await db.SaveChangesAsync();
            return (now.Id, next.Id);
        }
        var mine = await TwoRowsAsync(AgencyA);
        var type = await AddTypeAsync("Damage", EntryPatterns.Vandalism, mine.Now);
        var exported = await Send(new ExportAgencyConfigurationQuery());
        var file = exported with { EntryTypes = [exported.EntryTypes!.Single(t => t.Key == type.Key)] };

        // The agency's own file changes nothing.
        Assert.Equal(ImportRowKind.Unchanged, RowOf(await PreviewAsync(file), type.Key).Kind);

        // Another agency gets the row its officers are offered today, not the one to come.
        ActAs(UserB, AgencyB);
        var theirs = await TwoRowsAsync(AgencyB);
        var plan = await PreviewAsync(file);
        Assert.Null(RowOf(plan, type.Key).Reason);
        await Send(new ImportAgencyConfigurationCommand(file, [ConfigurationSections.EntryTypes], plan.BaseFingerprint));
        var charge = Assert.Single((await TypeAsync(type.Key)).Charges);
        Assert.Equal((theirs.Now, EntryTypeChargeStatus.Offered), (charge.Id!.Value, charge.Status));

        // A type that has a row no longer offered keeps it, as when it is saved, and the row says so.
        await using (var db = CreateDb())
        {
            var row = await db.Charges.SingleAsync(c => c.Id == theirs.Now);
            row.Deactivate();
            await db.SaveChangesAsync();
        }
        var again = RowOf(await PreviewAsync(file), type.Key);
        Assert.Equal(ImportRowKind.Unchanged, again.Kind);
        Assert.Contains("(29990042, switched off)", again.CurrentValue);
    }

    [Fact]
    public async Task An_agencys_own_file_says_that_it_takes_a_deleted_charge_off_a_type()
    {
        var graffiti = await AddChargeAsync("Graffiti", "290", dps: "29990042");
        var mischief = await AddChargeAsync("Criminal mischief", "290", dps: "29990043");
        var type = await AddTypeAsync("Damage", EntryPatterns.Vandalism, graffiti, mischief);
        await Send(new DeleteChargeCommand(mischief));

        // No file can name a charge that is gone, so the type would have one charge where it had two: the row says why.
        var row = RowOf(await PreviewAsync(await Send(new ExportAgencyConfigurationQuery())), type.Key);

        Assert.Equal(ImportRowKind.Change, row.Kind);
        Assert.Contains("a charge no longer in the catalog", row.CurrentValue);
        Assert.Equal("No longer in this agency's charges, so taken off the type: 1 charge.", row.Reason);
    }

    [Fact]
    public async Task An_import_gives_a_type_no_charge_a_save_would_refuse()
    {
        var charge = await AddChargeAsync("Graffiti", "290", dps: "29990042");
        var type = await AddTypeAsync("Tagging", EntryPatterns.Vandalism, charge);
        var exported = await Send(new ExportAgencyConfigurationQuery());
        // Named twice, it is still one charge.
        var tagging = exported.EntryTypes!.Single(t => t.Key == type.Key);
        var file = exported with { EntryTypes = [tagging with { Charges = [.. tagging.Charges!, .. tagging.Charges!] }] };
        Assert.Equal(ImportRowKind.Unchanged, RowOf(await PreviewAsync(file), type.Key).Kind);
        // The agency's own file changes nothing on a type whose charge is another state's by now.
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.AgencyState, "OK"));
        Assert.Equal(ImportRowKind.Unchanged, RowOf(await PreviewAsync(file), type.Key).Kind);

        ActAs(UserB, AgencyB);
        await AddChargeAsync("Graffiti", "290", AgencyB, active: false, dps: "29990042");

        var row = RowOf(await PreviewAsync(file), type.Key);
        Assert.Contains("no charges", row.IncomingValue);
        Assert.Contains("Switched off or not in effect today", row.Reason);
        Assert.Contains("Graffiti (offense code 29990042)", row.Reason);
    }

    [Fact]
    public async Task A_row_shows_what_else_of_a_type_the_file_changes_and_holds_its_place_to_the_limit()
    {
        var file = await Send(new ExportAgencyConfigurationQuery());
        var theft = file.EntryTypes!.Single(t => t.Key == "theft");
        AgencyConfigurationDocument With(ExportedEntryType type) => file with { EntryTypes = [type] };

        var row = RowOf(await PreviewAsync(With(theft with { Hint = "Taken from a shop", Kind = "Shoplifting", SentencesStartNarrative = false })), "theft");

        Assert.Equal(ImportRowKind.Change, row.Kind);
        Assert.Contains("Shoplifting, taken from a yard or porch", row.CurrentValue);
        Assert.Contains("hint: \"Taken from a shop\"", row.IncomingValue);
        Assert.Contains("kind: Shoplifting", row.IncomingValue);
        Assert.Contains("the narrative starts empty", row.IncomingValue);

        await Assert.ThrowsAsync<ValidationException>(() => PreviewAsync(With(theft with { SortOrder = ReportEntryTypes.MaxSortOrder + 1 })));
        // At the limit it is taken, and a type added after it still has a place.
        var last = With(theft with { SortOrder = ReportEntryTypes.MaxSortOrder });
        var plan = await PreviewAsync(last);
        await Send(new ImportAgencyConfigurationCommand(last, [ConfigurationSections.EntryTypes], plan.BaseFingerprint));
        Assert.Equal(ReportEntryTypes.MaxSortOrder, (await AddTypeAsync("After the last", EntryPatterns.Information)).SortOrder);
    }

    [Fact]
    public async Task An_agency_is_given_no_type_by_an_import_that_may_not_change_its_types_or_leaves_them_out()
    {
        var file = await Send(new ExportAgencyConfigurationQuery());
        ActAs(UserB, AgencyB);

        // Without admin.picklists the section is skipped, and nothing is written for it.
        ActWith(new HashSet<string> { Permissions.AdminConfig });
        Assert.Equal(ImportRowKind.Skipped, RowOf(await PreviewAsync(file), ConfigurationSections.EntryTypes).Kind);
        ActWith(null);
        ActAs(UserB, AgencyB);
        await Send(new PreviewAgencyConfigurationImportQuery(file, Sections: [ConfigurationSections.Picklists]));

        await using var db = CreateDb();
        Assert.False(await db.ReportEntryTypes.IgnoreQueryFilters().AnyAsync(t => t.AgencyId == AgencyB));
    }

    [Fact]
    public async Task A_type_changed_since_the_plan_was_read_is_not_overwritten()
    {
        var file = await Send(new ExportAgencyConfigurationQuery());
        var renamed = file with { EntryTypes = [file.EntryTypes!.Single(t => t.Key == "theft") with { Name = "Larceny" }] };
        var plan = await PreviewAsync(renamed);

        await Send(Change(await TypeAsync("theft"), "Stealing"));

        var stale = await Assert.ThrowsAsync<DomainException>(() =>
            Send(new ImportAgencyConfigurationCommand(renamed, [ConfigurationSections.EntryTypes], plan.BaseFingerprint)));
        Assert.Equal(ImportAgencyConfigurationCommand.ConfigurationChangedCode, stale.Code);
        Assert.Equal("Stealing", (await TypeAsync("theft")).Name);
    }

    private static string FindAbove(string relative)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, relative);
            if (File.Exists(candidate)) return candidate;
        }
        throw new FileNotFoundException($"{relative} not found above the test output directory.");
    }
}
