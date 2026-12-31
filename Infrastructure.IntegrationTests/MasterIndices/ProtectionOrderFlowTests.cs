using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Admin.Queries.GetAuditLogs;
using Modules.Records.Application.Names.Commands.UpdateNameDetails;
using Modules.Records.Application.Names.Merging.Commands.MergeNames;
using Modules.Records.Application.Names.Merging.Queries.GetNameMergePreview;
using Modules.Records.Application.ProtectionOrders;
using Modules.Records.Application.ProtectionOrders.Commands;
using Modules.Records.Application.ProtectionOrders.Queries;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.ProtectionOrders;
using Modules.Records.Domain.Tests.ProtectionOrders;
using Xunit;

namespace Infrastructure.IntegrationTests.MasterIndices;

/// <summary>
/// Protection orders through the real pipeline on SQLite (roadmap 1.18, PR 2): entry, the confidential details, who
/// sees what, the state gate, the status filters against the domain rule, name merges, and what reaches the outbox
/// and the audit trail.
/// </summary>
public sealed class ProtectionOrderFlowTests : MasterIndexHarness
{
    private static readonly IReadOnlySet<string> RecordsClerk = RolePermissions.For(RoleNames.Records);
    private static readonly IReadOnlySet<string> Officer = RolePermissions.For(RoleNames.Officer);
    private static readonly IReadOnlySet<string> Supervisor = RolePermissions.For(RoleNames.Supervisor);

    private const string HiddenStreet = "9 Hidden Way";
    private const string HiddenPhone = "555-0142";
    private const string PlaceDescription = "Blue door behind the church";

