using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Evidence.Dispositions;
using Modules.Records.Application.Evidence.Holds;
using Modules.Records.Application.ModuleAccess.Commands.SetAgencyModule;
using Modules.Records.Application.ModuleAccess.Queries.GetAgencyModules;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Evidence;
using Modules.Records.Domain.Evidence;
using Modules.Records.UI.Demo;
using Shared.Infrastructure.Persistence;

namespace Modules.Records.UI.Tests.Demo;

/// <summary>
/// The demo's evidence (roadmap 1.11 PR 3c, <see cref="DemoEvidence"/>) through the real host: a fresh database gets the five
/// items 1.10 seeded taken in, each chain recorded by the seeded person whose act it is (submitted, witnessed where its class
/// needs it, accepted; one checked out to the laboratory and back, one moved), every act an honest late entry; one is given back to
/// its owner and another waits for a visitor to approve its destruction (PR 5b-2); the visitor's
/// Supervisor role holds every evidence permission the demo gives it; the module is on for visitors (its screens, PR 9); a second
/// start adds nothing; and a database seeded before evidence, whose Supervisor row was already written and whose module was off
/// (every demo database deployed before PR 9), gains the grants, the module and the evidence at its next start, since the demo
/// switches the module back on before the seeding steps; while a configuration keeps the module off, only the grants are
/// written and the evidence waits. Its own seeded host.
/// </summary>
public sealed class DemoEvidenceTests(DemoDatasetSeedTests.SeededHost host) : IClassFixture<DemoDatasetSeedTests.SeededHost>
{
    /// <summary>Each item's chain as the seeder records it, by the code of the location it ends in.</summary>
    private static readonly Dictionary<string, EvidenceCustodyKind[]> Chains = new()
    {
        ["MAIN-DRUG"] =
        [
            EvidenceCustodyKind.Submitted, EvidenceCustodyKind.WitnessConfirmed, EvidenceCustodyKind.Accepted, EvidenceCustodyKind.CheckedOut,
            EvidenceCustodyKind.CheckedIn,
        ],
        ["MAIN-BULK"] = [EvidenceCustodyKind.Submitted, EvidenceCustodyKind.Accepted, EvidenceCustodyKind.Moved],
        ["MAIN-CASH"] = [EvidenceCustodyKind.Submitted, EvidenceCustodyKind.WitnessConfirmed, EvidenceCustodyKind.Accepted],
        ["MAIN-GEN"] = [EvidenceCustodyKind.Submitted, EvidenceCustodyKind.Accepted],
        [Gone] = [EvidenceCustodyKind.Submitted, EvidenceCustodyKind.Accepted, EvidenceCustodyKind.ReleasedToOwner],
    };

    /// <summary>In no location: given back to its owner.</summary>
    private const string Gone = "";

