using Infrastructure.IntegrationTests.MasterIndices;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Names.Commands.SaveNameAddress;
using Modules.Records.Application.Names.Commands.SaveNameAlias;
using Modules.Records.Application.Names.Commands.SaveNameEmail;
using Modules.Records.Application.Names.Merging.Commands.UnmergeName;
using Modules.Records.Application.Names.Organizations.Contacts;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.History;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.CourtOrderRegister;

/// <summary>
/// What a detail on somebody else's name record said before, learned from the arrest that an order takes a wrongly named person off (roadmap 1.29, PR 2a-3; 1.20, D17): a clerk
/// decides it, with the detail while that has the same source, and by itself once it has another.
/// </summary>
public sealed class CourtOrderPastDetailTests : CourtOrderPersonForgottenHarness
{
    private const string WasEmail = "quill@example.test", IsEmail = "odette@example.test";

    /// <summary>An arrest, somebody whom it is not about, and the report that put their details right since.</summary>
    private async Task<(Record Arrest, Guid Witness, Guid Later)> BesideAsync()
    {
        var r = await ArrestAsync();
        await WithoutTextAsync(r.IncidentId);
        return (r, await CreateNameAsync("Harbour", "Odette", new DateTime(1971, 2, 3)), await CreateIncidentAsync());
    }

    /// <summary>An email address that the arrest gave and the later report corrected: the arrest is its source no more.</summary>
    private async Task<Guid> EmailAsync(Guid witness, Guid arrest, Guid later)
    {
        var email = await Send(new SaveNameEmailCommand(witness, null, WasEmail, InvolvementOwnerTypes.Arrest, arrest));
        await Send(new SaveNameEmailCommand(witness, email, IsEmail, InvolvementOwnerTypes.Incident, later));
        await DeliverOutboxAsync();
        return email;
    }

    private async Task<(Guid Order, Guid Line)> OrderAsync(Guid arrest, Guid person, Guid? real = null)
    {
        var order = await MistakenAsync();
        return (order, await LineAsync(order, arrest, person, real));
    }

    private async Task<List<IndexFact>> FactsAsync()
    {
        await using var db = CreateDb();
        return await db.IndexFacts.AsNoTracking().OrderBy(f => f.RecordedAtUtc).ToListAsync();
    }

    private async Task<int?> UndecidedAsync(Guid order) => Assert.Single((await GetAsync(order)).ScopeLines).UndecidedRows;

    [Theory]
    [InlineData(CourtOrders.DeleteRow)]
    [InlineData(CourtOrders.KeepRow)]
    public async Task What_the_arrest_gave_of_a_detail_that_another_report_put_right_is_decided_by_itself(string decision)
    {
        var (r, witness, later) = await BesideAsync();
        var email = await EmailAsync(witness, r.ArrestId, later);
        var (order, line) = await OrderAsync(r.ArrestId, r.NameId, await RealAsync());

        var read = await RowsAsync(order, line);
        var past = Assert.Single(read.Rows);
        Assert.Equal((CourtOrderLineRowKinds.PastValue, witness, $"Email, before: {WasEmail}", false, null), (past.Kind, past.NameId, past.Text, past.IsRemoved, past.Decision));
        Assert.Equal((0, 0), (read.GoWithThePerson, read.Hidden));
        // Nobody else's history says what this record said, so it goes to nobody.
        Assert.Equal([CourtOrders.KeepRow, CourtOrders.DeleteRow], past.AllowedDecisions);
        Assert.Contains("what a record said before", (await Assert.ThrowsAsync<DomainException>(() => DecideAsync(order, line, (past.RowId, CourtOrders.MoveRow)))).Message, StringComparison.Ordinal);
        Assert.Equal((CourtOrders.RowsCode, 1), ((await Assert.ThrowsAsync<DomainException>(() => ConfirmAsync(order))).Code, await UndecidedAsync(order)));

        await DecideAsync(order, line, (past.RowId, decision));
        Assert.Equal(0, await UndecidedAsync(order));
        await ConfirmAsync(order);
        await CarryOutAsync(order);

        // The detail is the other report's, and stays either way.
        await using var db = CreateDb();
        var now = await db.Names.Where(n => n.Id == witness).SelectMany(n => n.Emails).Select(e => new { e.Id, e.Address }).SingleAsync();
        Assert.Equal((email, IsEmail), (now.Id, now.Address));
        string[] left = decision == CourtOrders.KeepRow ? [WasEmail, IsEmail] : [IsEmail];
        Assert.Equal(left, (await FactsAsync()).Select(f => f.Value));
        if (decision == CourtOrders.DeleteRow)
            Assert.Empty(await TracesAsync([WasEmail]));
    }

