using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Admin.Commands.RebuildReadModels;
using Modules.Records.Application.Common.Locks;
using Modules.Records.Application.Common.Locks.CanTakeOverRecordLock;
using Modules.Records.Application.PropertyItems.Commands.CreatePropertyItem;
using Modules.Records.Application.PropertyItems.Commands.PropertyItemLocks;
using Modules.Records.Application.PropertyItems.Commands.RestorePropertyItem;
using Modules.Records.Application.PropertyItems.Commands.SoftDeletePropertyItem;
using Modules.Records.Application.PropertyItems.Commands.UpdatePropertyItemDetails;
using Modules.Records.Application.PropertyItems.Queries.FindPropertyMatches;
using Modules.Records.Application.PropertyItems.Queries.GetPropertyCrossReferences;
using Modules.Records.Application.PropertyItems.Queries.GetPropertyItemById;
using Modules.Records.Application.PropertyItems.Queries.GetPropertyItemsPage;
using Modules.Records.Application.PropertyItems.Queries.SearchPropertyBySerial;
using Modules.Records.Application.PropertyItems;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Matching;

namespace Infrastructure.IntegrationTests.MasterIndices;

/// <summary>
/// The property index (roadmap 1.10) through the real pipeline: matching and cross-reference across
/// the agencies of one jurisdiction, the duplicate setting's modes, the agency rule for items that
/// cannot be told apart, what another agency sees, locks, delete and restore, and the rebuild.
/// </summary>
public sealed class PropertyIndexFlowTests : MasterIndexHarness
{
    private static PropertyItemDetailsInput Laptop(string serial = "C02XK1234", string make = "Apple") => new()
    {
        PropertyDescriptionCode = "07",
        IsIdentifiable = true,
        Make = make,
        Model = "MacBook Pro",
        SerialNumberState = PropertySerialStates.Known,
        SerialNumber = serial,
        Description = "Sticker of a cactus on the lid"
    };

    private static PropertyItemDetailsInput Cash() => new()
    {
        PropertyDescriptionCode = "20",
        IsIdentifiable = false,
        SerialNumberState = PropertySerialStates.None,
        Description = "Twenties in a bank envelope"
    };

    private async Task SetDuplicateModeAsync(Guid agencyId, string mode)
    {
        await using var db = CreateDb();
        db.AgencyConfigurations.Add(new AgencyConfiguration(JurisdictionId, agencyId, ConfigurationKeys.PropertyDuplicateMatch, mode));
        await db.SaveChangesAsync();
    }