    [Fact]
    public async Task A_fresh_database_gets_the_items_and_their_chains_and_a_database_seeded_before_gains_the_grants_the_module_and_the_items()
    {
        var agencyId = await DemoAgencyAsync();

        // A fresh database: five items, each in its storage location or given back, each chain as recorded by the people whose acts they are.
        await AssertSeededAsync(agencyId);
        Assert.DoesNotContain(host.Logs.Warnings, w => w.Contains("seeded evidence", StringComparison.Ordinal)
                                                        || w.Contains("evidence technician", StringComparison.Ordinal));
        Assert.Superset(DemoEvidence.SupervisorGains.ToHashSet(), (await SupervisorPermissionsAsync(agencyId)).ToHashSet());
        // The module is on for visitors: it has its screens (PR 9).
        Assert.True(await ModuleOnAsync(agencyId));

        // A second start adds nothing.
        var events = await InScopeAsync(db => db.EvidenceCustodyEvents.IgnoreQueryFilters().CountAsync(e => e.AgencyId == agencyId));
        await StartAgainAsync();
        Assert.Equal(events, await InScopeAsync(db => db.EvidenceCustodyEvents.IgnoreQueryFilters().CountAsync(e => e.AgencyId == agencyId)));
        Assert.Equal(5, await InScopeAsync(db => db.EvidenceItems.IgnoreQueryFilters().CountAsync(i => i.AgencyId == agencyId)));
        Assert.Equal(2, await InScopeAsync(db => db.EvidenceDispositionRequests.IgnoreQueryFilters().CountAsync(r => r.AgencyId == agencyId)));
        Assert.Equal(1, await InScopeAsync(db => db.EvidenceInventories.IgnoreQueryFilters().CountAsync(c => c.AgencyId == agencyId)));

        // A database seeded before evidence: no item, a Supervisor row DemoRelease wrote without the evidence permissions, and the
        // module switched off, as every demo database deployed before the screens has it.
        await InScopeAsync(async db =>
        {
            await db.EvidenceInventoryLines.IgnoreQueryFilters().Where(l => l.AgencyId == agencyId).ExecuteDeleteAsync();
            await db.EvidenceInventories.IgnoreQueryFilters().Where(c => c.AgencyId == agencyId).ExecuteDeleteAsync();
            await db.EvidenceHolds.IgnoreQueryFilters().Where(h => h.AgencyId == agencyId).ExecuteDeleteAsync();
            await db.EvidenceDispositionOutcomes.IgnoreQueryFilters().Where(o => o.AgencyId == agencyId).ExecuteDeleteAsync();
            await db.EvidenceDispositionDecisions.IgnoreQueryFilters().Where(d => d.AgencyId == agencyId).ExecuteDeleteAsync();
            await db.EvidenceSignOffs.IgnoreQueryFilters().Where(s => s.AgencyId == agencyId).ExecuteDeleteAsync();
            await db.EvidenceDispositionItems.IgnoreQueryFilters().Where(i => i.AgencyId == agencyId).ExecuteDeleteAsync();
            await db.Set<EvidenceDispositionTermsVersion>().IgnoreQueryFilters().Where(t => t.AgencyId == agencyId).ExecuteDeleteAsync();
            await db.EvidenceCustodyEvents.IgnoreQueryFilters().Where(e => e.AgencyId == agencyId).ExecuteDeleteAsync();
            await db.EvidenceDispositionRequests.IgnoreQueryFilters().Where(r => r.AgencyId == agencyId).ExecuteDeleteAsync();
            await db.EvidenceItems.IgnoreQueryFilters().Where(i => i.AgencyId == agencyId).ExecuteDeleteAsync();
            var withoutEvidence = string.Join(AgencyRole.Separator, (await SupervisorPermissionsAsync(agencyId))
                .Where(p => !p.StartsWith("evidence.", StringComparison.Ordinal)).Order(StringComparer.Ordinal));
            return await db.AgencyRoles.IgnoreQueryFilters()
                .Where(r => r.AgencyId == agencyId && r.RoleName == RoleNames.Supervisor)
                .ExecuteUpdateAsync(u => u.SetProperty(r => r.Permissions, withoutEvidence));
        });
        using (var scope = host.Services.CreateScope())
            scope.ServiceProvider.GetRequiredService<IAgencyRolePermissions>().Invalidate(agencyId);
        Assert.DoesNotContain(Permissions.EvidenceRead, await SupervisorPermissionsAsync(agencyId));
        var admin = await host.CreateUserAsync(RoleNames.Admin, agencyId, jurisdictionId: await JurisdictionAsync());
        var evidence = (await host.SendAsAsync(admin, new GetAgencyModulesQuery())).Single(m => m.Key == ModuleCatalog.Evidence);
        await host.SendAsAsync(admin, new SetAgencyModuleCommand(ModuleCatalog.Evidence, false, evidence.Version));
        Assert.False(await ModuleOnAsync(agencyId));

        // A start while the configuration keeps the module off (Demo:DisabledModules lists it): the grants are written and the
        // evidence waits, with a warning.
        const string offWarning = "evidence module is switched off";
        var configuration = host.Services.GetRequiredService<IConfiguration>();
        configuration[DemoModules.ConfigKey] = ModuleCatalog.Evidence;
        try
        {
            await StartAgainAsync();
        }
        finally
        {
            configuration[DemoModules.ConfigKey] = null;
        }
        Assert.False(await ModuleOnAsync(agencyId));
        Assert.Superset(DemoEvidence.SupervisorGains.ToHashSet(), (await SupervisorPermissionsAsync(agencyId)).ToHashSet());
        Assert.Equal(0, await InScopeAsync(db => db.EvidenceItems.IgnoreQueryFilters().CountAsync(i => i.AgencyId == agencyId)));
        var warned = host.Logs.Warnings.Count(w => w.Contains(offWarning, StringComparison.Ordinal));
        Assert.True(warned > 0);

        // Its next start (a deploy, not a reset): the module is switched back on before the seeding steps, so the grants are
        // written and the items taken in at once, with no warning.
        await StartAgainAsync();
        Assert.True(await ModuleOnAsync(agencyId));
        Assert.Superset(DemoEvidence.SupervisorGains.ToHashSet(), (await SupervisorPermissionsAsync(agencyId)).ToHashSet());
        await AssertSeededAsync(agencyId);
        Assert.Equal(warned, host.Logs.Warnings.Count(w => w.Contains(offWarning, StringComparison.Ordinal)));
        Assert.DoesNotContain(host.Logs.Warnings, w => w.Contains("could not add the seeded evidence", StringComparison.Ordinal)
                                                        || w.Contains("could not count the seeded evidence", StringComparison.Ordinal)
                                                        || w.Contains("could not give the seeded evidence", StringComparison.Ordinal)
                                                        || w.Contains("could not ask for the destruction", StringComparison.Ordinal));
    }

