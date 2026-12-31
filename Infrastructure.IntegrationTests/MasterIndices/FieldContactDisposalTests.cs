using System.Text.Json;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Admin.Commands.RebuildReadModels;
using Modules.Records.Application.Admin.Queries.GetAuditLogs;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.FieldContacts.Commands;
using Modules.Records.Application.FieldContacts.Queries;
using Modules.Records.Application.Incidents.Commands.RestoreIncident;
using Modules.Records.Application.Incidents.Commands.SoftDeleteIncident;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Involvements.Commands.UnlinkInvolvement;
using Modules.Records.Application.Names.Merging.Commands.MergeNames;
using Modules.Records.Application.Names.Merging.Commands.UnmergeName;
using Modules.Records.Application.ReadModels;
using Modules.Records.Application.Restrictions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.FieldContacts;
using Shared.Infrastructure.FieldContacts;

namespace Infrastructure.IntegrationTests.MasterIndices;

/// <summary>
/// The disposal of expired field contacts (roadmap 1.17, D20) through the real pipeline on SQLite: two people, everything of the contact gone from
/// every table but its number and its codes, a hold and a court order always before it, and who may find the people afterwards.
/// </summary>
public sealed class FieldContactDisposalTests : FieldContactDisposalHarness
{
    // ---- What goes, and what stays ----

    /// <summary>The tables that go on naming a disposed contact: its own row with its codes, its reporting officer, and the disposal.</summary>
    internal static readonly string[] StillNameIt =
    [
        "FieldContactActions.FieldContactId", "FieldContactDisposalLines.FieldContactId", "FieldContactStopData.FieldContactId", "FieldContacts.Id",
        "OfficersOfRecord.OwnerId",
    ];

    [Fact]
    public async Task Everything_about_a_contact_is_gone_from_every_table_but_its_number_its_day_and_its_codes()
    {
        await StartIntegrityAsync();
        var e = await EverythingAsync();
        foreach (var (table, column) in FieldContactRemoval.Beside)
            Assert.Contains($"{table}.{column}", await TracesAsync([e.Contact.Id]));
        Assert.All((string[])["NameMergeEntries.Detail", "OutboxMessages.Content", "DeadLetterMessages.Content"],
            place => Assert.Contains(place, TracesAsync([e.Contact.Id]).Result));
        await SealAuditLogAsync();

        var proposed = await ProposeAsync(e.Contact.Id);
        var saved = await ConfirmAsync(proposed.Id);
        Assert.Equal((FieldContactDisposalStatuses.Confirmed, 1), (saved.Status, saved.ContactCount));

        // Asked of every column there is, not of a list of them.
        Assert.Empty(await TracesAsync([Typed, .. e.Ids.Cast<object>()]));
        Assert.Equal(StillNameIt, await TracesAsync([e.Contact.Id]));

        var stored = await StoredAsync(e.Contact.Id);
        Assert.NotNull(stored.DisposedAtUtc);
        Assert.Equal((e.Contact.RecordNumber, AgencyA, FieldContactKind.MotorVehicleStop, Officer), (stored.RecordNumber, stored.AgencyId, stored.Kind, stored.CreatedBy));
        Assert.Equal(new DateTime(2026, 7, 14, 5, 0, 0), stored.ContactedAtUtc); // the day, from midnight in Texas
        Assert.Equal(("White", "Female", "Arrest"), (stored.StopData!.RaceOrEthnicity, stored.StopData.Gender, stored.StopData.Result));
        Assert.Equal([(OfficerOfRecordRoles.Reporting, (Guid?)Officer, "Oscar Officer")], await OfficersAsync(e.Contact.Id));

        // The people, the vehicle and the place keep their own records in the indexes.
        await using (var db = CreateDb())
        {
            Assert.Equal(2, await db.Names.IgnoreQueryFilters().CountAsync(n => n.Id == e.Driver || n.Id == e.Passenger));
            Assert.True(await db.Vehicles.IgnoreQueryFilters().AnyAsync(v => v.Id == e.Vehicle));
            Assert.True(await db.Locations.IgnoreQueryFilters().AnyAsync(l => l.Id == e.Place));

            // Their own pages listed the contact: those entries do not go on saying of a person, a vehicle or an address that there was one.
            var pages = await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking().Where(a => a.EventType.StartsWith("GetFieldContactsFor")).ToListAsync();
            Assert.Equal(3, pages.Count);
            Assert.All(pages, a => Assert.Equal((Guid.Empty, AuditTombstone.Message, AuditTombstone.Payload), (a.AggregateId, a.Message, a.Payload)));
            var pageIds = pages.Select(a => a.Id).ToList();
            var listed = await db.Set<AuditEntrySubjectReadModel>().IgnoreQueryFilters().AsNoTracking().Where(s => pageIds.Contains(s.AuditEntryId)).ToListAsync();
            Assert.Equal(6, listed.Count);
            Assert.All(listed, s => Assert.Equal((null, null), (s.RecordId, s.RecordNumber)));

            // The audit log says what became of it, by its number, and not who was on it.
            var told = await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking().SingleAsync(a => a.EventType == "FieldContactDisposalConfirmed");
            Assert.Contains(e.Contact.RecordNumber.ToString(System.Globalization.CultureInfo.InvariantCulture), told.Message, StringComparison.Ordinal);
            Assert.Equal((SecondClerk, AgencyA), (told.UserId, told.AgencyId));
        }
        // Emptied, not altered: every entry is there and the log's own check finds nothing wrong.
        await SealAuditLogAsync();
        var check = await VerifyAuditLogAsync();
        Assert.True(check is { Entries: > 20, Breaks: 0 }, check.ToString());
    }

