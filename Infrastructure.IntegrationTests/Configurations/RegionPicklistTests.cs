using FluentValidation;
using MediatR;
using Infrastructure.IntegrationTests.MasterIndices;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Setup;
using Modules.Records.Application.Configurations.Transfer;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Evidence.Locations;
using Modules.Records.Application.Picklists.Commands.ActivatePicklistItem;
using Modules.Records.Application.Picklists.Commands.AddMissingPicklistDefaults;
using Modules.Records.Application.Picklists.Commands.CreatePicklistItem;
using Modules.Records.Application.Picklists.Commands.DeactivatePicklistItem;
using Modules.Records.Application.Picklists.Commands.SetPicklistSetting;
using Modules.Records.Application.Picklists.Commands.UpdatePicklistItem;
using Modules.Records.Application.Picklists.Queries.GetPicklistItems;
using Modules.Records.Application.Picklists.Queries.GetPicklistItemsByIds;
using Modules.Records.Application.Picklists.Queries.GetPicklistLists;
using Modules.Records.Application.Picklists.Region;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Configurations;

/// <summary>
/// Roadmap 3.11 PR 12, D31: a region's picklist, published by copying it into each agency's own rows, through the real
/// pipeline and the real <c>AppDbContext</c>. What the copy does item by item is <c>RegionPicklistPlanTests</c>'.
/// </summary>
public sealed class RegionPicklistTests : MasterIndexHarness
{
    private const string Jails = PicklistTypes.BookingFacility;
    private const string Releases = PicklistTypes.CustodyReleaseMethod;

    protected override void ConfigureServices(IServiceCollection services)
    {
        services.AddSingleton<IAgencyNameLookup, NoAgencyNames>();
        services.AddSingleton<IUserRoleStore, TestInfrastructure.NoAccountsRoleStore>(); // an import reads it, for its roles
        services.AddSingleton<IRoleAssignments, TestInfrastructure.NoRoleAssignments>();
        // A context for each handler, as the host registers it: a publish sends a copy for each agency, and one that fails leaves the others' alone.
        var context = services.Single(d => d.ServiceType == typeof(AppDbContext));
        services.Replace(ServiceDescriptor.Transient(typeof(AppDbContext), context.ImplementationType!));
        services.Replace(ServiceDescriptor.Transient<IApplicationDbContext>(sp => sp.GetRequiredService<AppDbContext>()));
        services.AddTransient<IPipelineBehavior<CopyRegionPicklistCommand, bool>>(_ => new BeforeCopy(this));
    }

    /// <summary>What happens as the list is about to be copied to an agency.</summary>
    private Action<Guid> _beforeCopy = _ => { };

    private sealed class BeforeCopy(RegionPicklistTests test) : IPipelineBehavior<CopyRegionPicklistCommand, bool>
    {
        public Task<bool> Handle(CopyRegionPicklistCommand request, RequestHandlerDelegate<bool> next, CancellationToken cancellationToken)
        {
            test._beforeCopy(request.AgencyId);
            cancellationToken.ThrowIfCancellationRequested();
            return next(cancellationToken);
        }
    }

