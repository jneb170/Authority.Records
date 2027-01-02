using Infrastructure.IntegrationTests.MasterIndices;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.History;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Names.Commands.AcquireNameLock;
using Modules.Records.Application.Names.Commands.RecordNameDescriptors;
using Modules.Records.Application.Names.Merging.Commands.MergeNames;
using Modules.Records.Application.Names.Merging.Commands.UnmergeName;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.History;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Interfaces;

namespace Infrastructure.IntegrationTests.CourtOrderRegister;

/// <summary>
/// What the own fields of a name record show once an order has taken, closed or opened what their history says (roadmap 1.29, D12; PR 2b-2a): the newest of what is
/// left, for every field of the catalog and not only the five descriptors (<see cref="CourtOrderDescriptionTests"/>).
/// </summary>
public sealed class CourtOrderNameFieldsShownTests : CourtOrderPersonForgottenHarness
{
    private const string OwnPhone = "806-555-0142", GivenPhone = "806-555-0177";

    private static SourceReport Arrest(Guid id) => new(InvolvementOwnerTypes.Arrest, id);
    private static SourceReport Incident(Guid id) => new(InvolvementOwnerTypes.Incident, id);

    /// <summary>
    /// Writes values on a name as a save does, which keeps what was there before, and has the report give them. Until an edit can name its report (PR 2b-3) only a merge
    /// gives most of these fields one.
    /// </summary>
    private async Task GiveAsync(Guid nameId, SourceReport? report, params (string Property, object? Value)[] values)
    {
        List<Guid> before;
        await using (var db = CreateDb())
        {
            before = await db.IndexFacts.Select(f => f.Id).ToListAsync();
            var entry = db.Entry(await db.Names.SingleAsync(n => n.Id == nameId));
            foreach (var (property, value) in values)
                entry.Property(property).CurrentValue = value;
            await db.SaveChangesAsync();
        }
        if (report is null)
            return;
        await using var after = CreateDb();
        Assert.Equal(values.Select(v => NameFieldsShown.FieldOf(v.Property)).Distinct().Count(), await after.IndexFacts
            .Where(f => !before.Contains(f.Id) && f.Kind != IndexFactKinds.First)
            .ExecuteUpdateAsync(s => s.SetProperty(f => f.SourceOwnerType, report.OwnerType).SetProperty(f => f.SourceOwnerId, report.OwnerId).SetProperty(f => f.Origin, IndexFactOrigins.Report)));
    }

    private async Task<List<IndexFact>> FactsOfAsync(Guid nameId)
    {
        await using var db = CreateDb();
        return await db.IndexFacts.AsNoTracking().Where(f => f.SubjectId == nameId).OrderBy(f => f.RecordedAtUtc).ToListAsync();
    }

    private async Task<string?> PhoneOfAsync(Guid nameId) => (await NameAsync(nameId)).PrimaryPhone;

    private async Task<int> PairsOfAsync(Guid nameId)
    {
        await using var db = CreateDb();
        return await db.NameDuplicateCandidates.CountAsync(c => c.FirstNameId == nameId || c.SecondNameId == nameId);
    }

    /// <summary>An arrest of somebody, and another person whom it told of.</summary>
    private async Task<(Record Arrest, Guid Third)> ToldOfAsync()
    {
        var r = await ArrestAsync();
        await WithoutTextAsync(r.IncidentId);
        return (r, await CreateNameAsync("Harbinger", "Odalys", new DateTime(1971, 2, 3)));
    }

