using Authority.Records.Testing;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Modules.Records.Application.Admin.Commands.RebuildReadModels;
using Modules.Records.Application.Names.Commands.AcquireNameLock;
using Modules.Records.Application.Names.Commands.CreateName;
using Modules.Records.Application.Names.Commands.SaveNameAddress;
using Modules.Records.Application.Names.Commands.SaveNameAlias;
using Modules.Records.Application.Names.Commands.SaveNameIdentifier;
using Modules.Records.Application.Names.Commands.UpdateNameDetails;
using Modules.Records.Application.Names.Duplicates;
using Modules.Records.Application.Names.Duplicates.Commands.ScanNameDuplicates;
using Modules.Records.Application.Names.Duplicates.Queries.GetNameDuplicateCandidates;
using Modules.Records.Application.Names.Matching;
using Modules.Records.Application.Names.Organizations;
using Modules.Records.Application.Names.Organizations.SaveOrganizationDetails;
using Modules.Records.Application.Names.Queries.FindNameMatches;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Matching;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.MasterIndices;

/// <summary>
/// Organization matching (roadmap 1.13 PR 3b, D9, D10, A6): the same name, or the same company-wide number, at the same premises
/// is a strong match on create and on every edit that gives the premises or the number; a chain's other places stay moderate;
/// identifiers sent with a create are saved; a closed organization is listed after the open ones; and the one-time backfill
/// gives the organizations already in the index their new keys, then asks for a full duplicate scan.
/// </summary>
public sealed class OrganizationMatchingFlowTests : MasterIndexHarness
{
    private static CreateNameCommand Org(
        string name, Guid? premises = null, IReadOnlyList<OrganizationIdentifierInput>? identifiers = null,
        IReadOnlyList<Guid>? reviewed = null, string? reason = null, string? phone = null) =>
        new(NameTypes.Business, name, null, null, null, null, null, null, null, null, null, null, null, null,
            null, null, null, null, false, null,
            PrimaryPhone: phone, ReviewedMatchNameIds: reviewed, NotDuplicateReason: reason,
            PremisesLocationId: premises, Identifiers: identifiers);

    private async Task<Guid> IdOfAsync(long recordNumber)
    {
        await using var db = CreateDb();
        return await db.Names.Where(n => n.RecordNumber == recordNumber).Select(n => n.Id).SingleAsync();
    }

    private async Task<Guid> CreateOrgAsync(string name, Guid? premises = null, IReadOnlyList<OrganizationIdentifierInput>? identifiers = null) =>
        await IdOfAsync((await CreateNamePastDuplicateCheckAsync(Org(name, premises, identifiers))).RecordNumber);

    private Task<Guid> FeinTypeAsync() => RoleAsync(PicklistTypes.NameIdentifierType, OrganizationIdentifierTypes.Fein);

    private Task<Guid> PremisesTypeAsync() => RoleAsync(PicklistTypes.NameAddressType, NameAddressTypes.Premises);

    private async Task<int> NameCountAsync()
    {
        await using var db = CreateDb();
        return await db.Names.CountAsync();
    }

    // ---- create ----

    [Fact]
    public async Task SameStoreAtTheSamePremises_AsksToConfirm_ThenCreates_AndAudits()
    {
        var store = await CreateLocationAsync("Preston Rd", "Plano");
        var existing = await CreateOrgAsync("Walgreens #4412", store);

        var refused = await Assert.ThrowsAsync<PossibleDuplicateNameException>(() => Send(Org("WALGREEN CO.", store)));
        Assert.False(refused.IsBlocked);
        Assert.False(refused.ReasonRequired);
        var match = Assert.Single(refused.Matches);
        Assert.Equal(NameCreateMatchAction.Confirm, match.Action);
        Assert.Equal(existing, match.Candidate.NameId);
        Assert.Contains(match.Candidate.Evidence, e => e.Code == "ORG_NAME_PREMISES");
        Assert.Equal(1, await NameCountAsync());

        var created = await Send(Org("WALGREEN CO.", store, reviewed: [existing]));

        Assert.Equal(2, await NameCountAsync());
        await using var db = CreateDb();
        var audit = await db.AuditLogReadModels.SingleAsync(a => a.EventType == NameDuplicateOverrideAudit.EventType);
        Assert.Equal(await IdOfAsync(created.RecordNumber), audit.AggregateId);
        Assert.Contains("ORG_NAME_PREMISES", audit.Payload);
    }