    [Fact]
    public async Task An_agencys_admin_holds_none_of_the_regions_requests()
    {
        ActAs(UserA, AgencyA);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new GetRegionPicklistsQuery()));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new GetRegionPicklistQuery(Jails)));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new PreviewRegionPicklistQuery(Jails, [On("A", "A")], false)));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new PublishRegionPicklistCommand(Jails, [On("A", "A")], false, 0)));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new WithdrawRegionPicklistCommand(Jails, 0)));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new CopyRegionPicklistCommand(Jails, AgencyB)));
    }

    [Fact]
    public async Task Publishing_copies_the_list_into_each_agencys_own_rows_and_records_keep_what_they_point_at()
    {
        var own = await CreateAsync(AgencyA, Jails, "county", "Our name for it");
        var published = await PublishAsync(Jails, false, On("County", "County jail"), On("City", "City holding"));

        Assert.Equal((1, 2, 0), (published.Edition, published.CopiedTo.Count, published.NotCopiedTo.Count));
        Assert.Equal(["City holding", "Our name for it"], await LabelsAsync(AgencyA, Jails)); // its own place, last, stays too
        Assert.Equal(["County jail", "City holding"], await LabelsAsync(AgencyB, Jails));

        // The same row, so a record that names it reads as it did.
        ActAs(UserA, AgencyA);
        Assert.Equal("Our name for it", (await Send(new GetPicklistItemsByIdsQuery([own])))[own]);

        // Publishing the same list again changes nothing and writes nothing.
        var again = await PublishAsync(Jails, false, On("County", "County jail"), On("City", "City holding"));
        Assert.Equal((1, 0, 0), (again.Edition, again.CopiedTo.Count, again.NotCopiedTo.Count));
        Assert.Single(await RegionRowsAsync());

        var page = await AgencyViewAsync(AgencyA, Jails);
        Assert.Equal((true, false), (page.Published, page.Locked));
        Assert.Equal("County jail", page.Items.Single(i => i.ItemId == own).Label);
    }

    [Fact]
    public async Task A_locked_list_refuses_an_agencys_edits_and_lifting_the_lock_gives_back_its_own()
    {
        var annex = await CreateAsync(AgencyA, Jails, "Annex", "Our annex");
        await PublishAsync(Jails, true, On("County", "County jail"));
        Assert.Equal(["County jail"], await LabelsAsync(AgencyA, Jails));

        ActAs(UserA, AgencyA);
        var county = (await Send(new GetPicklistItemsQuery(Jails))).Single().Id;
        await RefusedAsync(() => Send(new CreatePicklistItemCommand(Jails, "New", "New", 9)));
        await RefusedAsync(() => Send(new UpdatePicklistItemCommand(county, "Other", 3)));
        await RefusedAsync(() => Send(new DeactivatePicklistItemCommand(county)));
        await RefusedAsync(() => Send(new ActivatePicklistItemCommand(annex)));
        // The lock is on the items: whether a value is required, and every other list, is still the agency's.
        await Send(new SetPicklistSettingCommand(Jails, true));
        await CreateAsync(AgencyA, PicklistTypes.Court, "Muni", "Municipal court");
        Assert.True((await Send(new GetPicklistListsQuery())).Single(l => l.Type == Jails) is { FromRegion: true, RegionLocked: true });

        await PublishAsync(Jails, false, On("County", "County jail"));
        Assert.Equal(["County jail", "Our annex"], (await LabelsAsync(AgencyA, Jails)).Order(StringComparer.Ordinal));
        await CreateAsync(AgencyA, Jails, "New", "New");
    }

    [Fact]
    public async Task An_agency_with_no_list_starts_from_the_regions_and_never_gets_a_default_the_region_left_out()
    {
        // Published with no agency given it, as an agency added to the region later meets it.
        await StoreRegionListAsync(Releases, On("Bond", "Bond posted"), Off("Old", "No longer used"));
        await StoreRegionListAsync(PicklistTypes.Court, On("JP1", "Justice court 1"));
        await StoreRegionListAsync(PicklistTypes.EvidencePackaging, On("Box", "Region box"));

        // The first read.
        Assert.Equal(["Bond posted"], await LabelsAsync(AgencyA, Releases));
        await CreateAsync(AgencyA, Releases, "Local", "A local way");
        Assert.Equal(["Bond posted", "A local way"], await LabelsAsync(AgencyA, Releases));

        // Agency setup, a list with no defaults of its own included.
        AgencyDefaultsResult? setUp = null;
        await AsRegionAdminAsync(async () =>
        {
            ActWith(new HashSet<string>(StringComparer.Ordinal) { Permissions.AgencySetUp, Permissions.JurisdictionSettings });
            setUp = await Send(new ApplyAgencyDefaultsCommand(AgencyB));
        });
        Assert.Contains(PicklistTypes.Court, setUp!.PicklistsSeeded);
        Assert.Equal(["Justice court 1"], await LabelsAsync(AgencyB, PicklistTypes.Court));
        Assert.Equal(["Bond posted"], await LabelsAsync(AgencyB, Releases));
        Assert.Equal(["Region box"], await LabelsAsync(AgencyB, PicklistTypes.EvidencePackaging));

        // An existing agency's evidence defaults.
        await using (var db = CreateDb())
        {
            await EvidenceDefaults.AddMissingAsync(db, JurisdictionId, AgencyA, CancellationToken.None);
            await db.SaveChangesAsync();
        }
        Assert.Equal(["Region box"], await LabelsAsync(AgencyA, PicklistTypes.EvidencePackaging));

        // Each knows what it was given, so nothing is left to copy.
        Assert.Equal(0, (await ListsAsync()).Single(l => l.Type == Releases).AgenciesWithout);
    }

    [Fact]
    public async Task A_region_starts_a_list_from_the_defaults_of_the_states_its_agencies_are_in()
    {
        await using (var db = CreateDb())
        {
            db.AgencyConfigurations.Add(new AgencyConfiguration(JurisdictionId, AgencyB, ConfigurationKeys.AgencyState, "OK"));
            await db.SaveChangesAsync();
        }
        var texas = (Existing: AgencyA, Later: Guid.NewGuid(), State: StateProfile.FromConfigValue("TX"));
        var oklahoma = (Existing: AgencyB, Later: Guid.NewGuid(), State: StateProfile.FromConfigValue("OK"));
        await using (var db = CreateDb())
        {
            db.AgencyConfigurations.Add(new AgencyConfiguration(JurisdictionId, oklahoma.Later, ConfigurationKeys.AgencyState, "OK"));
            await db.SaveChangesAsync();
        }
        foreach (var type in PicklistDefaults.StateDependent)
        {
            await LabelsAsync(AgencyA, type);
            await LabelsAsync(AgencyB, type);
            RegionPicklistDto? start = null;
            await AsRegionAdminAsync(async () => start = await Send(new GetRegionPicklistQuery(type)));

            var codes = start!.Items.Select(i => i.Value).ToList();
            foreach (var state in new[] { "TX", "OK" })
                Assert.Superset(PicklistDefaults.For(type, StateProfile.FromConfigValue(state)).Select(d => d.Value).ToHashSet(), codes.ToHashSet());
            Assert.Equal(codes.Distinct(), codes);

            // Published as it is offered, locked or not, each agency has what its own state's start with, in its order, and
            // nothing of the other's: one that has its list, and one that first opens it later.
            foreach (var locked in new[] { false, true })
            {
                var published = await PublishAsync(type, locked, [.. start.Items.Select(i => On(i.Value, i.Label))]);
                Assert.Empty(published.NotCopiedTo);
                foreach (var (existing, later, state) in new[] { texas, oklahoma })
                {
                    var own = PicklistDefaults.For(type, state).Select(d => d.Label).ToList();
                    Assert.Equal(own, await LabelsAsync(existing, type));
                    Assert.Equal(own, await LabelsAsync(later, type));
                }
            }
        }
    }

    [Fact]
    public async Task What_the_region_may_publish_is_checked()
    {
        await PublishAsync(Jails, false, On("County", "County jail"), On("City", "City holding"));

        await InvalidAsync(new PublishRegionPicklistCommand(PicklistTypes.VehicleMake, [On("FORD", "Ford")], false, 0));
        await InvalidAsync(new PublishRegionPicklistCommand("NoSuchList", [On("A", "A")], false, 0));
        await InvalidAsync(new PublishRegionPicklistCommand(Jails, [], false, 1));
        await InvalidAsync(new PublishRegionPicklistCommand(Jails, [Off("County", "County jail")], false, 1));
        await InvalidAsync(new PublishRegionPicklistCommand(Jails, [On("County", "A"), On("COUNTY", "B")], false, 1));
        await InvalidAsync(new PublishRegionPicklistCommand(Jails, [On("County", " ")], false, 1));
        await InvalidAsync(new PublishRegionPicklistCommand(Jails, [On("County", "County jail")], null, 1));
        await InvalidAsync(new PublishRegionPicklistCommand(Jails, [On("County", "County jail")], false, null));

        // Published, an item may be switched off but not left out; and an old edition is refused.
        await AsRegionAdminAsync(async () =>
        {
            var leftOut = await Assert.ThrowsAsync<DomainException>(() => Send(new PublishRegionPicklistCommand(Jails, [On("County", "County jail")], false, 1)));
            Assert.Equal(JurisdictionPicklist.ItemLeftOutCode, leftOut.Code);
            await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => Send(new PublishRegionPicklistCommand(Jails, [On("County", "X"), On("City", "Y")], false, 0)));
            var fixedOne = await Assert.ThrowsAsync<DomainException>(() => Send(new PublishRegionPicklistCommand(
                PicklistTypes.FieldContactPersonRole, [On("Extra", "Extra"), .. PicklistDefaults.For(PicklistTypes.FieldContactPersonRole).Select(d => Off(d.Value, d.Label))], false, 0)));
            Assert.Equal("picklist.locked", fixedOne.Code);
        });
        Assert.Equal(["County jail", "City holding"], await LabelsAsync(AgencyA, Jails));
    }

    [Fact]
    public async Task An_agency_that_could_not_be_saved_holds_up_no_other_and_publishing_again_finishes_it()
    {
        await using (var db = CreateDb())
            await db.Database.ExecuteSqlRawAsync(
                $"CREATE TRIGGER NotNow BEFORE INSERT ON PicklistItems WHEN NEW.AgencyId = '{AgencyB.ToString().ToUpperInvariant()}' BEGIN SELECT RAISE(ABORT, 'not now'); END");

        var first = await PublishAsync(Jails, false, On("County", "County jail"));
        Assert.Equal("Alder Police | Birch Police", $"{string.Join(", ", first.CopiedTo)} | {string.Join(", ", first.NotCopiedTo)}");
        Assert.Equal(1, (await ListsAsync()).Single(l => l.Type == Jails).AgenciesWithout);
        await using (var db = CreateDb())
        {
            // The region's row says the list went to every agency, so this agency's own trail says that it did not get there.
            var missed = await db.AuditLogReadModels.IgnoreQueryFilters().SingleAsync(a => a.EventType == "RegionPicklistNotCopied");
            Assert.Equal(AgencyB, missed.AgencyId);
            Assert.EndsWith("and publishing it again finishes it.", missed.Message, StringComparison.Ordinal);
        }

        await using (var db = CreateDb())
            await db.Database.ExecuteSqlRawAsync("DROP TRIGGER NotNow");
        var second = await PublishAsync(Jails, false, On("County", "County jail"));
        Assert.Equal((1, "Birch Police"), (second.Edition, string.Join(", ", second.CopiedTo)));
        Assert.Equal(0, (await ListsAsync()).Single(l => l.Type == Jails).AgenciesWithout);
        Assert.Single(await RegionRowsAsync());
    }

    [Fact]
    public async Task Whatever_stops_one_agencys_copy_the_others_get_theirs_and_its_own_trail_says_so()
    {
        _beforeCopy = agency =>
        {
            if (agency == AgencyA)
                throw new TimeoutException("The database took too long.");
        };
        var result = await PublishAsync(Jails, false, On("County", "County jail"));

        Assert.Equal("Birch Police | Alder Police", $"{string.Join(", ", result.CopiedTo)} | {string.Join(", ", result.NotCopiedTo)}");
        await using var db = CreateDb();
        Assert.Equal(AgencyA, (await db.AuditLogReadModels.IgnoreQueryFilters().SingleAsync(a => a.EventType == "RegionPicklistNotCopied")).AgencyId);
    }

    [Fact]
    public async Task A_publish_whose_page_is_closed_once_it_is_saved_still_reaches_every_agency()
    {
        using var closed = new CancellationTokenSource();
        _beforeCopy = agency =>
        {
            if (agency == AgencyB)
                closed.Cancel();
        };
        await AsRegionAdminAsync(async () =>
        {
            using var scope = Provider.CreateScope();
            await scope.ServiceProvider.GetRequiredService<ISender>().Send(new PublishRegionPicklistCommand(Jails, [On("County", "County jail")], true, 0), closed.Token);
        });
        Assert.True(closed.IsCancellationRequested);
        Assert.Equal(["County jail"], await LabelsAsync(AgencyA, Jails));
        Assert.Equal(["County jail"], await LabelsAsync(AgencyB, Jails));

        // Called off before it is saved, it changes nothing.
        await AsRegionAdminAsync(async () =>
        {
            using var scope = Provider.CreateScope();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                scope.ServiceProvider.GetRequiredService<ISender>().Send(new WithdrawRegionPicklistCommand(Jails, 1), closed.Token));
        });
        Assert.True((await AgencyViewAsync(AgencyA, Jails)).Locked);
    }

    [Fact]
    public async Task An_agency_keeps_its_list_as_it_is_once_the_region_stops_publishing()
    {
        await PublishAsync(Releases, false, On("Bond", "Bond posted"));
        await WithdrawAsync(Releases);

        // Adding an item seeds a list first, which must not bring back the defaults the region left out.
        await CreateAsync(AgencyA, Releases, "Local", "A local way");
        Assert.Equal(["Bond posted", "A local way"], await LabelsAsync(AgencyA, Releases));
    }

    [Fact]
    public async Task An_agency_that_could_not_be_given_its_own_back_is_told_how_that_is_finished()
    {
        await CreateAsync(AgencyB, Jails, "Annex", "Our annex");
        await PublishAsync(Jails, true, On("County", "County jail"));
        await using (var db = CreateDb())
            await db.Database.ExecuteSqlRawAsync(
                $"CREATE TRIGGER NotNow BEFORE UPDATE ON PicklistItems WHEN NEW.AgencyId = '{AgencyB.ToString().ToUpperInvariant()}' BEGIN SELECT RAISE(ABORT, 'not now'); END");

        await WithdrawAsync(Jails);
        Assert.Equal(["County jail"], await LabelsAsync(AgencyB, Jails));
        await using (var db = CreateDb())
        {
            var missed = await db.AuditLogReadModels.IgnoreQueryFilters().SingleAsync(a => a.EventType == "RegionPicklistNotCopied");
            Assert.Equal(AgencyB, missed.AgencyId);
            Assert.EndsWith("and stopping its publication again finishes it.", missed.Message, StringComparison.Ordinal);
            await db.Database.ExecuteSqlRawAsync("DROP TRIGGER NotNow");
        }

        await WithdrawAsync(Jails);
        Assert.Equal(["County jail", "Our annex"], (await LabelsAsync(AgencyB, Jails)).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Each_publish_is_one_row_every_agency_reads_and_each_item_is_in_its_agencys_trail()
    {
        await PublishAsync(Jails, false, On("County", "County jail"), On("City", "City holding"));
        await PublishAsync(Jails, true, On("City", "City holding"), Off("County", "Central jail"));
        await WithdrawAsync(Jails);
        await PublishAsync(Jails, false, On("City", "City lockup"), Off("County", "Central jail"));
        await WithdrawAsync(Jails);
        await PublishAsync(Jails, false, On("City", "City lockup"), Off("County", "Central jail"));

        var rows = await RegionRowsAsync();
        Assert.All(rows, r => Assert.Null(r.AgencyId));
        Assert.Equal(
        [
            "Region picklist \"Booking Facility\" published to the region's agencies: 2 items added.",
            "Region picklist \"Booking Facility\" published to the region's agencies: 1 item relabelled, 1 item switched off, the order changed, locked.",
            "The region stopped publishing the Booking Facility picklist, and its lock was lifted. Each agency keeps its items.",
            "Region picklist \"Booking Facility\" published again to the region's agencies: 1 item relabelled.",
            "The region stopped publishing the Booking Facility picklist. Each agency keeps its items.",
            "Region picklist \"Booking Facility\" published again to the region's agencies.",
        ], rows.Select(r => r.Message));
        Assert.Contains("\"From\":\"County jail\",\"To\":\"Central jail\"", rows[1].Payload, StringComparison.Ordinal);
        Assert.Contains("\"From\":\"City holding\",\"To\":\"City lockup\"", rows[3].Payload, StringComparison.Ordinal);

        await using var db = CreateDb();
        foreach (var agency in new[] { AgencyA, AgencyB })
            Assert.True(await db.AuditLogReadModels.IgnoreQueryFilters().AnyAsync(r =>
                r.AgencyId == agency && r.EventType == "PicklistItemDeactivated"), "The item switched off is in the agency's own trail.");
    }

    [Fact]
    public async Task A_preview_changes_nothing_and_names_no_item_of_an_agencys_own()
    {
        await CreateAsync(AgencyA, Jails, "Annex", "Our annex");
        IReadOnlyList<RegionPicklistAgencyDto> effects = [];
        await AsRegionAdminAsync(async () => effects = await Send(new PreviewRegionPicklistQuery(Jails, [On("County", "County jail")], true)));

        var alder = effects.Single(e => e.AgencyId == AgencyA).Effect;
        Assert.Equal((false, 1), (alder.HasList, alder.OwnItemsStop));
        Assert.Equal(["County jail"], alder.Added);
        Assert.Equal(["Our annex"], await LabelsAsync(AgencyA, Jails));
        Assert.Empty(await RegionRowsAsync());
        Assert.DoesNotContain(await ListsAsync(), l => l.Published);
    }

    [Fact]
    public async Task An_import_changes_no_item_of_a_locked_list_and_a_lock_since_its_preview_asks_for_a_new_one()
    {
        await CreateAsync(AgencyA, Jails, "Annex", "Our annex");
        ActAs(UserA, AgencyA);
        var file = await Send(new ExportAgencyConfigurationQuery());
        file = file with { Picklists = [new ExportedPicklist(Jails, true, false, [new ExportedPicklistItem("File", "From the file", 0, true)])] };
        string[] sections = [ConfigurationSections.Picklists];
        var before = await Send(new PreviewAgencyConfigurationImportQuery(file, Sections: sections));

        await PublishAsync(Jails, true, On("County", "County jail"));
        ActAs(UserA, AgencyA);
        await Assert.ThrowsAsync<DomainException>(() => Send(new ImportAgencyConfigurationCommand(file, sections, before.BaseFingerprint)));

        var preview = await Send(new PreviewAgencyConfigurationImportQuery(file, Sections: sections));
        Assert.Contains(preview.Rows, r => r.Kind == ImportRowKind.Skipped && r.Reason!.StartsWith("Locked by the region", StringComparison.Ordinal));
        await Send(new ImportAgencyConfigurationCommand(file, sections, preview.BaseFingerprint));
        Assert.Equal(["County jail"], await LabelsAsync(AgencyA, Jails));
    }

    [Fact]
    public async Task The_defaults_an_agency_lacks_are_not_added_to_a_list_that_is_or_was_the_regions()
    {
        const string arrests = PicklistTypes.ArrestType;
        await using (var db = CreateDb())
        {
            db.PicklistItems.Add(new PicklistItem(JurisdictionId, AgencyA, arrests, "Custodial", "Custodial", 0));
            await db.SaveChangesAsync();
        }
        Assert.Equal(6, await MissingAsync());

        // Locked: refused, as every change to the list is.
        await PublishAsync(arrests, true, On("OnView", "On view"));
        Assert.Equal(0, await MissingAsync());
        await RefusedAsync(() => Send(new AddMissingPicklistDefaultsCommand(arrests)));

        // Published and not locked, then no longer published: the agency adds items of its own, and what the region left out stays out.
        await PublishAsync(arrests, false, On("OnView", "On view"));
        Assert.Equal(0, await MissingAsync());
        Assert.Empty((await Send(new AddMissingPicklistDefaultsCommand(arrests))).Added);
        await WithdrawAsync(arrests);
        Assert.Equal(0, await MissingAsync());
        Assert.Empty((await Send(new AddMissingPicklistDefaultsCommand(arrests))).Added);
        Assert.Equal(["Custodial", "On view"], (await LabelsAsync(AgencyA, arrests)).Order(StringComparer.Ordinal));

        async Task<int> MissingAsync()
        {
            ActAs(UserA, AgencyA);
            return (await Send(new GetPicklistListsQuery())).Single(l => l.Type == arrests).MissingDefaults.Count;
        }
    }

    [Fact]
    public async Task The_defaults_an_agency_lacks_are_the_regions_to_give_before_its_list_is_copied_too()
    {
        // The region's list is stored, and copying it to this agency failed.
        const string arrests = PicklistTypes.ArrestType;
        await using (var db = CreateDb())
        {
            db.PicklistItems.Add(new PicklistItem(JurisdictionId, AgencyA, arrests, "Custodial", "Custodial", 0));
            await db.SaveChangesAsync();
        }
        await StoreRegionListAsync(arrests, On("OnView", "On view"));

        ActAs(UserA, AgencyA);
        Assert.Empty((await Send(new GetPicklistListsQuery())).Single(l => l.Type == arrests).MissingDefaults);
        Assert.Empty((await Send(new AddMissingPicklistDefaultsCommand(arrests))).Added);
        Assert.Equal(["Custodial"], await LabelsAsync(AgencyA, arrests));
    }

    private static RegionPicklistEntry On(string value, string label) => new(value, label, true);
    private static RegionPicklistEntry Off(string value, string label) => new(value, label, false);

    private async Task<RegionPicklistPublishedDto> PublishAsync(string type, bool locked, params RegionPicklistEntry[] items)
    {
        RegionPicklistPublishedDto? result = null;
        await AsRegionAdminAsync(async () =>
            result = await Send(new PublishRegionPicklistCommand(type, items, locked, (await Send(new GetRegionPicklistQuery(type)))!.Edition)));
        return result!;
    }

    private Task WithdrawAsync(string type) => AsRegionAdminAsync(async () =>
        await Send(new WithdrawRegionPicklistCommand(type, (await Send(new GetRegionPicklistQuery(type)))!.Edition)));

    private Task InvalidAsync(PublishRegionPicklistCommand command) =>
        AsRegionAdminAsync(() => Assert.ThrowsAsync<ValidationException>(() => Send(command)));

    private static async Task RefusedAsync(Func<Task> act) =>
        Assert.Equal("picklist.region-locked", (await Assert.ThrowsAsync<DomainException>(act)).Code);

    private async Task<IReadOnlyList<RegionPicklistSummaryDto>> ListsAsync()
    {
        IReadOnlyList<RegionPicklistSummaryDto> lists = [];
        await AsRegionAdminAsync(async () => lists = await Send(new GetRegionPicklistsQuery()));
        return lists;
    }

    private async Task<AgencyRegionPicklistDto> AgencyViewAsync(Guid agency, string type)
    {
        ActAs(agency == AgencyB ? UserB : UserA, agency);
        return (await Send(new GetAgencyRegionPicklistQuery(type)))!;
    }

    private async Task<Guid> CreateAsync(Guid agency, string type, string value, string label)
    {
        ActAs(agency == AgencyB ? UserB : UserA, agency);
        return await Send(new CreatePicklistItemCommand(type, value, label, 50));
    }

    private async Task<List<string>> LabelsAsync(Guid agency, string type)
    {
        ActAs(agency == AgencyB ? UserB : UserA, agency);
        IReadOnlyList<PicklistItemDto> items = await Send(new GetPicklistItemsQuery(type));
        return [.. items.Select(i => i.Label)];
    }

    /// <summary>The region's list as published, with no agency given it: what an agency set up later meets.</summary>
    private async Task StoreRegionListAsync(string type, params RegionPicklistEntry[] items)
    {
        await using var db = CreateDb();
        var list = new JurisdictionPicklist(JurisdictionId, type);
        list.Publish(items, false, UserA, DateTime.UtcNow);
        db.JurisdictionPicklists.Add(list);
        await db.SaveChangesAsync();
    }

    private async Task<List<Modules.Records.Application.ReadModels.AuditLogReadModel>> RegionRowsAsync()
    {
        await using var db = CreateDb();
        return await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking()
            .Where(a => a.EventType == "RegionPicklistPublished").OrderBy(a => a.OccurredOnUtc).ToListAsync();
    }

    private sealed class NoAgencyNames : IAgencyNameLookup
    {
        public Task<string?> GetNameAsync(Guid agencyId, CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
    }
}