    /// <summary>Two values for every property of a name that keeps a history, but what kind of name it is.</summary>
    private async Task<(string Property, object? Own, object? Given)[]> EveryFieldAsync() =>
    [
        (nameof(Name.LastOrBusinessName), "Harbinger", "Harbour"), (nameof(Name.FirstName), "Odalys", "Odette"), (nameof(Name.MiddleName), null, "Quill"),
        (nameof(Name.SuffixId), Guid.NewGuid(), null), (nameof(Name.SexId), Guid.NewGuid(), Guid.NewGuid()), (nameof(Name.RaceId), null, Guid.NewGuid()),
        (nameof(Name.EthnicityId), Guid.NewGuid(), Guid.NewGuid()), (nameof(Name.DateOfBirth), new DateTime(1971, 2, 3), new DateTime(1972, 3, 4)),
        (nameof(Name.PlaceOfBirth), "Lubbock", "Amarillo"), (nameof(Name.IsCitizen), true, false), (nameof(Name.DeceasedDate), null, new DateTime(2026, 1, 2)),
        (nameof(Name.IsUnidentified), false, true), (nameof(Name.DriversLicenseNumber), "12345678", "87654321"), (nameof(Name.DriversLicenseStateId), Guid.NewGuid(), null),
        (nameof(Name.SocialSecurityNumber), "123-45-6789", "987-65-4321"), (nameof(Name.FbiNumber), "730114KB6", "730114KB7"), (nameof(Name.LocalNumber), null, "L-17"),
        (nameof(Name.FingerprintClassification), "12 M 9", "13 M 9"), (nameof(Name.ModusOperandi), "Pries the rear door.", "Breaks the front window."),
        (nameof(Name.PrimaryPhone), OwnPhone, GivenPhone), (nameof(Name.PrimaryPhoneExtension), "12", null), (nameof(Name.WorkPhone), null, "806-555-0101"),
        (nameof(Name.WorkPhoneExtension), null, "7"), (nameof(Name.OtherPhone), "806-555-0102", null), (nameof(Name.OtherPhoneExtension), "3", null),
        (nameof(Name.PrimaryLocationId), await CreateLocationAsync("Main St"), await CreateLocationAsync("Oak St")), (nameof(Name.SecondaryLocationId), null, await CreateLocationAsync("Elm St")),
        (nameof(Name.OrganizationTypeCode), "BANK", "CHURCH"), (nameof(Name.ClosedOn), new DateOnly(2025, 5, 6), new DateOnly(2026, 5, 6)),
        (nameof(Name.HeightInches), 70, 71), (nameof(Name.WeightLbs), 160, 185), (nameof(Name.HairColorId), Guid.NewGuid(), Guid.NewGuid()),
        (nameof(Name.EyeColorId), null, Guid.NewGuid()), (nameof(Name.SkinToneId), Guid.NewGuid(), Guid.NewGuid()),
    ];

    private static void AssertShows(IEnumerable<(string Property, object? Value)> values, Name name) =>
        Assert.Equal(values, values.Select(v => (v.Property, IndexFactField.Read(name, v.Property))));