    [Fact]
    public async Task Nothing_brings_a_disposed_contact_back_to_any_surface()
    {
        var e = await EverythingAsync();
        await DisposeOfAsync(e.Contact.Id);

        async Task NowhereAsync()
        {
            foreach (var act in new Action[] { () => As(Officer), () => As(Supervisor), () => { As(Clerk); ActWith(new HashSet<string>(Permissions.All)); } })
            {
                act();
                Assert.Empty(await SurfacesAsync(e.Contact, e.Driver, e.Passenger, e.Vehicle, e.Place));
            }
            As(Clerk);
            foreach (var view in Enum.GetValues<FieldContactRetentionView>())
            {
                var queue = await QueueAsync(view);
                Assert.Equal((0, 0), (queue.Contacts.TotalCount, queue.RestrictedCount));
            }
            Assert.Null(await Send(new GetFieldContactForRetentionQuery(e.Contact.Id)));
            await NotFoundAsync(() => HoldAsync(e.Contact.Id, LastDay.AddDays(60)));
        }
        await NowhereAsync();

        // Nor are the people on it shown to more users than before: it was closed as sensitive, and nothing else is said of them.
        As(Officer);
        Assert.Equal((false, false, false), await NameSeenAsync(e.Passenger));
        ActWith(With(RoleNames.Officer, Permissions.RestrictedSensitive));
        Assert.Equal((true, true, true), await NameSeenAsync(e.Passenger));

        // A longer period, a report restored, and a day on which it would not have expired yet.
        await SetPeriodAsync(ConfigurationKeys.FieldContactRetentionMonths, 60);
        await using (var db = CreateDb())
            await db.Incidents.IgnoreQueryFilters().Where(i => i.Id == e.ClosedReports[0]).ExecuteUpdateAsync(s => s.SetProperty(i => i.IsDeleted, false));
        await NowhereAsync();
        ItIs(new DateOnly(2026, 12, 1));
        await NowhereAsync();

        // The read models written again from the records, with who may see what.
        ActAs(Clerk, AgencyA);
        ActInRole(RoleNames.Admin);
        await Send(new RebuildReadModelsCommand());
        await DeliverOutboxAsync();
        await NowhereAsync();
        // The audit log names it again by now, for those who asked for it just above and did not find it.
        Assert.Equal(StillNameIt, await TracesAsync([e.Contact.Id], "AuditTrailEntries", "AuditEntrySubjects", "RestrictedRefusalChecks"));
    }

    /// <summary>What was typed to find the contact goes with it, whatever else it found; what found others alone keeps all it says.</summary>
    [Fact]
    public async Task An_entry_of_a_search_that_found_the_contact_loses_what_was_asked_and_keeps_the_others_it_found()
    {
        As(Officer);
        var person = await CreateNameAsync("Sample", "Jordan", dob: new DateTime(1988, 2, 2));
        var gone = await CreateAsync(Named(person));
        var stays = await CreateAsync(await EntryAsync(persons: Named(person)) with { ContactedAt = ContactedAt.AddDays(40) });
        Assert.Equal(2, (await Send(new SearchFieldContactsQuery(Name: "Sample"))).TotalCount);
        Assert.Equal(1, (await Send(new SearchFieldContactsQuery(Name: "Sample", From: new DateOnly(2026, 8, 1)))).TotalCount);
        Assert.Equal(2, (await Send(new GetFieldContactsForNameQuery(person)))!.Contacts.TotalCount);
        ItIs(LastDay.AddDays(1));
        await DisposeOfAsync(gone.Id);

        await using var db = CreateDb();
        var entries = await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking()
            .Where(a => a.EventType == nameof(SearchFieldContactsQuery) || a.EventType == nameof(GetFieldContactsForNameQuery)).OrderBy(a => a.OccurredOnUtc).ToListAsync();
        Assert.Equal(3, entries.Count);
        async Task<List<(string, Guid?)>> ListedAsync(Guid entry) => (await db.Set<AuditEntrySubjectReadModel>().IgnoreQueryFilters().AsNoTracking()
            .Where(s => s.AuditEntryId == entry).ToListAsync()).Select(s => (s.RecordType, s.RecordId)).OrderBy(s => s.RecordType).ThenBy(s => s.RecordId is null).ToList();
        const string contact = RestrictableRecordTypes.FieldContact;

        Assert.Equal(AuditTombstone.Payload, entries[0].Payload);
        Assert.Equal([(contact, stays.Id), (contact, null)], await ListedAsync(entries[0].Id));
        Assert.Contains("Sample", entries[1].Payload, StringComparison.Ordinal);
        Assert.Equal(stays.Id, entries[1].AggregateId);
        // The person's own page, which lists the one that stays: whose page it was goes, or it would say that they had another.
        Assert.Equal((Guid.Empty, AuditTombstone.Payload), (entries[2].AggregateId, entries[2].Payload));
        Assert.Equal([(contact, stays.Id), (contact, null), (AuditSubjects.Name, null)], await ListedAsync(entries[2].Id));
    }

    /// <summary>Somebody the contact was put right from, and one whose entry was merged into another's, had it on their page once.</summary>
    [Fact]
    public async Task The_entries_of_everybody_whose_page_ever_listed_the_contact_lose_them()
    {
        As(Officer);
        var (wrong, retired, kept) = (await CreateNameAsync("Sample", "Jon", dob: new DateTime(1970, 1, 1)),
            await CreateNameAsync("Sample", "Jordan", dob: new DateTime(1988, 2, 2)), await CreateNameAsync("Sample", "Jordana", dob: new DateTime(1988, 2, 2)));
        var contact = await CreateAsync(Named(wrong));
        async Task LookAsync(Guid person) => Assert.Equal(1, (await Send(new GetFieldContactsForNameQuery(person)))!.Contacts.TotalCount);
        await LookAsync(wrong);
        await SaveAsync(contact.Id, await EntryAsync(persons: Named(retired)));
        await LookAsync(retired);
        As(Supervisor);
        await Send(new MergeNamesCommand(kept, retired, [], "Same person"));
        await LookAsync(kept);
        ItIs(LastDay.AddDays(1));
        await DisposeOfAsync(contact.Id);

        await using var db = CreateDb();
        var pages = await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking().Where(a => a.EventType == nameof(GetFieldContactsForNameQuery)).ToListAsync();
        Assert.Equal(3, pages.Count);
        Assert.All(pages, a => Assert.Equal((Guid.Empty, AuditTombstone.Payload), (a.AggregateId, a.Payload)));
        var ids = pages.Select(a => a.Id).ToList();
        Assert.All(await db.Set<AuditEntrySubjectReadModel>().IgnoreQueryFilters().Where(s => ids.Contains(s.AuditEntryId)).ToListAsync(), s => Assert.Null(s.RecordId));
        // That they were entered, changed and merged is said of the people, and stays.
        Assert.All([wrong, retired, kept], n => Assert.True(db.AuditLogReadModels.IgnoreQueryFilters().Any(a => a.AggregateId == n)));
    }

