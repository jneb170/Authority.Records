using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.History;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Names.Commands.RemoveNameProfileItem;
using Modules.Records.Application.Names.Commands.SaveNameAddress;
using Modules.Records.Application.Names.Commands.SaveNameAlias;
using Modules.Records.Application.Names.Commands.SaveNameEmail;
using Modules.Records.Application.Names.Commands.SaveNameEmployer;
using Modules.Records.Application.Names.Merging;
using Modules.Records.Application.Names.Merging.Commands.MergeNames;
using Modules.Records.Application.Names.Merging.Commands.UnmergeName;
using Modules.Records.Application.Names.Organizations.Contacts;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.History;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.MasterIndices;

/// <summary>
/// The history of a name as one reader may see it (roadmap 1.29, D15), from records that real commands changed, sealed and merged. Where something is hidden, what they are
/// told is compared as text with what they were told before it was ever recorded. What the facts of a field come to has its own tests (<c>IndexHistoryTests</c>).
/// </summary>
public sealed class NameHistoryReaderTests : MasterIndexHarness
{
    private static readonly DateTime Dob = new(1988, 4, 12);
    private static readonly DateOnly Made = new(2021, 3, 4);
    private const string Own = "512-555-0100", Theirs = "512-555-0199", OwnSsn = "234-56-7891", TheirSsn = "345-67-8912";

    private static readonly IReadOnlySet<string>
        AllButTheCustodians = Without(Permissions.RestrictedSealed), NoJuvenile = Without(Permissions.RestrictedJuvenile),
        NoPseudonym = Without(Permissions.RecordsPseudonym), NoLocations = Without(Permissions.LocationRead);

    private static IReadOnlySet<string> Without(params string[] permissions) => Permissions.Agency.Except(permissions).ToHashSet();

    public NameHistoryReaderTests() => ActWith(Without());

    private async Task<IndexHistory?> ReadAsync(Guid nameId, bool tellsErrors = true)
    {
        using var scope = Provider.CreateScope();
        return await NameHistoryReader.ReadAsync(
            scope.ServiceProvider.GetRequiredService<IApplicationDbContext>(), scope.ServiceProvider.GetRequiredService<ICurrentUserContext>(), nameId, tellsErrors, CancellationToken.None);
    }

    /// <summary>Everything a screen could make of it, and both answers for days before, between and after.</summary>
    private async Task<string> TextAsync(Guid nameId, bool tellsErrors = true)
    {
        var history = await ReadAsync(nameId, tellsErrors);
        Assert.NotNull(history);
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        DateOnly[] days = [Made.AddDays(-1), Made, new(2022, 6, 1), today.AddDays(-2), today, today.AddDays(1)];
        return JsonSerializer.Serialize(new
        {
            history.RecordId,
            Fields = history.Fields.Select(f => new { f.Field.Key, f.ItemId, f.HasHistory, f.RemovedOn, f.Entries, Answers = days.Select(f.AsOf) }),
            Shown = days.Select(d => history.ShownOn(d)?.Select(r => new { r.RecordId, r.Showed, r.BeganOn, Values = r.Values.Select(v => new { v.Field.Key, v.ItemId, v.Entry }) })),
        });
    }

    private static IndexFieldHistory Field(IndexHistory? history, string key) => history!.Fields.Single(f => f.Field.Key == key);

    private async Task SetAsync(Guid nameId, string property, object? value)
    {
        await using var db = CreateDb();
        db.Entry(await db.Names.SingleAsync(n => n.Id == nameId)).Property(property).CurrentValue = value;
        await db.SaveChangesAsync();
    }

    private async Task<Guid> PersonAsync(string last = "Carter", string? phone = Own, string? ssn = null, DateOnly? made = null)
    {
        var id = await CreateNameAsync(last, "Marcus", Dob, phone: phone, ssn: ssn);
        await using var db = CreateDb();
        await db.Names.Where(n => n.Id == id).ExecuteUpdateAsync(s => s.SetProperty(n => n.CreatedAt, (made ?? Made).ToDateTime(new TimeOnly(18, 0), DateTimeKind.Utc)));
        return id;
    }

    /// <summary>Changed to another number and back. The fact in the middle, for a test to hide, is the one nobody can tell from the record.</summary>
    private async Task<Guid> ChangedAndBackAsync(Guid nameId)
    {
        await SetAsync(nameId, nameof(Name.PrimaryPhone), Theirs);
        await SetAsync(nameId, nameof(Name.PrimaryPhone), Own);
        await using var db = CreateDb();
        var facts = await db.IndexFacts.Where(f => f.SubjectId == nameId).OrderBy(f => f.RecordedAtUtc).Select(f => new { f.Id, f.Kind }).ToListAsync();
        Assert.Equal([IndexFactKinds.First, IndexFactKinds.Changed, IndexFactKinds.Changed], facts.Select(f => f.Kind));
        return facts[1].Id;
    }

    /// <summary>As an edit that names its report will save it (PR 2b).</summary>
    private async Task FromAsync(Guid factId, Guid incidentId)
    {
        await using var db = CreateDb();
        Assert.Equal(1, await db.IndexFacts.Where(f => f.Id == factId).ExecuteUpdateAsync(s => s
            .SetProperty(f => f.SourceOwnerType, InvolvementOwnerTypes.Incident).SetProperty(f => f.SourceOwnerId, incidentId)));
    }

    private async Task MarkJuvenileAsync(string type, Guid id)
    {
        await using var db = CreateDb();
        if (type == MasterIndexTypes.Name)
            db.AddRange(
                RestrictedRecord.NameStillClosed(id, JurisdictionId, AgencyA, RecordRestrictions.Juvenile, DateTime.UtcNow),
                new JuvenileOnlyNameRecord(id, id, CourtOrders.NameRecord, JurisdictionId, AgencyA, recordDeleted: true, DateTime.UtcNow));
        else
            db.Add(new RestrictedRecord(id, JurisdictionId, AgencyA, type, RecordRestrictions.Juvenile, DateTime.UtcNow));
        await db.SaveChangesAsync();
    }

    private void AsReader(IReadOnlySet<string> permissions) { ActAs(UserB, AgencyA); ActWith(permissions); }

    private void AsClerk() { ActAs(UserA, AgencyA); ActWith(Without()); }

    private async Task<Guid> MergeAsync(Guid survivor, Guid retired, params string[] fields) =>
        (await Send(new MergeNamesCommand(survivor, retired, fields, "Same person: fingerprints match"))).MergeId;

    // ---- Who may see the name ----