    [Fact]
    public async Task A_detail_that_is_the_arrests_still_says_what_it_said_before_and_both_are_decided_at_once()
    {
        var (r, witness, _) = await BesideAsync();
        var (order, line) = await OrderAsync(r.ArrestId, r.NameId);
        var alias = await AliasAsync(witness, r.ArrestId, "Quillfeather", "Marlowe");
        await Send(new SaveNameAliasCommand(witness, alias, null, "Quillby", "Marlowe", null));
        await DeliverOutboxAsync();

        var row = Assert.Single((await RowsAsync(order, line)).Rows);
        Assert.Equal((alias, NameProfileItemKinds.Alias, "Quillby, Marlowe (before: Quillfeather, Marlowe)"), (row.RowId, row.Kind, row.Text));
        // What it says now repeats nobody: what it said did.
        Assert.Equal(CourtOrders.DeleteRow, row.SuggestedDecision);

        // Back to what it said, and it tells the other. The words are the same as at first, the detail is not.
        await DecideAsync(order, line, (alias, CourtOrders.KeepRow));
        await Send(new SaveNameAliasCommand(witness, alias, null, "Quillfeather", "Marlowe", null));
        await DeliverOutboxAsync();
        row = Assert.Single((await RowsAsync(order, line)).Rows);
        Assert.Equal(("Quillfeather, Marlowe (before: Quillby, Marlowe)", null), (row.Text, row.Decision));

        await DecideAsync(order, line, (alias, CourtOrders.DeleteRow));
        await ConfirmAsync(order);
        await CarryOutAsync(order);
        Assert.Empty(await FactsAsync());
        Assert.Empty(await TracesAsync(["Quillby"]));
    }

    [Fact]
    public async Task What_the_arrest_gave_of_the_persons_own_records_or_of_them_on_anothers_goes_and_nobody_is_asked()
    {
        var (r, witness, later) = await BesideAsync();
        await EmailAsync(r.NameId, r.ArrestId, later);
        // A business whose contact they were by the arrest, and somebody else is by now.
        var bakery = await CreateNameAsync("Larkspur Bakery", null, nameType: NameTypes.Business);
        var contact = await Send(new SaveNameOrganizationContactCommand(
            bakery, null, r.NameId, OrganizationContactRoles.KeyHolder, null, null, "806-555-0142", InvolvementOwnerTypes.Arrest, r.ArrestId));
        await Send(new SaveNameOrganizationContactCommand(
            bakery, contact, witness, OrganizationContactRoles.KeyHolder, null, null, null, InvolvementOwnerTypes.Incident, later));
        await DeliverOutboxAsync();
        var (order, line) = await OrderAsync(r.ArrestId, r.NameId);

        var read = await RowsAsync(order, line);
        Assert.Equal((0, 0, 0), (read.Rows.Count, read.Hidden, read.GoWithThePerson));
        await ConfirmAsync(order);
        await CarryOutAsync(order);

        Assert.DoesNotContain(await FactsAsync(), f => f.SourceOwnerId == r.ArrestId || f.RefersToNameId == r.NameId);
        Assert.Empty(await TracesAsync([WasEmail, "806-555-0142"]));
        await using var db = CreateDb();
        Assert.Equal(witness, await db.Names.Where(n => n.Id == bakery).SelectMany(n => n.OrganizationContacts).Select(c => c.ContactNameId).SingleAsync());
    }