    private async Task AddPicklistCodeAsync(Guid agencyId, string type, string code, string label)
    {
        await using var db = CreateDb();
        db.PicklistItems.Add(new PicklistItem(JurisdictionId, agencyId, type, code, label, 1));
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task SecondEntryOfTheSameSerial_ByAnotherAgency_IsStoppedUntilReviewed_ThenAudited()
    {
        ActAs(UserA, AgencyA);
        var first = await Send(new CreatePropertyItemCommand(Laptop()));
        Assert.Empty(first.CrossReferences);

        ActAs(UserB, AgencyB);
        var stopped = await Assert.ThrowsAsync<PossibleDuplicatePropertyException>(
            () => Send(new CreatePropertyItemCommand(Laptop("c02-xk-1234"))));
        var match = Assert.Single(stopped.Matches);
        Assert.Equal(first.Id, match.PropertyItemId);
        Assert.Equal(MatchStrength.VeryStrong, match.Strength);
        Assert.DoesNotContain("C02XK1234", stopped.Message);

        var created = await Send(new CreatePropertyItemCommand(Laptop("c02-xk-1234"), [first.Id]));
        Assert.Equal(first.Id, Assert.Single(created.CrossReferences).PropertyItemId);

        await using var db = CreateDb();
        var audit = await db.AuditLogReadModels.SingleAsync(a => a.EventType == PropertyDuplicateOverrideAudit.EventType);
        Assert.Equal(created.Id, audit.AggregateId);
        Assert.Contains("SERIAL_AND_MAKE", audit.Payload);
        Assert.DoesNotContain("C02XK1234", audit.Payload);
        Assert.DoesNotContain("c02-xk-1234", audit.Payload, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task RequireReason_AsksForAReasonAfterTheReview()
    {
        ActAs(UserA, AgencyA);
        await SetDuplicateModeAsync(AgencyA, PropertyDuplicateMatchModes.RequireReason);
        var first = await Send(new CreatePropertyItemCommand(Laptop()));

        var noReason = await Assert.ThrowsAsync<PossibleDuplicatePropertyException>(
            () => Send(new CreatePropertyItemCommand(Laptop(), [first.Id])));
        Assert.True(noReason.ReasonMissing);
        Assert.True(noReason.ReasonRequired);

        await Send(new CreatePropertyItemCommand(Laptop(), [first.Id], "Owner has two of the same laptop"));
    }

    [Fact]
    public async Task Advise_CreatesAndReturnsTheCandidates()
    {
        ActAs(UserA, AgencyA);
        await SetDuplicateModeAsync(AgencyA, PropertyDuplicateMatchModes.Advise);
        var first = await Send(new CreatePropertyItemCommand(Laptop()));

        var second = await Send(new CreatePropertyItemCommand(Laptop()));

        Assert.Equal(first.Id, Assert.Single(second.CrossReferences).PropertyItemId);
        // Not stopped, but still audited as created past a strong match.
        await using var db = CreateDb();
        Assert.True(await db.AuditLogReadModels.AnyAsync(
            a => a.EventType == PropertyDuplicateOverrideAudit.EventType && a.AggregateId == second.Id));
    }

    [Fact]
    public async Task ACandidateThatAppearedSinceTheReview_StopsTheCreateAgain()
    {
        ActAs(UserA, AgencyA);
        await SetDuplicateModeAsync(AgencyA, PropertyDuplicateMatchModes.Advise);
        var first = await Send(new CreatePropertyItemCommand(Laptop()));
        var second = await Send(new CreatePropertyItemCommand(Laptop()));

        ActAs(UserB, AgencyB);
        var stopped = await Assert.ThrowsAsync<PossibleDuplicatePropertyException>(
            () => Send(new CreatePropertyItemCommand(Laptop(), [first.Id])));
        Assert.Contains(stopped.Matches, m => m.PropertyItemId == second.Id);
    }

    [Fact]
    public async Task AnItemInAnotherJurisdiction_IsNeverACandidate()
    {
        await using (var db = CreateDb())
        {
            db.PropertyItems.Add(new PropertyItem(Guid.NewGuid(), Guid.NewGuid(), Laptop().ToDetails()));
            await db.SaveChangesAsync();
        }

        ActAs(UserA, AgencyA);
        var created = await Send(new CreatePropertyItemCommand(Laptop()));

        Assert.Empty(created.CrossReferences);
    }

    [Fact]
    public async Task AMisreadSerial_IsOfferedAsAModerateMatch()
    {
        ActAs(UserA, AgencyA);
        var item = await Send(new CreatePropertyItemCommand(Laptop("ABC1034")));

        var matches = await Send(new FindPropertyMatchesQuery(SerialNumber: "abc 1O34"));

        var match = Assert.Single(matches);
        Assert.Equal(item.Id, match.PropertyItemId);
        Assert.Equal(MatchStrength.Moderate, match.Strength);
    }

    [Fact]
    public async Task ItemsThatCannotBeToldApart_AreTheEnteringAgencysOnly()
    {
        ActAs(UserA, AgencyA);
        var cash = await Send(new CreatePropertyItemCommand(Cash()));
        Assert.NotNull(await Send(new GetPropertyItemByIdQuery(cash.Id)));
        Assert.Equal(1, (await Send(new GetPropertyItemsPageQuery(IdentifiableOnly: false))).TotalCount);
        Assert.Equal(0, (await Send(new GetPropertyItemsPageQuery())).TotalCount);

        ActAs(UserB, AgencyB);
        Assert.Null(await Send(new GetPropertyItemByIdQuery(cash.Id)));
        Assert.Null(await Send(new GetPropertyCrossReferencesQuery(cash.Id)));
        Assert.Equal(0, (await Send(new GetPropertyItemsPageQuery(IdentifiableOnly: false))).TotalCount);
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => Send(Versioned(new UpdatePropertyItemDetailsCommand(cash.Id, Cash() with { Description = "Changed" }))));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new AcquirePropertyItemLockCommand(cash.Id)));
    }

    [Fact]
    public async Task OnlyTheEnteringAgency_CanMakeASharedItemOneThatCannotBeToldApart()
    {
        var bag = Laptop() with { PropertyDescriptionCode = "25", SerialNumberState = PropertySerialStates.None, SerialNumber = null };
        ActAs(UserA, AgencyA);
        var item = await Send(new CreatePropertyItemCommand(bag));

        ActAs(UserB, AgencyB);
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => Send(Versioned(new UpdatePropertyItemDetailsCommand(item.Id, bag with { IsIdentifiable = false }))));