    [Fact]
    public async Task Whoever_may_not_open_the_name_is_told_nothing()
    {
        var name = await PersonAsync();
        Assert.NotNull(await ReadAsync(name));
        Assert.Null(await ReadAsync(Guid.NewGuid()));

        AsReader(Without(Permissions.NameRead));
        Assert.Null(await ReadAsync(name));

        AsReader(NoJuvenile);
        Assert.NotNull(await ReadAsync(name));
        await MarkJuvenileAsync(MasterIndexTypes.Name, name);
        Assert.Null(await ReadAsync(name));
        AsReader(Without());
        Assert.NotNull(await ReadAsync(name));
    }

    [Fact]
    public async Task Every_field_answers_and_a_changed_one_with_both_values()
    {
        var name = await PersonAsync();
        var email = await Send(new SaveNameEmailCommand(name, null, "marcus@example.com"));
        await SetAsync(name, nameof(Name.PrimaryPhone), Theirs);

        var history = await ReadAsync(name);

        Assert.Equal(["birth-date", "email", "name", "primary-phone", "type"], history!.Fields.Select(f => f.Field.Key).Order());
        Assert.Equal(["primary-phone"], history.Fields.Where(f => f.HasHistory).Select(f => f.Field.Key));
        var phone = Field(history, "primary-phone");
        Assert.Contains(Own, phone.AsOf(new DateOnly(2022, 6, 1)).LastKnown!.Value, StringComparison.Ordinal);
        Assert.Contains(Theirs, phone.AsOf(new DateOnly(2022, 6, 1)).Next!.Value, StringComparison.Ordinal);
        Assert.Equal((email, (Guid?)UserA), (Field(history, "email").ItemId, Field(history, "email").Entries.Single().RecordedByUserId));

        // A row that was removed is history.
        await Send(new RemoveNameProfileItemCommand(name, NameProfileItemKinds.Email, email));
        var removed = Field(await ReadAsync(name), "email");
        Assert.True(removed.HasHistory);
        Assert.NotNull(removed.RemovedOn);
    }

    // ---- Hidden reports ----

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task What_a_sealed_report_gave_leaves_nothing_but_to_a_custodian(bool tellsErrors)
    {
        var name = await PersonAsync();
        AsReader(AllButTheCustodians);
        var before = await TextAsync(name, tellsErrors);
        AsClerk();
        var incident = await CreateIncidentAsync();
        await FromAsync(await ChangedAndBackAsync(name), incident);
        await Send(new SaveNameEmailCommand(name, null, "marcus@example.com", InvolvementOwnerTypes.Incident, incident));
        await SealAsync(InvolvementOwnerTypes.Incident, incident);

        AsReader(AllButTheCustodians);
        Assert.Equal(before, await TextAsync(name, tellsErrors));

        // Another agency's custodian shares the index, and is none of this agency's records.
        ActAs(Guid.NewGuid(), AgencyB);
        ActWith(Without());
        Assert.Equal(before, await TextAsync(name, tellsErrors));

        AsReader(Without());
        var history = await ReadAsync(name, tellsErrors);
        Assert.Equal([false, true, false], Field(history, "primary-phone").Entries.Select(e => e.SealedSince));
        Assert.Equal((true, (Guid?)incident), (Field(history, "email").Entries.Single().SealedSince, Field(history, "email").Entries.Single().Source?.OwnerId));
    }

    /// <summary>A juvenile's report closes no value of the record, so the one it shows has to be explained to whoever may not know of the report.</summary>
    [Fact]
    public async Task What_the_record_still_shows_from_a_closed_report_is_an_edit_with_no_report()
    {
        var name = await PersonAsync();
        var incident = await CreateIncidentAsync();
        await SetAsync(name, nameof(Name.PrimaryPhone), Theirs);
        await using (var db = CreateDb())
            await FromAsync(await db.IndexFacts.Where(f => f.SubjectId == name && f.Kind == IndexFactKinds.Changed).Select(f => f.Id).SingleAsync(), incident);
        await MarkJuvenileAsync(InvolvementOwnerTypes.Incident, incident);

        AsReader(NoJuvenile);
        var entry = Field(await ReadAsync(name), "primary-phone").Entries[^1];
        Assert.Contains(Theirs, entry.Value, StringComparison.Ordinal);
        Assert.Equal((IndexFactKinds.Changed, (SourceReport?)null, IndexFactDateBases.Recorded), (entry.Kind, entry.Source, entry.Date.Basis));
        Assert.DoesNotContain(incident.ToString(), await TextAsync(name), StringComparison.OrdinalIgnoreCase);

        AsReader(Without());
        Assert.Equal(incident, Field(await ReadAsync(name), "primary-phone").Entries[^1].Source?.OwnerId);
    }

    /// <summary>A custodian closed it with a sealed record (D16): the order's own agency's custodians alone are shown it.</summary>
    [Fact]
    public async Task What_an_order_closed_is_shown_to_that_agencys_custodians_alone()
    {
        var name = await PersonAsync();
        AsReader(AllButTheCustodians);
        var before = await TextAsync(name);
        AsClerk();
        var fact = await ChangedAndBackAsync(name);
        await RestrictFromPublicAsync(CourtOrders.IncidentRecord, await CreateIncidentAsync());
        await using (var db = CreateDb())
        {
            var line = await db.CourtOrders.SelectMany(o => o.ScopeLines).Select(l => l.Id).SingleAsync();
            await db.IndexFacts.Where(f => f.Id == fact).ExecuteUpdateAsync(s => s.SetProperty(f => f.ClosedByOrderLineId, line));
        }

        AsReader(AllButTheCustodians);
        Assert.Equal(before, await TextAsync(name));
        ActAs(Guid.NewGuid(), AgencyB);
        ActWith(Without());
        Assert.Equal(before, await TextAsync(name));
        AsReader(Without());
        Assert.Equal([false, true, false], Field(await ReadAsync(name), "primary-phone").Entries.Select(e => e.SealedSince));
    }

    // ---- What was wrong ----

    [Fact]
    public async Task That_a_value_was_wrong_is_told_only_to_who_may_know_it_and_with_it_what_the_record_showed()
    {
        var name = await PersonAsync();
        var wrong = await ChangedAndBackAsync(name);
        await using (var db = CreateDb())
        {
            // As saying so will save it (PR 7).
            await db.IndexFacts.Where(f => f.Id == wrong).ExecuteUpdateAsync(s => s.SetProperty(f => f.InErrorAtUtc, DateTime.UtcNow));
            await db.IndexFacts.Where(f => f.SubjectId == name && f.Kind == IndexFactKinds.Changed && f.Id != wrong)
                .ExecuteUpdateAsync(s => s.SetProperty(f => f.CorrectsFactId, wrong).SetProperty(f => f.Kind, IndexFactKinds.Corrected));
        }

        var told = await ReadAsync(name);
        Assert.Equal([false, true, false], Field(told, "primary-phone").Entries.Select(e => e.InError));
        Assert.NotNull(told!.ShownOn(Made));

        var untold = await ReadAsync(name, tellsErrors: false);
        Assert.Null(untold!.ShownOn(Made));
        Assert.DoesNotContain(Theirs, await TextAsync(name, tellsErrors: false), StringComparison.Ordinal);
        Assert.DoesNotContain(IndexFactKinds.Corrected, Field(untold, "primary-phone").Entries.Select(e => e.Kind));
    }