    private async Task AssertSeededAsync(Guid agencyId)
    {
        var (items, events, codes) = await InScopeAsync(async db =>
        {
            var items = await db.EvidenceItems.IgnoreQueryFilters().AsNoTracking().Where(i => i.AgencyId == agencyId).ToListAsync();
            var ids = items.Select(i => i.Id).ToList();
            var events = await db.EvidenceCustodyEvents.IgnoreQueryFilters().AsNoTracking()
                .Where(e => ids.Contains(e.EvidenceItemId)).ToListAsync();
            var codes = await db.EvidenceStorageLocations.IgnoreQueryFilters().AsNoTracking()
                .Where(l => l.AgencyId == agencyId).ToDictionaryAsync(l => l.Id, l => l.Code);
            return (items, events, codes);
        });
        string CodeOf(EvidenceItem i) => i.LocationId is { } location ? codes[location] : Gone;
        Assert.All(items, i => Assert.Equal(CodeOf(i) == Gone ? EvidenceStatus.Disposed : EvidenceStatus.InStorage, i.Status));
        Assert.Equal(Chains.Keys.Order(StringComparer.Ordinal), items.Select(CodeOf).Order(StringComparer.Ordinal));

        foreach (var item in items)
        {
            var chain = events.Where(e => e.EvidenceItemId == item.Id).OrderBy(e => e.Sequence).ToList();
            Assert.Equal(Chains[CodeOf(item)], chain.Select(e => e.Kind));
            // Each act by the person whose act it is: the detective submits, the officer witnesses, the technician does the rest.
            Assert.Contains("Whitfield", chain[0].RecordedByName, StringComparison.Ordinal);
            Assert.All(chain.Where(e => e.Kind == EvidenceCustodyKind.WitnessConfirmed), e => Assert.Contains("Feld", e.RecordedByName, StringComparison.Ordinal));
            Assert.All(chain.Where(e => e.Kind is not (EvidenceCustodyKind.Submitted or EvidenceCustodyKind.WitnessConfirmed)),
                e => Assert.Contains("Holloway", e.RecordedByName, StringComparison.Ordinal));
            // Dated when it happened, before the seeding: an honest late entry with its reason (D8), in order. But for the return, which is
            // carried out as the demo is seeded.
            Assert.All(chain.Where(e => e.Kind != EvidenceCustodyKind.ReleasedToOwner), e => Assert.Equal((true, DemoEvidence.LateEntryReason), (e.IsLateEntry, e.Reason)));
            Assert.All(chain.Where(e => e.Kind == EvidenceCustodyKind.ReleasedToOwner), e => Assert.Equal((false, null), (e.IsLateEntry, e.Reason)));
            Assert.Equal(chain.Select(e => e.OccurredAtUtc).Order(), chain.Select(e => e.OccurredAtUtc));
        }

        // The witnessed items were witnessed by the officer named at submission; the laboratory trip came back.
        var cash = items.Single(i => CodeOf(i) == "MAIN-CASH");
        Assert.Equal((180.00m, EvidenceRetentionClasses.Currency), (cash.CurrencyAmount, cash.RetentionClass));
        var drugs = items.Single(i => CodeOf(i) == "MAIN-DRUG");
        Assert.Equal(EvidenceRetentionClasses.Drugs, drugs.RetentionClass);
        Assert.NotNull(drugs.IntakeWitnessConfirmedAtUtc);
        Assert.Null(drugs.HolderPartyCode);

        // The technician's one count of the property room (PR 6): the four it holds expected, the bag alone not where the system has it.
        var (count, last) = await InScopeAsync(async db =>
        {
            var count = Assert.Single(await db.EvidenceInventories.IgnoreQueryFilters().AsNoTracking().Where(c => c.AgencyId == agencyId).ToListAsync());
            var lines = await db.EvidenceInventoryLines.IgnoreQueryFilters().AsNoTracking().Where(l => l.EvidenceInventoryId == count.Id).ToListAsync();
            return (count, lines.GroupBy(l => l.EvidenceItemId!.Value).ToDictionary(g => g.Key, g => g.MaxBy(l => l.Sequence)!));
        });
        Assert.Equal((EvidenceInventoryStatus.Completed, EvidenceInventoryKind.Inventory, 4, 1, "MAIN"),
            (count.Status, count.Kind, count.ExpectedCount, count.DiscrepancyCount, codes[count.LocationId]));
        Assert.Contains("Holloway", count.ConductorName, StringComparison.Ordinal);
        Assert.Equal((EvidenceInventoryResult.Found, EvidenceInventoryResult.Found), (last[cash.Id].Result, last[drugs.Id].Result));
        var bag = last[items.Single(i => CodeOf(i) == "MAIN-BULK").Id];
        Assert.Equal((EvidenceInventoryResult.FoundElsewhere, "MAIN-GEN"), (bag.Result, codes[bag.ScannedLocationId!.Value]));

        // The prosecutor's request to keep the bag (PR 4a), placed once by the commander.
        var hold = Assert.Single(await InScopeAsync(db => db.EvidenceHolds.IgnoreQueryFilters().AsNoTracking().Where(h => h.AgencyId == agencyId).ToListAsync()));
        Assert.Equal((bag.EvidenceItemId, EvidenceHoldReason.Prosecutor, DemoEvidence.HoldNote), (hold.EvidenceItemId, hold.Reason, hold.Note));
        Assert.Contains("Alvarado", hold.PlacedByName, StringComparison.Ordinal);

        // The end of the park arrest's prosecution (PR 4b), recorded once by the commander: nothing holds the marijuana, whose days run.
        var conclusion = Assert.Single(await InScopeAsync(db => db.EvidenceHoldReleases.IgnoreQueryFilters().AsNoTracking().Where(r => r.AgencyId == agencyId).ToListAsync()));
        Assert.Equal((EvidenceHoldReleaseKind.ProsecutionConcluded, InvolvementOwnerTypes.Arrest, DemoEvidence.ConclusionNote),
            (conclusion.Kind, conclusion.OwnerType, conclusion.Reason));
        Assert.Contains("Alvarado", conclusion.RecordedByName, StringComparison.Ordinal);
        var commander = await host.CreateUserAsync(RoleNames.Command, agencyId, jurisdictionId: await JurisdictionAsync());
        var kept = (await host.SendAsAsync(commander, new GetEvidenceHoldsQuery(drugs.Id)))!;
        Assert.Empty(kept.Holds);
        Assert.Equal(["ReportClosed:90"], kept.Retention!.Rules);
        Assert.True(kept.Retention.EligibleOn > DateOnly.FromDateTime(DateTime.UtcNow));
        Assert.NotEmpty((await host.SendAsAsync(commander, new GetEvidenceHoldsQuery(bag.EvidenceItemId!.Value)))!.Holds);

        await AssertDispositionsAsync(agencyId, items.Single(i => CodeOf(i) == Gone), items.Single(i => CodeOf(i) == "MAIN-GEN"));
    }