        ActAs(UserA, AgencyA);
        await Send(Versioned(new UpdatePropertyItemDetailsCommand(item.Id, bag with { IsIdentifiable = false })));
        ActAs(UserB, AgencyB);
        Assert.Null(await Send(new GetPropertyItemByIdQuery(item.Id)));
    }

    [Fact]
    public async Task AHiddenItemsHistory_StaysInItsAgencysAuditTrail()
    {
        ActAs(UserA, AgencyA);
        var cash = await Send(new CreatePropertyItemCommand(Cash()));
        await Send(new AcquirePropertyItemLockCommand(cash.Id));
        await Send(Versioned(new UpdatePropertyItemDetailsCommand(cash.Id, Cash() with { Description = "Counted: 400 dollars" })));
        await Send(new ReleasePropertyItemLockCommand(cash.Id));
        await Send(new SoftDeletePropertyItemCommand(cash.Id));
        await Send(new RestorePropertyItemCommand(cash.Id));

        await using var db = CreateDb();
        var rows = await db.AuditLogReadModels.Where(a => a.AggregateId == cash.Id).ToListAsync();
        Assert.True(rows.Count >= 6, $"expected a row per change, got {rows.Count}");
        Assert.All(rows, r => Assert.Equal(AgencyA, r.AgencyId));
    }

    [Fact]
    public async Task AnotherAgency_CannotRestoreAHiddenItem()
    {
        ActAs(UserA, AgencyA);
        var cash = await Send(new CreatePropertyItemCommand(Cash()));
        await Send(new SoftDeletePropertyItemCommand(cash.Id));

        ActAs(UserB, AgencyB);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new RestorePropertyItemCommand(cash.Id)));

        await using var db = CreateDb();
        Assert.True((await db.PropertyItems.IgnoreQueryFilters().SingleAsync(p => p.Id == cash.Id)).IsDeleted);
    }

    [Fact]
    public async Task DeletingAnItemYouHaveLocked_ReleasesTheLock()
    {
        ActAs(UserA, AgencyA);
        var item = await Send(new CreatePropertyItemCommand(Laptop()));
        await Send(new AcquirePropertyItemLockCommand(item.Id));

        await Send(new SoftDeletePropertyItemCommand(item.Id));
        await Send(new RestorePropertyItemCommand(item.Id));

        Assert.False((await Send(new GetPropertyItemByIdQuery(item.Id)))!.IsLocked);
    }

    [Fact]
    public async Task AnotherAgency_SeesTheItemButNotWhoEnteredIt()
    {
        ActAs(UserA, AgencyA);
        var item = await Send(new CreatePropertyItemCommand(Laptop()));
        var own = await Send(new GetPropertyItemByIdQuery(item.Id));
        Assert.True(own!.EnteredByYourAgency);
        Assert.Equal(UserA, own.CreatedBy);

        ActAs(UserB, AgencyB);
        var other = await Send(new GetPropertyItemByIdQuery(item.Id));
        Assert.NotNull(other);
        Assert.False(other.EnteredByYourAgency);
        Assert.Null(other.CreatedBy);
        Assert.Null(other.CreatedAtUtc);
    }

    [Fact]
    public async Task SavingANewSerial_MatchesAgain_AndOtherChangesDoNot()
    {
        ActAs(UserA, AgencyA);
        await SetDuplicateModeAsync(AgencyA, PropertyDuplicateMatchModes.Advise);
        var bike = await Send(new CreatePropertyItemCommand(Laptop("WTU123456") with { PropertyDescriptionCode = "76", Make = "Trek" }));
        var other = await Send(new CreatePropertyItemCommand(Laptop("WTU999999") with { PropertyDescriptionCode = "76", Make = "Trek" }));

        var colourOnly = await Send(Versioned(new UpdatePropertyItemDetailsCommand(other.Id,
            Laptop("WTU999999") with { PropertyDescriptionCode = "76", Make = "Trek", Color = "Red" })));
        Assert.Equal([nameof(PropertyItem.Color)], colourOnly.ChangedFields);
        Assert.Empty(colourOnly.CrossReferences);

        var newSerial = await Send(Versioned(new UpdatePropertyItemDetailsCommand(other.Id,
            Laptop("WTU123456") with { PropertyDescriptionCode = "76", Make = "Trek", Color = "Red" })));
        Assert.Equal(bike.Id, Assert.Single(newSerial.CrossReferences).PropertyItemId);
        Assert.Equal(bike.Id, Assert.Single((await Send(new GetPropertyCrossReferencesQuery(other.Id)))!).PropertyItemId);
    }

    [Fact]
    public async Task GunCodes_MustBeLoadedInTheAgencysNcicTable()
    {
        ActAs(UserA, AgencyA);
        var pistol = new PropertyItemDetailsInput
        {
            PropertyDescriptionCode = "13",
            IsIdentifiable = true,
            SerialNumberState = PropertySerialStates.Known,
            SerialNumber = "BXYZ123",
            GunMakeCode = "GLC",
            Caliber = "9"
        };

        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new CreatePropertyItemCommand(pistol)));

        await AddPicklistCodeAsync(AgencyA, PicklistTypes.GunMake, "GLC", "Glock");
        var created = await Send(new CreatePropertyItemCommand(pistol));

        var dto = await Send(new GetPropertyItemByIdQuery(created.Id));
        Assert.Equal("Glock", dto!.GunMakeLabel);
        Assert.Equal("Firearms", dto.PropertyDescriptionLabel);

        // Another agency that has not loaded the code sees the code itself.
        ActAs(UserB, AgencyB);
        Assert.Equal("GLC", (await Send(new GetPropertyItemByIdQuery(created.Id)))!.GunMakeLabel);
    }

    [Fact]
    public async Task SerialFragmentSearch_FindsIdentifiableItemsAndNeedsFourCharacters()
    {
        ActAs(UserA, AgencyA);
        await SetDuplicateModeAsync(AgencyA, PropertyDuplicateMatchModes.Advise);
        var item = await Send(new CreatePropertyItemCommand(Laptop("SN-8812-7734")));

        var page = await Send(new SearchPropertyBySerialQuery("8812"));
        Assert.Equal(item.Id, Assert.Single(page.Items).Id);

        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() => Send(new SearchPropertyBySerialQuery("881")));
    }

    [Fact]
    public async Task LockedByAnotherUser_RefusesTheSave()
    {
        ActAs(UserA, AgencyA);
        var item = await Send(new CreatePropertyItemCommand(Laptop()));
        await Send(new AcquirePropertyItemLockCommand(item.Id));
        Assert.True((await Send(new GetPropertyItemByIdQuery(item.Id)))!.IsLocked);

        ActAs(UserB, AgencyB);
        await Assert.ThrowsAsync<Modules.Records.Domain.Common.Exceptions.DomainException>(
            () => Send(Versioned(new UpdatePropertyItemDetailsCommand(item.Id, Laptop() with { Color = "Gold" }))));

        ActAs(UserA, AgencyA);
        await Send(new ReleasePropertyItemLockCommand(item.Id));
        await using var db = CreateDb();
        Assert.False((await db.PropertyItemReadModels.SingleAsync(r => r.Id == item.Id)).IsLocked);
    }

    [Fact]
    public async Task DeleteAndRestore_HideAndShowTheItem()
    {
        ActAs(UserA, AgencyA);
        var item = await Send(new CreatePropertyItemCommand(Laptop()));

        await Send(new SoftDeletePropertyItemCommand(item.Id));
        Assert.Null(await Send(new GetPropertyItemByIdQuery(item.Id)));
        Assert.Equal(0, (await Send(new GetPropertyItemsPageQuery())).TotalCount);

        await SetDuplicateModeAsync(AgencyA, PropertyDuplicateMatchModes.Advise);
        var again = await Send(new CreatePropertyItemCommand(Laptop()));

        var crossReferences = await Send(new RestorePropertyItemCommand(item.Id));
        Assert.Equal(again.Id, Assert.Single(crossReferences).PropertyItemId);
        Assert.NotNull(await Send(new GetPropertyItemByIdQuery(item.Id)));
        Assert.Equal(2, (await Send(new GetPropertyItemsPageQuery())).TotalCount);
    }

    [Fact]
    public async Task Delete_WhileAnotherUserEditsTheItem_IsRefused()
    {
        ActAs(UserA, AgencyA);
        var item = await Send(new CreatePropertyItemCommand(Laptop()));
        await Send(new AcquirePropertyItemLockCommand(item.Id));

        ActAs(UserB, AgencyB);
        await Assert.ThrowsAsync<Modules.Records.Domain.Common.Exceptions.DomainException>(
            () => Send(new SoftDeletePropertyItemCommand(item.Id)));
        Assert.NotNull(await Send(new GetPropertyItemByIdQuery(item.Id)));
    }

    [Fact]
    public async Task Rebuild_KeepsEveryAgencysItems()
    {
        ActAs(UserB, AgencyB);
        var cash = await Send(new CreatePropertyItemCommand(Cash()));
        ActAs(UserA, AgencyA);
        var laptop = await Send(new CreatePropertyItemCommand(Laptop()));
        var deleted = await Send(new CreatePropertyItemCommand(Laptop("DELETED99") with { PropertyDescriptionCode = "26" }));
        await Send(new SoftDeletePropertyItemCommand(deleted.Id));

        // Start from a lost read model, so the rebuild has to write every row itself.
        await using (var lost = CreateDb())
            await lost.PropertyItemReadModels.IgnoreQueryFilters().ExecuteDeleteAsync();

        var result = await Send(new RebuildReadModelsCommand());

        Assert.Equal(2, result.PropertyItemsRebuilt); // the deleted item has no row
        await using var db = CreateDb();
        var ids = await db.PropertyItemReadModels.IgnoreQueryFilters().Select(r => r.Id).ToListAsync();
        Assert.Contains(cash.Id, ids);
        Assert.Contains(laptop.Id, ids);
        Assert.DoesNotContain(deleted.Id, ids);
        var row = await db.PropertyItemReadModels.SingleAsync(r => r.Id == laptop.Id);
        Assert.Equal("C02XK1234", row.SerialNumber);
        Assert.Equal("APPLE", row.MakeKey);
    }

    [Fact]
    public async Task AReplayedCreateAfterDelete_DoesNotBringTheRowBack()
    {
        ActAs(UserA, AgencyA);
        var item = await Send(new CreatePropertyItemCommand(Laptop()));
        await Send(new SoftDeletePropertyItemCommand(item.Id));

        await Publish(new Modules.Records.Domain.DomainEvents.PropertyItemCreatedDomainEvent(item.Id, JurisdictionId));

        await using var db = CreateDb();
        Assert.False(await db.PropertyItemReadModels.IgnoreQueryFilters().AnyAsync(r => r.Id == item.Id));
    }

    [Fact]
    public async Task RestoringAnItemThatIsNotDeleted_ChangesNothing()
    {
        ActAs(UserA, AgencyA);
        var item = await Send(new CreatePropertyItemCommand(Laptop()));

        await Send(new RestorePropertyItemCommand(item.Id));

        await using var db = CreateDb();
        Assert.False(await db.OutboxMessages.AnyAsync(o => o.AggregateId == item.Id && o.Type.Contains("Restored")));
    }

    [Fact]
    public async Task AnotherAgencysLiveLock_IsJudgedByTheHoldersTimeout()
    {
        // Agency B times locks out after 60 seconds, agency A keeps the 10-minute default. A lock A
        // took two minutes ago is live by A's measure, so B must not simply acquire over it.
        await using (var db = CreateDb())
        {
            db.AgencyConfigurations.Add(new AgencyConfiguration(JurisdictionId, AgencyB, ConfigurationKeys.LockTimeoutSeconds, "60"));
            await db.SaveChangesAsync();
        }

        ActAs(UserA, AgencyA);
        var item = await Send(new CreatePropertyItemCommand(Laptop()));
        await Send(new AcquirePropertyItemLockCommand(item.Id));
        await using (var db = CreateDb())
        {
            await db.PropertyItems.Where(p => p.Id == item.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(p => p.LockedAtUtc, DateTime.UtcNow.AddMinutes(-2)));
        }

        ActAs(UserB, AgencyB);
        await Assert.ThrowsAsync<Modules.Records.Domain.Common.Exceptions.DomainException>(
            () => Send(new AcquirePropertyItemLockCommand(item.Id)));

        // What B reads agrees with what B may do: the item shows as locked, by A's user.
        var seen = await Send(new GetPropertyItemByIdQuery(item.Id));
        Assert.True(seen!.IsLocked);
        Assert.Equal(UserA, seen.LockedByUserId);
        Assert.True(Assert.Single((await Send(new GetPropertyItemsPageQuery())).Items).IsLocked);

        // Nor may B take it over: A's user holds it, and only A's agency can. The advice a lock refusal gives says so too.
        Assert.False(await Send(new CanTakeOverRecordLockQuery(LockableRecord.PropertyItem, item.Id)));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(
            () => Send(new TakeOverPropertyItemLockCommand(item.Id, "Officer went off shift")));

        await using (var db = CreateDb())
            Assert.Equal(UserA, (await db.PropertyItems.SingleAsync(p => p.Id == item.Id)).LockedByUserId);
    }

    [Fact]
    public async Task TakeOverAndRenew_WithinTheAgency()
    {
        var colleague = Guid.NewGuid();
        ActAs(UserA, AgencyA);
        var item = await Send(new CreatePropertyItemCommand(Laptop()));
        await Send(new AcquirePropertyItemLockCommand(item.Id));
        await Send(new RenewPropertyItemLockCommand(item.Id));

        ActAs(colleague, AgencyA);
        await Assert.ThrowsAsync<Modules.Records.Domain.Common.Exceptions.DomainException>(
            () => Send(new RenewPropertyItemLockCommand(item.Id)));
        await Send(new TakeOverPropertyItemLockCommand(item.Id, "Officer went off shift"));

        var seen = await Send(new GetPropertyItemByIdQuery(item.Id));
        Assert.Equal(colleague, seen!.LockedByUserId);
        await using var db = CreateDb();
        Assert.Equal(AgencyA, (await db.PropertyItems.SingleAsync(p => p.Id == item.Id)).LockedByAgencyId);
        var row = await db.PropertyItemReadModels.SingleAsync(r => r.Id == item.Id);
        Assert.Equal(colleague, row.LockedByUserId);
    }

    [Fact]
    public async Task TheList_FiltersAndSortsOnItsColumns()
    {
        ActAs(UserA, AgencyA);
        await SetDuplicateModeAsync(AgencyA, PropertyDuplicateMatchModes.Advise);
        var laptop = await Send(new CreatePropertyItemCommand(Laptop("SER00001", "Apple")));
        var tv = await Send(new CreatePropertyItemCommand(Laptop("SER00002", "Zenith") with
        {
            PropertyDescriptionCode = "26", Model = "Console", Description = "Wood cabinet"
        }));

        Assert.Equal(tv.Id, Assert.Single((await Send(new GetPropertyItemsPageQuery(PropertyDescriptionCode: "26"))).Items).Id);
        Assert.Equal(laptop.Id, Assert.Single((await Send(new GetPropertyItemsPageQuery(Make: "appl"))).Items).Id);
        Assert.Equal(tv.Id, Assert.Single((await Send(new GetPropertyItemsPageQuery(Model: "cons"))).Items).Id);
        Assert.Equal(tv.Id, Assert.Single((await Send(new GetPropertyItemsPageQuery(DescriptionContains: "WOOD"))).Items).Id);

        var byMake = await Send(new GetPropertyItemsPageQuery(SortField: PropertyListSortFields.Make, SortDescending: false));
        Assert.Equal([laptop.Id, tv.Id], byMake.Items.Select(i => i.Id));
        var byDescription = await Send(new GetPropertyItemsPageQuery(SortField: PropertyListSortFields.Description, SortDescending: true));
        Assert.Equal([tv.Id, laptop.Id], byDescription.Items.Select(i => i.Id));
    }

    [Fact]
    public async Task OutboxAndAudit_HoldNoSerialOrOwnerAppliedNumber()
    {
        ActAs(UserA, AgencyA);
        var item = await Send(new CreatePropertyItemCommand(Laptop() with { OwnerAppliedNumber = "TXDL55501234" }));
        await Send(Versioned(new UpdatePropertyItemDetailsCommand(item.Id, Laptop("ZZQ987654") with { OwnerAppliedNumber = "TXDL55509999" })));

        await using var db = CreateDb();
        var payloads = await db.OutboxMessages.Where(o => o.AggregateId == item.Id).Select(o => o.Content).ToListAsync();
        Assert.NotEmpty(payloads);
        Assert.All(payloads, p =>
        {
            Assert.DoesNotContain("C02XK1234", p);
            Assert.DoesNotContain("ZZQ987654", p);
            Assert.DoesNotContain("TXDL5550", p);
        });
        var audit = await db.AuditLogReadModels.Where(a => a.AggregateId == item.Id).Select(a => a.Payload).ToListAsync();
        Assert.NotEmpty(audit);
        Assert.All(audit, p =>
        {
            Assert.DoesNotContain("C02XK1234", p);
            Assert.DoesNotContain("ZZQ987654", p);
            Assert.DoesNotContain("TXDL5550", p);
        });
    }
}