    // ---- Merges ----

    [Fact]
    public async Task A_survivors_history_has_the_merged_records_and_each_says_what_it_showed()
    {
        var survivor = await PersonAsync();
        var retired = await PersonAsync("Karter", Theirs, made: new DateOnly(2016, 5, 9));
        var merge = await MergeAsync(survivor, retired, NameMergeFields.PrimaryPhone);
        await BackdateAsync(merge, days: 3);

        var phone = Field(await ReadAsync(survivor), "primary-phone");
        Assert.Contains(phone.Entries, e => e.Kind == IndexFactKinds.Merged && e.RecordId == survivor);
        Assert.Contains(phone.Entries, e => e.Kind == IndexFactKinds.First && e.RecordId == retired);
        Assert.Contains(Theirs, phone.AsOf(new DateOnly(2018, 1, 1)).LastKnown!.Value, StringComparison.Ordinal);

        var (then, now) = (new DateOnly(2022, 6, 1), DateOnly.FromDateTime(DateTime.UtcNow));
        Assert.Equal([Own, Theirs], (await PhonesAsync(survivor, then)).Order());
        Assert.Equal([Theirs], await PhonesAsync(survivor, now));
        Assert.Equal(
            [(survivor, IndexRecordShowed.Values), (retired, IndexRecordShowed.Merged)],
            (await ReadAsync(survivor))!.ShownOn(now)!.Select(r => (r.RecordId, r.Showed)));
    }

    /// <summary>In the answer of every day, as if they had never been merged. In what the record showed, the number that was not hers, and that it was undone.</summary>
    [Fact]
    public async Task An_undone_merge_is_only_in_what_the_record_showed()
    {
        var survivor = await PersonAsync();
        var retired = await PersonAsync("Karter", Theirs, made: new DateOnly(2016, 5, 9));
        var (before, theirsBefore) = (await TextAsync(survivor, tellsErrors: false), await TextAsync(retired));

        var merge = await MergeAsync(survivor, retired, NameMergeFields.PrimaryPhone);
        await BackdateAsync(merge, days: 3);
        await Send(new UnmergeNameCommand(merge, "Different people after all"));

        Assert.Equal(before, await TextAsync(survivor, tellsErrors: false));
        var now = DateOnly.FromDateTime(DateTime.UtcNow);
        Assert.Equal([Theirs], await PhonesAsync(survivor, now.AddDays(-2)));
        Assert.Equal([Own], await PhonesAsync(survivor, now.AddDays(1)));
        var shown = Assert.Single((await ReadAsync(survivor))!.ShownOn(now.AddDays(-2))!);
        Assert.True(shown.Values.Single(v => v.Field.Key == "primary-phone").Entry.Undone);
        // The alias the merge made of the other's name was on it too, and is no alias of hers.
        Assert.True(shown.Values.Single(v => v.Field.Key == "alias").Entry.Undone);

        Assert.Equal(IndexRecordShowed.Merged, Assert.Single((await ReadAsync(retired))!.ShownOn(now.AddDays(-2))!).Showed);
        Assert.Equal(theirsBefore, (await TextAsync(retired)).Replace($"\"Showed\":{(int)IndexRecordShowed.Merged},\"BeganOn\":null,\"Values\":[]", ShownOf(theirsBefore), StringComparison.Ordinal));

        static string ShownOf(string text) => text[text.LastIndexOf("\"Showed\"", StringComparison.Ordinal)..^4];
    }