    /// <summary>The keys given back to the owner their report names, and the pepper spray's destruction, which a visiting supervisor may approve (PR 5b-2).</summary>
    private async Task AssertDispositionsAsync(Guid agencyId, EvidenceItem keys, EvidenceItem spray)
    {
        var supervisor = await host.CreateUserAsync(RoleNames.Supervisor, agencyId, jurisdictionId: await JurisdictionAsync());
        var requests = (await host.SendAsAsync(supervisor, new GetEvidenceDispositionsPageQuery())).Items;
        Assert.Equal(2, requests.Count);

        var returned = (await host.SendAsAsync(supervisor, new GetEvidenceDispositionQuery(requests.Single(r => r.Kind == EvidenceDispositionKind.ReturnToOwner).Id)))!;
        Assert.Equal((EvidenceDispositionStatus.Completed, "Brooks, Hannah Lee", DemoEvidence.ReturnReason), (returned.Status, returned.Terms.RecipientName, returned.Terms.Reason));
        Assert.Equal(keys.Id, Assert.Single(returned.Items).ItemId);
        var release = await InScopeAsync(db => db.EvidenceCustodyEvents.IgnoreQueryFilters().AsNoTracking()
            .SingleAsync(e => e.EvidenceItemId == keys.Id && e.Kind == EvidenceCustodyKind.ReleasedToOwner));
        Assert.Equal(("Brooks, Hannah Lee", EvidenceIdentification.DriverLicense, "StolenCheckMade"), (release.RecipientName, release.IdentificationSeen!.Value, release.Attestations));

        var asked = (await host.SendAsAsync(supervisor, new GetEvidenceDispositionQuery(requests.Single(r => r.Kind == EvidenceDispositionKind.Destroy).Id)))!;
        Assert.Equal((EvidenceDispositionStatus.Requested, DemoEvidence.DestroyReason), (asked.Status, asked.Terms.Reason));
        var item = Assert.Single(asked.Items);
        Assert.Equal((spray.Id, true, 0, 0), (item.ItemId, item.CallerMayDecide, item.Blockers.Count, item.SignOffsNeeded.Count));
    }