    private static DateOnly AgencyToday() =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, AgencyTimeZone.FromConfigValue(null)));

    /// <summary>The name section for a name that is there (null only for a name not in the jurisdiction or deleted).</summary>
    private async Task<IReadOnlyList<ProtectionOrderOnNameDto>> OnNameAsync(Guid nameId) =>
        await Send(new GetProtectionOrdersForNameQuery(nameId)) ?? throw new InvalidOperationException("Name record not found.");

    private async Task<long> NameNumberAsync(Guid nameId)
    {
        await using var db = CreateDb();
        return await db.Names.Where(n => n.Id == nameId).Select(n => n.RecordNumber).SingleAsync();
    }

    private async Task<ProtectionOrderDetails> DetailsAsync(Guid restrained, Guid victim, string typeValue = TexasProtectionOrderTypes.EmergencyProtection)
    {
        var options = await Send(new GetProtectionOrderOptionsQuery());
        var today = AgencyToday();
        return new ProtectionOrderDetails
        {
            TypeId = options.Types.Single(t => t.Value == typeValue).Id,
            IssuingCourtName = "Magistrate, Precinct 2",
            CourtCaseNumber = "MAG-2026-0099",
            IssuedOn = today.AddDays(-1),
            ReceivedOn = today,
            ReceivedFrom = ProtectionOrderSource.Magistrate,
            Parties =
            [
                new(null, ProtectionOrderPartyRole.Restrained, restrained),
                new(null, ProtectionOrderPartyRole.Protected, victim, "Jane Q. Doe",
                    options.Relationships.Single(r => r.Value == "Spouse").Id),
            ],
            Conditions =
            [
                new(options.Conditions.Single(c => c.Value == NcicProtectionOrderConditions.StayAway).Id, ConditionAppliesTo.RestrainedPerson, "500 feet of the residence"),
                new(options.Conditions.Single(c => c.Value == NcicProtectionOrderConditions.NoFirearms).Id),
            ],
            Places = [new(null, ProtectionOrderPlaceKind.Residence, 500, DistanceUnit.Feet)],
        };
    }

    private async Task<CreateProtectionOrderResult> CreateOrderAsync(Guid restrained, Guid victim, int expiresInDays = 75,
        string typeValue = TexasProtectionOrderTypes.EmergencyProtection)
    {
        ActWith(RecordsClerk);
        var details = await DetailsAsync(restrained, victim, typeValue);
        return await Send(new CreateProtectionOrderCommand(details,
            new ProtectionOrderExpiry(ProtectionOrderExpiryKind.Date, details.IssuedOn.AddDays(expiresInDays))));
    }

    private async Task AddConfidentialDetailsAsync(Guid orderId)
    {
        ActWith(RecordsClerk);
        var order = (await Send(new GetProtectionOrderByIdQuery(orderId)))!;
        var victimParty = order.Parties.Single(p => p.Role == ProtectionOrderPartyRole.Protected);
        await Send(new UpdateProtectionOrderConfidentialDetailsCommand(orderId,
            [new(victimParty.Id, new PostalAddress(HiddenStreet, "Springfield", "TX", "75002", "Collin", null), HiddenPhone, null, null, null)],
            [new(order.Places.Single().Id, PlaceDescription)]));
    }

    [Fact]
    public async Task A_records_clerk_enters_an_emergency_order_and_it_reads_back_in_effect()
    {
        var restrained = await CreateNameAsync("Roe", "Richard", dob: new DateTime(1985, 4, 2));
        var victim = await CreateNameAsync("Doe", "Jane");

        var created = await CreateOrderAsync(restrained, victim);
        var order = (await Send(new GetProtectionOrderByIdQuery(created.Id)))!;

        Assert.True(created.RecordNumber >= 50000);
        Assert.Empty(created.Advisories);
        Assert.Equal(ProtectionOrderStatus.InEffect, order.Status);
        Assert.True(order.InForce);
        Assert.Contains("Per this agency's records", order.StatusSentence);
        Assert.Equal("Roe, Richard", order.Parties.Single(p => p.Role == ProtectionOrderPartyRole.Restrained).DisplayName);
        Assert.Equal("Spouse", order.Parties.Single(p => p.Role == ProtectionOrderPartyRole.Protected).RelationshipLabel);
        Assert.Equal(["04", "07"], order.Conditions.Select(c => c.NcicCode).Order());
        Assert.False(order.HasConfidentialDetails);
        Assert.Equal(created.Id, (await Send(new GetProtectionOrderByRecordNumberQuery(created.RecordNumber)))!.Id);
    }

    [Fact]
    public async Task An_expiry_outside_the_statutes_range_is_advised_never_refused()
    {
        var created = await CreateOrderAsync(await CreateNameAsync("Roe", "Ray"), await CreateNameAsync("Doe", "Joan"), expiresInDays: 30);

        Assert.Equal("expiry-before-statutory-range", Assert.Single(created.Advisories).Code);
        Assert.Contains("art. 17.292(j)", created.Advisories[0].Message);
    }

    [Fact]
    public async Task The_confidential_details_need_their_own_permission_and_survive_an_edit_by_someone_without_it()
    {
        var restrained = await CreateNameAsync("Roe", "Rick");
        var victim = await CreateNameAsync("Doe", "Jill");
        var created = await CreateOrderAsync(restrained, victim);
        await AddConfidentialDetailsAsync(created.Id);

        // An officer reads the order and learns that confidential details exist, never what they are.
        ActWith(Officer);
        var seenByOfficer = (await Send(new GetProtectionOrderByIdQuery(created.Id)))!;
        Assert.True(seenByOfficer.HasConfidentialDetails);
        Assert.True(seenByOfficer.Places.Single().HasDescription);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new GetProtectionOrderConfidentialDetailsQuery(created.Id)));
        var officerEdit = await DetailsAsync(restrained, victim);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new UpdateProtectionOrderCommand(created.Id, officerEdit)));

        // A supervisor (write, not confidential) corrects the court; the details stay.
        ActWith(Supervisor);
        var current = (await Send(new GetProtectionOrderByIdQuery(created.Id)))!;
        var details = await DetailsAsync(restrained, victim) with
        {
            IssuingCourtName = "County Court at Law No. 3",
            Parties = current.Parties.Select(p => new ProtectionOrderPartyInput(p.Id, p.Role, p.NameId, p.NameAsOnOrder, p.RelationshipId)).ToList(),
            Places = current.Places.Select(p => new ProtectionOrderPlaceInput(p.Id, p.Kind, p.MinimumDistance, p.DistanceUnit)).ToList(),
        };
        await Send(new UpdateProtectionOrderCommand(created.Id, details));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new GetProtectionOrderConfidentialDetailsQuery(created.Id)));

        ActWith(RecordsClerk);
        var confidential = (await Send(new GetProtectionOrderConfidentialDetailsQuery(created.Id)))!;
        Assert.Equal(HiddenStreet, Assert.Single(confidential.Contacts).Address!.Street);
        Assert.Equal(PlaceDescription, Assert.Single(confidential.Places).Description);
        Assert.Equal("County Court at Law No. 3", (await Send(new GetProtectionOrderByIdQuery(created.Id)))!.IssuingCourtName);
    }

    [Fact]
    public async Task Another_agency_and_a_role_without_the_read_permission_see_nothing()
    {
        var restrained = await CreateNameAsync("Roe", "Rob");
        var victim = await CreateNameAsync("Doe", "June");
        var created = await CreateOrderAsync(restrained, victim);

        ActAs(UserB, AgencyB);
        ActWith(RecordsClerk);
        Assert.Null(await Send(new GetProtectionOrderByIdQuery(created.Id)));
        Assert.Empty((await Send(new GetProtectionOrdersPageQuery())).Items);
        Assert.Empty(await OnNameAsync(victim));
        await Assert.ThrowsAnyAsync<Exception>(() => Send(new UpdateProtectionOrderConfidentialDetailsCommand(created.Id, [], [])));

        ActAs(UserA, AgencyA);
        ActWith(new HashSet<string>(RecordsClerk.Where(p => p != Permissions.ProtectionOrderRead)));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new GetProtectionOrdersPageQuery()));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new GetProtectionOrdersForNameQuery(victim)));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new GetProtectionOrderByIdQuery(created.Id)));
        var preview = (await Send(new GetNameMergePreviewQuery(await NameNumberAsync(victim), await NameNumberAsync(restrained))))!;
        Assert.Null(preview.First.ProtectionOrders);
        Assert.Null(preview.Second.ProtectionOrders);

        ActWith(RecordsClerk);
        preview = (await Send(new GetNameMergePreviewQuery(await NameNumberAsync(victim), await NameNumberAsync(restrained))))!;
        Assert.Equal(1, preview.First.ProtectionOrders);
    }

    [Fact]
    public async Task A_deleted_names_orders_are_not_found_by_a_reader_who_may_not_see_deleted_names()
    {
        // Roadmap 1.3, D30: a deleted name is not found, nor are the orders that name it, as for its other links.
        var restrained = await CreateNameAsync("Roe", "Russ");
        var victim = await CreateNameAsync("Doe", "Joy");
        await CreateOrderAsync(restrained, victim);
        var deleter = new HashSet<string>(Officer) { Permissions.NameDelete };
        ActWith(deleter);
        await Send(new Modules.Records.Application.Names.Commands.SoftDeleteName.SoftDeleteNameCommand(victim));

        ActWith(Officer);
        // Not found: null (a 404 over HTTP), told apart without reading the name.
        Assert.Null(await Send(new GetProtectionOrdersForNameQuery(victim)));
        Assert.Single(await OnNameAsync(restrained));

        ActWith(deleter);
        Assert.Single(await OnNameAsync(victim));
    }

    [Fact]
    public async Task The_name_section_says_null_only_for_a_name_that_is_not_there()
    {
        var withNone = await CreateNameAsync("Doe", "Nothing");
        var deletedWithNone = await CreateNameAsync("Doe", "Gone");
        var deleter = new HashSet<string>(Officer) { Permissions.NameDelete };
        ActWith(deleter);
        await Send(new Modules.Records.Application.Names.Commands.SoftDeleteName.SoftDeleteNameCommand(deletedWithNone));

        ActWith(Officer);
        Assert.Empty(await OnNameAsync(withNone));
        Assert.Null(await Send(new GetProtectionOrdersForNameQuery(Guid.NewGuid())));
        Assert.Null(await Send(new GetProtectionOrdersForNameQuery(deletedWithNone)));
        // Even for a reader who may see deleted names: with no order on it, a deleted name is not there, as its read says.
        ActWith(deleter);
        Assert.Null(await Send(new GetProtectionOrdersForNameQuery(deletedWithNone)));
    }

    [Fact]
    public async Task The_order_shows_on_both_persons_name_records()
    {
        var restrained = await CreateNameAsync("Roe", "Russ");
        var victim = await CreateNameAsync("Doe", "Joy");
        var created = await CreateOrderAsync(restrained, victim);
        ActWith(Officer);

        var onVictim = Assert.Single(await OnNameAsync(victim));
        var onRestrained = Assert.Single(await OnNameAsync(restrained));

        Assert.Equal(created.Id, onVictim.Id);
        Assert.Equal(ProtectionOrderPartyRole.Protected, onVictim.Role);
        Assert.Equal(ProtectionOrderPartyRole.Restrained, onRestrained.Role);
        Assert.Equal("Roe, Russ", Assert.Single(onVictim.OtherParties).DisplayName);
        Assert.True(onVictim.InForce);
    }

    [Fact]
    public async Task An_agency_outside_Texas_is_never_offered_nor_allowed_a_Texas_type()
    {
        await using (var db = CreateDb())
        {
            db.AgencyConfigurations.Add(new AgencyConfiguration(JurisdictionId, AgencyB, ConfigurationKeys.AgencyState, "OK"));
            await db.SaveChangesAsync();
        }

        ActAs(UserB, AgencyB);
        ActWith(RecordsClerk);
        await Send(new GetProtectionOrderOptionsQuery()); // seeds the generic lists

        // An item marked for Texas that reached the agency anyway (an import, a state change) is never offered.
        await using (var db = CreateDb())
        {
            db.PicklistItems.Add(new PicklistItem(JurisdictionId, AgencyB, PicklistTypes.ProtectionOrderType,
                TexasProtectionOrderTypes.ProtectiveOrder, "Protective order (Family Code ch. 85)", 99));
            await db.SaveChangesAsync();
        }

        var options = await Send(new GetProtectionOrderOptionsQuery());
        Assert.DoesNotContain(options.Types, t => t.Value.StartsWith("TX:", StringComparison.Ordinal));
        Assert.DoesNotContain(options.Conditions, c => c.Value.StartsWith("TX:", StringComparison.Ordinal));
        Assert.Contains(options.Types, t => t.Value == "FINAL");

        Guid texasTypeId;
        await using (var db = CreateDb())
            texasTypeId = await db.PicklistItems.IgnoreQueryFilters()
                .Where(p => p.AgencyId == AgencyB && p.Value == TexasProtectionOrderTypes.ProtectiveOrder).Select(p => p.Id).SingleAsync();
        var details = await DetailsAsync(await CreateNameAsync("Roe", "Otto"), await CreateNameAsync("Doe", "Okla"), "FINAL") with { TypeId = texasTypeId };
        var refused = await Assert.ThrowsAsync<DomainException>(() => Send(new CreateProtectionOrderCommand(details,
            new ProtectionOrderExpiry(ProtectionOrderExpiryKind.Date, details.IssuedOn.AddDays(365)))));
        Assert.Contains("another state", refused.Message);

        // A generic order has no Texas advisories.
        var generic = await Send(new CreateProtectionOrderCommand(details with { TypeId = options.Types.Single(t => t.Value == "FINAL").Id },
            new ProtectionOrderExpiry(ProtectionOrderExpiryKind.Date, details.IssuedOn.AddDays(3650))));
        Assert.Empty(generic.Advisories);

        // Nor is it told to confirm in a Texas system: NCIC only, where the state's system is not on file.
        var sentence = (await Send(new GetProtectionOrderByIdQuery(generic.Id)))!.StatusSentence;
        Assert.DoesNotContain("TCIC", sentence);
        Assert.EndsWith("Per this agency's records: confirm in NCIC before acting.", sentence);
    }

    [Fact]
    public async Task The_list_filters_agree_with_the_status_rule_on_every_case()
    {
        ActWith(RecordsClerk);
        var options = await Send(new GetProtectionOrderOptionsQuery());
        var epoType = options.Types.Single(t => t.Value == TexasProtectionOrderTypes.EmergencyProtection).Id;
        var movableType = options.Types.Single(t => t.Value == TexasProtectionOrderTypes.ProtectiveOrder).Id;
        var today = AgencyToday();
        var expected = new Dictionary<Guid, (ProtectionOrderStatus Status, ProtectionOrderStatusFacts Facts)>();
        var restrained = await CreateNameAsync("Roe", "Filter");
        var victim = await CreateNameAsync("Doe", "Filter");

        await using (var db = CreateDb())
        {
            foreach (var row in ProtectionOrderStatusCases.All(today))
            {
                var (name, effectiveOn, kind, expiresOn, terminatedOn, movable, status) =
                    ((string)row[0], (DateOnly)row[1], (ProtectionOrderExpiryKind)row[2], (DateOnly?)row[3], (DateOnly?)row[4], (bool)row[5], (ProtectionOrderStatus)row[6]);
                var issuedOn = new[] { effectiveOn, today, expiresOn?.AddDays(-1) ?? today }.Min();
                var order = new ProtectionOrderFactory().Create(JurisdictionId, AgencyA, new ProtectionOrderDetails
                {
                    TypeId = movable ? movableType : epoType,
                    IssuingCourtName = name,
                    IssuedOn = issuedOn,
                    EffectiveOn = effectiveOn,
                    ReceivedOn = issuedOn,
                    Parties = [new(null, ProtectionOrderPartyRole.Restrained, restrained), new(null, ProtectionOrderPartyRole.Protected, victim)],
                }, new ProtectionOrderExpiry(kind, expiresOn), today, UserA);
                if (terminatedOn is { } terminated)
                {
                    // A standing termination, and a withdrawn one before it that must not count.
                    var context = new UserModificationContext(UserA);
                    var withdrawn = order.Terminate(new(ProtectionOrderTerminationKind.Dismissed, issuedOn, today, ProtectionOrderSource.CourtOrClerk), context, today);
                    order.WithdrawTermination(withdrawn, "Notice was for another case", context);
                    order.Terminate(new(ProtectionOrderTerminationKind.Vacated, terminated, today, ProtectionOrderSource.CourtOrClerk), context, today);
                }
                db.ProtectionOrders.Add(order);
                expected[order.Id] = (status, new ProtectionOrderStatusFacts(effectiveOn, kind, expiresOn, terminatedOn, movable));
            }
            await db.SaveChangesAsync();
        }

        Assert.Equal(ProtectionOrderStatusCases.All(today).Count(), expected.Count);
        foreach (var filter in Enum.GetValues<ProtectionOrderStatusFilter>())
        {
            var page = await Send(new GetProtectionOrdersPageQuery(Statuses: [filter], PageSize: ListPaging.MaxPageSize));
            var want = expected.Where(e => filter switch
            {
                ProtectionOrderStatusFilter.InForce => ProtectionOrderStatusRules.IsInForce(e.Value.Status),
                ProtectionOrderStatusFilter.ExpiringSoon => ProtectionOrderStatusRules.IsExpiringSoon(
                    e.Value.Facts, today, ProtectionOrderStatusRules.DefaultExpiringSoonDays),
                _ => e.Value.Status.ToString() == filter.ToString(),
            }).Select(e => e.Key).Order().ToList();
            Assert.True(want.SequenceEqual(page.Items.Select(i => i.Id).Order()), $"Filter {filter}");
            Assert.All(page.Items, i => Assert.Equal(expected[i.Id].Status, i.Status));
        }
    }

    [Fact]
    public async Task A_name_merge_moves_the_party_in_every_agency_and_never_refuses_or_reveals_an_order_naming_both()
    {
        var restrained = await CreateNameAsync("Roe", "Merge");
        var victim = await CreateNameAsync("Doe", "Merge");
        var victimDuplicate = await CreateNameAsync("Doe", "Mergee");
        ActAs(UserB, AgencyB);
        var created = await CreateOrderAsync(restrained, victim);

        // A reviewer in agency A merges the victim's two records: agency B's order follows the survivor.
        ActAs(UserA, AgencyA);
        ActWith(Supervisor);
        await Send(new MergeNamesCommand(victimDuplicate, victim, [], "Same person"));

        ActAs(UserB, AgencyB);
        ActWith(Officer);
        Assert.Equal(created.Id, Assert.Single(await OnNameAsync(victimDuplicate)).Id);

        // A merge of the two sides of agency B's order is not refused, and tells the reviewer in agency A exactly what a
        // merge of two names with no order tells them.
        ActAs(UserA, AgencyA);
        ActWith(Supervisor);
        var withOrder = await Send(new MergeNamesCommand(restrained, victimDuplicate, [], "Same person"));
        // The control repeats the same steps without an order: its retired name too survived an earlier merge.
        var controlRetired = await CreateNameAsync("Doe", "Controlee");
        await Send(new MergeNamesCommand(controlRetired, await CreateNameAsync("Doe", "Control"), [], "Same person"));
        var control = await Send(new MergeNamesCommand(await CreateNameAsync("Roe", "Control"), controlRetired, [], "Same person"));
        Assert.Equal(control with { MergeId = withOrder.MergeId, SurvivorRecordNumber = withOrder.SurvivorRecordNumber, RetiredRecordNumber = withOrder.RetiredRecordNumber }, withOrder);

        // Agency B still finds the order on the survivor, is told to check it, and can still edit it.
        ActAs(UserB, AgencyB);
        ActWith(RecordsClerk);
        var onName = Assert.Single(await OnNameAsync(restrained), o => o.Id == created.Id);
        Assert.Equal(ProtectionOrderPartyRole.Restrained, onName.Role);
        Assert.Empty(onName.OtherParties);
        Assert.Contains(onName.Advisories, a => a.Code == "parties-are-one-person");
        var order = (await Send(new GetProtectionOrderByIdQuery(created.Id)))!;
        Assert.Contains(order.Advisories, a => a.Code == "parties-are-one-person");
        var edit = await DetailsAsync(restrained, victimDuplicate) with
        {
            IssuingCourtName = "Corrected court",
            Parties = order.Parties.Select(p => new ProtectionOrderPartyInput(p.Id, p.Role, p.NameId, p.NameAsOnOrder, p.RelationshipId)).ToList(),
            Places = order.Places.Select(p => new ProtectionOrderPlaceInput(p.Id, p.Kind, p.MinimumDistance, p.DistanceUnit)).ToList(),
        };
        await Send(new UpdateProtectionOrderCommand(created.Id, edit, order.Version));
        Assert.Equal("Corrected court", (await Send(new GetProtectionOrderByIdQuery(created.Id)))!.IssuingCourtName);
    }

    [Fact]
    public async Task A_restrained_person_under_the_adult_age_marks_the_order_for_record_restrictions()
    {
        var today = AgencyToday();
        var juvenile = await CreateNameAsync("Roe", "Junior", dob: today.AddYears(-15).ToDateTime(TimeOnly.MinValue));
        var created = await CreateOrderAsync(juvenile, await CreateNameAsync("Doe", "Parent"));

        Assert.True(await JuvenileFlagAsync(created.Id));

        // Merged into an adult's record, the restrained person is worked out again.
        var adult = await CreateNameAsync("Roe", "Senior", dob: new DateTime(1970, 1, 1));
        ActWith(Supervisor);
        await Send(new MergeNamesCommand(adult, juvenile, [], "Same person, wrong date of birth"));
        Assert.False(await JuvenileFlagAsync(created.Id));

        // Merged the other way, taking the juvenile's date of birth (not saved yet when the flag is worked out).
        var juvenileAgain = await CreateNameAsync("Roe", "Junior", dob: today.AddYears(-15).ToDateTime(TimeOnly.MinValue));
        await Send(new MergeNamesCommand(adult, juvenileAgain, [NameMergeFields.DateOfBirth], "Same person; the court has the true date of birth"));
        Assert.True(await JuvenileFlagAsync(created.Id));
    }

    [Fact]
    public async Task A_juvenile_restrained_persons_birth_date_and_address_are_read_only_by_holders_of_restricted_juvenile()
    {
        var juvenile = await CreateNameAsync("Roe", "Minor", dob: AgencyToday().AddYears(-15).ToDateTime(TimeOnly.MinValue));
        var victim = await CreateNameAsync("Doe", "Guardian");
        ActWith(RecordsClerk);
        var details = await DetailsAsync(juvenile, victim) with
        {
            RestrainedAddress = new PostalAddress("12 Elm St", "Springfield", "TX", "75002", null, null),
        };
        var created = await Send(new CreateProtectionOrderCommand(details,
            new ProtectionOrderExpiry(ProtectionOrderExpiryKind.Date, details.IssuedOn.AddDays(75))));

        // A records clerk holds restricted.juvenile: the order reads in full.
        var full = (await Send(new GetProtectionOrderByIdQuery(created.Id)))!;
        Assert.False(full.RestrainedJuvenileDetailsWithheld);
        Assert.Equal("12 Elm St", full.RestrainedAddress!.Street);
        Assert.NotNull(full.Parties.Single(p => p.Role == ProtectionOrderPartyRole.Restrained).DateOfBirth);

        // A reader who does not, even one who may edit the order and read its confidential details, still has the order,
        // its terms and the restrained person's name (Family Code 86.001), never their date of birth or address.
        var deskOfficer = Officer.Concat([Permissions.ProtectionOrderWrite, Permissions.ProtectionOrderConfidential]).ToHashSet(StringComparer.Ordinal);
        Assert.DoesNotContain(Permissions.RestrictedJuvenile, deskOfficer);
        ActWith(deskOfficer);
        foreach (var seen in new[]
                 {
                     (await Send(new GetProtectionOrderByIdQuery(created.Id)))!,
                     (await Send(new GetProtectionOrderByRecordNumberQuery(created.RecordNumber)))!,
                 })
        {
            Assert.True(seen.RestrainedJuvenileDetailsWithheld);
            Assert.Null(seen.RestrainedAddress);
            Assert.False(seen.RestrainedAddressWithheld); // not a protected person's address: the juvenile mask withholds it
            var restrained = seen.Parties.Single(p => p.Role == ProtectionOrderPartyRole.Restrained);
            Assert.Null(restrained.DateOfBirth);
            Assert.Equal("Roe, Minor", restrained.DisplayName);
            Assert.Equal(2, seen.Conditions.Count);
            Assert.True(seen.InForce);
        }
        Assert.Null((await Send(new GetProtectionOrderConfidentialDetailsQuery(created.Id)))!.RestrainedAddress);

        // An edit made from the masked view (no address in it) keeps the address; it never clears it.
        var read = (await Send(new GetProtectionOrderByIdQuery(created.Id)))!;
        await Send(new UpdateProtectionOrderCommand(created.Id, await DetailsAsync(juvenile, victim) with
        {
            IssuingCourtName = "County Court at Law No. 2",
            RestrainedAddress = read.RestrainedAddress,
            Parties = read.Parties.Select(p => new ProtectionOrderPartyInput(p.Id, p.Role, p.NameId, p.NameAsOnOrder, p.RelationshipId)).ToList(),
            Places = read.Places.Select(p => new ProtectionOrderPlaceInput(p.Id, p.Kind, p.MinimumDistance, p.DistanceUnit)).ToList(),
        }, read.Version));

        // A correction that would lift the mask for them (an adult as the restrained person, or an issue date by which the
        // juvenile is an adult) is refused, and nothing is saved.
        var adult = await CreateNameAsync("Roe", "Elder", dob: new DateTime(1970, 1, 1));
        read = (await Send(new GetProtectionOrderByIdQuery(created.Id)))!;
        var swapped = await DetailsAsync(adult, victim) with
        {
            RestrainedAddress = null,
            Parties = read.Parties.Where(p => p.Role != ProtectionOrderPartyRole.Restrained)
                .Select(p => new ProtectionOrderPartyInput(p.Id, p.Role, p.NameId, p.NameAsOnOrder, p.RelationshipId))
                .Append(new ProtectionOrderPartyInput(null, ProtectionOrderPartyRole.Restrained, adult))
                .ToList(),
            Places = read.Places.Select(p => new ProtectionOrderPlaceInput(p.Id, p.Kind, p.MinimumDistance, p.DistanceUnit)).ToList(),
        };
        var refused = await Assert.ThrowsAsync<DomainException>(() => Send(new UpdateProtectionOrderCommand(created.Id, swapped, read.Version)));
        Assert.Equal(ProtectionOrderRules.JuvenileMaskLiftedMessage, refused.Message);
        Assert.True((await Send(new GetProtectionOrderByIdQuery(created.Id)))!.RestrainedJuvenileDetailsWithheld);

        ActWith(RecordsClerk);
        var after = (await Send(new GetProtectionOrderByIdQuery(created.Id)))!;
        Assert.Equal("County Court at Law No. 2", after.IssuingCourtName);
        Assert.Equal("12 Elm St", after.RestrainedAddress!.Street);
        Assert.Equal("12 Elm St", (await Send(new GetProtectionOrderConfidentialDetailsQuery(created.Id)))!.RestrainedAddress!.Street);
    }

    [Fact]
    public async Task The_juvenile_mask_follows_a_birth_date_recorded_after_the_order_and_covers_a_place_of_service_at_the_address()
    {
        var restrained = await CreateNameAsync("Roe", "Unknown"); // no date of birth yet: not juvenile
        var victim = await CreateNameAsync("Doe", "Guardian");
        ActWith(RecordsClerk);
        var details = await DetailsAsync(restrained, victim) with
        {
            RestrainedAddress = new PostalAddress("12 Elm St", "Springfield", "TX", "75002", null, null),
        };
        var created = await Send(new CreateProtectionOrderCommand(details,
            new ProtectionOrderExpiry(ProtectionOrderExpiryKind.Date, details.IssuedOn.AddDays(75))));
        await Send(new RecordProtectionOrderServiceCommand(created.Id,
            new(null, ProtectionOrderServiceOutcome.Served, AgencyToday(), ServedByUserId: UserA, Place: "12 Elm St, front door")));

        // Another user, who did not record the service, without restricted.juvenile: an unknown age is not juvenile.
        ActAs(UserB, AgencyA);
        ActWith(Officer);
        var before = (await Send(new GetProtectionOrderByIdQuery(created.Id)))!;
        Assert.False(before.RestrainedJuvenileDetailsWithheld);
        Assert.Equal("12 Elm St, front door", Assert.Single(before.History.Service).Place);

        // The records unit records the restrained person's date of birth on the name: 15. The order is not saved again.
        ActAs(UserA, AgencyA);
        ActWith(RecordsClerk);
        var dob = AgencyToday().AddYears(-15).ToDateTime(TimeOnly.MinValue);
        await Send(Versioned(new UpdateNameDetailsCommand(restrained, NameTypes.Person, "Roe", "Unknown", null, null, null, dob,
            null, null, null, null, null, null, null, null, null, null, null, false, null)));

        ActAs(UserB, AgencyA);
        ActWith(Officer);
        var seen = (await Send(new GetProtectionOrderByIdQuery(created.Id)))!;
        Assert.True(seen.RestrainedJuvenileDetailsWithheld);
        Assert.Null(seen.RestrainedAddress);
        Assert.Null(seen.Parties.Single(p => p.Role == ProtectionOrderPartyRole.Restrained).DateOfBirth);
        var service = Assert.Single(seen.History.Service);
        Assert.Null(service.Place); // service at the juvenile's home would name the address withheld above
        Assert.True(service.PlaceWithheld);

        // A holder of restricted.juvenile reads them all.
        ActWith(RecordsClerk);
        var full = (await Send(new GetProtectionOrderByIdQuery(created.Id)))!;
        Assert.False(full.RestrainedJuvenileDetailsWithheld);
        Assert.Equal("12 Elm St, front door", Assert.Single(full.History.Service).Place);
        ActAs(UserA, AgencyA);
    }

    [Fact]
    public async Task A_refusal_never_tells_a_masked_reader_that_the_juveniles_address_is_a_protected_persons()
    {
        var juvenile = await CreateNameAsync("Roe", "Minor", dob: AgencyToday().AddYears(-15).ToDateTime(TimeOnly.MinValue));
        var victim = await CreateNameAsync("Doe", "Mother");
        var duplicate = await CreateNameAsync("Doe", "Mother");
        ActWith(RecordsClerk);
        var details = await DetailsAsync(juvenile, victim) with
        {
            RestrainedAddress = new PostalAddress(HiddenStreet, "Springfield", "TX", "75002", null, null),
        };
        var created = await Send(new CreateProtectionOrderCommand(details,
            new ProtectionOrderExpiry(ProtectionOrderExpiryKind.Date, details.IssuedOn.AddDays(60))));
        await AddConfidentialDetailsAsync(created.Id); // the victim's address is the restrained juvenile's: a shared home

        // A reader who may edit orders and read their confidential details, but not juvenile records: the address is
        // withheld as a juvenile's, with nothing saying it is the victim's.
        var deskOfficer = Officer.Concat([Permissions.ProtectionOrderWrite, Permissions.ProtectionOrderConfidential]).ToHashSet(StringComparer.Ordinal);
        ActWith(deskOfficer);
        var read = (await Send(new GetProtectionOrderByIdQuery(created.Id)))!;
        Assert.True(read.RestrainedJuvenileDetailsWithheld);
        Assert.False(read.RestrainedAddressWithheld);
        var confidential = (await Send(new GetProtectionOrderConfidentialDetailsQuery(created.Id)))!;
        Assert.DoesNotContain(confidential.Advisories, a => a.Code == "restrained-address-is-protected");
        Assert.Null(confidential.RestrainedAddress);

        // Replacing the victim with their duplicate would show the address; the refusal does not say whose it is.
        var parties = read.Parties.Where(p => p.Role == ProtectionOrderPartyRole.Restrained)
            .Select(p => new ProtectionOrderPartyInput(p.Id, p.Role, p.NameId, p.NameAsOnOrder, p.RelationshipId))
            .Append(new ProtectionOrderPartyInput(null, ProtectionOrderPartyRole.Protected, duplicate, null, null)).ToList();
        var replaced = await DetailsAsync(juvenile, victim) with
        {
            RestrainedAddress = null,
            Parties = parties,
            Places = read.Places.Select(p => new ProtectionOrderPlaceInput(p.Id, p.Kind, p.MinimumDistance, p.DistanceUnit)).ToList(),
        };
        var refused = await Assert.ThrowsAsync<DomainException>(() => Send(new UpdateProtectionOrderCommand(created.Id, replaced, read.Version)));
        Assert.Equal(ProtectionOrderRules.WithheldDetailsMessage, refused.Message);
    }

    private async Task<bool> JuvenileFlagAsync(Guid orderId)
    {
        await using var db = CreateDb();
        return await db.ProtectionOrders.IgnoreQueryFilters().Where(o => o.Id == orderId).Select(o => o.RestrainedPersonIsJuvenile).SingleAsync();
    }

    [Fact]
    public async Task A_restrained_address_that_is_the_victims_home_is_read_only_with_the_confidential_details()
    {
        var restrained = await CreateNameAsync("Roe", "Home");
        var victim = await CreateNameAsync("Doe", "Home");
        ActWith(RecordsClerk);
        var details = await DetailsAsync(restrained, victim) with
        {
            RestrainedAddress = new PostalAddress(HiddenStreet, "Springfield", "TX", "75002", null, null),
        };
        var created = await Send(new CreateProtectionOrderCommand(details,
            new ProtectionOrderExpiry(ProtectionOrderExpiryKind.Date, details.IssuedOn.AddDays(75))));
        Assert.NotNull((await Send(new GetProtectionOrderByIdQuery(created.Id)))!.RestrainedAddress);
        await AddConfidentialDetailsAsync(created.Id);

        ActWith(Officer);
        var seen = (await Send(new GetProtectionOrderByIdQuery(created.Id)))!;
        Assert.Null(seen.RestrainedAddress);
        Assert.True(seen.RestrainedAddressWithheld);

        ActWith(RecordsClerk);
        var confidential = (await Send(new GetProtectionOrderConfidentialDetailsQuery(created.Id)))!;
        Assert.Equal(HiddenStreet, confidential.RestrainedAddress!.Street);
        Assert.Contains(confidential.Advisories, a => a.Code == "restrained-address-is-protected");

        // A supervisor's edit made from the order's own view (no address in it) keeps the address.
        ActWith(Supervisor);
        var read = (await Send(new GetProtectionOrderByIdQuery(created.Id)))!;
        await Send(new UpdateProtectionOrderCommand(created.Id, await DetailsAsync(restrained, victim) with
        {
            IssuingCourtName = "County Court at Law No. 1",
            RestrainedAddress = read.RestrainedAddress,
            Parties = read.Parties.Select(p => new ProtectionOrderPartyInput(p.Id, p.Role, p.NameId, p.NameAsOnOrder, p.RelationshipId)).ToList(),
            Places = read.Places.Select(p => new ProtectionOrderPlaceInput(p.Id, p.Kind, p.MinimumDistance, p.DistanceUnit)).ToList(),
        }, read.Version));
        ActWith(RecordsClerk);
        Assert.Equal(HiddenStreet, (await Send(new GetProtectionOrderConfidentialDetailsQuery(created.Id)))!.RestrainedAddress!.Street);
        Assert.True((await Send(new GetProtectionOrderByIdQuery(created.Id)))!.RestrainedAddressWithheld);
    }

    [Fact]
    public async Task A_correction_that_would_show_the_victims_address_by_removing_them_is_refused()
    {
        var restrained = await CreateNameAsync("Roe", "Shared");
        var victim = await CreateNameAsync("Doe", "Shared");
        var duplicate = await CreateNameAsync("Doe", "Shared");
        ActWith(RecordsClerk);
        var details = await DetailsAsync(restrained, victim) with
        {
            RestrainedAddress = new PostalAddress(HiddenStreet, "Springfield", "TX", "75002", null, null),
        };
        var created = await Send(new CreateProtectionOrderCommand(details,
            new ProtectionOrderExpiry(ProtectionOrderExpiryKind.Date, details.IssuedOn.AddDays(75))));
        await AddConfidentialDetailsAsync(created.Id);

        // The victim's duplicate name record replaces them (remove and add), from the order's own view: no address.
        // A supervisor, who may not see the confidential details, may not delete them: refused before anything else.
        ActWith(Supervisor);
        var read = (await Send(new GetProtectionOrderByIdQuery(created.Id)))!;
        var parties = read.Parties.Where(p => p.Role == ProtectionOrderPartyRole.Restrained)
            .Select(p => new ProtectionOrderPartyInput(p.Id, p.Role, p.NameId, p.NameAsOnOrder, p.RelationshipId))
            .Append(new ProtectionOrderPartyInput(null, ProtectionOrderPartyRole.Protected, duplicate, null, null))
            .ToList();
        var places = read.Places.Select(p => new ProtectionOrderPlaceInput(p.Id, p.Kind, p.MinimumDistance, p.DistanceUnit)).ToList();
        var replaced = await DetailsAsync(restrained, victim) with { RestrainedAddress = null, Parties = parties, Places = places };
        var refused = await Assert.ThrowsAsync<DomainException>(() => Send(new UpdateProtectionOrderCommand(created.Id, replaced, read.Version)));
        Assert.Equal(ProtectionOrderRules.RemovalNeedsConfidentialMessage, refused.Message);

        // A records clerk may, but not so that every reader sees the victim's address.
        ActWith(RecordsClerk);
        refused = await Assert.ThrowsAsync<DomainException>(() => Send(new UpdateProtectionOrderCommand(created.Id, replaced, read.Version)));
        Assert.Equal(ProtectionOrderRules.WithheldAddressShownMessage, refused.Message);

        // Nothing was saved: every reader still has the address withheld, and the victim is still on the order.
        ActWith(Officer);
        var after = (await Send(new GetProtectionOrderByIdQuery(created.Id)))!;
        Assert.True(after.RestrainedAddressWithheld);
        Assert.Null(after.RestrainedAddress);
        Assert.Contains(after.Parties, p => p.NameId == victim);

        // The same correction sent with the address the clerk read, spelt differently or with less of it, is refused too.
        ActWith(RecordsClerk);
        foreach (var same in new[]
        {
            new PostalAddress(HiddenStreet.ToUpperInvariant(), "SPRINGFIELD", "TX", null, null, null),
            new PostalAddress(HiddenStreet + " Apt 2", null, null, null, null, null),
        })
        {
            refused = await Assert.ThrowsAsync<DomainException>(() => Send(new UpdateProtectionOrderCommand(created.Id,
                replaced with { RestrainedAddress = same }, read.Version)));
            Assert.Equal(ProtectionOrderRules.WithheldAddressShownMessage, refused.Message);
        }

        // Replacing the address itself is not this: the withheld one leaves the order.
        await Send(new UpdateProtectionOrderCommand(created.Id, replaced with
        {
            RestrainedAddress = new PostalAddress("200 Oak Ave", "Springfield", "TX", "75002", null, null),
        }, read.Version));
        ActWith(Officer);
        after = (await Send(new GetProtectionOrderByIdQuery(created.Id)))!;
        Assert.False(after.RestrainedAddressWithheld);
        Assert.Equal("200 Oak Ave", after.RestrainedAddress!.Street);
    }

    [Fact]
    public async Task A_correction_that_would_show_a_place_of_service_at_the_victims_address_is_refused()
    {
        var restrained = await CreateNameAsync("Roe", "Doorstep");
        var victim = await CreateNameAsync("Doe", "Doorstep");
        var created = await CreateOrderAsync(restrained, victim);
        await AddConfidentialDetailsAsync(created.Id);
        ActWith(Officer);
        await Send(new RecordProtectionOrderServiceCommand(created.Id,
            new(null, ProtectionOrderServiceOutcome.Served, AgencyToday(), ServedByUserId: UserA, Place: $"{HiddenStreet}, front porch")));

        // Another user, from the order's own view, where the place is withheld: a records clerk, who may delete the
        // victim's confidential details but not show their address.
        ActAs(UserB, AgencyA);
        ActWith(RecordsClerk);
        var read = (await Send(new GetProtectionOrderByIdQuery(created.Id)))!;
        Assert.True(Assert.Single(read.History.Service).PlaceWithheld);
        var parties = read.Parties.Where(p => p.Role == ProtectionOrderPartyRole.Restrained)
            .Select(p => new ProtectionOrderPartyInput(p.Id, p.Role, p.NameId, p.NameAsOnOrder, p.RelationshipId))
            .Append(new ProtectionOrderPartyInput(null, ProtectionOrderPartyRole.Protected, await CreateNameAsync("Doe", "Other"), null, null))
            .ToList();
        var places = read.Places.Select(p => new ProtectionOrderPlaceInput(p.Id, p.Kind, p.MinimumDistance, p.DistanceUnit)).ToList();
        var correction = await DetailsAsync(restrained, victim) with { RestrainedAddress = read.RestrainedAddress, Parties = parties, Places = places };
        var refused = await Assert.ThrowsAsync<DomainException>(() => Send(new UpdateProtectionOrderCommand(created.Id, correction, read.Version)));
        Assert.Equal(ProtectionOrderRules.WithheldAddressShownMessage, refused.Message);
        Assert.True(Assert.Single((await Send(new GetProtectionOrderByIdQuery(created.Id)))!.History.Service).PlaceWithheld);
        ActAs(UserA, AgencyA);
    }

    [Fact]
    public async Task A_writer_without_the_confidential_details_cannot_remove_them_and_learns_nothing_about_them_trying()
    {
        // The supervisor records an attempt at a place made of guesses, one of them the victim's address, so that a
        // refusal that depended on a match would tell them which. It does not: every removal of a person with
        // confidential details is refused alike, matching or not.
        foreach (var guess in new[] { "12 Oak St; " + HiddenStreet, "12 Oak St; 40 Pine Rd" })
        {
            var restrained = await CreateNameAsync("Roe", "Guess");
            var victim = await CreateNameAsync("Doe", "Guess");
            var created = await CreateOrderAsync(restrained, victim);
            await AddConfidentialDetailsAsync(created.Id);
            ActWith(Supervisor);
            await Send(new RecordProtectionOrderServiceCommand(created.Id,
                new(null, ProtectionOrderServiceOutcome.NotServed, AgencyToday(), ServedByUserId: UserA, Place: guess)));
            var read = (await Send(new GetProtectionOrderByIdQuery(created.Id)))!;
            var correction = await DetailsAsync(restrained, victim) with
            {
                RestrainedAddress = read.RestrainedAddress,
                Parties = read.Parties.Where(p => p.Role == ProtectionOrderPartyRole.Restrained)
                    .Select(p => new ProtectionOrderPartyInput(p.Id, p.Role, p.NameId, p.NameAsOnOrder, p.RelationshipId))
                    .Append(new ProtectionOrderPartyInput(null, ProtectionOrderPartyRole.Protected, await CreateNameAsync("Doe", "Other"), null, null))
                    .ToList(),
                Places = read.Places.Select(p => new ProtectionOrderPlaceInput(p.Id, p.Kind, p.MinimumDistance, p.DistanceUnit)).ToList(),
            };
            var refused = await Assert.ThrowsAsync<DomainException>(() => Send(new UpdateProtectionOrderCommand(created.Id, correction, read.Version)));
            Assert.Equal(ProtectionOrderRules.RemovalNeedsConfidentialMessage, refused.Message);
        }

        // A protected person with nothing confidential recorded is theirs to replace.
        var plain = await CreateOrderAsync(await CreateNameAsync("Roe", "Plain"), await CreateNameAsync("Doe", "Plain"));
        ActWith(Supervisor);
        var order = (await Send(new GetProtectionOrderByIdQuery(plain.Id)))!;
        var replacement = await CreateNameAsync("Doe", "Replacement");
        await Send(new UpdateProtectionOrderCommand(plain.Id, await DetailsAsync(order.Parties.Single(p => p.Role == ProtectionOrderPartyRole.Restrained).NameId, replacement) with
        {
            Parties = order.Parties.Where(p => p.Role == ProtectionOrderPartyRole.Restrained)
                .Select(p => new ProtectionOrderPartyInput(p.Id, p.Role, p.NameId, p.NameAsOnOrder, p.RelationshipId))
                .Append(new ProtectionOrderPartyInput(null, ProtectionOrderPartyRole.Protected, replacement, null, null))
                .ToList(),
            Places = order.Places.Select(p => new ProtectionOrderPlaceInput(p.Id, p.Kind, p.MinimumDistance, p.DistanceUnit)).ToList(),
        }, order.Version));
        Assert.Contains((await Send(new GetProtectionOrderByIdQuery(plain.Id)))!.Parties, p => p.NameId == replacement);
    }

    [Fact]
    public async Task No_read_of_an_order_outside_its_confidential_details_carries_one_even_for_a_records_clerk()
    {
        var victim = await CreateNameAsync("Doe", "Json");
        ActWith(RecordsClerk);
        var details = await DetailsAsync(await CreateNameAsync("Roe", "Json"), victim) with
        {
            // The restrained person's address is the victim's (a shared home), so it is withheld too.
            RestrainedAddress = new PostalAddress(HiddenStreet.ToUpperInvariant() + ".", "springfield", "TX", null, null, null),
        };
        var created = await Send(new CreateProtectionOrderCommand(details,
            new ProtectionOrderExpiry(ProtectionOrderExpiryKind.Date, details.IssuedOn.AddDays(75))));
        await AddConfidentialDetailsAsync(created.Id);

        ActWith(RecordsClerk);
        var reads = new object?[]
        {
            await Send(new GetProtectionOrderByIdQuery(created.Id)),
            await Send(new GetProtectionOrderByRecordNumberQuery(created.RecordNumber)),
            await Send(new GetProtectionOrdersPageQuery()),
            await OnNameAsync(victim),
        };
        foreach (var json in reads.Select(r => System.Text.Json.JsonSerializer.Serialize(r)))
        {
            Assert.DoesNotContain(HiddenStreet, json, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(HiddenPhone, json);
            Assert.DoesNotContain(PlaceDescription, json);
        }
    }

    [Fact]
    public async Task No_outbox_message_or_audit_row_holds_an_address_a_phone_number_or_a_place()
    {
        var created = await CreateOrderAsync(await CreateNameAsync("Roe", "Audit"), await CreateNameAsync("Doe", "Audit"));
        await AddConfidentialDetailsAsync(created.Id);

        await using var db = CreateDb();
        var outbox = await db.OutboxMessages.Where(o => o.AggregateId == created.Id).Select(o => o.Content).ToListAsync();
        var audit = await db.AuditLogReadModels.IgnoreQueryFilters()
            .Where(a => a.AggregateId == created.Id).Select(a => a.Message + " " + a.Payload).ToListAsync();

        Assert.NotEmpty(outbox);
        Assert.Contains(audit, a => a.Contains("confidential details updated"));
        foreach (var text in outbox.Concat(audit))
        {
            Assert.DoesNotContain(HiddenStreet, text);
            Assert.DoesNotContain(HiddenPhone, text);
            Assert.DoesNotContain(PlaceDescription, text);
            Assert.DoesNotContain("Jane Q. Doe", text);
        }
    }

    [Fact]
    public async Task Delete_needs_the_supervisory_permission_and_hides_the_order_until_restored()
    {
        var victim = await CreateNameAsync("Doe", "Deleted");
        var created = await CreateOrderAsync(await CreateNameAsync("Roe", "Deleted"), victim);

        ActWith(RecordsClerk);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new SoftDeleteProtectionOrderCommand(created.Id, "Wrong person")));

        ActWith(Supervisor);
        await Send(new SoftDeleteProtectionOrderCommand(created.Id, "Entered on the wrong person"));
        Assert.Null(await Send(new GetProtectionOrderByIdQuery(created.Id)));
        Assert.Empty(await OnNameAsync(victim));

        await Send(new RestoreProtectionOrderCommand(created.Id));
        Assert.NotNull(await Send(new GetProtectionOrderByIdQuery(created.Id)));
    }

    [Fact]
    public async Task The_edit_lock_keeps_a_second_editor_out()
    {
        var created = await CreateOrderAsync(await CreateNameAsync("Roe", "Lock"), await CreateNameAsync("Doe", "Lock"));
        ActWith(RecordsClerk);
        await Send(new AcquireProtectionOrderLockCommand(created.Id));

        ActAs(UserB, AgencyA);
        ActWith(Officer);
        await Assert.ThrowsAsync<DomainException>(() => Send(new AcquireProtectionOrderLockCommand(created.Id)));

        ActAs(UserA, AgencyA);
        ActWith(RecordsClerk);
        await Send(new ReleaseProtectionOrderLockCommand(created.Id));
        Assert.False((await Send(new GetProtectionOrderByIdQuery(created.Id)))!.IsLocked);
    }

    [Fact]
    public async Task A_save_over_a_newer_version_is_refused_and_the_confidential_details_do_not_move_it()
    {
        var restrained = await CreateNameAsync("Roe", "Version");
        var victim = await CreateNameAsync("Doe", "Version");
        var created = await CreateOrderAsync(restrained, victim);
        ActWith(RecordsClerk);
        var read = (await Send(new GetProtectionOrderByIdQuery(created.Id)))!;
        Assert.NotEqual(Guid.Empty, read.Version);

        await AddConfidentialDetailsAsync(created.Id);
        Assert.Equal(read.Version, (await Send(new GetProtectionOrderByIdQuery(created.Id)))!.Version);

        // A party change alone (another table) moves the version.
        var edit = await DetailsAsync(restrained, victim) with
        {
            Parties = read.Parties.Select(p => new ProtectionOrderPartyInput(p.Id, p.Role, p.NameId, p.Role == ProtectionOrderPartyRole.Protected ? "J. Doe" : null, p.RelationshipId)).ToList(),
            Places = read.Places.Select(p => new ProtectionOrderPlaceInput(p.Id, p.Kind, p.MinimumDistance, p.DistanceUnit)).ToList(),
        };
        await Send(new UpdateProtectionOrderCommand(created.Id, edit, read.Version));
        var after = (await Send(new GetProtectionOrderByIdQuery(created.Id)))!;
        Assert.NotEqual(read.Version, after.Version);

        var stale = await Assert.ThrowsAsync<RecordVersionConflictException>(() => Send(new UpdateProtectionOrderCommand(created.Id, edit, read.Version)));
        Assert.Contains("protection order", stale.Message);
    }

    [Fact]
    public async Task The_audit_log_finds_an_order_by_number_and_links_it_only_for_a_reader_of_orders()
    {
        var created = await CreateOrderAsync(await CreateNameAsync("Roe", "Logs"), await CreateNameAsync("Doe", "Logs"));
        var command = RolePermissions.For(RoleNames.Command);

        ActWith(command);
        var rows = (await Send(new GetJurisdictionAuditLogsQuery(new AuditLogSearchRequest(RecordNumber: created.RecordNumber)))).Items;
        Assert.NotEmpty(rows);
        Assert.All(rows, r => Assert.Equal("ProtectionOrder", r.RecordType));
        Assert.Contains(rows, r => r.NavigationUrl == $"/app/protection-orders/by-number/{created.RecordNumber}");

        ActWith(new HashSet<string>(command.Where(p => p != Permissions.ProtectionOrderRead)));
        rows = (await Send(new GetJurisdictionAuditLogsQuery(new AuditLogSearchRequest(RecordType: "ProtectionOrder")))).Items;
        Assert.NotEmpty(rows);
        Assert.All(rows, r => Assert.Null(r.NavigationUrl));
    }

    [Fact]
    public async Task An_order_naming_both_people_that_another_user_has_open_stops_the_merge_like_any_other()
    {
        var restrained = await CreateNameAsync("Roe", "Open");
        var victim = await CreateNameAsync("Doe", "Open");
        ActAs(UserB, AgencyB);
        var created = await CreateOrderAsync(restrained, victim);
        ActWith(RecordsClerk);
        await Send(new AcquireProtectionOrderLockCommand(created.Id));

        ActAs(UserA, AgencyA);
        ActWith(Supervisor);
        var refused = await Assert.ThrowsAsync<DomainException>(() => Send(new MergeNamesCommand(restrained, victim, [], "Same person")));
        Assert.Equal("record.locked", refused.Code);
        Assert.Contains("another agency", refused.Message);
        Assert.DoesNotContain("order", refused.Message, StringComparison.OrdinalIgnoreCase);
    }

    // ---- History (roadmap 1.18, PR 3) ----

    [Fact]
    public async Task An_officer_records_service_and_the_order_reads_served_on_the_name_record_too()
    {
        var victim = await CreateNameAsync("Doe", "Served");
        var created = await CreateOrderAsync(await CreateNameAsync("Roe", "Served"), victim);

        ActWith(new HashSet<string>(Officer.Where(p => p != Permissions.ProtectionOrderServe)));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new RecordProtectionOrderServiceCommand(created.Id,
            new(null, ProtectionOrderServiceOutcome.Served, AgencyToday(), ServedByUserId: UserA))));

        ActWith(Officer);
        var method = (await Send(new GetProtectionOrderOptionsQuery())).ServiceMethods.Single(m => m.Value == "InPerson").Id;
        await Send(new RecordProtectionOrderServiceCommand(created.Id,
            new(null, ProtectionOrderServiceOutcome.Served, AgencyToday(), new TimeOnly(14, 5), method, ServedByUserId: UserA, Place: "County jail lobby")));

        var order = (await Send(new GetProtectionOrderByIdQuery(created.Id)))!;
        Assert.Equal(ProtectionOrderServiceState.Served, order.ServiceState);
        var entry = Assert.Single(order.History.Service);
        Assert.Equal("In person", entry.MethodLabel);
        Assert.Equal(ProtectionOrderServiceState.Served, Assert.Single(await OnNameAsync(victim)).ServiceState);

        // Another agency's user is not a user of this agency.
        await Assert.ThrowsAsync<DomainException>(() => Send(new RecordProtectionOrderServiceCommand(created.Id,
            new(null, ProtectionOrderServiceOutcome.Served, AgencyToday(), ServedByUserId: Guid.NewGuid()))));
    }

    [Fact]
    public async Task An_unserved_temporary_ex_parte_order_says_the_law_needs_service()
    {
        ActWith(RecordsClerk);
        var created = await CreateOrderAsync(await CreateNameAsync("Roe", "ExParte"), await CreateNameAsync("Doe", "ExParte"),
            expiresInDays: 14, typeValue: TexasProtectionOrderTypes.TemporaryExParte);

        var sentence = (await Send(new GetProtectionOrderByIdQuery(created.Id)))!.StatusSentence;
        Assert.Contains("Penal Code 25.07(a)", sentence);

        await Send(new RecordProtectionOrderServiceCommand(created.Id,
            new(null, ProtectionOrderServiceOutcome.Served, AgencyToday(), ServedByText: "Constable, Precinct 2")));
        Assert.DoesNotContain("25.07(a)", (await Send(new GetProtectionOrderByIdQuery(created.Id)))!.StatusSentence);
    }

    [Fact]
    public async Task A_termination_ends_the_order_everywhere_and_a_withdrawn_one_brings_it_back()
    {
        var victim = await CreateNameAsync("Doe", "Vacated");
        var created = await CreateOrderAsync(await CreateNameAsync("Roe", "Vacated"), victim);
        ActWith(RecordsClerk);

        var termination = await Send(new TerminateProtectionOrderCommand(created.Id,
            new(ProtectionOrderTerminationKind.Vacated, AgencyToday(), AgencyToday(), ProtectionOrderSource.CourtOrClerk, "County Court at Law No. 2")));

        var order = (await Send(new GetProtectionOrderByIdQuery(created.Id)))!;
        Assert.Equal(ProtectionOrderStatus.Terminated, order.Status);
        Assert.False(order.InForce);
        Assert.Contains("vacated from", order.StatusSentence);
        Assert.Contains((await Send(new GetProtectionOrdersPageQuery(Statuses: [ProtectionOrderStatusFilter.Terminated]))).Items, i => i.Id == created.Id);
        Assert.DoesNotContain((await Send(new GetProtectionOrdersPageQuery(Statuses: [ProtectionOrderStatusFilter.InForce]))).Items, i => i.Id == created.Id);
        Assert.False(Assert.Single(await OnNameAsync(victim)).InForce);

        await Send(new WithdrawProtectionOrderTerminationCommand(created.Id, termination, "The notice was for another case"));
        order = (await Send(new GetProtectionOrderByIdQuery(created.Id)))!;
        Assert.Equal(ProtectionOrderStatus.InEffect, order.Status);
        Assert.NotNull(Assert.Single(order.History.Terminations).Withdrawal);
    }

    [Fact]
    public async Task An_expiry_change_keeps_the_old_expiry_and_does_not_move_the_edit_version()
    {
        var created = await CreateOrderAsync(await CreateNameAsync("Roe", "Extended"), await CreateNameAsync("Doe", "Extended"));
        ActWith(RecordsClerk);
        var before = (await Send(new GetProtectionOrderByIdQuery(created.Id)))!;

        var advisories = await Send(new ChangeProtectionOrderExpiryCommand(created.Id, new(
            new ProtectionOrderExpiry(ProtectionOrderExpiryKind.Date, before.IssuedOn.AddDays(200)),
            ProtectionOrderExpiryChangeReason.CourtExtended, AgencyToday(), ProtectionOrderSource.CourtOrClerk, "Extended at hearing")));

        Assert.Contains(advisories, a => a.Code == "expiry-after-statutory-range");
        var after = (await Send(new GetProtectionOrderByIdQuery(created.Id)))!;
        Assert.Equal(before.IssuedOn.AddDays(200), after.ExpiresOn);
        Assert.Equal(before.ExpiresOn, Assert.Single(after.History.ExpiryChanges).PreviousExpiresOn);
        Assert.Equal(before.Version, after.Version);
    }

    [Fact]
    public async Task Custody_notices_show_on_the_name_record_and_modifications_wait_for_service()
    {
        var victim = await CreateNameAsync("Doe", "Custody");
        var created = await CreateOrderAsync(await CreateNameAsync("Roe", "Custody"), victim);
        ActWith(RecordsClerk);
        var today = AgencyToday();

        await Send(new RecordProtectionOrderServiceCommand(created.Id,
            new(null, ProtectionOrderServiceOutcome.Served, today.AddDays(-1), ServedByUserId: UserA)));
        await Send(new RecordProtectionOrderModificationCommand(created.Id,
            new(today, today, ProtectionOrderSource.CourtOrClerk, "County Court at Law No. 2", "Stay-away distance raised")));
        await Send(new RecordProtectionOrderCustodyNoticeCommand(created.Id,
            new(ProtectionOrderCustodyKind.Confined, today.AddDays(-1), today, ProtectionOrderSource.OtherAgency)));

        var onName = Assert.Single(await OnNameAsync(victim));
        Assert.Equal(ProtectionOrderServiceState.ModificationNotServed, onName.ServiceState);
        Assert.Equal(ProtectionOrderCustodyKind.Confined, onName.Custody!.Kind);
        Assert.Single((await Send(new GetProtectionOrderByIdQuery(created.Id)))!.History.Modifications);
    }

    [Fact]
    public async Task Related_orders_show_from_both_sides_and_never_reach_another_agency()
    {
        var restrained = await CreateNameAsync("Roe", "Mutual");
        var victim = await CreateNameAsync("Doe", "Mutual");
        var first = await CreateOrderAsync(restrained, victim);
        var second = await CreateOrderAsync(victim, restrained);
        ActAs(UserB, AgencyB);
        var elsewhere = await CreateOrderAsync(restrained, victim);

        ActAs(UserA, AgencyA);
        ActWith(RecordsClerk);
        await Send(new LinkRelatedProtectionOrderCommand(first.Id, new(second.Id, ProtectionOrderRelationKind.OtherSideOf)));
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new LinkRelatedProtectionOrderCommand(first.Id,
            new(elsewhere.Id, ProtectionOrderRelationKind.Related))));
        Assert.Equal("The other protection order was not found.", refused.Message);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new TerminateProtectionOrderCommand(first.Id,
            new(ProtectionOrderTerminationKind.Superseded, AgencyToday(), AgencyToday(), ProtectionOrderSource.CourtOrClerk, SupersedingOrderId: elsewhere.Id))));

        var outgoing = Assert.Single((await Send(new GetProtectionOrderByIdQuery(first.Id)))!.History.RelatedOrders);
        Assert.False(outgoing.Incoming);
        Assert.Equal(second.RecordNumber, outgoing.OtherRecordNumber);
        var incoming = Assert.Single((await Send(new GetProtectionOrderByIdQuery(second.Id)))!.History.RelatedOrders);
        Assert.True(incoming.Incoming);
        Assert.Equal(first.RecordNumber, incoming.OtherRecordNumber);
    }

    [Fact]
    public async Task The_incident_link_needs_the_incident_permission_and_is_never_cleared_by_someone_without_it()
    {
        var created = await CreateOrderAsync(await CreateNameAsync("Roe", "Linked"), await CreateNameAsync("Doe", "Linked"));
        var incident = await CreateIncidentAsync();
        ActWith(RecordsClerk);
        await Send(new LinkProtectionOrderRecordsCommand(created.Id, incident, null));
        Assert.Equal(incident, (await Send(new GetProtectionOrderByIdQuery(created.Id)))!.LinkedIncident!.Id);

        // A records clerk without incident.read sees no link and cannot clear it.
        var noIncidents = new HashSet<string>(RecordsClerk.Where(p => p != Permissions.IncidentRead));
        ActWith(noIncidents);
        Assert.Null((await Send(new GetProtectionOrderByIdQuery(created.Id)))!.LinkedIncident);
        await Send(new LinkProtectionOrderRecordsCommand(created.Id, null, null));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new LinkProtectionOrderRecordsCommand(created.Id, Guid.NewGuid(), null)));
        ActWith(RecordsClerk);
        Assert.NotNull((await Send(new GetProtectionOrderByIdQuery(created.Id)))!.LinkedIncident);

        // Another agency's incident is not found.
        ActAs(UserB, AgencyB);
        var theirs = await CreateIncidentAsync();
        ActAs(UserA, AgencyA);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new LinkProtectionOrderRecordsCommand(created.Id, theirs, null)));
    }

    [Fact]
    public async Task History_changes_reach_the_audit_trail_by_kind_and_with_their_text_only_in_the_values()
    {
        var created = await CreateOrderAsync(await CreateNameAsync("Roe", "Trail"), await CreateNameAsync("Doe", "Trail"));
        ActWith(RecordsClerk);
        var today = AgencyToday();
        await Send(new RecordProtectionOrderServiceCommand(created.Id, new(null, ProtectionOrderServiceOutcome.Served, today,
            ServedByText: "Deputy Ortiz", Place: "Kitchen of 9 Hidden Way", Notes: "Victim present")));
        await Send(new RecordProtectionOrderCustodyNoticeCommand(created.Id,
            new(ProtectionOrderCustodyKind.Released, today, today, ProtectionOrderSource.OtherAgency, "Released on bond to his sister")));

        await using var db = CreateDb();
        var rows = await db.AuditLogReadModels.IgnoreQueryFilters()
            .Where(a => a.AggregateId == created.Id).Select(a => new { a.Message, a.Payload }).ToListAsync();
        var outbox = await db.OutboxMessages.Where(o => o.AggregateId == created.Id).Select(o => o.Content).ToListAsync();

        Assert.Contains(rows, r => r.Message.Contains("Protection order service entry recorded."));
        Assert.Contains(rows, r => r.Message.Contains("Protection order custody notice recorded."));
        string[] typed = ["Ortiz", "Hidden Way", "Victim present", "sister"];
        foreach (var text in rows.Select(r => r.Message + " " + AuditLogValues.WithoutValues(r.Payload)).Concat(outbox))
            foreach (var secret in typed)
                Assert.DoesNotContain(secret, text);

        // The values are shown to who may read the order (1.4, "Old and new values"), but for where it was served: that can be a protected person's
        // address, which the order itself shows with its confidential details alone (D11).
        ActWith(new HashSet<string>([.. RecordsClerk.Where(p => p != Permissions.ProtectionOrderConfidential), Permissions.AuditRead]));
        var shown = string.Join('\n', (await Send(new GetJurisdictionAuditLogsQuery(new AuditLogSearchRequest(RecordNumber: created.RecordNumber)))).Items.Select(r => r.Payload));
        Assert.All(typed.Except(["Hidden Way"]), t => Assert.Contains(t, shown));
        Assert.DoesNotContain("Hidden Way", shown);
        Assert.Contains("""{"Field":"Place","Withheld":true}""", shown);
        ActWith(new HashSet<string>([.. RecordsClerk, Permissions.ProtectionOrderConfidential, Permissions.AuditRead]));
        shown = string.Join('\n', (await Send(new GetJurisdictionAuditLogsQuery(new AuditLogSearchRequest(RecordNumber: created.RecordNumber)))).Items.Select(r => r.Payload));
        Assert.Contains("Hidden Way", shown);
    }

    [Fact]
    public async Task A_place_of_service_at_the_victims_home_is_read_only_with_the_confidential_details()
    {
        var created = await CreateOrderAsync(await CreateNameAsync("Roe", "Kitchen"), await CreateNameAsync("Doe", "Kitchen"));
        await AddConfidentialDetailsAsync(created.Id);
        ActWith(Officer);
        await Send(new RecordProtectionOrderServiceCommand(created.Id, new(null, ProtectionOrderServiceOutcome.Served, AgencyToday(),
            ServedByUserId: UserA, Place: "Front porch, " + HiddenStreet.ToUpperInvariant())));

        // The officer who recorded it sees what they wrote: withholding it from them would tell them it matched.
        var own = Assert.Single((await Send(new GetProtectionOrderByIdQuery(created.Id)))!.History.Service);
        Assert.Equal("Front porch, " + HiddenStreet.ToUpperInvariant(), own.Place);
        Assert.False(own.PlaceWithheld);

        // Any other reader without the confidential details has it withheld.
        ActAs(UserB, AgencyA);
        var seen = Assert.Single((await Send(new GetProtectionOrderByIdQuery(created.Id)))!.History.Service);
        Assert.Null(seen.Place);
        Assert.True(seen.PlaceWithheld);

        ActAs(UserA, AgencyA);
        ActWith(RecordsClerk);
        var confidential = (await Send(new GetProtectionOrderConfidentialDetailsQuery(created.Id)))!;
        Assert.Contains(HiddenStreet.ToUpperInvariant(), Assert.Single(confidential.ServicePlaces).Place);
    }

    [Fact]
    public async Task The_served_filter_agrees_with_the_orders_service_state()
    {
        var restrained = await CreateNameAsync("Roe", "Served");
        var victim = await CreateNameAsync("Doe", "Served");
        var today = AgencyToday();
        ProtectionOrderServiceInput Served(Guid? modificationId = null) =>
            new(modificationId, ProtectionOrderServiceOutcome.Served, today, ServedByUserId: UserA);

        var nothing = await CreateOrderAsync(restrained, victim);
        var attempted = await CreateOrderAsync(restrained, victim);
        var served = await CreateOrderAsync(restrained, victim);
        var modified = await CreateOrderAsync(restrained, victim);
        var modifiedServed = await CreateOrderAsync(restrained, victim);
        var withdrawn = await CreateOrderAsync(restrained, victim);
        var modificationWithdrawn = await CreateOrderAsync(restrained, victim);

        ActWith(RecordsClerk);
        await Send(new RecordProtectionOrderServiceCommand(attempted.Id, new(null, ProtectionOrderServiceOutcome.NotServed, today, ServedByText: "Constable")));
        await Send(new RecordProtectionOrderServiceCommand(served.Id, Served()));
        foreach (var id in new[] { modified.Id, modifiedServed.Id })
        {
            await Send(new RecordProtectionOrderServiceCommand(id, Served()));
            var modification = await Send(new RecordProtectionOrderModificationCommand(id, new(today, today, ProtectionOrderSource.CourtOrClerk, Summary: "Distance raised")));
            if (id == modifiedServed.Id)
                await Send(new RecordProtectionOrderServiceCommand(id, Served(modification)));
        }
        // The original served, then a modification recorded and withdrawn: the original is the version again, so served.
        await Send(new RecordProtectionOrderServiceCommand(modificationWithdrawn.Id, Served()));
        var mistaken = await Send(new RecordProtectionOrderModificationCommand(modificationWithdrawn.Id,
            new(today, today, ProtectionOrderSource.CourtOrClerk, Summary: "Entered on the wrong order")));
        await Send(new WithdrawProtectionOrderModificationCommand(modificationWithdrawn.Id, mistaken, "Wrong order"));
        var entry = await Send(new RecordProtectionOrderServiceCommand(withdrawn.Id, Served()));
        await Send(new WithdrawProtectionOrderServiceCommand(withdrawn.Id, entry, "Wrong order"));

        async Task<HashSet<Guid>> ListAsync(bool servedOnly) => (await Send(new GetProtectionOrdersPageQuery(NameId: victim, Served: servedOnly)))
            .Items.Select(o => o.Id).ToHashSet();
        var all = new[] { nothing, attempted, served, modified, modifiedServed, withdrawn, modificationWithdrawn };
        var states = new Dictionary<Guid, ProtectionOrderServiceState>();
        foreach (var order in all)
            states[order.Id] = (await Send(new GetProtectionOrderByIdQuery(order.Id)))!.ServiceState;

        Assert.Equal(all.Where(o => states[o.Id] == ProtectionOrderServiceState.Served).Select(o => o.Id).ToHashSet(), await ListAsync(true));
        Assert.Equal(all.Where(o => states[o.Id] != ProtectionOrderServiceState.Served).Select(o => o.Id).ToHashSet(), await ListAsync(false));
        Assert.Equal(new HashSet<Guid> { served.Id, modifiedServed.Id, modificationWithdrawn.Id }, await ListAsync(true));
        Assert.Equal(ProtectionOrderServiceState.ModificationNotServed, states[modified.Id]);
    }
}