    /// <summary>What 3.7 counts of the agency's stops (amendment A10): every stop with its answers, whatever became of whom it was about.</summary>
    [Fact]
    public async Task A_disposed_stop_still_counts_with_its_answers()
    {
        var e = await EverythingAsync();
        await DisposeOfAsync(e.Contact.Id);
        await using var db = CreateDb();
        async Task<int> StopsAsync(params string[] past) => await db.FieldContacts.IgnoreQueryFilters([QueryFilterNames.Visibility, .. past])
            .CountAsync(c => c.Kind == FieldContactKind.MotorVehicleStop && c.StopData!.Result == "Arrest" && c.ContactedAtUtc.Year == 2026);
        using (SystemAccess.Begin())
        {
            Assert.Equal(0, await StopsAsync()); // who does not ask for them does not get them, in the host's own work either
            Assert.Equal(1, await StopsAsync(QueryFilterNames.Disposed));
        }
    }

    /// <summary>A table that can say something of a contact is one the disposal empties, or one that is known to go on naming it.</summary>
    [Fact]
    public async Task Every_table_that_can_name_a_contact_is_one_a_disposal_knows()
    {
        // Emptied through the contact itself, or searched for its events.
        string[] own = ["FieldContactPersons", "FieldContactVehicles", "FieldContactActions", "FieldContactLinks", "FieldContactStopData"];
        var known = FieldContactRemoval.Beside.Select(b => b.Table).Concat(FieldContactRemoval.KeptBesides).Concat(own).ToHashSet();
        Assert.All(CourtOrderStoreCatalog.All.Where(s => s.Keys.Any(k => k.Of.Contains("FieldContacts"))), s => Assert.Contains(s.Table, known));

        // The tables shared by kinds of record have no key that says so: each is one of those, or never has a contact's id, for the reason given.
        Dictionary<string, string> never = new()
        {
            ["AuditTrailEntries"] = "emptied by IAuditTombstones",
            ["AuditEntrySubjects"] = "the same",
            ["CourtOrderScopeLines"] = "a contact on an open order is not disposed of, and an order that is finished keeps its own account of what it decided",
            ["CourtOrderSetAsides"] = "the same",
        };
        await using var db = CreateDb();
        var shared = db.Model.GetEntityTypes().Where(t => t.GetProperties().Any(p => p.Name is "RecordType" or "OwnerType"))
            .Select(t => t.GetTableName()!).Distinct().Where(t => !known.Contains(t) && !never.ContainsKey(t)).Order(StringComparer.Ordinal).ToList();
        Assert.Equal(string.Join("\n", TakesNoContact), string.Join("\n", shared));
    }

    /// <summary>
    /// Tables with a type of record beside an id that no writer gives a field contact's. A table that begins to take one, or a new table that does,
    /// moves to <see cref="FieldContactRemoval.Beside"/> (its rows go) or to <see cref="FieldContactRemoval.KeptBesides"/> (they stay, and why).
    /// </summary>
    private static readonly string[] TakesNoContact =
    [
        "AddedFields", "Attachments", "EvidenceHoldReleases", "EvidenceHolds", "EvidenceItems", "InterfaceLedgerEntries", "InterfaceMessageRecords",
        "InterfaceOutsideReferences", "InterfaceRecordSources", "InterfaceSendStates", "InterfaceSentContents", "InterfaceSuggestions",
        "InvolvementReadModels", "IssuedPublicOutputRecords", "LocationInvolvements", "MugshotLinkReadModels", "MugshotLinks", "NameInvolvements",
        "NarrativeLinkReadModels", "NarrativeLinks", "PinnedRecords", "PropertyInvolvements", "PropertyReportItemNumbers", "RecentRecords", "RecordNumbersInUse", "RecordOutputSubjects",
        "ReleaseCopies", "ReleaseRequestRecordLinks", "ReportFactAreas", "ReportFactsQueue", "ReportVehicleNumbers", "UserRecordChanges",
        "VehicleInvolvements", "VictimPseudonyms",
    ];

    // ---- Who ----

    [Theory]
    [InlineData(null, null, false)]
    [InlineData(FieldContactDisposalConfirmations.SameUserMayConfirm, null, true)]
    [InlineData(FieldContactDisposalConfirmations.SameUserMayConfirm, FieldContactDisposalConfirmations.AnotherUser, false)]
    [InlineData(FieldContactDisposalConfirmations.AnotherUser, FieldContactDisposalConfirmations.SameUserMayConfirm, false)]
    public async Task One_person_disposes_of_a_contact_only_where_the_agency_let_them_all_along(string? whenProposed, string? whenConfirmed, bool allowed)
    {
        async Task SetTo(string? value)
        {
            await using var db = CreateDb();
            await db.AgencyConfigurations.Where(c => c.Key == ConfigurationKeys.FieldContactDisposalConfirmation).ExecuteDeleteAsync();
            if (value is not null)
                await SetAsync(ConfigurationKeys.FieldContactDisposalConfirmation, value);
        }
        var contact = await CreateAsync();
        ItIs(LastDay.AddDays(1));
        await SetTo(whenProposed);
        var proposed = await ProposeAsync(contact.Id);
        if (whenConfirmed is not null)
            await SetTo(whenConfirmed);

        As(Clerk);
        var listed = (await DisposalsAsync()).Single;
        Assert.Equal((allowed, !allowed), (listed.CanConfirm, listed.NeedsAnotherUser));
        var confirm = () => Send(new ConfirmFieldContactDisposalCommand(proposed.Id, proposed.Version));
        if (allowed)
            await confirm();
        else
            await RefusedAsync(FieldContactDisposal.AnotherUserCode, confirm);
        Assert.Equal(allowed, (await StoredAsync(contact.Id)).DisposedAtUtc is not null);

        As(SecondClerk);
        if (!allowed)
            Assert.True((await DisposalsAsync()).Single.CanConfirm);
    }