    [Fact]
    public async Task TheAgencysStrongMatchSetting_AsksForAReason_ForAnOrganizationToo()
    {
        var store = await CreateLocationAsync("Preston Rd", "Plano");
        await CreateOrgAsync("Walgreens", store);
        await using (var db = CreateDb())
        {
            db.AgencyConfigurations.Add(new AgencyConfiguration(
                JurisdictionId, AgencyA, ConfigurationKeys.NameDuplicateStrongMatch, NameDuplicateStrongMatchModes.RequireReason));
            await db.SaveChangesAsync();
        }

        var refused = await Assert.ThrowsAsync<PossibleDuplicateNameException>(() => Send(Org("Walgreens", store)));

        Assert.True(refused.ReasonRequired);
        Assert.False(refused.IsBlocked);
    }

    [Fact]
    public async Task AChainsOtherPlace_IsCreatedWithoutAsking_AndListedAsModerate()
    {
        var storeA = await CreateLocationAsync("Preston Rd", "Plano");
        var storeB = await CreateLocationAsync("Coit Rd", "Plano");
        var existing = await CreateOrgAsync("Walgreens", storeA);

        await Send(Org("Walgreens", storeB));

        var matches = await Send(new FindNameMatchesQuery(NameTypes.Business, "Walgreen Co.", LocationId: storeB));
        var other = Assert.Single(matches, m => m.NameId == existing);
        Assert.Equal(["BUSINESS_NAME"], other.Evidence.Select(e => e.Code));
        Assert.Equal(2, await NameCountAsync());
    }

    [Fact]
    public async Task IdentifiersSentWithTheCreate_AreSaved_AndTheSameEmployerNumberAtThePremisesIsStrong()
    {
        var fein = await FeinTypeAsync();
        var store = await CreateLocationAsync("Preston Rd", "Plano");
        var elsewhere = await CreateLocationAsync("Coit Rd", "Plano");
        var existing = await IdOfAsync((await Send(Org("Walgreens", store, [new(fein, "36-1924025", "IRS")]))).RecordNumber);

        await using (var db = CreateDb())
        {
            var saved = Assert.Single(await db.Names.AsNoTracking().Where(n => n.Id == existing).SelectMany(n => n.Identifiers).ToListAsync());
            Assert.Equal((fein, "36-1924025", "IRS"), (saved.IdentifierTypeId, saved.Value, saved.IssuingAuthority));
        }

        // Another name at the same premises with the same number: strong, though the names differ.
        var refused = await Assert.ThrowsAsync<PossibleDuplicateNameException>(() =>
            Send(Org("Duane Reade", store, [new(fein, "361924025", null)])));
        Assert.Contains(Assert.Single(refused.Matches).Candidate.Evidence, e => e.Code == "ORG_ID_PREMISES");
        IdentifierLeakAssert.NotInText(refused.Message, "361924025");

        // At another place it is a chain's number: listed, not asked about.
        await Send(Org("Duane Reade", elsewhere, [new(fein, "361924025", null)]));
        Assert.Equal(2, await NameCountAsync());
    }

    [Fact]
    public async Task Identifiers_AreRefusedOnAPerson_AndNeverTheSocialSecurityType()
    {
        var fein = await FeinTypeAsync();
        var ssnType = await RoleAsync(PicklistTypes.NameIdentifierType, "SOC");

        var person = new CreateNameCommand(NameTypes.Person, "Reyes", "Anthony", null, null, null, null, null, null, null, null, null, null, null,
            null, null, null, null, false, null, Identifiers: [new(fein, "12-3456789")]);
        var onPerson = await Assert.ThrowsAsync<ValidationException>(() => Send(person));
        Assert.Contains(onPerson.Errors, e => e.PropertyName == nameof(CreateNameCommand.Identifiers));

        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(Org("Reyes Plumbing", identifiers: [new(ssnType, "TAX-77")])));
        var ssnShaped = await Assert.ThrowsAsync<ValidationException>(() => Send(Org("Reyes Plumbing", identifiers: [new(fein, "123-45-6789")])));
        Assert.Contains(ssnShaped.Errors, e => e.PropertyName.StartsWith(nameof(CreateNameCommand.Identifiers) + "[0]"));
        Assert.Equal(0, await NameCountAsync());