    private Task StartAgainAsync() =>
        DemoSeeder.SeedAsync(host.Services, host.Services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(DemoEvidenceTests)));

    private Task<IReadOnlySet<string>> SupervisorPermissionsAsync(Guid agencyId) => InScopeAsync(async db =>
        (await db.AgencyRoles.IgnoreQueryFilters().AsNoTracking().SingleAsync(r => r.AgencyId == agencyId && r.RoleName == RoleNames.Supervisor))
        .EffectivePermissions(RolePermissions.For(RoleNames.Supervisor).ToArray()));

    private Task<bool> ModuleOnAsync(Guid agencyId) => InScopeAsync(async db =>
        await db.AgencyModules.IgnoreQueryFilters().AsNoTracking()
            .Where(m => m.AgencyId == agencyId && m.ModuleKey == ModuleCatalog.Evidence)
            .Select(m => (bool?)m.IsEnabled).SingleOrDefaultAsync() ?? true);

    private async Task<Guid> DemoAgencyAsync()
    {
        using var scope = host.Services.CreateScope();
        var auth = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        var jurisdiction = await JurisdictionAsync();
        return (await auth.Agencies.IgnoreQueryFilters()
            .SingleAsync(a => a.JurisdictionId == jurisdiction && a.Code == DemoUserDefaults.AgencyCode)).Id;
    }

    private async Task<Guid> JurisdictionAsync()
    {
        using var scope = host.Services.CreateScope();
        var auth = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        return (await auth.Jurisdictions.IgnoreQueryFilters().SingleAsync(j => j.Code == DemoUserDefaults.JurisdictionCode)).Id;
    }

    private async Task<T> InScopeAsync<T>(Func<AppDbContext, Task<T>> work)
    {
        using var scope = host.Services.CreateScope();
        return await work(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }
}