    [Fact]
    public async Task Every_field_goes_back_to_what_it_said_before_the_removed_arrest_gave_another_value()
    {
        var (r, third) = await ToldOfAsync();
        var fields = await EveryFieldAsync();
        Assert.Equal(IndexFactCatalog.Of(typeof(Name)).SelectMany(f => f.Parts).Select(p => p.Property).Where(p => p != nameof(Name.NameType)).Order(StringComparer.Ordinal),
            fields.Select(f => f.Property).Order(StringComparer.Ordinal));
        await GiveAsync(third, null, [.. fields.Select(f => (f.Property, f.Own))]);
        await GiveAsync(third, Arrest(r.ArrestId), [.. fields.Select(f => (f.Property, f.Given))]);
        var own = (await FactsOfAsync(third)).Where(f => f.SourceOwnerId is null).Select(f => f.Id).ToList();
        AssertShows(fields.Select(f => (f.Property, f.Given)), await NameAsync(third));
        await Send(new AcquireNameLockCommand(third));
        var was = await NameAsync(third);
        BackUp();

        await CarryOutAsync(await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId)));
        await ShowsItsOwnAsync();

        // And so after a restore, with nobody signed in.
        await RestoreAsync();
        AssertShows(fields.Select(f => (f.Property, f.Given)), await NameAsync(third));
        Assert.Equal(1, (await CheckAsync()).RemovedAgain);
        await ShowsItsOwnAsync();

        async Task ShowsItsOwnAsync()
        {
            var name = await NameAsync(third);
            AssertShows(fields.Select(f => (f.Property, f.Own)), name);
            Assert.NotEqual(was.ContentVersion, name.ContentVersion); // a form that was open shows what went
            Assert.Equal((null, null), (name.LockedByUserId, name.LockedAtUtc));
            Assert.Equal(own.Order(), (await FactsOfAsync(third)).Select(f => f.Id).Order()); // the history says nothing of the change (D15)
            await using var db = CreateDb();
            var row = await db.NameReadModels.IgnoreQueryFilters().SingleAsync(n => n.Id == third);
            Assert.Equal(("Harbinger", OwnPhone, "123-45-6789", 160), (row.LastOrBusinessName, row.PrimaryPhone, row.SocialSecurityNumber, row.WeightLbs));
        }
    }

    /// <summary>Nothing says that the field was emptied (D15), and an edit that fills it again does not say that the record was made with what went.</summary>
    [Fact]
    public async Task What_the_removed_arrest_alone_gave_is_blank_and_comes_back_with_no_later_edit()
    {
        var (r, third) = await ToldOfAsync();
        await GiveAsync(third, Arrest(r.ArrestId), (nameof(Name.PrimaryPhone), GivenPhone), (nameof(Name.IsUnidentified), true));

        await CarryOutAsync(await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId)));

        var name = await NameAsync(third);
        Assert.Equal((null, false), (name.PrimaryPhone, name.IsUnidentified));
        Assert.Empty(await FactsOfAsync(third));
        await GiveAsync(third, null, (nameof(Name.PrimaryPhone), OwnPhone));
        Assert.Equal((IndexFactKinds.Filled, $$"""{"number":"{{OwnPhone}}"}"""), Assert.Single((await FactsOfAsync(third)).Select(f => (f.Kind, f.Value!))));
        Assert.Empty(await TracesAsync([GivenPhone]));
    }

    [Fact]
    public async Task What_somebody_typed_since_stays_and_so_does_the_version_of_the_record()
    {
        var (r, third) = await ToldOfAsync();
        await GiveAsync(third, Arrest(r.ArrestId), (nameof(Name.PrimaryPhone), GivenPhone), (nameof(Name.PlaceOfBirth), "Amarillo"));
        await GiveAsync(third, null, (nameof(Name.PrimaryPhone), OwnPhone), (nameof(Name.PlaceOfBirth), "Lubbock"));
        var was = await NameAsync(third);

        await CarryOutAsync(await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId)));

        var name = await NameAsync(third);
        Assert.Equal((OwnPhone, "Lubbock", was.ContentVersion), (name.PrimaryPhone, name.PlaceOfBirth, name.ContentVersion));
    }

    [Fact]
    public async Task Somebody_taken_out_of_a_report_no_longer_shows_what_it_gave_them_and_the_others_on_it_do()
    {
        var (incident, person, other) = await SuspectOnlyAsync();
        foreach (var name in new[] { person, other })
        {
            await GiveAsync(name, null, (nameof(Name.PrimaryPhone), OwnPhone));
            await GiveAsync(name, Incident(incident), (nameof(Name.PrimaryPhone), GivenPhone));
        }

        var order = await TakingOutAsync(incident, person);
        await ReadTextsAsync(order);
        await CarryOutAsync(order);

        Assert.Equal((OwnPhone, GivenPhone), (await PhoneOfAsync(person), await PhoneOfAsync(other)));
    }

    [Theory]
    [InlineData(CourtOrders.DeleteRow, OwnPhone)]
    [InlineData(CourtOrders.KeepRow, GivenPhone)]
    public async Task In_a_mistaken_identity_somebody_else_keeps_or_loses_what_the_arrest_gave_them_as_the_clerk_decides(string decision, string shown)
    {
        var (r, third) = await ToldOfAsync();
        await GiveAsync(third, null, (nameof(Name.PrimaryPhone), OwnPhone));
        await GiveAsync(third, Arrest(r.ArrestId), (nameof(Name.PrimaryPhone), GivenPhone));
        var order = await MistakenAsync();
        var line = await LineAsync(order, r.ArrestId, r.NameId, await RealAsync());
        await DecideAsync(order, line, (Assert.Single((await RowsAsync(order, line)).Rows).RowId, decision));
        await ConfirmAsync(order);

        await CarryOutAsync(order);

        Assert.Equal(shown, await PhoneOfAsync(third));
    }

    /// <summary>
    /// A record from before the history began, of which only the undone merge says what it went back to: the merge goes with the person who was merged into it by mistake,
    /// and the value is its own. Where the removed arrest had given it, it goes all the same.
    /// </summary>
    [Theory]
    [InlineData(false, OwnPhone)]
    [InlineData(true, null)]
    public async Task What_an_undone_merge_gave_back_stays_when_the_merge_goes_unless_the_removed_arrest_gave_it(bool ofArrest, string? shown)
    {
        var (r, third) = await ToldOfAsync();
        await GiveAsync(r.NameId, null, (nameof(Name.PrimaryPhone), GivenPhone));
        await GiveAsync(third, ofArrest ? Arrest(r.ArrestId) : null, (nameof(Name.PrimaryPhone), OwnPhone));
        var merge = (await Send(new MergeNamesCommand(third, r.NameId, [NameMergeFields.PrimaryPhone], "Same person: fingerprints match"))).MergeId;
        await Send(new UnmergeNameCommand(merge, "Different people after all"));
        await DeliverOutboxAsync();
        await using (var db = CreateDb())
            await db.IndexFacts.Where(f => f.SubjectId == third && f.Kind != IndexFactKinds.Unmerged).ExecuteDeleteAsync();
        Assert.Equal((IndexFactKinds.Unmerged, ofArrest ? r.ArrestId : null), Assert.Single((await FactsOfAsync(third)).Select(f => (f.Kind, f.SourceOwnerId))));

        await CarryOutAsync(await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.IncidentRecord, r.IncidentId), (CourtOrders.NameRecord, r.NameId)));

        Assert.Empty(await FactsOfAsync(third));
        Assert.Equal(shown, await PhoneOfAsync(third));
    }

    /// <summary>Two records of a pair that only the number of a removed arrest made one: that they were matched would say that they had it.</summary>
    [Fact]
    public async Task Records_that_were_matched_on_what_the_removed_arrest_gave_are_matched_no_longer()
    {
        var (r, third) = await ToldOfAsync();
        var fourth = await CreateNameAsync("Wexcombe", "Tamsin", new DateTime(1988, 7, 6), ssn: "123-45-6789");
        await GiveAsync(third, Arrest(r.ArrestId), (nameof(Name.SocialSecurityNumber), "123-45-6789"));
        await DeliverOutboxAsync();
        await RunNameDuplicateScanAsync();
        Assert.Equal(1, await PairsOfAsync(fourth));

        await CarryOutAsync(await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId)));

        Assert.Equal((0, null), (await PairsOfAsync(fourth), (await NameAsync(third)).SocialSecurityNumber));
    }

    // ---- Whoever takes a wrongly named person's place ----

    /// <summary>
    /// What the arrest told of somebody else is moved to whoever was arrested: their name shows it where it is the newest, and the arrest's own copy of them, and the
    /// report's, say what their name does.
    /// </summary>
    [Fact]
    public async Task Whoever_was_arrested_shows_the_description_they_are_given_where_it_is_the_newest()
    {
        var (r, third) = await ToldOfAsync();
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Arrest, r.ArrestId, r.NameId, await RoleAsync(PicklistTypes.NameInvolvementRole, "Suspect")));
        var real = await RealAsync();
        await DescribeAsync(real, -400, 69, 160, null);
        await DescribeAsync(real, -10, 70, null, null);
        await DescribeAsync(third, -30, 71, 185, Arrest(r.ArrestId));
        var order = await MistakenAsync();
        var line = await LineAsync(order, r.ArrestId, r.NameId, real);
        await DecideAsync(order, line, [.. (await RowsAsync(order, line)).Rows.Select(d => (d.RowId, CourtOrders.MoveRow))]);
        await ConfirmAsync(order);
        BackUp();
        var was = await NameAsync(real);

        await CarryOutAsync(order);
        await ShowsAsync();

        await RestoreAsync();
        Assert.Equal(1, (await CheckAsync()).RemovedAgain);
        await ShowsAsync();

        async Task ShowsAsync()
        {
            var name = await NameAsync(real);
            Assert.Equal((70, 185), (name.HeightInches, name.WeightLbs)); // of the height they have a newer one
            Assert.NotEqual(was.ContentVersion, name.ContentVersion);
            Assert.Equal((null, null), ((await NameAsync(third)).HeightInches, (await NameAsync(third)).WeightLbs));
            await using var db = CreateDb();
            Assert.Equal(185, (await db.NameReadModels.IgnoreQueryFilters().SingleAsync(n => n.Id == real)).WeightLbs);
            Assert.Equal([(real, 185)], (await db.ArrestNameSnapshots.IgnoreQueryFilters().Where(s => s.ArrestId == r.ArrestId).Select(s => new { s.SourceNameId, s.WeightLbs }).ToListAsync()).Select(s => (s.SourceNameId!.Value, s.WeightLbs!.Value)));
            Assert.Equal([(real, 185)], (await db.NameInvolvements.IgnoreQueryFilters().Where(i => i.OwnerId == r.ArrestId).Select(i => new { i.NameId, i.Snapshot!.WeightLbs }).ToListAsync()).Select(i => (i.NameId, i.WeightLbs!.Value)));
        }
    }

    private Task DescribeAsync(Guid nameId, int day, int? height, int? weight, SourceReport? source) =>
        Send(new RecordNameDescriptorsCommand(nameId, DateTime.UtcNow.Date.AddDays(day), height, weight, null, null, null, source?.OwnerType, source?.OwnerId));

    // ---- A seal, its lift and the check after a restore ----

    /// <summary>The four that a custodian decides of are left to that decision (1.20, B7): here nobody is asked of them, as the name is not on the sealed arrest.</summary>
    private static bool IsDecided(string property) => CourtOrders.NameFields.Contains(property);

    [Fact]
    public async Task Every_field_but_the_four_a_custodian_decides_goes_back_at_a_seal_returns_at_its_lift_and_goes_back_again_after_a_restore()
    {
        var (r, third) = await ToldOfAsync();
        var fields = await EveryFieldAsync();
        var (open, shut) = (fields.Select(f => (f.Property, f.Given)).ToList(), fields.Select(f => (f.Property, IsDecided(f.Property) ? f.Given : f.Own)).ToList());
        await GiveAsync(third, null, [.. fields.Select(f => (f.Property, f.Own))]);
        await GiveAsync(third, Arrest(r.ArrestId), [.. open]);
        var facts = (await FactsOfAsync(third)).Select(f => f.Id).ToList();
        await Send(new AcquireNameLockCommand(third));
        var was = await NameAsync(third);
        var order = await SealingAsync((CourtOrders.ArrestRecord, r.ArrestId));
        BackUp();

        await CarryOutAsync(order);
        await ShowsAsync(shut);

        await RestoreAsync();
        AssertShows(open, await NameAsync(third));
        Assert.False((await CheckAsync()).NeedsAttention);
        await ShowsAsync(shut);

        await LiftSealAsync(order);
        await ShowsAsync(open);

        async Task ShowsAsync(List<(string Property, object? Value)> values)
        {
            var name = await NameAsync(third);
            AssertShows(values, name);
            Assert.NotEqual(was.ContentVersion, name.ContentVersion);
            Assert.Equal((null, null), (name.LockedByUserId, name.LockedAtUtc));
            Assert.Equal(facts.Order(), (await FactsOfAsync(third)).Select(f => f.Id).Order()); // each stays, closed with its report, and none tells of the seal
            await using var db = CreateDb();
            var row = await db.NameReadModels.IgnoreQueryFilters().SingleAsync(n => n.Id == third);
            Assert.Equal((name.LastOrBusinessName, name.PrimaryPhone, name.SocialSecurityNumber), (row.LastOrBusinessName, row.PrimaryPhone, row.SocialSecurityNumber));
        }
    }

    [Fact]
    public async Task Records_that_were_matched_on_what_the_sealed_arrest_gave_are_matched_no_longer()
    {
        var (r, third) = await ToldOfAsync();
        var fourth = await CreateNameAsync("Wexcombe", "Tamsin", new DateTime(1988, 7, 6), ssn: "123-45-6789");
        await GiveAsync(third, Arrest(r.ArrestId), (nameof(Name.SocialSecurityNumber), "123-45-6789"));
        await DeliverOutboxAsync();
        await RunNameDuplicateScanAsync();
        Assert.Equal(1, await PairsOfAsync(fourth));

        await SealedAsync((CourtOrders.ArrestRecord, r.ArrestId));

        Assert.Equal((0, null), (await PairsOfAsync(fourth), (await NameAsync(third)).SocialSecurityNumber));
    }

    /// <summary>The name went back at the seal, so the later removal of the arrest has nothing to choose, and another sealed report's value never takes the place.</summary>
    [Fact]
    public async Task What_a_sealed_arrest_gave_goes_with_it_later_and_the_name_shows_what_it_did_since_the_seal()
    {
        var (r, third) = await ToldOfAsync();
        await GiveAsync(third, null, (nameof(Name.PrimaryPhone), OwnPhone));
        await GiveAsync(third, Incident(r.IncidentId), (nameof(Name.PrimaryPhone), "806-555-0199"));
        await GiveAsync(third, Arrest(r.ArrestId), (nameof(Name.PrimaryPhone), GivenPhone));
        await SealedAsync((CourtOrders.IncidentRecord, r.IncidentId));
        Assert.Equal(GivenPhone, await PhoneOfAsync(third));
        await SealedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        Assert.Equal(OwnPhone, await PhoneOfAsync(third));
        var was = await NameAsync(third);

        await CarryOutAsync(await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId)));

        Assert.Equal((OwnPhone, was.ContentVersion), (await PhoneOfAsync(third), (await NameAsync(third)).ContentVersion));
        Assert.DoesNotContain(await FactsOfAsync(third), f => f.SourceOwnerId == r.ArrestId);
    }

    /// <summary>What an entry by an agency proposed for a name it found, which says of no report that it is from it.</summary>
    private async Task ProposeAsync(Guid nameId, Guid agencyId, NameProposedValues values, params string[] fields)
    {
        await using var db = CreateDb();
        db.NameProposedUpdates.Add(NameProposedUpdate.FromAutoLink(JurisdictionId, nameId, agencyId, UserA, fields, values, DateTime.UtcNow));
        await db.SaveChangesAsync();
    }

    /// <summary>
    /// A value the order takes off the name is in the entries of the edits that wrote it and that wrote over it, and in the messages of both (D19): also where somebody
    /// typed another since, so that the name shows nothing else than before. The entry of an edit says all that the name held then, so one of another field goes too; one
    /// from before the value came is the record's own.
    /// </summary>
    [Fact]
    public async Task What_the_edits_said_of_a_value_that_goes_is_gone_from_the_trail_and_the_messages()
    {
        var r = await ArrestAsync();
        await WithoutTextAsync(r.IncidentId);
        await EditNameAsync(r.NameId, c => c with { PlaceOfBirth = "Amarillo" });
        await ProposeAsync(r.NameId, AgencyA, new NameProposedValues { MiddleName = "Wexcombe", PrimaryPhone = GivenPhone }, nameof(Name.MiddleName), nameof(Name.PrimaryPhone));
        await EditNameAsync(r.NameId, c => c with { MiddleName = "Wexcombe", PrimaryPhone = GivenPhone });
        await EditNameAsync(r.NameId, c => c with { PrimaryPhone = OwnPhone });
        await EditNameAsync(r.NameId, c => c with { PlaceOfBirth = "Lubbock" });
        Assert.Superset(new HashSet<string> { "AuditTrailEntries.Payload", "OutboxMessages.Content", "Names.MiddleName" }, (await TracesAsync(["Wexcombe"])).ToHashSet());

        await CarryOutAsync(await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId)));

        var name = await NameAsync(r.NameId);
        Assert.Equal((null, OwnPhone), (name.MiddleName, name.PrimaryPhone));
        Assert.Empty(await TracesAsync(["Wexcombe"]));
        Assert.Empty(await TracesAsync([GivenPhone]));
        await using var db = CreateDb();
        var edits = await db.AuditLogReadModels.AsNoTracking().Where(a => a.AggregateId == r.NameId && a.EventType == "NameDetailsUpdated").OrderBy(a => a.OccurredOnUtc).ToListAsync();
        Assert.Equal([true, false, false, false], edits.Select(e => e.Payload.Contains("Changes", StringComparison.Ordinal)));
    }

    /// <summary>Whether somebody was a child on another report rests on the birth date of their name: what a removed arrest gave made them one there, or hid that they were.</summary>
    [Theory]
    [InlineData(-15, -36, RecordRestrictions.Juvenile)]
    [InlineData(-36, -15, RecordRestrictions.None)]
    public async Task Another_report_is_a_childs_or_not_by_the_birth_date_that_the_name_shows_since(int own, int given, RecordRestrictions marked)
    {
        var (r, third) = await ToldOfAsync();
        var other = await CreateIncidentAsync();
        await PutOnReportAsync(other, third, "Suspect");
        await EditNameAsync(third, c => c with { DateOfBirth = Born(own) });
        await GiveAsync(third, Arrest(r.ArrestId), (nameof(Name.DateOfBirth), Born(given)));
        Assert.NotEqual(marked, await MarksOfAsync(other));

        await CarryOutAsync(await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId)));

        Assert.Equal((Born(own), marked), ((await NameAsync(third)).DateOfBirth, await MarksOfAsync(other)));

        static DateTime Born(int years) => DateTime.UtcNow.Date.AddYears(years).AddDays(-10);
    }

    /// <summary>
    /// Another agency's people put the number, and the surname, right by hand beside a part that this agency's entry had proposed: what goes with the proposal is what it said.
    /// </summary>
    [Fact]
    public async Task What_somebody_typed_beside_a_part_that_goes_with_a_proposal_stays()
    {
        var r = await ArrestAsync();
        await WithoutTextAsync(r.IncidentId);
        var state = Guid.NewGuid();
        await ProposeAsync(r.NameId, AgencyA, new NameProposedValues { MiddleName = "Wexcombe", DriversLicenseNumber = "87654321", DriversLicenseStateId = state },
            nameof(Name.MiddleName), nameof(Name.DriversLicenseNumber), nameof(Name.DriversLicenseStateId));
        await GiveAsync(r.NameId, null, (nameof(Name.MiddleName), "Wexcombe"), (nameof(Name.DriversLicenseNumber), "87654321"), (nameof(Name.DriversLicenseStateId), state));
        await GiveAsync(r.NameId, null, (nameof(Name.LastOrBusinessName), "Harbour"), (nameof(Name.DriversLicenseNumber), "12345678"));

        await CarryOutAsync(await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId)));

        var name = await NameAsync(r.NameId);
        Assert.Equal(("Harbour", "Marlowe", null, "12345678", state), (name.LastOrBusinessName, name.FirstName, name.MiddleName, name.DriversLicenseNumber, name.DriversLicenseStateId));
    }

    /// <summary>A merge or an edit that read the name before the seal and is saved after it would hand on what the seal took off.</summary>
    [Fact]
    public async Task A_save_that_read_the_name_before_the_seal_is_refused_after_it()
    {
        var (r, third) = await ToldOfAsync();
        await GiveAsync(third, null, (nameof(Name.WeightLbs), 160));
        await GiveAsync(third, Arrest(r.ArrestId), (nameof(Name.WeightLbs), 185));
        await using var db = CreateDb();
        var read = await db.Names.SingleAsync(n => n.Id == third);

        await SealedAsync((CourtOrders.ArrestRecord, r.ArrestId));

        Assert.Equal(160, (await NameAsync(third)).WeightLbs);
        db.Entry(read).Property(n => n.PlaceOfBirth).CurrentValue = "Amarillo";
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => db.SaveChangesAsync());
    }

    /// <summary>
    /// A seal keeps what a custodian had it take off a name, and its lift puts that back. Where an order removes what gave such a value since, the seal's line
    /// keeps what the name would have shown without it: the lift would show the removed one again, and nothing in the history would say it. What somebody typed stays kept.
    /// </summary>
    [Theory]
    [InlineData(null, null)]
    [InlineData(null, "after the seal")]
    [InlineData(null, "before the seal")]
    [InlineData("L-5", null)]
    [InlineData("L-5", "after the seal")]
    [InlineData("L-5", "before the seal")]
    public async Task A_number_that_the_removed_arrest_gave_does_not_come_back_when_the_seal_that_kept_it_is_lifted(string? earlier, string? restoredFrom)
    {
        var r = await ArrestAsync();
        await WithoutTextAsync(r.IncidentId);
        var other = await WitnessedAsync(r.NameId);
        if (earlier is not null)
            await EditNameAsync(r.NameId, c => c with { LocalNumber = earlier });
        await GiveNumberAsync(r.NameId);
        await EditNameAsync(r.NameId, c => c with { ModusOperandi = "Pries the rear door." });
        if (restoredFrom == "before the seal")
            BackUp();
        var seal = await SealingAsync((CourtOrders.IncidentRecord, other));
        await ClearEveryNameFieldAsync(seal);
        await CarryOutAsync(seal);
        var removal = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        if (restoredFrom == "after the seal")
            BackUp();

        await CarryOutAsync(removal);
        if (restoredFrom is not null)
        {
            await RestoreAsync();
            await CheckAsync();
        }
        Assert.Null((await NameAsync(r.NameId)).LocalNumber);
        await LiftSealAsync(seal);

        var name = await NameAsync(r.NameId);
        Assert.Equal((earlier, "Pries the rear door."), (name.LocalNumber, name.ModusOperandi));
        Assert.Empty(await TracesAsync([Number]));
    }

    private const string Number = "L-9931";

    /// <summary>A number that an entry of agency A proposed for the name, and somebody took over.</summary>
    private async Task GiveNumberAsync(Guid nameId)
    {
        await ProposeAsync(nameId, AgencyA, new NameProposedValues { LocalNumber = Number }, nameof(Name.LocalNumber));
        await EditNameAsync(nameId, c => c with { LocalNumber = Number });
    }

    /// <summary>A report that names the person beside the arrest.</summary>
    private async Task<Guid> WitnessedAsync(Guid nameId)
    {
        var other = await CreateIncidentAsync();
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, other, nameId, await RoleAsync(PicklistTypes.NameInvolvementRole, "Witness")));
        return other;
    }

    /// <summary>Of two orders that seal, the one whose own record is removed hands what it kept to the other: not what the removal takes.</summary>
    [Fact]
    public async Task What_a_removal_takes_is_not_handed_from_one_seal_to_another()
    {
        var r = await ArrestAsync();
        await WithoutTextAsync(r.IncidentId);
        var (first, second) = (await WitnessedAsync(r.NameId), await WitnessedAsync(r.NameId));
        await GiveNumberAsync(r.NameId);
        var seals = new List<Guid>();
        foreach (var report in new[] { first, second })
        {
            seals.Add(await SealingAsync((CourtOrders.IncidentRecord, report)));
            await ClearEveryNameFieldAsync(seals[^1]);
            await CarryOutAsync(seals[^1]);
        }

        await CarryOutAsync(await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.IncidentRecord, first)));

        Assert.Empty(await TracesAsync([Number]));
        await LiftSealAsync(seals[^1]);
        Assert.Null((await NameAsync(r.NameId)).LocalNumber);
    }

    /// <summary>One order that removes the arrest and keeps another report closed: what the name shows once the arrest is gone is what the closed one is asked of.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_order_that_keeps_another_report_closed_takes_off_the_name_what_is_left_without_the_arrest(bool clear)
    {
        var r = await ArrestAsync();
        await WithoutTextAsync(r.IncidentId);
        var closed = await WitnessedAsync(r.NameId);
        await EditNameAsync(r.NameId, c => c with { LocalNumber = "L-5" });
        await GiveNumberAsync(r.NameId);
        AsCustodian();
        var orderId = await LogAsync(Today.AddDays(-5));
        await Send(new AddCourtOrderScopeLineCommand(orderId, null, CourtOrders.ArrestRecord, r.ArrestId, CourtOrders.Remove, Instruction: "Adviser: remove it."));
        var order = new Retaining(orderId, r, r, await Send(new AddCourtOrderScopeLineCommand(
            orderId, null, CourtOrders.IncidentRecord, closed, CourtOrders.Retain, Note: Clause, RetainClosed: true, Instruction: "Adviser: as the order says.")));
        await SayTermsAsync(order);
        await DecideKeptNameFieldsAsync(order, clear);
        await ConfirmAsync(orderId);
        await ReadTextsAsync(orderId);
        await LeaveEveryTextAsync(orderId);

        await CarryOutAsync(orderId);

        Assert.Equal(clear ? null : "L-5", (await NameAsync(r.NameId)).LocalNumber);
        Assert.Equal(clear ? "L-5" : null, (await OrderInDbAsync(orderId)).ScopeLines.SelectMany(l => l.NameFields).SingleOrDefault(f => f.Field == CourtOrders.NameLocalNumber)?.Kept);
        Assert.Empty(await TracesAsync([Number]));
    }

    /// <summary>
    /// The agencies of a jurisdiction share the name records, so another one's order can keep what an order here takes. A lift there that read the order before would put back
    /// what it kept then, so its save is refused.
    /// </summary>
    [Fact]
    public async Task A_lift_in_another_agency_that_read_what_its_order_kept_before_the_removal_is_refused_after_it()
    {
        var r = await ArrestAsync();
        await WithoutTextAsync(r.IncidentId);
        await GiveNumberAsync(r.NameId);
        var place = await CreateLocationAsync("Oak St");
        var contact = TestFieldContacts.New(JurisdictionId, AgencyB, place, UserB, TestFieldContacts.Named(await NameAsync(r.NameId), UserB));
        await using (var db = CreateDb())
        {
            db.FieldContacts.Add(contact);
            await db.SaveChangesAsync();
        }
        ActAs(UserB, AgencyB);
        var seal = await SealingAsync((CourtOrders.FieldContactRecord, contact.Id));
        await ClearEveryNameFieldAsync(seal);
        await CarryOutAsync(seal);
        AsCustodian();
        await using var lifting = CreateDb();
        var read = await lifting.CourtOrders.IgnoreQueryFilters().SingleAsync(o => o.Id == seal);
        Assert.Equal(Number, Assert.Single(read.ScopeLines.SelectMany(l => l.NameFields), f => f.Field == CourtOrders.NameLocalNumber).Kept);

        await CarryOutAsync(await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId)));

        Assert.Empty(await TracesAsync([Number]));
        Assert.Equal(read.ContentVersion, (await OrderInDbAsync(seal)).ContentVersion);
        lifting.Entry(read).Property(o => o.ContentVersion).CurrentValue = Guid.NewGuid();
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => lifting.SaveChangesAsync());
    }

    /// <summary>
    /// A merge notes what it wrote over and what it gave, and its undoing goes by that: a number that an order took in between would be back on the name, in its history and
    /// in the messages.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Undoing_a_merge_does_not_bring_back_a_number_that_the_removed_arrest_gave(bool gaveBoth)
    {
        var r = await ArrestAsync();
        await WithoutTextAsync(r.IncidentId);
        var other = await CreateNameAsync("Harbinger", "Odalys", new DateTime(1971, 2, 3));
        await GiveNumberAsync(r.NameId);
        if (gaveBoth)
            await ProposeAsync(other, AgencyA, new NameProposedValues { LocalNumber = "L-5" }, nameof(Name.LocalNumber));
        await EditNameAsync(other, c => c with { LocalNumber = "L-5" });
        var merge = (await Send(new MergeNamesCommand(r.NameId, other, [NameMergeFields.LocalNumber], "Same person: fingerprints match"))).MergeId;
        await using var undoing = CreateDb();
        var read = await undoing.NameMerges.SingleAsync(m => m.Id == merge);

        var removal = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        await ReadTextsAsync(removal);
        await CarryOutAsync(removal);

        Assert.Equal(gaveBoth ? null : "L-5", (await NameAsync(r.NameId)).LocalNumber);
        Assert.Empty(await TracesAsync([Number]));
        // Whoever was undoing it just then had read what it noted.
        undoing.Entry(read).Property(m => m.UnmergeReason).CurrentValue = "Different people after all";
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => undoing.SaveChangesAsync());
        if (gaveBoth)
            await EditNameAsync(r.NameId, c => c with { LocalNumber = "L-5" });
        await Send(new UnmergeNameCommand(merge, "Different people after all"));
        Assert.Equal(gaveBoth ? "L-5" : null, (await NameAsync(r.NameId)).LocalNumber);
        Assert.Empty(await TracesAsync([Number]));
    }

    /// <summary>A mistaken merge brought the same number once and its undoing took it back: that does not make it the record's own beside what the arrest said.</summary>
    [Fact]
    public async Task A_number_that_an_undone_merge_had_brought_is_not_kept_for_a_lift_once_the_arrest_that_gave_it_is_removed()
    {
        var r = await ArrestAsync();
        await WithoutTextAsync(r.IncidentId);
        var witness = await WitnessedAsync(r.NameId);
        var other = await CreateNameAsync("Harbinger", "Odalys", new DateTime(1971, 2, 3));
        await EditNameAsync(other, c => c with { LocalNumber = Number });
        var merge = (await Send(new MergeNamesCommand(r.NameId, other, [NameMergeFields.LocalNumber], "Same person: fingerprints match"))).MergeId;
        await Send(new UnmergeNameCommand(merge, "Different people after all"));
        await GiveNumberAsync(r.NameId);
        var seal = await SealingAsync((CourtOrders.IncidentRecord, witness));
        await ClearEveryNameFieldAsync(seal);
        await CarryOutAsync(seal);
        var removal = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        await ReadTextsAsync(removal);

        await CarryOutAsync(removal);
        await LiftSealAsync(seal);

        Assert.Null((await NameAsync(r.NameId)).LocalNumber);
        Assert.Equal(Number, (await NameAsync(other)).LocalNumber);
    }
}