        var search = await Assert.ThrowsAsync<ValidationException>(() =>
            Send(new FindNameMatchesQuery(NameTypes.Person, "Reyes", Identifiers: [new(fein, "12-3456789")])));
        Assert.Contains(search.Errors, e => e.PropertyName == nameof(FindNameMatchesQuery.Identifiers));
    }

    [Fact]
    public async Task AClosedOrganization_IsListedAfterTheOpenOnes_WithItsClosedDate()
    {
        var store = await CreateLocationAsync("Preston Rd", "Plano");
        var closed = await CreateOrgAsync("Downtown Plano Video", store);
        var open = await CreateOrgAsync("Downtown Plano Video");
        await Send(new AcquireNameLockCommand(closed));
        await Send(Versioned(new SaveOrganizationDetailsCommand(closed, null, new DateOnly(2025, 8, 31), null)));

        // The closed one scores higher (same premises) but comes second.
        var matches = await Send(new FindNameMatchesQuery(NameTypes.Business, "Downtown Plano Video", LocationId: store));

        Assert.Equal([open, closed], matches.Select(m => m.NameId));
        Assert.Equal(new DateOnly(2025, 8, 31), matches[1].ClosedOn);
        Assert.Null(matches[0].ClosedOn);
    }

    // ---- edits ----

    [Fact]
    public async Task APremisesRowAddedLater_MeetsTheSameCheck_AndTheOverrideIsAudited()
    {
        var premisesType = await PremisesTypeAsync();
        var store = await CreateLocationAsync("Preston Rd", "Plano");
        var existing = await CreateOrgAsync("Walgreens", store);
        var edited = await CreateOrgAsync("Walgreen Co.");

        var refused = await Assert.ThrowsAsync<PossibleDuplicateNameException>(() =>
            Send(new SaveNameAddressCommand(edited, null, store, premisesType, null, null)));
        Assert.True(refused.IsEdit);
        Assert.Equal(existing, Assert.Single(refused.Matches).Candidate.NameId);
        await using (var db = CreateDb())
            Assert.Empty(await db.Names.AsNoTracking().Where(n => n.Id == edited).SelectMany(n => n.Addresses).ToListAsync());

        // An address of another type, or a premises row that has ended, is not where it operates now.
        await Send(new SaveNameAddressCommand(edited, null, store, null, null, null));
        await Send(new SaveNameAddressCommand(edited, null, store, premisesType, new DateTime(2019, 1, 1), new DateTime(2020, 1, 1)));

        await Send(new SaveNameAddressCommand(edited, null, store, premisesType, null, null, ReviewedMatchNameIds: [existing]));

        await using var check = CreateDb();
        Assert.Equal(3, await check.Names.AsNoTracking().Where(n => n.Id == edited).SelectMany(n => n.Addresses).CountAsync());
        var audit = await check.AuditLogReadModels.SingleAsync(a => a.EventType == NameDuplicateEditOverrideAudit.EventType);
        Assert.Equal(edited, audit.AggregateId);
        Assert.Contains("ORG_NAME_PREMISES", audit.Payload);

        // The rows are keyed as they are saved (the ended one with its end date), so the next search finds the premises.
        var premisesKeys = await check.NameMatchKeyReadModels
            .Where(k => k.NameId == edited && k.KeySource == NameMatchKeyReadModel.PremisesKeySource)
            .Select(k => new { k.PremisesLocationId, k.PremisesToDate })
            .ToListAsync();
        Assert.Equal(2, premisesKeys.Count);
        Assert.All(premisesKeys, k => Assert.Equal(store, k.PremisesLocationId));
        Assert.Contains(premisesKeys, k => k.PremisesToDate == new DateOnly(2020, 1, 1));
        var found = await Send(new FindNameMatchesQuery(NameTypes.Business, "Walgreens #12"));
        Assert.Contains(found, m => m.NameId == edited && m.Evidence.Any(e => e.Code == "BUSINESS_NAME"));
        Assert.Equal(MatchStrength.Strong, Assert.Single(await Send(new FindNameMatchesQuery(
            NameTypes.Business, "Walgreen", LocationId: store, ExcludeNameId: existing))).Strength);
    }

    [Fact]
    public async Task AnOrganizationWhosePremisesRowHasEnded_IsNoLongerStrongThere()
    {
        var premisesType = await PremisesTypeAsync();
        var store = await CreateLocationAsync("Preston Rd", "Plano");
        var moved = await CreateOrgAsync("Walgreen Co.");
        await Send(new SaveNameAddressCommand(moved, null, store, premisesType, new DateTime(2019, 1, 1), new DateTime(2020, 1, 1)));

        // Its only tie to the place ended, so the same name there now is a moderate match, listed but not asked about.
        var found = Assert.Single(await Send(new FindNameMatchesQuery(NameTypes.Business, "Walgreens", LocationId: store)));
        Assert.Equal(moved, found.NameId);
        Assert.Equal(MatchStrength.Moderate, found.Strength);
        Assert.DoesNotContain(found.Evidence, e => e.Code == "ORG_NAME_PREMISES");

        var created = await Send(Org("Walgreens", store));
        Assert.True(created.RecordNumber > 0);
    }

    [Fact]
    public async Task MovingThePrimaryLocationToTheSamePremises_IsChecked()
    {
        var storeA = await CreateLocationAsync("Preston Rd", "Plano");
        var storeB = await CreateLocationAsync("Coit Rd", "Plano");
        var existing = await CreateOrgAsync("Walgreens", storeA);
        var edited = await CreateOrgAsync("Walgreens", storeB);

        UpdateNameDetailsCommand Move(IReadOnlyList<Guid>? reviewed = null) => new(
            edited, NameTypes.Business, "Walgreens", null, null, null, null, null, null, null, null, null, null, null, null,
            null, null, null, null, false, null, PrimaryLocationId: storeA, ReviewedMatchNameIds: reviewed);
        await Send(new AcquireNameLockCommand(edited));

        var refused = await Assert.ThrowsAsync<PossibleDuplicateNameException>(() => Send(Versioned(Move())));
        Assert.Equal(existing, Assert.Single(refused.Matches).Candidate.NameId);

        await Send(Versioned(Move([existing])));
        await using var db = CreateDb();
        Assert.Equal(storeA, await db.Names.Where(n => n.Id == edited).Select(n => n.PrimaryLocationId).SingleAsync());
    }

    [Fact]
    public async Task MovingThePrimaryLocationAway_LeavesTheOldOneBehind_SoARenameInTheSameSaveIsNotMatchedThere()
    {
        var storeA = await CreateLocationAsync("Preston Rd", "Plano");
        var storeB = await CreateLocationAsync("Coit Rd", "Plano");
        await CreateOrgAsync("Acme Hardware", storeA);
        var edited = await CreateOrgAsync("Zenith Tools", storeA);

        // Renamed to the other store's name and moved away from it in one save: at storeB only, a chain's other place.
        await Send(new AcquireNameLockCommand(edited));
        await Send(Versioned(new UpdateNameDetailsCommand(
            edited, NameTypes.Business, "Acme Hardware", null, null, null, null, null, null, null, null, null, null, null, null,
            null, null, null, null, false, null, PrimaryLocationId: storeB)));

        await using var db = CreateDb();
        var saved = await db.Names.Where(n => n.Id == edited).Select(n => new { n.LastOrBusinessName, n.PrimaryLocationId }).SingleAsync();
        Assert.Equal(("Acme Hardware", (Guid?)storeB), (saved.LastOrBusinessName, saved.PrimaryLocationId));
    }

    [Fact]
    public async Task Rebuild_WritesAnOrganizationsKeysAsItsSavesDid()
    {
        var fein = await FeinTypeAsync();
        var premisesType = await PremisesTypeAsync();
        var storeA = await CreateLocationAsync("Preston Rd", "Plano");
        var storeB = await CreateLocationAsync("Coit Rd", "Plano");
        var id = await CreateOrgAsync("Zenith Tools & Supply", storeA, [new(fein, "74-1592638", "IRS")]);
        await Send(new SaveNameAddressCommand(id, null, storeB, premisesType, new DateTime(2019, 1, 1), new DateTime(2020, 1, 1)));
        await Send(new SaveNameAliasCommand(id, null, null, "Zenith Supply Co.", null, null));
        var before = await KeySignaturesAsync(id);

        await Send(new RebuildReadModelsCommand());

        Assert.Equal(before, await KeySignaturesAsync(id));
        Assert.Contains(before, k => k.StartsWith(NameMatchKeyReadModel.PrimaryKeySource + "|ZENITHTOOLANDSUPPLY|", StringComparison.Ordinal));
        Assert.Contains(before, k => k.StartsWith(NameMatchKeyReadModel.AliasKeySource + "|ZENITHSUPPLY|", StringComparison.Ordinal));
        Assert.Contains(before, k => k.StartsWith(NameMatchKeyReadModel.OrganizationIdentifierKeySource + "|", StringComparison.Ordinal)
                                      && k.Contains($"|{OrganizationIdentifierTypes.Fein}:741592638|", StringComparison.Ordinal));
        Assert.Contains(before, k => k.StartsWith(NameMatchKeyReadModel.PremisesKeySource + "|", StringComparison.Ordinal)
                                      && k.EndsWith($"|{storeB}|2020-01-01", StringComparison.Ordinal));
        Assert.Contains(before, k => k.StartsWith(NameMatchKeyReadModel.PremisesKeySource + "|", StringComparison.Ordinal)
                                      && k.EndsWith($"|{storeA}|", StringComparison.Ordinal));
    }

    /// <summary>A name's keys as text, all but their row and source ids (a rebuild writes new ones), sorted.</summary>
    private async Task<List<string>> KeySignaturesAsync(Guid nameId)
    {
        await using var db = CreateDb();
        var keys = await db.NameMatchKeyReadModels.AsNoTracking().Where(k => k.NameId == nameId).ToListAsync();
        return keys
            .Select(k => string.Join('|', k.KeySource, k.LastNameKey, k.OrganizationIdentifierKey, k.OrganizationIdentifierIssuerKey,
                k.PremisesLocationId, k.PremisesToDate?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)))
            .Order(StringComparer.Ordinal)
            .ToList();
    }

    [Fact]
    public async Task AnEmployerNumberAddedLater_AtTheSamePremises_IsChecked()
    {
        var fein = await FeinTypeAsync();
        var store = await CreateLocationAsync("Preston Rd", "Plano");
        var existing = await CreateOrgAsync("Walgreens", store, [new(fein, "36-1924025", "IRS")]);
        var edited = await CreateOrgAsync("Duane Reade", store);

        var refused = await Assert.ThrowsAsync<PossibleDuplicateNameException>(() =>
            Send(new SaveNameIdentifierCommand(edited, null, fein, "361924025", null)));

        Assert.Equal(existing, Assert.Single(refused.Matches).Candidate.NameId);
        Assert.Contains(refused.Matches[0].Candidate.Evidence, e => e.Code == "ORG_ID_PREMISES");
        await Send(new SaveNameIdentifierCommand(edited, null, fein, "361924025", null, ReviewedMatchNameIds: [existing]));
    }

    // ---- the one-time backfill (D10, A6) ----

    [Fact]
    public async Task Backfill_GivesExistingOrganizationsTheirNewKeys_Once_ThenAsksForAFullScan()
    {
        var fein = await FeinTypeAsync();
        var store = await CreateLocationAsync("Preston Rd", "Plano");
        var first = await CreateOrgAsync("Walgreens #4412", store, [new(fein, "36-1924025", "IRS")]);
        var second = await CreateOrgAsync("WALGREEN CO.", store);
        await CreateNameAsync("Carter", "Marcus"); // a person is never touched

        // An index from before this change: names keyed only by the forms names had before (WALGREENS, not WALGREEN), no
        // identifier or premises rows, and the last scan saw every name.
        await using (var db = CreateDb())
        {
            await db.NameMatchKeyReadModels
                .Where(k => k.KeySource == NameMatchKeyReadModel.OrganizationIdentifierKeySource || k.KeySource == NameMatchKeyReadModel.PremisesKeySource)
                .ExecuteDeleteAsync();
            await db.NameMatchKeyReadModels.Where(k => k.NameId == first && k.LastNameKey == "WALGREEN").ExecuteDeleteAsync();
            Assert.Equal(["WALGREENS"], await db.NameMatchKeyReadModels.Where(k => k.NameId == first).Select(k => k.LastNameKey).ToListAsync());
            db.NameDuplicateScanStates.Add(NameDuplicateScanState.For(JurisdictionId));
            await db.SaveChangesAsync();
        }

        await Send(new ScanNameDuplicatesCommand(FullScan: true));
        await using (var db = CreateDb())
            Assert.NotNull(await db.NameDuplicateScanStates.Select(s => s.LastScanStartedAtUtc).SingleAsync());

        // Before the backfill the store is still found, and strongly: its premises are the read model's own location.
        async Task<IReadOnlyList<Modules.Records.Application.DTOs.NameMatchCandidateDto>> FindAtStoreAsync() =>
            await Send(new FindNameMatchesQuery(NameTypes.Business, "Walgreen Co.", LocationId: store));
        Assert.Equal(MatchStrength.Strong, Assert.Single(await FindAtStoreAsync(), m => m.NameId == first).Strength);

        await OrganizationMatchKeyBackfillRunner.RunAsync(Provider, NullLogger.Instance, batchSize: 1);

        Assert.Equal(MatchStrength.Strong, Assert.Single(await FindAtStoreAsync(), m => m.NameId == first).Strength);
        await using (var db = CreateDb())
        {
            var sources = await db.NameMatchKeyReadModels.Where(k => k.NameId == first).Select(k => k.KeySource).ToListAsync();
            Assert.Contains(NameMatchKeyReadModel.OrganizationIdentifierKeySource, sources);
            Assert.Contains(NameMatchKeyReadModel.PremisesKeySource, sources);
            Assert.Contains(await db.NameMatchKeyReadModels.Where(k => k.NameId == first).Select(k => k.LastNameKey).ToListAsync(), k => k == "WALGREEN");
            Assert.True(await db.Set<CompletedDataStep>().AnyAsync(s => s.Key == OrganizationMatchKeyBackfillRunner.StepKey));
            Assert.Null(await db.NameDuplicateScanStates.Select(s => s.LastScanStartedAtUtc).SingleAsync()); // a full scan is due
        }

        // A second batch over the same names writes nothing.
        await using (var db = CreateDb())
            Assert.Equal(0, (await OrganizationMatchKeyBackfill.RunBatchAsync(db, JurisdictionId, long.MinValue, 50, CancellationToken.None)).Written);

        // The next scan queues the two records of the one store.
        await Send(new ScanNameDuplicatesCommand());
        var queue = await Send(new GetNameDuplicateCandidatesQuery(NameDuplicateStatuses.Open));
        var pair = Assert.Single(queue.Items);
        Assert.Equal(NameDuplicateCandidate.Order(first, second), (pair.First.NameId, pair.Second.NameId));
        Assert.Contains(pair.Evidence, e => e.Code == "ORG_NAME_PREMISES");
    }

    [Fact]
    public async Task Backfill_OnAnIndexAlreadyKeyed_WritesNothing_ButStillAsksForTheOneFullScan()
    {
        await CreateOrgAsync("Walgreens", await CreateLocationAsync("Preston Rd", "Plano"));
        await using (var db = CreateDb())
        {
            db.NameDuplicateScanStates.Add(NameDuplicateScanState.For(JurisdictionId));
            await db.SaveChangesAsync();
        }
        await Send(new ScanNameDuplicatesCommand(FullScan: true));

        await using (var db = CreateDb())
            Assert.Equal(0, (await OrganizationMatchKeyBackfill.RunBatchAsync(db, JurisdictionId, long.MinValue, 50, CancellationToken.None)).Written);

        // A run stopped after writing keys leaves the next one nothing to write, so the scan is asked for at the end either way.
        await OrganizationMatchKeyBackfillRunner.RunAsync(Provider, NullLogger.Instance);

        await using (var check = CreateDb())
        {
            Assert.Null(await check.NameDuplicateScanStates.Select(s => s.LastScanStartedAtUtc).SingleAsync());
            Assert.True(await check.Set<CompletedDataStep>().AnyAsync(s => s.Key == OrganizationMatchKeyBackfillRunner.StepKey));
        }

        // Once done, it never runs again.
        await Send(new ScanNameDuplicatesCommand(FullScan: true));
        await OrganizationMatchKeyBackfillRunner.RunAsync(Provider, NullLogger.Instance);
        await using var after = CreateDb();
        Assert.NotNull(await after.NameDuplicateScanStates.Select(s => s.LastScanStartedAtUtc).SingleAsync());
    }
}