    /// <summary>The other record is a juvenile's only: that the two were ever one is for who may know of that record.</summary>
    [Fact]
    public async Task A_merge_with_a_record_the_reader_may_not_open_is_not_told_and_undone_never_was()
    {
        var survivor = await PersonAsync();
        var retired = await PersonAsync("Karter", Theirs, made: new DateOnly(2016, 5, 9));
        AsReader(NoJuvenile);
        var before = await TextAsync(survivor);
        AsClerk();
        var merge = await MergeAsync(survivor, retired, NameMergeFields.PrimaryPhone);
        await BackdateAsync(merge, days: 3);
        await MarkJuvenileAsync(MasterIndexTypes.Name, retired);
        // While they are one, both are closed or neither is. The reader asks of each all the same.
        AsReader(NoJuvenile);
        Assert.Null(await ReadAsync(survivor));
        await using (var db = CreateDb())
            Assert.Equal(1, await db.JuvenileOnlyNameRecords.Where(j => j.NameId == survivor).ExecuteDeleteAsync());

        // The number is on the record for everybody: an edit like any other.
        AsReader(NoJuvenile);
        var phone = Field(await ReadAsync(survivor), "primary-phone");
        Assert.DoesNotContain(IndexFactKinds.Merged, phone.Entries.Select(e => e.Kind));
        var text = await TextAsync(survivor);
        Assert.DoesNotContain(retired.ToString(), text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(merge.ToString(), text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(Theirs, text, StringComparison.Ordinal);

        AsClerk();
        await Send(new UnmergeNameCommand(merge, "Different people after all"));

        AsReader(NoJuvenile);
        Assert.Equal(before, await TextAsync(survivor));
        AsClerk();
        Assert.NotEqual(before, await TextAsync(survivor));
    }

    // ---- Protected victims, contacts, and what is shown masked ----

    [Fact]
    public async Task Whoever_is_shown_a_pseudonym_gets_no_history_of_what_tells_who_it_is_and_is_not_told_so()
    {
        var name = await PersonAsync();
        var incident = await CreateIncidentAsync();
        var involvement = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incident, name, await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim")));
        await Send(new RecordVictimPseudonymCommand(involvement, "A.B.", VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 20)));
        AsReader(NoPseudonym);
        var before = await TextAsync(name);
        AsClerk();
        await ChangedAndBackAsync(name);
        Assert.Equal(["primary-phone"], (await ReadAsync(name))!.Fields.Where(f => f.HasHistory).Select(f => f.Field.Key));

        AsReader(NoPseudonym);
        Assert.Equal(before, await TextAsync(name));
    }

    /// <summary>Typed a month ago, before any merge of these tests.</summary>
    private async Task<Guid> OldEmailAsync(Guid nameId, string address)
    {
        var id = await Send(new SaveNameEmailCommand(nameId, null, address));
        await using var db = CreateDb();
        await db.Names.SelectMany(n => n.Emails).Where(e => e.Id == id).ExecuteUpdateAsync(s => s.SetProperty(e => e.RecordedAtUtc, DateTime.UtcNow.AddDays(-30)));
        return id;
    }

    private async Task ProtectAsync(Guid nameId)
    {
        var involvement = await Send(new LinkNameInvolvementCommand(
            InvolvementOwnerTypes.Incident, await CreateIncidentAsync(), nameId, await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim")));
        await Send(new RecordVictimPseudonymCommand(involvement, "A.B.", VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 20)));
    }

    /// <summary>
    /// A record merged into a protected victim's has fields that would tell who it is and fields that would not. To leave out the first alone would be a gap that nobody else's
    /// history has: the same as before the merge, as everything that the page shows is.
    /// </summary>
    [Fact]
    public async Task What_was_merged_into_a_protected_victim_leaves_no_gap_that_tells_of_them()
    {
        var name = await PersonAsync();
        // The same person twice, with nothing that the other record does not say.
        var twin = await PersonAsync(phone: null, made: new DateOnly(2016, 5, 9));
        await ProtectAsync(name);
        AsReader(NoPseudonym);
        var before = await TextAsync(name);
        AsClerk();
        var merge = await MergeAsync(name, twin);
        await BackdateAsync(merge, days: 3);

        AsReader(NoPseudonym);
        Assert.Equal(before, await TextAsync(name));
        AsReader(Without());
        Assert.NotEqual(before, await TextAsync(name));

        AsClerk();
        await Send(new UnmergeNameCommand(merge, "Different people after all"));
        AsReader(NoPseudonym);
        Assert.Equal(before, await TextAsync(name));
    }

    /// <summary>What the page shows since is told, and not where it came from.</summary>
    [Fact]
    public async Task What_a_merge_gave_a_protected_victim_is_an_edit_to_whoever_is_not_told_who_they_are()
    {
        var name = await PersonAsync();
        var other = await PersonAsync("Karter", Theirs, ssn: TheirSsn, made: new DateOnly(2016, 5, 9));
        var email = await OldEmailAsync(other, "marcus@example.com");
        await ProtectAsync(name);
        var merge = await MergeAsync(name, other, NameMergeFields.PrimaryPhone, NameMergeFields.SocialSecurityNumber);
        await BackdateAsync(merge, days: 3);

        AsReader(NoPseudonym);
        var history = await ReadAsync(name);

        Assert.All(history!.Fields, f => Assert.Single(f.Entries));
        Assert.Equal((IndexFactKinds.Filled, IndexFactDateBases.Recorded), (Field(history, "ssn").Entries[0].Kind, Field(history, "ssn").Entries[0].Date.Basis));
        Assert.Equal(email, Field(history, "email").ItemId);
        var text = await TextAsync(name);
        Assert.DoesNotContain(other.ToString(), text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(merge.ToString(), text, StringComparison.OrdinalIgnoreCase);
        // Nor is there a day on which the row that came along was nobody's.
        Assert.All(new[] { -10, 1 }, day => Assert.Contains(history.ShownOn(DateOnly.FromDateTime(DateTime.UtcNow).AddDays(day))!.Single().Values, v => v.ItemId == email));
    }

    /// <summary>The same merge undone, read on the other record: what it said for those days is the protected person's, and none of it is on their own page's history.</summary>
    [Fact]
    public async Task What_a_protected_victim_left_on_a_record_they_were_merged_into_is_not_shown_on_it()
    {
        var survivor = await PersonAsync();
        var victim = await PersonAsync("Karter", Theirs, made: new DateOnly(2016, 5, 9));
        await OldEmailAsync(victim, "marcus@example.com");
        await ProtectAsync(victim);
        AsReader(NoPseudonym);
        var (before, theirs) = (await TextAsync(survivor), await TextAsync(victim));
        AsClerk();
        var merge = await MergeAsync(survivor, victim, NameMergeFields.PrimaryPhone);
        await BackdateAsync(merge, days: 3);
        await Send(new UnmergeNameCommand(merge, "Different people after all"));

        AsReader(NoPseudonym);
        Assert.Equal(before, await TextAsync(survivor));
        Assert.Equal(theirs, await TextAsync(victim));
        AsReader(Without());
        Assert.Contains("Karter", await TextAsync(survivor), StringComparison.Ordinal);
    }

    /// <summary>A row goes with a merge and comes back with its undoing. What was typed on it meanwhile was typed on the other person's page.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task What_was_typed_on_a_row_while_it_was_on_a_record_the_reader_is_not_told_of_is_not_shown(bool isProtected)
    {
        var name = await PersonAsync();
        var email = await OldEmailAsync(name, "marcus@example.com");
        var other = await CreateNameAsync("Karter", "Lena", new DateTime(1990, 2, 2));
        var merge = await MergeAsync(other, name);
        await BackdateAsync(merge, days: 3);
        await Send(new SaveNameEmailCommand(other, email, "lena@shelter.example.com"));
        await Send(new SaveNameEmailCommand(other, email, "front@example.com"));
        await Send(new UnmergeNameCommand(merge, "Different people after all"));
        if (isProtected)
            await ProtectAsync(other);
        else
            await MarkJuvenileAsync(MasterIndexTypes.Name, other);

        AsReader(Without());
        Assert.Contains("lena@shelter.example.com", await TextAsync(name), StringComparison.Ordinal);

        AsReader(isProtected ? NoPseudonym : NoJuvenile);
        var text = await TextAsync(name);
        Assert.DoesNotContain("lena@shelter.example.com", text, StringComparison.Ordinal);
        Assert.DoesNotContain(other.ToString(), text, StringComparison.OrdinalIgnoreCase);
        // What the row said before, and what the page shows of it now.
        var entries = Field(await ReadAsync(name), "email").Entries;
        Assert.Equal(["marcus@example.com", "front@example.com"], entries.Select(e => e.Value));
    }

    /// <summary>The page shows a row that somebody removed no longer, so what it said last is not what everybody sees.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task What_a_row_said_when_it_was_removed_on_a_record_the_reader_is_not_told_of_is_not_shown(bool isProtected)
    {
        var name = await PersonAsync();
        var email = await OldEmailAsync(name, "marcus@example.com");
        var other = await CreateNameAsync("Karter", "Lena", new DateTime(1990, 2, 2));
        var merge = await MergeAsync(other, name);
        await BackdateAsync(merge, days: 3);
        await Send(new SaveNameEmailCommand(other, email, "lena@shelter.example.com"));
        await Send(new RemoveNameProfileItemCommand(other, NameProfileItemKinds.Email, email));
        await Send(new UnmergeNameCommand(merge, "Different people after all"));
        if (isProtected)
            await ProtectAsync(other);
        else
            await MarkJuvenileAsync(MasterIndexTypes.Name, other);

        AsReader(Without());
        Assert.Contains("lena@shelter.example.com", await TextAsync(name), StringComparison.Ordinal);

        AsReader(isProtected ? NoPseudonym : NoJuvenile);
        Assert.DoesNotContain("lena@shelter.example.com", await TextAsync(name), StringComparison.Ordinal);
        var left = Field(await ReadAsync(name), "email");
        Assert.Equal(["marcus@example.com"], left.Entries.Select(e => e.Value));
        Assert.NotNull(left.RemovedOn);
    }

    /// <summary>
    /// A merge of two businesses' or two persons' records points everybody's rows at the one that stays, and its undoing points them back: the same employer, the same contact (D13).
    /// What was typed on such a row meanwhile names the other record.
    /// </summary>
    [Fact]
    public async Task A_row_changed_while_the_one_it_names_was_merged_by_mistake_names_the_same_one_all_along()
    {
        var shop = await CreateNameAsync("Acme Supply", null, nameType: NameTypes.Business);
        var (victim, other) = (await PersonAsync(), await PersonAsync("Karter", null));
        var row = await Send(new SaveNameOrganizationContactCommand(shop, null, victim, OrganizationContactRoles.KeyHolder, null, null, Own, null, null));
        var (mine, theirs) = (await CreateNameAsync("Harbor Cafe", null, nameType: NameTypes.Business), await CreateNameAsync("Harbor Cafe and Bar", null, nameType: NameTypes.Business));
        var clerk = await PersonAsync("Young", null);
        var job = await Send(new SaveNameEmployerCommand(clerk, null, "Harbor Cafe", mine, "Cook", null, null));

        var merges = new[] { await MergeAsync(other, victim), await MergeAsync(theirs, mine) };
        await Send(new SaveNameOrganizationContactCommand(shop, row, other, OrganizationContactRoles.EmergencyContact, null, null, Own, null, null));
        await Send(new SaveNameEmployerCommand(clerk, job, "Harbor Cafe", theirs, "Manager", null, null));
        foreach (var merge in merges)
            await Send(new UnmergeNameCommand(merge, "Not the same after all"));

        var history = Field(await ReadAsync(clerk), "employer");
        Assert.Equal([IndexFactKinds.First, IndexFactKinds.Changed], history.Entries.Select(e => e.Kind));
        Assert.All(history.Entries, e => Assert.Contains(mine.ToString(), e.Value, StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(theirs.ToString(), await TextAsync(clerk), StringComparison.OrdinalIgnoreCase);
        history = Field(await ReadAsync(shop), "contact");
        Assert.Equal([IndexFactKinds.First, IndexFactKinds.Changed], history.Entries.Select(e => e.Kind));
        Assert.All(history.Entries, e => Assert.Contains(victim.ToString(), e.Value, StringComparison.OrdinalIgnoreCase));

        // Who is not told who the contact is learns of no other person that they were once taken for.
        await ProtectAsync(victim);
        AsReader(NoPseudonym);
        Assert.DoesNotContain(other.ToString(), await TextAsync(shop), StringComparison.OrdinalIgnoreCase);
        Assert.Single(Field(await ReadAsync(shop), "contact").Entries);
    }

    /// <summary>
    /// Merged by mistake into a person the reader is not told of, and typed on meanwhile: the phone that was typed for the contact then can be that person's, though the row
    /// names its own contact again.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task What_was_typed_for_a_contact_while_merged_into_a_person_the_reader_is_not_told_of_is_not_shown(bool isProtected)
    {
        var shop = await CreateNameAsync("Acme Supply", null, nameType: NameTypes.Business);
        var (contact, other) = (await PersonAsync(), await PersonAsync("Karter", null));
        var row = await Send(new SaveNameOrganizationContactCommand(shop, null, contact, OrganizationContactRoles.KeyHolder, null, null, Own, null, null));
        var merge = await MergeAsync(other, contact);
        await Send(new SaveNameOrganizationContactCommand(shop, row, other, OrganizationContactRoles.KeyHolder, null, null, Theirs, null, null));
        await Send(new UnmergeNameCommand(merge, "Different people after all"));
        await Send(new SaveNameOrganizationContactCommand(shop, row, contact, OrganizationContactRoles.KeyHolder, null, null, Own, null, null));
        if (isProtected)
            await ProtectAsync(other);
        else
            await MarkJuvenileAsync(MasterIndexTypes.Name, other);

        AsReader(Without());
        Assert.Contains(Theirs, await TextAsync(shop), StringComparison.Ordinal);

        AsReader(isProtected ? NoPseudonym : NoJuvenile);
        Assert.DoesNotContain(Theirs, await TextAsync(shop), StringComparison.Ordinal);
    }

    /// <summary>The start that a contact row took from the other business's goes with the merge, also out of what was typed beside it meanwhile.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task What_was_typed_beside_the_dates_that_a_merge_gave_a_contact_does_not_keep_them(bool isClosed)
    {
        var (shop, twin) = (await CreateNameAsync("Acme Supply", null, nameType: NameTypes.Business), await CreateNameAsync("ACME Supply Co", null, nameType: NameTypes.Business));
        var keeper = await PersonAsync();
        var row = await Send(new SaveNameOrganizationContactCommand(shop, null, keeper, OrganizationContactRoles.KeyHolder, new DateTime(2024, 1, 5), null, null, null, null));
        await Send(new SaveNameOrganizationContactCommand(twin, null, keeper, OrganizationContactRoles.KeyHolder, new DateTime(2019, 6, 1), null, null, null, null));
        var merge = await MergeAsync(shop, twin);
        await Send(new SaveNameOrganizationContactCommand(shop, row, keeper, OrganizationContactRoles.KeyHolder, new DateTime(2019, 6, 1), null, Own, null, null));
        await Send(new UnmergeNameCommand(merge, "Two businesses after all"));
        if (isClosed)
        {
            await MarkJuvenileAsync(MasterIndexTypes.Name, twin);
            AsReader(NoJuvenile);
            Assert.DoesNotContain("2019-06-01", await TextAsync(shop), StringComparison.Ordinal);
        }

        var contact = Field(await ReadAsync(shop), "contact");
        Assert.All(contact.Entries, e => Assert.Contains("2024-01-05", e.Value, StringComparison.Ordinal));
        Assert.Contains(Own, contact.Entries[^1].Value, StringComparison.Ordinal);
    }

    /// <summary>
    /// An update that another agency proposed for a person waits on the page of the record they were merged into. What was taken from it there stays after the undoing, until somebody
    /// sees that it was never this person's.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task What_was_proposed_for_a_record_the_reader_is_not_told_of_is_not_shown_on_another_that_it_was_merged_into(bool isProtected)
    {
        var name = await PersonAsync();
        var other = await PersonAsync("Karter", null, made: new DateOnly(2016, 5, 9));
        await using (var db = CreateDb())
        {
            db.NameProposedUpdates.Add(NameProposedUpdate.FromAutoLink(
                JurisdictionId, other, AgencyA, UserA, [nameof(Name.PrimaryPhone)], new NameProposedValues { PrimaryPhone = Theirs }, DateTime.UtcNow));
            await db.SaveChangesAsync();
        }
        var merge = await MergeAsync(name, other);
        await BackdateAsync(merge, days: 3);
        await SetAsync(name, nameof(Name.PrimaryPhone), Theirs);
        await Send(new UnmergeNameCommand(merge, "Different people after all"));
        if (isProtected)
            await ProtectAsync(other);
        else
            await MarkJuvenileAsync(MasterIndexTypes.Name, other);

        // The page still shows it: an edit like any other.
        AsReader(isProtected ? NoPseudonym : NoJuvenile);
        Assert.Equal([Own, Theirs], Field(await ReadAsync(name), "primary-phone").Entries.Select(NumberOf));

        AsClerk();
        await SetAsync(name, nameof(Name.PrimaryPhone), Own);
        Assert.Contains(Theirs, await TextAsync(name), StringComparison.Ordinal);
        AsReader(isProtected ? NoPseudonym : NoJuvenile);
        Assert.DoesNotContain(Theirs, await TextAsync(name), StringComparison.Ordinal);

        static string NumberOf(IndexHistoryEntry entry) => entry.Value!.Contains(Own, StringComparison.Ordinal) ? Own : Theirs;
    }

    /// <summary>Removed before the merge was undone, a contact row keeps the other business's start, which no page shows.</summary>
    [Fact]
    public async Task A_contact_removed_while_two_businesses_were_merged_does_not_tell_the_start_it_had_from_the_one_the_reader_may_not_see()
    {
        var (shop, twin) = (await CreateNameAsync("Acme Supply", null, nameType: NameTypes.Business), await CreateNameAsync("ACME Supply Co", null, nameType: NameTypes.Business));
        var keeper = await PersonAsync();
        var row = await Send(new SaveNameOrganizationContactCommand(shop, null, keeper, OrganizationContactRoles.KeyHolder, new DateTime(2024, 1, 5), null, null, null, null));
        await Send(new SaveNameOrganizationContactCommand(twin, null, keeper, OrganizationContactRoles.KeyHolder, new DateTime(2019, 6, 1), null, null, null, null));
        var merge = await MergeAsync(shop, twin);
        await Send(new RemoveNameProfileItemCommand(shop, NameProfileItemKinds.OrganizationContact, row));
        await Send(new UnmergeNameCommand(merge, "Two businesses after all"));
        await MarkJuvenileAsync(MasterIndexTypes.Name, twin);

        AsReader(NoJuvenile);
        Assert.DoesNotContain("2019-06-01", await TextAsync(shop), StringComparison.Ordinal);
        Assert.Contains("2024-01-05", Assert.Single(Field(await ReadAsync(shop), "contact").Entries).Value, StringComparison.Ordinal);
    }

    /// <summary>
    /// A merge by mistake gave a middle name, and somebody corrected the last name meanwhile. Undoing it takes the middle name off. The correction was made the day it was made.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task What_was_corrected_beside_a_merged_part_counts_from_the_day_it_was_corrected(bool isClosed)
    {
        var name = await PersonAsync();
        var other = await PersonAsync("Karter", Theirs, made: new DateOnly(2016, 5, 9));
        await using (var db = CreateDb())
            await db.Names.Where(n => n.Id == other).ExecuteUpdateAsync(s => s.SetProperty(n => n.MiddleName, "Quincy"));
        var merge = await MergeAsync(name, other, NameMergeFields.MiddleName);
        await BackdateAsync(merge, days: 10);
        await SetAsync(name, nameof(Name.LastOrBusinessName), "Cartier");
        await using (var db = CreateDb())
        {
            var (fact, then) = (await db.IndexFacts.Where(f => f.SubjectId == name && f.Field == "name").OrderByDescending(f => f.RecordedAtUtc).FirstAsync(), DateTime.UtcNow.AddDays(-5));
            await db.IndexFacts.Where(f => f.Id == fact.Id).ExecuteUpdateAsync(s => s.SetProperty(f => f.RecordedAtUtc, then).SetProperty(f => f.ShownFromUtc, then)
                .SetProperty(f => f.EarliestOn, DateOnly.FromDateTime(then)).SetProperty(f => f.LatestOn, DateOnly.FromDateTime(then)));
        }

        await Send(new UnmergeNameCommand(merge, "Different people after all"));

        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var field = Field(await ReadAsync(name), "name");
        Assert.Equal(["Carter", "Cartier"], field.Entries.Select(e => LastNameOf(e.Value)));
        Assert.DoesNotContain("Quincy", string.Concat(field.Entries.Select(e => e.Value)), StringComparison.Ordinal);
        Assert.Equal("Carter", LastNameOf(field.AsOf(today.AddDays(-8)).LastKnown?.Value));
        Assert.Equal("Cartier", LastNameOf(field.AsOf(today.AddDays(-3)).LastKnown?.Value));
        if (!isClosed)
            return;

        // Who may not be told of the merge is told of an edit, and an edit is of the day it was recorded.
        await MarkJuvenileAsync(MasterIndexTypes.Name, other);
        AsReader(NoJuvenile);
        var last = Field(await ReadAsync(name), "name").Entries[^1];
        Assert.Equal(("Cartier", IndexFactKinds.Changed), (LastNameOf(last.Value), last.Kind));
        Assert.InRange(last.RecordedAtUtc!.Value.Date - last.Date.LatestOn!.Value.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero, TimeSpan.FromDays(1));
    }

    /// <summary>Typed back while two records were merged by mistake: what the record shows is the newest again, and not the value that it replaced.</summary>
    [Fact]
    public async Task What_an_undoing_shows_again_is_the_newest_value_also_where_an_older_one_was_typed_back()
    {
        var name = await PersonAsync();
        var other = await PersonAsync("Karter", Theirs, made: new DateOnly(2016, 5, 9));
        await using (var db = CreateDb())
            await db.Names.Where(n => n.Id == other).ExecuteUpdateAsync(s => s.SetProperty(n => n.MiddleName, "Quincy"));
        await SetAsync(name, nameof(Name.LastOrBusinessName), "Cartier");
        var merge = await MergeAsync(name, other, NameMergeFields.MiddleName);
        await SetAsync(name, nameof(Name.LastOrBusinessName), "Carter");

        await Send(new UnmergeNameCommand(merge, "Different people after all"));

        var field = Field(await ReadAsync(name), "name");
        Assert.Equal(["Carter", "Cartier", "Carter"], field.Entries.Select(e => LastNameOf(e.Value)));
        Assert.Equal("Carter", LastNameOf(field.AsOf(DateOnly.FromDateTime(DateTime.UtcNow).AddDays(1)).LastKnown?.Value));
    }

    private static string? LastNameOf(string? value) =>
        IndexFactCatalog.Find(MasterIndexTypes.Name, "name")!.PartsOf(value, null).GetValueOrDefault(nameof(Name.LastOrBusinessName));

    /// <summary>Two merges, each of them a mistake: what the first brought went on with the second. The reader may be told of the second and not of the first.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task What_came_through_another_record_from_one_the_reader_is_not_told_of_is_not_shown(bool isProtected)
    {
        var (closed, middle, last) = (
            await PersonAsync("Karter", Theirs, made: new DateOnly(2016, 5, 9)), await PersonAsync("Harper", phone: null), await PersonAsync());
        await OldEmailAsync(closed, "marcus@example.com");
        await OldEmailAsync(middle, "harper@example.com");
        var first = await MergeAsync(middle, closed, NameMergeFields.PrimaryPhone);
        await BackdateAsync(first, days: 5);
        var second = await MergeAsync(last, middle, NameMergeFields.PrimaryPhone);
        await BackdateAsync(second, days: 3);
        await Send(new UnmergeNameCommand(second, "Different people after all"));
        await Send(new UnmergeNameCommand(first, "Different people after all"));
        if (isProtected)
            await ProtectAsync(closed);
        else
            await MarkJuvenileAsync(MasterIndexTypes.Name, closed);
        string[] ofClosed = ["Karter", Theirs, "marcus@example.com", closed.ToString(), first.ToString()];

        AsReader(Without());
        var all = await TextAsync(last);
        Assert.All(ofClosed[..3], said => Assert.Contains(said, all, StringComparison.Ordinal));

        AsReader(isProtected ? NoPseudonym : NoJuvenile);
        foreach (var id in new[] { middle, last })
        {
            var text = await TextAsync(id);
            Assert.All(ofClosed, said => Assert.DoesNotContain(said, text, StringComparison.OrdinalIgnoreCase));
        }
        // What was the other record's own is told.
        var shown = (await ReadAsync(last))!.ShownOn(DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-2))!.Single().Values;
        Assert.Contains(shown, v => v.Entry is { Undone: true, Value: { } value } && value.Contains("Harper", StringComparison.Ordinal));
        Assert.Contains(shown, v => v.Entry.Value == "harper@example.com");
    }

    /// <summary>A number from a record that is told of, beside an extension from one that is not, and the merge that gave the number undone first.</summary>
    [Fact]
    public async Task A_value_with_a_part_from_a_record_the_reader_is_not_told_of_is_not_shown()
    {
        var (closed, open, name) = (await PersonAsync("Karter", null), await PersonAsync("Harper", Theirs), await PersonAsync());
        await SetAsync(closed, nameof(Name.PrimaryPhoneExtension), "7731");
        var first = await MergeAsync(name, closed, NameMergeFields.PrimaryPhoneExtension);
        await BackdateAsync(first, days: 5);
        var second = await MergeAsync(name, open, NameMergeFields.PrimaryPhone);
        await BackdateAsync(second, days: 3);
        await Send(new UnmergeNameCommand(second, "Different people after all"));
        await Send(new UnmergeNameCommand(first, "Different people after all"));
        await MarkJuvenileAsync(MasterIndexTypes.Name, closed);

        Assert.Contains(await ExtensionsAsync(), e => e);
        AsReader(NoJuvenile);
        Assert.DoesNotContain(await ExtensionsAsync(), e => e);

        async Task<List<bool>> ExtensionsAsync()
        {
            var (history, today) = ((await ReadAsync(name))!, DateOnly.FromDateTime(DateTime.UtcNow));
            return [.. Enumerable.Range(-6, 8).SelectMany(day => history.ShownOn(today.AddDays(day))!.Single().Values).Where(v => v.Field.Key == "primary-phone")
                .Select(v => v.Entry.Value!.Contains("7731", StringComparison.Ordinal))];
        }
    }

    [Fact]
    public async Task A_contact_the_reader_may_not_see_is_no_row_and_no_earlier_value()
    {
        var shop = await CreateNameAsync("Acme Supply", null, nameType: NameTypes.Business);
        var (keeper, minor) = (await PersonAsync(), await PersonAsync("Young", null));
        AsReader(NoJuvenile);
        var before = await TextAsync(shop);
        AsClerk();
        await Send(new SaveNameOrganizationContactCommand(shop, null, minor, OrganizationContactRoles.KeyHolder, null, null, Theirs, null, null));
        var row = await Send(new SaveNameOrganizationContactCommand(shop, null, keeper, OrganizationContactRoles.EmergencyContact, null, null, null, null, null));
        var with = await Send(new SaveNameOrganizationContactCommand(shop, null, minor, OrganizationContactRoles.SecurityOrAlarm, null, null, null, null, null));
        await Send(new SaveNameOrganizationContactCommand(shop, with, keeper, OrganizationContactRoles.SecurityOrAlarm, null, null, null, null, null));
        await MarkJuvenileAsync(MasterIndexTypes.Name, minor);

        AsReader(NoJuvenile);
        var contacts = (await ReadAsync(shop))!.Fields.Where(f => f.Field.Key == "contact").ToList();
        Assert.Equal(new[] { row, with }.Order(), contacts.Select(c => c.ItemId!.Value).Order());
        Assert.All(contacts, c => Assert.False(c.HasHistory));
        Assert.DoesNotContain(minor.ToString(), await TextAsync(shop), StringComparison.OrdinalIgnoreCase);

        AsClerk();
        Assert.Contains(minor.ToString(), await TextAsync(shop), StringComparison.OrdinalIgnoreCase);
        Assert.NotEqual(before, await TextAsync(shop));
    }

    /// <summary>The business's page shows the protected person as its contact, as it shows any other. What was there before is theirs.</summary>
    [Fact]
    public async Task What_a_contact_who_is_a_protected_victim_was_reached_at_before_is_not_told()
    {
        var shop = await CreateNameAsync("Acme Supply", null, nameType: NameTypes.Business);
        var (victim, next) = (await PersonAsync(), await PersonAsync("Harper", null));
        Task<Guid> SaveAsync(Guid? row, Guid person, string? phone, string role = OrganizationContactRoles.KeyHolder) =>
            Send(new SaveNameOrganizationContactCommand(shop, row, person, role, null, null, phone, null, null));
        var row = await SaveAsync(null, victim, Own);
        await ProtectAsync(victim);
        AsReader(NoPseudonym);
        var before = await TextAsync(shop);

        AsClerk();
        await SaveAsync(row, victim, Theirs);
        await SaveAsync(row, victim, Own);
        await Send(new RemoveNameProfileItemCommand(shop, NameProfileItemKinds.OrganizationContact, await SaveAsync(null, victim, Theirs, OrganizationContactRoles.EmergencyContact)));
        Assert.Contains(Theirs, await TextAsync(shop), StringComparison.Ordinal);
        AsReader(NoPseudonym);
        Assert.Equal(before, await TextAsync(shop));

        AsClerk();
        await SaveAsync(row, next, null);
        AsReader(NoPseudonym);
        var text = await TextAsync(shop);
        Assert.DoesNotContain(victim.ToString(), text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(next.ToString(), text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_Social_Security_number_is_masked_and_an_address_has_words_only_for_who_may_read_locations()
    {
        var name = await PersonAsync(ssn: OwnSsn);
        await SetAsync(name, nameof(Name.SocialSecurityNumber), TheirSsn);
        var place = await CreateLocationAsync("Juniper Rd");
        var address = await Send(new SaveNameAddressCommand(name, null, place, null, null, null));
        await Send(new SaveNameAddressCommand(name, address, await CreateLocationAsync("Cypress Ave"), null, null, null));

        var history = await ReadAsync(name);
        Assert.Equal(["***-**-7891", "***-**-8912"], Field(history, "ssn").Entries.Select(e => e.Value));
        var text = await TextAsync(name);
        Assert.DoesNotContain("234-56", text, StringComparison.Ordinal);
        Assert.Contains("Juniper", Field(history, "address").Entries[0].Label, StringComparison.Ordinal);
        Assert.Contains("Cypress", Field(history, "address").Entries[1].Label, StringComparison.Ordinal);

        AsReader(NoLocations);
        text = await TextAsync(name);
        Assert.DoesNotContain("Juniper", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Cypress", text, StringComparison.Ordinal);
    }

    /// <summary>The record still shows the address that a closed report gave, and the words kept with it are those of that day: the place has lost the name of who lives there since.</summary>
    [Fact]
    public async Task The_words_of_an_address_from_a_closed_report_do_not_name_a_protected_person_who_lives_there()
    {
        var (name, home, incident) = (await PersonAsync(), await CreateLocationAsync("Main St"), await CreateIncidentAsync());
        await SetAddressAsync("Harbinger residence, 100 Main St, Austin");
        var victim = await CreateNameAsync("Harbinger", "Odalys", new DateTime(1971, 2, 3));
        await Send(new SaveNameAddressCommand(victim, null, home, null, null, null));
        await ProtectAsync(victim);
        await SetAsync(name, nameof(Name.PrimaryLocationId), home);
        await using (var db = CreateDb())
            await FromAsync(await db.IndexFacts.Where(f => f.SubjectId == name).Select(f => f.Id).SingleAsync(), incident);
        await SetAddressAsync("100 Main St, Austin");
        await MarkJuvenileAsync(InvolvementOwnerTypes.Incident, incident);

        AsReader(Without());
        Assert.Contains("Harbinger", await TextAsync(name), StringComparison.Ordinal);
        AsReader(Without(Permissions.RestrictedJuvenile, Permissions.RecordsPseudonym));
        Assert.Equal(home.ToString("D"), Field(await ReadAsync(name), "primary-address").Entries[^1].Value);
        Assert.DoesNotContain("Harbinger", await TextAsync(name), StringComparison.Ordinal);

        async Task SetAddressAsync(string address)
        {
            await using var db = CreateDb();
            db.Entry(await db.Locations.SingleAsync(l => l.Id == home)).Property(l => l.Address).CurrentValue = address;
            await db.SaveChangesAsync();
        }
    }

    /// <summary>A row goes with a merge, and what was typed there keeps whose it is.</summary>
    [Fact]
    public async Task A_detail_row_is_told_on_the_record_it_was_on()
    {
        var survivor = await PersonAsync();
        var retired = await PersonAsync("Karter", null, made: new DateOnly(2016, 5, 9));
        var alias = await Send(new SaveNameAliasCommand(retired, null, null, "Cartier", "Marc", null));
        await using (var db = CreateDb())
            await db.Names.SelectMany(n => n.Aliases).Where(a => a.Id == alias).ExecuteUpdateAsync(s => s.SetProperty(a => a.RecordedAtUtc, DateTime.UtcNow.AddDays(-30)));
        await BackdateAsync(await MergeAsync(survivor, retired), days: 3);

        var history = (await ReadAsync(survivor))!;
        var now = DateOnly.FromDateTime(DateTime.UtcNow);
        Assert.Equal(retired, Assert.Single(history.ShownOn(now.AddDays(-10))!, r => r.Values.Any(v => v.ItemId == alias)).RecordId);
        Assert.Equal(survivor, Assert.Single(history.ShownOn(now)!, r => r.Values.Any(v => v.ItemId == alias)).RecordId);
    }

    private async Task<List<string>> PhonesAsync(Guid nameId, DateOnly day) =>
        [.. (await ReadAsync(nameId))!.ShownOn(day)!.SelectMany(r => r.Values).Where(v => v.Field.Key == "primary-phone")
            .Select(v => v.Entry.Value!.Contains(Own, StringComparison.Ordinal) ? Own : Theirs)];

    /// <summary>As if they had been merged that many days ago, with every fact and row that the merge wrote.</summary>
    private async Task BackdateAsync(Guid mergeId, int days)
    {
        await using var db = CreateDb();
        var (merged, then) = (await db.NameMerges.Where(m => m.Id == mergeId).Select(m => m.MergedAtUtc).SingleAsync(), DateTime.UtcNow.AddDays(-days));
        await db.NameMerges.Where(m => m.Id == mergeId).ExecuteUpdateAsync(s => s.SetProperty(m => m.MergedAtUtc, then));
        await db.IndexFacts.Where(f => f.MergeId == mergeId).ExecuteUpdateAsync(s => s.SetProperty(f => f.RecordedAtUtc, then).SetProperty(f => f.ShownFromUtc, then));
        await db.Names.SelectMany(n => n.Aliases).Where(a => a.RecordedAtUtc >= merged).ExecuteUpdateAsync(s => s.SetProperty(a => a.RecordedAtUtc, then));
    }
}