    [Fact]
    public async Task One_that_was_to_be_kept_is_decided_again_once_a_merge_puts_its_detail_on_the_persons_record()
    {
        var (r, witness, later) = await BesideAsync();
        await EmailAsync(witness, r.ArrestId, later);
        var (order, line) = await OrderAsync(r.ArrestId, r.NameId);
        await DecideAsync(order, line, (Assert.Single((await RowsAsync(order, line)).Rows).RowId, CourtOrders.KeepRow));
        await ConfirmAsync(order);

        await MergeAsync(survivor: r.NameId, retired: witness);

        var past = Assert.Single((await RowsAsync(order, line)).Rows, d => d.Kind == CourtOrderLineRowKinds.PastValue);
        Assert.Equal((r.NameId, null), (past.NameId, past.Decision));
        Assert.Equal([CourtOrders.DeleteRow], past.AllowedDecisions);
        Assert.Contains("undecided", (await RefusedAsync(order, CourtOrders.EvidenceNotDirected)).Message, StringComparison.Ordinal);
    }

    /// <summary>The detail was kept as the arrest's, and is another report's by now: what the arrest said is nobody's decision yet.</summary>
    [Fact]
    public async Task A_detail_put_right_by_another_report_after_the_scope_was_confirmed_stops_the_order()
    {
        var (r, witness, later) = await BesideAsync();
        var email = await Send(new SaveNameEmailCommand(witness, null, WasEmail, InvolvementOwnerTypes.Arrest, r.ArrestId));
        await DeliverOutboxAsync();
        var (order, line) = await OrderAsync(r.ArrestId, r.NameId);
        await DecideAsync(order, line, (email, CourtOrders.KeepRow));
        await ConfirmAsync(order);

        await Send(new SaveNameEmailCommand(witness, email, IsEmail, InvolvementOwnerTypes.Incident, later));
        await DeliverOutboxAsync();

        Assert.Equal(1, await UndecidedAsync(order));
        Assert.Contains("Details learned from the record are undecided", (await RefusedAsync(order, CourtOrders.EvidenceNotDirected)).Message, StringComparison.Ordinal);
    }

    /// <summary>The words kept with a past address are the location's own, and so is the address a detail has now.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_past_address_is_read_by_whoever_reads_places_and_without_the_name_of_who_is_protected_there(bool isStillTheArrests)
    {
        var (r, witness, later) = await BesideAsync();
        var home = await CreateLocationAsync();
        await using (var db = CreateDb())
        {
            db.Entry(await db.Locations.SingleAsync(l => l.Id == home)).Property(l => l.Address).CurrentValue = "Harbinger residence, 100 Main St, Austin";
            await db.SaveChangesAsync();
        }
        var victim = await CreateNameAsync("Harbinger", "Odalys", new DateTime(1975, 5, 6));
        await Send(new SaveNameAddressCommand(victim, null, home, null, null, null));
        await Send(new RecordVictimPseudonymCommand(
            await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, await CreateIncidentAsync(), victim, await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim"))),
            "A.B.", VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 20)));
        var address = await Send(new SaveNameAddressCommand(witness, null, home, null, null, null, InvolvementOwnerTypes.Arrest, r.ArrestId));
        if (!isStillTheArrests)
            await Send(new SaveNameAddressCommand(witness, address, await CreateLocationAsync("Larkspur Ln"), null, null, null, InvolvementOwnerTypes.Incident, later));
        await DeliverOutboxAsync();
        var (order, line) = await OrderAsync(r.ArrestId, r.NameId);

        Assert.Contains("Harbinger residence", Assert.Single((await RowsAsync(order, line)).Rows).Text, StringComparison.Ordinal);

        ActWith(Clerk.Except([Permissions.RecordsPseudonym]).ToHashSet());
        var text = Assert.Single((await RowsAsync(order, line)).Rows).Text;
        Assert.DoesNotContain("Harbinger", text, StringComparison.Ordinal);
        Assert.Contains("100 Main St", text, StringComparison.Ordinal);