    [Fact]
    public async Task Only_who_answers_for_retention_proposes_confirms_withdraws_or_lists_a_disposal()
    {
        var contact = await CreateAsync();
        ItIs(LastDay.AddDays(1));
        var proposed = await ProposeAsync(contact.Id);
        foreach (var user in new[] { Officer, Supervisor, Analyst })
        {
            As(user);
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new ProposeFieldContactDisposalCommand([contact.Id], ScheduleItem, "Past")));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new ConfirmFieldContactDisposalCommand(proposed.Id, proposed.Version)));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new WithdrawFieldContactDisposalCommand(proposed.Id)));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new GetFieldContactDisposalsQuery()));
        }
        // Another agency's disposal is not found by whoever answers for their own.
        ActAs(UserB, AgencyB);
        ActInRole(RoleNames.Records);
        Assert.Empty((await DisposalsAsync()).Items);
        foreach (var act in new Func<Task>[]
                 {
                     () => Send(new ConfirmFieldContactDisposalCommand(proposed.Id, proposed.Version)), () => Send(new WithdrawFieldContactDisposalCommand(proposed.Id)),
                 })
            Assert.Equal("Disposal not found.", (await Assert.ThrowsAsync<InvalidOperationException>(act)).Message);
        await RefusedAsync(FieldContactDisposal.SelectionChangedCode, () => Send(new ProposeFieldContactDisposalCommand([contact.Id], ScheduleItem, "Past")));
    }

    [Fact]
    public async Task A_visitor_of_the_demo_removes_nothing()
    {
        var contact = await CreateAsync();
        ItIs(LastDay.AddDays(1));
        var proposed = await ProposeAsync(contact.Id);
        As(SecondClerk);
        ActAsDemoVisitor();
        await NotConfirmedAsync(FieldContactDisposal.Code, proposed.Id, contact.Id);
    }

    // ---- What a disposal may take ----

    public static TheoryData<string> Kept => ["held", "restored report", "longer period", "sealed", "held for a court order", "on an open order", "set aside from one", "restricted from who confirms"];

    /// <summary>What keeps a contact after its disposal was proposed always wins: the confirmation is refused whole, in words that say neither which nor why.</summary>
    [Theory]
    [MemberData(nameof(Kept))]
    public async Task Whatever_keeps_a_contact_in_the_meantime_stops_its_disposal(string why)
    {
        As(Supervisor);
        var report = await CreateIncidentAsync(open: false);
        As(Officer);
        var (contact, other) = (await CreateAsync(), await CreateAsync());
        await LinkAsync(contact.Id, InvolvementOwnerTypes.Incident, report);
        ActInRole(RoleNames.Admin);
        await Send(new SoftDeleteIncidentCommand(report));
        ItIs(LastDay.AddDays(1));
        var proposed = await ProposeAsync(contact.Id, other.Id);

        switch (why)
        {
            case "held": await HoldAsync(contact.Id, LastDay.AddDays(60)); break;
            case "restored report": ActInRole(RoleNames.Admin); await Send(new RestoreIncidentCommand(report)); break;
            case "longer period": await SetPeriodAsync(ConfigurationKeys.FieldContactRetentionMonths, 48); break;
            case "sealed": await SealAsync(RestrictableRecordTypes.FieldContact, contact.Id); break;
            case "held for a court order": await HoldForCourtOrderAsync(RestrictableRecordTypes.FieldContact, contact.Id); break;
            case "on an open order": await OnAnOpenOrderAsync(contact.Id, setAside: false); break;
            case "set aside from one": await OnAnOpenOrderAsync(contact.Id, setAside: true); break;
            // An expired contact is on no screen to be restricted from; one that was restricted before may be closed to who confirms alone.
            case "restricted from who confirms":
                await using (var db = CreateDb())
                {
                    db.Add(new RestrictedRecord(contact.Id, JurisdictionId, AgencyA, RestrictableRecordTypes.FieldContact, RecordRestrictions.Internal, DateTime.UtcNow));
                    await db.SaveChangesAsync();
                }
                break;
        }

        var refused = await NotConfirmedAsync(FieldContactDisposal.SelectionChangedCode, proposed.Id, contact.Id);
        Assert.Null((await StoredAsync(other.Id)).DisposedAtUtc); // whole
        foreach (var said in new[] { "seal", "court", "order", "hold", "report", "restrict" })
            Assert.DoesNotContain(said, refused.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Nothing was removed", refused.Message, StringComparison.Ordinal);

        // Taken back, the other is proposed alone and goes.
        await Send(new WithdrawFieldContactDisposalCommand(proposed.Id));
        if (why != "longer period")
        {
            await DisposeOfAsync(other.Id);
            Assert.NotNull((await StoredAsync(other.Id)).DisposedAtUtc);
        }
    }

    private async Task OnAnOpenOrderAsync(Guid contactId, bool setAside)
    {
        await using var db = CreateDb();
        var order = NewOrder(setAside);
        if (setAside)
            order.SetAside([new CourtOrderRecordRef(CourtOrders.FieldContactRecord, contactId, null)], CourtOrders.SetAsideReasons[0], "Not them", UserA, DateTime.UtcNow);
        else
            order.AddScopeLine(CourtOrders.FieldContactRecord, contactId, null, CourtOrders.Seal, Guid.NewGuid(), null, null, UserA, DateTime.UtcNow);
        db.Add(order);
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task Only_contacts_on_the_proposers_own_queue_are_proposed_and_all_of_them_or_none()
    {
        var (expired, held) = (await CreateAsync(), await CreateAsync());
        var recent = await CreateAsync(await EntryAsync() with { ContactedAt = ContactedAt.AddDays(40) });
        As(Supervisor);
        ActWith(With(RoleNames.Supervisor, Permissions.RestrictedInternal));
        var restricted = await CreateAsync();
        await Send(new RestrictRecordCommand(RestrictableRecordTypes.FieldContact, restricted.Id, RestrictionCategories.Internal, "Complaint."));
        ItIs(LastDay.AddDays(1));
        As(Clerk);
        await HoldAsync(held.Id, LastDay.AddDays(60));
        async Task<string> RefusalAsync(Guid id) =>
            (await RefusedAsync(FieldContactDisposal.SelectionChangedCode, () => ProposeAsync(expired.Id, id))).Message;

        // The same words for one that is there and one that never was.
        var never = await RefusalAsync(Guid.NewGuid());
        foreach (var kept in new[] { recent.Id, held.Id, restricted.Id })
            Assert.Equal(never, await RefusalAsync(kept));
        Assert.Empty((await DisposalsAsync()).Items);

        await ProposeAsync(expired.Id);
        Assert.Equal([(expired.Id, true)], (await QueueAsync()).Contacts.Items.Select(r => (r.Contact.Id, r.DisposalId is not null)));
    }

    [Fact]
    public async Task A_contact_is_on_one_open_proposal_and_a_withdrawn_one_leaves_it_free()
    {
        var (first, second) = (await CreateAsync(), await CreateAsync());
        ItIs(LastDay.AddDays(1));
        var before = (await StoredAsync(first.Id)).RowVersion;
        var proposed = await ProposeAsync(first.Id);
        Assert.NotEqual(before, (await StoredAsync(first.Id)).RowVersion); // so that a second proposal that read it at the same moment is not saved
        var refused = await RefusedAsync(FieldContactDisposal.Code, () => ProposeAsync(first.Id, second.Id));
        Assert.Contains($"Field contact {first.RecordNumber} is already proposed", refused.Message, StringComparison.Ordinal);

        // Whoever answers for retention may take it back, and why it was proposed goes with it.
        As(SecondClerk);
        await Send(new WithdrawFieldContactDisposalCommand(proposed.Id));
        Assert.DoesNotContain("FieldContactDisposals.Reason", await TracesAsync(["Past its period"]));
        await RefusedAsync(FieldContactDisposal.NotOpenCode, () => ConfirmAsync(proposed.Id));
        Assert.Empty((await DisposalsAsync()).Items);

        await DisposeOfAsync(first.Id, second.Id);
        var done = (await DisposalsAsync(FieldContactDisposalView.Confirmed)).Single;
        Assert.Equal(("Rita Records", "Rosa Retention", 2, ScheduleItem), (done.ProposedBy, done.ConfirmedBy, done.ContactCount, done.ScheduleItem));
        Assert.Equal([(null, first.RecordNumber), (null, second.RecordNumber)], done.Contacts.Select(c => (c.Id, c.RecordNumber)));
        await RefusedAsync(FieldContactDisposal.NotOpenCode, () => ConfirmAsync(done.Id));
    }

    [Fact]
    public async Task Who_does_not_see_every_contact_of_a_proposal_is_told_how_many_and_not_why()
    {
        var (open, closed) = (await CreateAsync(), await CreateAsync());
        As(Supervisor);
        ActWith(With(RoleNames.Supervisor, Permissions.RestrictedInternal));
        await Send(new RestrictRecordCommand(RestrictableRecordTypes.FieldContact, closed.Id, RestrictionCategories.Internal, "Complaint."));
        ItIs(LastDay.AddDays(1));
        As(Clerk);
        ActWith(With(RoleNames.Records, Permissions.RestrictedInternal));
        var proposed = await Send(new ProposeFieldContactDisposalCommand([open.Id, closed.Id], ScheduleItem, "The complaint about Sample is closed"));

        As(SecondClerk);
        var listed = (await DisposalsAsync()).Single;
        Assert.Equal((2, 1, false, null, true), (listed.ContactCount, listed.NotOnQueueCount, listed.CanConfirm, listed.Reason, listed.ReasonWithheld));
        Assert.Equal([open.Id], listed.Contacts.Select(c => c.Id!.Value));
        await NotConfirmedAsync(FieldContactDisposal.SelectionChangedCode, proposed.Id, open.Id);

        ActWith(With(RoleNames.Records, Permissions.RestrictedInternal));
        listed = (await DisposalsAsync()).Single;
        Assert.Equal((0, true, "The complaint about Sample is closed"), (listed.NotOnQueueCount, listed.CanConfirm, listed.Reason));
        await Send(new ConfirmFieldContactDisposalCommand(proposed.Id, listed.Version));

        // Nothing says any more whom they were closed to: the reason stays with the two who saw them.
        async Task<string?> ReasonAsync() => (await DisposalsAsync(FieldContactDisposalView.Confirmed)).Single.Reason;
        Assert.NotNull(await ReasonAsync());
        As(Clerk);
        Assert.NotNull(await ReasonAsync());
        ActAs(Supervisor, AgencyA);
        ActInRole(RoleNames.Records);
        Assert.Null(await ReasonAsync());
    }

    [Fact]
    public async Task A_disposal_that_fails_at_the_last_moment_removes_nothing()
    {
        var e = await EverythingAsync();
        var proposed = await ProposeAsync(e.Contact.Id);
        var version = await VersionAsync(proposed.Id);
        string[] log = ["AuditLogReadModels", "AuditEntrySubjects"];
        var before = await ContentAsync(log);
        BeforeCommit = () => throw new IOException("The disk is full.");
        await Assert.ThrowsAsync<IOException>(() => ConfirmAsync(proposed.Id));
        BeforeCommit = null;
        Assert.Equal(before, await ContentAsync(log));
        Assert.Equal(version, await VersionAsync(proposed.Id));

        await ConfirmAsync(proposed.Id);
        Assert.Empty(await TracesAsync([Typed]));
    }

    [Fact]
    public async Task No_disposal_runs_while_the_read_models_are_rebuilt()
    {
        var contact = await CreateAsync();
        ItIs(LastDay.AddDays(1));
        var proposed = await ProposeAsync(contact.Id);
        using (RebuildReadModelsHandler.Begin(JurisdictionId))
            await NotConfirmedAsync(FieldContactDisposal.BusyCode, proposed.Id, contact.Id);
        await ConfirmAsync(proposed.Id);
    }

    [Fact]
    public async Task A_deleted_contact_is_disposed_of_like_any_other_and_stays_deleted()
    {
        var contact = await CreateAsync();
        As(Supervisor);
        await Send(new SoftDeleteFieldContactCommand(contact.Id, $"{Typed} was entered twice"));
        ItIs(LastDay.AddDays(1));
        await DisposeOfAsync(contact.Id);
        Assert.Empty(await TracesAsync([Typed]));
        Assert.True((await StoredAsync(contact.Id)).IsDeleted);
        As(Supervisor);
        await NotFoundAsync(() => Send(new RestoreFieldContactCommand(contact.Id)));
    }

    // ---- The people ----

    private void AsAuthorWhoSeesNoJuveniles()
    {
        As(Officer);
        ActWith(Without(RoleNames.Officer, Permissions.RestrictedJuvenile));
    }

    /// <summary>The row a contact leaves for a name keeps a child's name open to whoever saw the contact; without it the name is a juvenile's alone.</summary>
    [Fact]
    public async Task A_name_left_on_a_juveniles_record_alone_closes_when_the_contact_that_kept_it_open_goes()
    {
        As(Supervisor);
        var grown = await CreateNameAsync("Young", "Sam", dob: new DateTime(2008, 9, 1)); // 16 at the arrest, 17 when stopped
        var contact = await SubmittedAsync(await EntryAsync(persons: Named(grown)));
        As(Supervisor);
        var arrest = await ArrestAsync(grown);
        await using (var db = CreateDb())
            await db.Arrests.Where(a => a.Id == arrest).ExecuteUpdateAsync(s => s.SetProperty(a => a.ArrestedAt, new DateTime(2025, 6, 1, 12, 0, 0)));
        ActInRole(RoleNames.Admin);
        await Send(new RebuildReadModelsCommand());
        As(Colleague);
        ActWith(Without(RoleNames.Officer, Permissions.RestrictedJuvenile));
        Assert.Equal((true, true, true), await NameSeenAsync(grown));

        ItIs(LastDay.AddDays(1));
        await DisposeOfAsync(contact.Id);
        As(Colleague);
        ActWith(Without(RoleNames.Officer, Permissions.RestrictedJuvenile));
        Assert.Equal((false, false, false), await NameSeenAsync(grown));
    }

    /// <summary>
    /// Destroying a child's contact must not show the child to everybody: the name of one that nothing else is said of stays closed, to the
    /// contact's author too, but for as long as a record that is not a juvenile's names them.
    /// </summary>
    [Fact]
    public async Task A_child_whose_only_record_was_the_contact_stays_closed()
    {
        As(Officer);
        var child = await CreateNameAsync("Young", "Sam", dob: new DateTime(2012, 3, 3));
        var adult = await CreateNameAsync("Older", "Olive", dob: new DateTime(1980, 3, 3));
        var contact = await CreateAsync(Named(child), Named(adult, FieldContactPersonRole.Companion));
        ItIs(JuvenileLastDay.AddDays(1));
        await DisposeOfAsync(contact.Id);

        async Task<(bool Child, bool Adult)> ListedAsync()
        {
            var (first, second) = (await NameSeenAsync(child), await NameSeenAsync(adult));
            Assert.All([first, second], seen => Assert.True(seen is (true, true, true) or (false, false, false)));
            return (first.Listed, second.Listed);
        }
        AsAuthorWhoSeesNoJuveniles();
        Assert.Equal((false, true), await ListedAsync());
        As(Clerk); // who sees every juvenile's records
        Assert.Equal((true, true), await ListedAsync());
        // By a mark of the name's own, which does not say what closed it.
        Assert.Equal(StillNameIt.Except(["FieldContactActions.FieldContactId", "FieldContactStopData.FieldContactId"]),
            await TracesAsync([contact.Id]));

        // A rebuild and a save of the name leave it as it is, and a rebuild closes it again after a version from before this, which takes the name's row away.
        await using (var db = CreateDb())
            Assert.Equal(1, await db.Set<JuvenileOnlyNameRecord>().IgnoreQueryFilters().Where(j => j.NameId == child).ExecuteDeleteAsync());
        ActInRole(RoleNames.Admin);
        await Send(new RebuildReadModelsCommand());
        AsAuthorWhoSeesNoJuveniles();
        Assert.Equal((false, true), await ListedAsync());
        ActInRole(RoleNames.Admin);
        var twin = await CreateNameAsync("Young", "Samuel", dob: new DateTime(2012, 3, 3));
        As(Supervisor);
        var merged = await Send(new MergeNamesCommand(twin, child, [], "Same person"));
        AsAuthorWhoSeesNoJuveniles();
        Assert.False((await NameSeenAsync(twin)).Listed); // the name that took its place is closed with it
        As(Supervisor);
        await Send(new UnmergeNameCommand(merged.MergeId, "Not the same person"));
        AsAuthorWhoSeesNoJuveniles();
        Assert.Equal((true, false), ((await NameSeenAsync(twin)).Listed, (await NameSeenAsync(child)).Listed));

        // On a report as its victim, they are shown like anybody else, in the audit log too, for as long as they are on it.
        As(Supervisor);
        var incident = await CreateIncidentAsync(open: false);
        var link = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incident, child, await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim")));
        async Task<AuditLogEntryDto> LinkedAsync()
        {
            As(Supervisor);
            ActWith(Permissions.All.Where(p => p != Permissions.RestrictedJuvenile).ToHashSet());
            var rows = await Send(new GetJurisdictionAuditLogsQuery(new AuditLogSearchRequest(
                FromUtc: DateTime.UtcNow.AddDays(-1), ToUtc: DateTime.UtcNow.AddDays(1), PageSize: 200)));
            return rows.Items.First(r => r.AggregateId == child && r.EventType.StartsWith("Name", StringComparison.Ordinal));
        }
        Assert.False((await LinkedAsync()).RecordRestricted);
        AsAuthorWhoSeesNoJuveniles();
        Assert.True((await NameSeenAsync(child)).Listed);

        As(Supervisor);
        await Send(new UnlinkInvolvementCommand(MasterIndexTypes.Name, link));
        AsAuthorWhoSeesNoJuveniles();
        Assert.False((await NameSeenAsync(child)).Listed);
        Assert.True((await LinkedAsync()).RecordRestricted);
    }

    /// <summary>
    /// A name that another closed record says something of too is closed to the same people as before, whichever of the two is disposed of first: to
    /// whoever may see the one record and not the other as well.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_name_on_two_closed_contacts_stays_closed_to_who_sees_only_the_other(bool informantFirst)
    {
        var name = await CreateNameAsync("Sample", "Twice");
        var (complaint, informant) = (await CreateAsync(Named(name)), await CreateAsync(Named(name)));
        As(Supervisor);
        ActWith(With(RoleNames.Supervisor, Permissions.RestrictedInternal, Permissions.RestrictedSensitive));
        await Send(new RestrictRecordCommand(RestrictableRecordTypes.FieldContact, complaint.Id, RestrictionCategories.Internal, "Complaint."));
        await Send(new RestrictRecordCommand(RestrictableRecordTypes.FieldContact, informant.Id, RestrictionCategories.Sensitive, "Informant."));
        ItIs(LastDay.AddDays(1));
        async Task<(bool SensitiveAlone, bool Both)> SeenAsync()
        {
            As(Colleague);
            ActWith(With(RoleNames.Officer, Permissions.RestrictedSensitive));
            var alone = await NameSeenAsync(name);
            ActWith(With(RoleNames.Officer, Permissions.RestrictedSensitive, Permissions.RestrictedInternal));
            return (alone.Listed, (await NameSeenAsync(name)).Listed);
        }
        Assert.False((await SeenAsync()).SensitiveAlone);

        foreach (var contact in informantFirst ? new[] { informant, complaint } : [complaint, informant])
        {
            As(Clerk);
            ActWith(With(RoleNames.Records, Permissions.RestrictedInternal, Permissions.RestrictedSensitive));
            await Send(new ProposeFieldContactDisposalCommand([contact.Id], ScheduleItem, "Past its period"));
            As(SecondClerk);
            ActWith(With(RoleNames.Records, Permissions.RestrictedInternal, Permissions.RestrictedSensitive));
            var listed = (await DisposalsAsync()).Single;
            await Send(new ConfirmFieldContactDisposalCommand(listed.Id, listed.Version));
            Assert.Equal((false, true), await SeenAsync());
        }
    }

    /// <summary>
    /// A contact kept to some users by an order of nondisclosure closes its person's name to the others, and so does the mark it leaves, no more: a record
    /// they may see opens it to them. The mark is not the order's own on the name, which would hide it whatever else names the person.
    /// </summary>
    [Fact]
    public async Task A_name_from_a_contact_under_nondisclosure_is_opened_by_a_record_that_is_not()
    {
        ActInRole(RoleNames.Admin);
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.NondisclosureAccess, NondisclosureAccesses.PermissionOnly));
        As(Officer);
        var name = await CreateNameAsync("Sample", "Kept");
        var contact = await CreateAsync(Named(name));
        await using (var db = CreateDb())
        {
            db.Add(new RestrictedRecord(contact.Id, JurisdictionId, AgencyA, RestrictableRecordTypes.FieldContact, RecordRestrictions.Nondisclosed, DateTime.UtcNow));
            await db.SaveChangesAsync();
        }
        ItIs(LastDay.AddDays(1));
        As(Clerk);
        ActWith(With(RoleNames.Records, Permissions.RestrictedNondisclosure));
        await Send(new ProposeFieldContactDisposalCommand([contact.Id], ScheduleItem, "Past its period"));
        As(SecondClerk);
        ActWith(With(RoleNames.Records, Permissions.RestrictedNondisclosure));
        var listed = (await DisposalsAsync()).Single;
        await Send(new ConfirmFieldContactDisposalCommand(listed.Id, listed.Version));

        As(Colleague);
        ActWith(Without(RoleNames.Officer, Permissions.RestrictedNondisclosure));
        Assert.Equal((false, false, false), await NameSeenAsync(name));
        As(Supervisor);
        ActWith(With(RoleNames.Supervisor, Permissions.RestrictedNondisclosure));
        await ArrestAsync(name);
        As(Colleague);
        ActWith(Without(RoleNames.Officer, Permissions.RestrictedNondisclosure));
        Assert.Equal((true, true, true), await NameSeenAsync(name));
        await using (var db = CreateDb()) // by its mark, which is still there
            Assert.Equal(RecordRestrictions.Nondisclosed, (await db.Set<RestrictedRecord>().IgnoreQueryFilters().SingleAsync(r => r.RecordId == name)).Flags);
    }

    /// <summary>
    /// A child taken by mistake for somebody whose name is open is closed again once the merge is undone, whichever of the two names was kept and
    /// whether the contact was disposed of before the merge or while it stood.
    /// </summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task A_child_merged_by_mistake_with_somebody_whose_name_is_open_is_closed_again_when_the_merge_is_undone(bool childIsKept, bool mergedFirst)
    {
        As(Officer);
        var child = await CreateNameAsync("Young", "Sam", dob: new DateTime(2012, 3, 3));
        var adult = await CreateNameAsync("Young", "Samuel", dob: new DateTime(1980, 3, 3));
        var contact = await CreateAsync(Named(child));
        As(Supervisor);
        var incident = await CreateIncidentAsync(open: false);
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incident, adult, await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim")));

        async Task DisposedAsync()
        {
            ItIs(JuvenileLastDay.AddDays(1));
            await DisposeOfAsync(contact.Id);
        }
        async Task<(bool Child, bool Adult)> ListedAsync()
        {
            AsAuthorWhoSeesNoJuveniles();
            return ((await NameSeenAsync(child)).Listed, (await NameSeenAsync(adult)).Listed);
        }
        if (!mergedFirst)
        {
            await DisposedAsync();
            Assert.Equal((false, true), await ListedAsync());
        }
        As(Supervisor);
        var (kept, retired) = childIsKept ? (child, adult) : (adult, child);
        var merged = await Send(new MergeNamesCommand(kept, retired, [], "Same person"));
        if (mergedFirst)
            await DisposedAsync();
        Assert.Equal((childIsKept, !childIsKept), await ListedAsync());

        As(Supervisor);
        await Send(new UnmergeNameCommand(merged.MergeId, "Not the same person"));
        Assert.Equal((false, true), await ListedAsync());
    }

    /// <summary>
    /// The name the contact was written with is closed also where a second merge left the person's line on a name it retired, since the contact names the
    /// one it kept on a line of its own.
    /// </summary>
    [Fact]
    public async Task A_child_entered_twice_and_merged_twice_is_closed_again_when_both_merges_are_undone()
    {
        As(Officer);
        var first = await CreateNameAsync("Young", "Sam", dob: new DateTime(2012, 3, 3));
        var second = await CreateNameAsync("Young", "Sammy", dob: new DateTime(2012, 3, 3));
        var third = await CreateNameAsync("Young", "Samuel", dob: new DateTime(2012, 3, 3));
        var contact = await CreateAsync(Named(first), Named(third, FieldContactPersonRole.Companion));
        As(Supervisor);
        var one = await Send(new MergeNamesCommand(second, first, [], "Same person"));
        var two = await Send(new MergeNamesCommand(third, second, [], "Same person"));
        ItIs(JuvenileLastDay.AddDays(1));
        await DisposeOfAsync(contact.Id);
        As(Supervisor);
        await Send(new UnmergeNameCommand(two.MergeId, "Not the same person"));
        await Send(new UnmergeNameCommand(one.MergeId, "Not the same person"));

        AsAuthorWhoSeesNoJuveniles();
        Assert.False((await NameSeenAsync(first)).Listed);
        Assert.True((await NameSeenAsync(second)).Listed); // never on the contact as it was written
    }

    [Fact]
    public async Task An_undone_merge_passes_over_a_disposed_contact()
    {
        var (retired, survivor) = (await CreateNameAsync("Sample", "Retired"), await CreateNameAsync("Sample", "Survivor"));
        var (gone, stays) = (await CreateAsync(Named(retired)), await CreateAsync(await EntryAsync(persons: Named(retired)) with { ContactedAt = ContactedAt.AddDays(40) }));
        As(Supervisor);
        var merged = await Send(new MergeNamesCommand(survivor, retired, [], "Same person"));
        ItIs(LastDay.AddDays(1));
        await DisposeOfAsync(gone.Id);

        As(Supervisor);
        await Send(new UnmergeNameCommand(merged.MergeId, "Not the same person"));
        Assert.Empty(await PersonsAsync(gone.Id));
        Assert.Equal(retired, Assert.Single(await PersonsAsync(stays.Id)).NameId);
    }

    /// <summary>What is typed about a disposal outlives the links that say who is protected, so nobody protected is ever stored in it.</summary>
    [Fact]
    public async Task A_protected_victim_typed_in_a_disposal_is_never_stored()
    {
        var (contact, incident, _, _, _) = await VictimAsync(draftReport: true);
        await using (var db = CreateDb())
            await db.Incidents.IgnoreQueryFilters().Where(i => i.Id == incident).ExecuteUpdateAsync(s => s.SetProperty(i => i.IsDeleted, true));
        ItIs(LastDay.AddDays(1));
        As(Clerk);
        ActWith(With(RoleNames.Records, Permissions.RecordsPseudonym)); // who may read the name
        var proposed = await Send(new ProposeFieldContactDisposalCommand([contact], "Pseudovictim file 4", "Alma Pseudovictim's contact is past its period"));
        Assert.DoesNotContain(await TracesAsync(["Pseudovictim"]), place => place.StartsWith("FieldContactDisposal", StringComparison.Ordinal));
        Assert.Contains("[Name withheld]", (await DisposalsAsync()).Single.Reason, StringComparison.Ordinal);

        await ConfirmAsync(proposed.Id);
        foreach (var user in new[] { Clerk, SecondClerk })
        {
            As(user);
            var done = (await DisposalsAsync(FieldContactDisposalView.Confirmed)).Single;
            Assert.DoesNotContain("Pseudovictim", JsonSerializer.Serialize(done), StringComparison.OrdinalIgnoreCase);
            Assert.Contains("[Name withheld]", done.Reason, StringComparison.Ordinal);
        }
    }
}