        ActWith(Clerk.Except([Permissions.LocationRead]).ToHashSet());
        var read = await RowsAsync(order, line);
        Assert.Equal((0, 1, 1), (read.Rows.Count, read.Hidden, read.HiddenUndecided));
    }

    /// <summary>It is counted, as a detail on a name record they may not open is: somebody who may has to decide it.</summary>
    [Theory]
    [InlineData("a second report that is closed")]
    [InlineData("a merge with a record that is closed")]
    [InlineData("a contact who is protected")]
    public async Task One_that_leads_to_what_the_clerk_may_not_see_is_counted_and_not_shown(string leadsTo)
    {
        var (r, witness, later) = await BesideAsync();
        await EmailAsync(witness, r.ArrestId, later);
        var (order, line) = await OrderAsync(r.ArrestId, r.NameId);
        Assert.Single((await RowsAsync(order, line)).Rows);

        var hides = Permissions.RestrictedSealed;
        if (leadsTo == "a second report that is closed")
        {
            var report = await CreateIncidentAsync();
            await PlantAsync(witness, "work-phone", "{\"number\":\"806-555-0177\"}", r.ArrestId, also: report);
            await SealAsync(RestrictableRecordTypes.Incident, report);
        }
        else if (leadsTo == "a merge with a record that is closed")
        {
            var child = await CreateNameAsync("Fennimore", "Odo", new DateTime(2012, 6, 6));
            var merge = await MergedAsync(survivor: witness, retired: child);
            await PlantAsync(witness, "work-phone", "{\"number\":\"806-555-0177\"}", r.ArrestId, origin: IndexFactOrigin.Merge(merge));
            await Send(new UnmergeNameCommand(merge, "Different people after all"));
            await using (var db = CreateDb())
            {
                db.AddRange(
                    RestrictedRecord.NameStillClosed(child, JurisdictionId, AgencyA, RecordRestrictions.Juvenile, DateTime.UtcNow),
                    new JuvenileOnlyNameRecord(child, child, CourtOrders.NameRecord, JurisdictionId, AgencyA, recordDeleted: true, DateTime.UtcNow));
                await db.SaveChangesAsync();
            }
            hides = Permissions.RestrictedJuvenile;
        }
        else
        {
            var victim = await CreateNameAsync("Harbinger", "Odalys", new DateTime(1975, 5, 6));
            await Send(new RecordVictimPseudonymCommand(
                await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, later, victim, await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim"))),
                "A.B.", VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 20)));
            var bakery = await CreateNameAsync("Larkspur Bakery", null, nameType: NameTypes.Business);
            var contact = await Send(new SaveNameOrganizationContactCommand(
                bakery, null, victim, OrganizationContactRoles.KeyHolder, null, null, "806-555-0177", InvolvementOwnerTypes.Arrest, r.ArrestId));
            await Send(new SaveNameOrganizationContactCommand(
                bakery, contact, witness, OrganizationContactRoles.KeyHolder, null, null, null, InvolvementOwnerTypes.Incident, later));
            hides = Permissions.RecordsPseudonym;
        }
        await DeliverOutboxAsync();
        Assert.Contains((await RowsAsync(order, line)).Rows, d => d.Text.Contains("806-555-0177", StringComparison.Ordinal));

        ActWith(Clerk.Except([hides]).ToHashSet());
        var read = await RowsAsync(order, line);

        Assert.Equal((1, 1), (read.Hidden, read.HiddenUndecided));
        Assert.Equal([$"Email, before: {WasEmail}"], read.Rows.Select(d => d.Text));
    }

    /// <summary>The page of the name leaves out a detail whose report is closed, with all it said before: that there is one would tell of the report.</summary>
    [Fact]
    public async Task One_whose_detail_a_closed_report_has_put_right_since_is_counted_and_not_shown()
    {
        var (r, witness, later) = await BesideAsync();
        await EmailAsync(witness, r.ArrestId, later);
        var (order, line) = await OrderAsync(r.ArrestId, r.NameId);
        await SealAsync(RestrictableRecordTypes.Incident, later);
        Assert.Single((await RowsAsync(order, line)).Rows);

        ActWith(Clerk.Except([Permissions.RestrictedSealed]).ToHashSet());
        var read = await RowsAsync(order, line);

        Assert.Equal((0, 1, 1), (read.Rows.Count, read.Hidden, read.HiddenUndecided));
    }

    /// <summary>Another agency's seal closes it to everybody of this one. Nobody here could decide it, so the order does not wait, and what the arrest said stays.</summary>
    [Theory]
    [InlineData("the report that put it right")]
    [InlineData("a second report that gave it")]
    [InlineData("a name record it came from")]
    public async Task One_that_another_agencys_seal_closes_is_not_waited_for_and_stays(string closed)
    {
        var (r, witness, later) = await BesideAsync();
        var said = WasEmail;
        if (closed == "the report that put it right")
        {
            await EmailAsync(witness, r.ArrestId, later);
            await SealElsewhereAsync(new RestrictedRecord(later, JurisdictionId, AgencyB, RestrictableRecordTypes.Incident, RecordRestrictions.Sealed, DateTime.UtcNow));
        }
        else if (closed == "a second report that gave it")
        {
            await PlantAsync(witness, "work-phone", said = "{\"number\":\"806-555-0177\"}", r.ArrestId, also: later);
            await SealElsewhereAsync(new RestrictedRecord(later, JurisdictionId, AgencyB, RestrictableRecordTypes.Incident, RecordRestrictions.Sealed, DateTime.UtcNow));
        }
        else
        {
            var other = await CreateNameAsync("Fennimore", "Odo", new DateTime(1982, 6, 6));
            var merge = await MergedAsync(survivor: witness, retired: other);
            await PlantAsync(witness, "work-phone", said = "{\"number\":\"806-555-0177\"}", r.ArrestId, origin: IndexFactOrigin.Merge(merge));
            await Send(new UnmergeNameCommand(merge, "Different people after all"));
            await SealElsewhereAsync(
                RestrictedRecord.NameStillClosed(other, JurisdictionId, AgencyB, RecordRestrictions.Sealed, DateTime.UtcNow),
                new JuvenileOnlyNameRecord(other, other, CourtOrders.NameRecord, JurisdictionId, AgencyB, recordDeleted: false, DateTime.UtcNow));
        }
        await DeliverOutboxAsync();
        var (order, line) = await OrderAsync(r.ArrestId, r.NameId);

        var read = await RowsAsync(order, line);
        Assert.Equal((0, 0, 0), (read.Rows.Count, read.Hidden, read.HiddenUndecided));
        Assert.Equal(0, await UndecidedAsync(order));
        await ConfirmAsync(order);
        await CarryOutAsync(order);
        Assert.Contains(await FactsAsync(), f => f.Value == said && f.SourceOwnerId == r.ArrestId);
    }

    /// <summary>While two records were merged the contact's row named the one that stayed. The history tells it of the contact it is about, and so does this.</summary>
    [Fact]
    public async Task What_was_typed_of_a_contact_while_they_were_merged_by_mistake_is_told_of_them()
    {
        var (r, witness, later) = await BesideAsync();
        var bakery = await CreateNameAsync("Larkspur Bakery", null, nameType: NameTypes.Business);
        var contact = await CreateNameAsync("Fennimore", "Odo", new DateTime(1982, 6, 6));
        var row = await Send(new SaveNameOrganizationContactCommand(bakery, null, contact, OrganizationContactRoles.KeyHolder, null, null, null));
        var merge = await MergedAsync(survivor: witness, retired: contact);
        await Send(new SaveNameOrganizationContactCommand(
            bakery, row, witness, OrganizationContactRoles.KeyHolder, null, null, "806-555-0177", InvolvementOwnerTypes.Arrest, r.ArrestId));
        await Send(new SaveNameOrganizationContactCommand(
            bakery, row, witness, OrganizationContactRoles.KeyHolder, null, null, "806-555-0188", InvolvementOwnerTypes.Incident, later));
        await Send(new UnmergeNameCommand(merge, "Different people after all"));
        await DeliverOutboxAsync();
        var (order, line) = await OrderAsync(r.ArrestId, r.NameId);

        var past = Assert.Single((await RowsAsync(order, line)).Rows);

        Assert.Contains("806-555-0177", past.Text, StringComparison.Ordinal);
        Assert.Contains("Fennimore", past.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("Harbour", past.Text, StringComparison.Ordinal);
    }

    /// <summary>
    /// The same of an order that takes the person out of a report: the phone the report gave them as a contact named the other record, which the report never
    /// mentioned, and it is the person's all the same.
    /// </summary>
    [Fact]
    public async Task What_the_report_gave_of_them_as_a_contact_while_they_were_merged_by_mistake_goes_when_they_are_taken_out_of_it()
    {
        var (incident, person, _) = await SuspectOnlyAsync();
        var witness = await CreateNameAsync("Harbour", "Odette", new DateTime(1971, 2, 3));
        var later = await CreateIncidentAsync();
        var bakery = await CreateNameAsync("Larkspur Bakery", null, nameType: NameTypes.Business);
        var row = await Send(new SaveNameOrganizationContactCommand(bakery, null, person, OrganizationContactRoles.KeyHolder, null, null, null));
        var merge = await MergedAsync(survivor: witness, retired: person);
        await Send(new SaveNameOrganizationContactCommand(
            bakery, row, witness, OrganizationContactRoles.KeyHolder, null, null, "806-555-0177", InvolvementOwnerTypes.Incident, incident));
        await Send(new SaveNameOrganizationContactCommand(
            bakery, row, witness, OrganizationContactRoles.KeyHolder, null, null, "806-555-0188", InvolvementOwnerTypes.Incident, later));
        await Send(new UnmergeNameCommand(merge, "Different people after all"));
        await DeliverOutboxAsync();

        var order = await TakingOutAsync(incident, person);
        await ReadTextsAsync(order);
        await CarryOutAsync(order);

        var left = (await FactsAsync()).Select(f => f.Value ?? string.Empty).ToList();
        Assert.DoesNotContain(left, value => value.Contains("806-555-0177", StringComparison.Ordinal));
        // What another report typed then is not the order's record's.
        Assert.Contains(left, value => value.Contains("806-555-0188", StringComparison.Ordinal));
        Assert.Empty(await TracesAsync(["806-555-0177"]));
    }

    /// <summary>
    /// Whoever reads the list gets each row's digest, and a number that is only counted or masked could be found from it by trying each one. So the digest
    /// names the entries read and never what they say: with another value in the same entry it is the same.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_digest_of_a_row_does_not_hold_what_was_said_before(bool isStillTheArrests)
    {
        var (r, witness, later) = await BesideAsync();
        var email = await Send(new SaveNameEmailCommand(witness, null, WasEmail, InvolvementOwnerTypes.Arrest, r.ArrestId));
        if (isStillTheArrests)
            await Send(new SaveNameEmailCommand(witness, email, IsEmail, InvolvementOwnerTypes.Arrest, r.ArrestId));
        else
            await Send(new SaveNameEmailCommand(witness, email, IsEmail, InvolvementOwnerTypes.Incident, later));
        await DeliverOutboxAsync();
        var (order, line) = await OrderAsync(r.ArrestId, r.NameId);
        var read = Assert.Single((await RowsAsync(order, line)).Rows);
        Assert.Contains(WasEmail, read.Text, StringComparison.Ordinal);

        await using (var db = CreateDb())
            await db.IndexFacts.Where(f => f.Value == WasEmail).ExecuteUpdateAsync(s => s.SetProperty(f => f.Value, "marlowe@example.test"));
        var other = Assert.Single((await RowsAsync(order, line)).Rows);

        Assert.Contains("marlowe@example.test", other.Text, StringComparison.Ordinal);
        Assert.Equal(read.Digest, other.Digest);
    }

    /// <summary>
    /// A value that names no merge the clerk may not see can still have come through one: an edit beside what a merge gave names another, and the undoing
    /// marks it all the same. A merge that is not found says nothing of whose it was.
    /// </summary>
    [Theory]
    [InlineData("marked by the undoing")]
    [InlineData("a merge that is not there")]
    public async Task What_an_undone_merge_brought_and_what_came_from_a_merge_not_found_is_counted_and_not_shown(string how)
    {
        var (r, witness, _) = await BesideAsync();
        var child = await CreateNameAsync("Fennimore", "Odo", new DateTime(2012, 6, 6));
        var merge = await MergedAsync(survivor: witness, retired: child);
        await PlantAsync(witness, "work-phone", "{\"number\":\"806-555-0177\"}", r.ArrestId,
            origin: how == "a merge that is not there" ? IndexFactOrigin.Merge(Guid.NewGuid()) : null);
        await Send(new UnmergeNameCommand(merge, "Different people after all"));
        await using (var db = CreateDb())
        {
            if (how == "marked by the undoing")
            {
                var undoneAt = (await db.NameMerges.AsNoTracking().SingleAsync()).UnmergedAtUtc;
                await db.IndexFacts.Where(f => f.Field == "work-phone").ExecuteUpdateAsync(s => s.SetProperty(f => f.UndoneAtUtc, undoneAt));
            }
            db.AddRange(
                RestrictedRecord.NameStillClosed(child, JurisdictionId, AgencyA, RecordRestrictions.Juvenile, DateTime.UtcNow),
                new JuvenileOnlyNameRecord(child, child, CourtOrders.NameRecord, JurisdictionId, AgencyA, recordDeleted: true, DateTime.UtcNow));
            await db.SaveChangesAsync();
        }
        await DeliverOutboxAsync();
        var (order, line) = await OrderAsync(r.ArrestId, r.NameId);

        ActWith(Clerk.Except([Permissions.RestrictedJuvenile]).ToHashSet());
        var read = await RowsAsync(order, line);

        Assert.Equal((0, 1, 1), (read.Rows.Count, read.Hidden, read.HiddenUndecided));
    }

    /// <summary>No report is the source of a record's own field yet (2b). A value that says one is asked about all the same, and a Social Security number is masked.</summary>
    [Fact]
    public async Task A_past_value_of_the_record_itself_is_told_by_its_field_and_a_social_security_number_is_masked()
    {
        var (r, witness, _) = await BesideAsync();
        await PlantAsync(witness, "ssn", "123-45-6789", r.ArrestId);
        await PlantAsync(witness, "name", "{\"last\":\"Quillfeather\",\"first\":\"Marlowe\"}", r.ArrestId);
        await PlantAsync(witness, "fbi-number", null, r.ArrestId); // emptied: nothing to decide
        var (order, line) = await OrderAsync(r.ArrestId, r.NameId);

        var rows = (await RowsAsync(order, line)).Rows;

        Assert.Equal(["Name, before: Quillfeather, Marlowe", "Social Security number, before: ***-**-6789"], rows.Select(d => d.Text).Order(StringComparer.Ordinal));
        Assert.Equal(CourtOrders.DeleteRow, rows.Single(d => d.Text.StartsWith("Name", StringComparison.Ordinal)).SuggestedDecision);
        Assert.Equal(2, await UndecidedAsync(order));
    }

    private async Task<Guid> MergedAsync(Guid survivor, Guid retired)
    {
        await MergeAsync(survivor, retired);
        await using var db = CreateDb();
        return await db.NameMerges.Select(m => m.Id).SingleAsync();
    }

    private async Task SealElsewhereAsync(params object[] marks)
    {
        await using var db = CreateDb();
        db.AddRange(marks);
        await db.SaveChangesAsync();
    }

    private async Task PlantAsync(Guid nameId, string field, string? value, Guid arrest, Guid? also = null, IndexFactOrigin? origin = null)
    {
        await using var db = CreateDb();
        db.Add(new IndexFact(
            new IndexFactSubject(JurisdictionId, MasterIndexTypes.Name, nameId), field, new IndexFactValue(value), IndexFactDate.NotKnown,
            value is null ? IndexFactKinds.Emptied : IndexFactKinds.Changed, IndexFactSaidBy.Default,
            new IndexFactRecording(DateTime.UtcNow, UserA, AgencyA, DateTime.UtcNow), origin ?? IndexFactOrigin.Report,
            new SourceReport(InvolvementOwnerTypes.Arrest, arrest), also is { } report ? new SourceReport(InvolvementOwnerTypes.Incident, report) : null));
        await db.SaveChangesAsync();
    }
}
