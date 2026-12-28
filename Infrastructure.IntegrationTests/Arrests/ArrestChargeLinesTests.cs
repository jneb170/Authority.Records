using FluentValidation;
using Infrastructure.IntegrationTests.MasterIndices;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Arrests;
using Modules.Records.Application.Arrests.Commands.CreateArrest;
using Modules.Records.Application.Arrests.Commands.SaveArrestPage;
using Modules.Records.Application.Arrests.Queries.GetArrestsPage;
using Modules.Records.Application.Arrests.Tracking;
using Modules.Records.Application.Charges.Commands.UnlinkChargeFromArrest;
using Modules.Records.Application.Charges.Queries.GetChargesByArrest;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Printing.Export;
using Modules.Records.Application.Printing.Reports;
using Modules.Records.Application.Reports.Outputs;
using Modules.Records.Application.Restrictions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.Arrests;

/// <summary>
/// An arrest's charges as lines (post-MVP item 5, PR 1): their order, counts, offense date and family violence answer, saved
/// with the arrest page's whole list or with the charges to add and remove; and the numbers that follow the arrest to court.
/// Dates are fixed.
/// </summary>
public sealed class ArrestChargeLinesTests : MasterIndexHarness
{
    private const string Trn = "123456789X";
    private static readonly DateTime ArrestedAt = new(2026, 6, 15, 12, 0, 0);
    private static readonly DateOnly ArrestDay = new(2026, 6, 15);

    private async Task<Guid> ChargeAsync(string name, DateOnly? from = null, Guid? agency = null)
    {
        await using var db = CreateDb();
        var charge = Charge.FromDpsList(JurisdictionId, agency ?? AgencyA, $"9999{await db.Charges.IgnoreQueryFilters().CountAsync():0000}", name, "PC", "42.01",
            OffenseLevel.ClassAMisdemeanor, 1, from ?? new DateOnly(2020, 1, 1));
        db.Charges.Add(charge);
        await db.SaveChangesAsync();
        return charge.Id;
    }

    private async Task<Guid> ArrestAsync(string number = "A26-0901")
    {
        var nameId = await CreateNameAsync("LINES" + number[^4..], "PAT", new DateTime(1980, 1, 1));
        await using var db = CreateDb();
        var arrest = new Arrest(JurisdictionId, AgencyA, nameId, ArrestedAt, number, null);
        db.Arrests.Add(arrest);
        await db.SaveChangesAsync();
        return arrest.Id;
    }

    private async Task SaveAsync(Guid arrestId, IReadOnlyList<ArrestChargeInput>? charges, Guid[]? add = null, Guid[]? remove = null, DateTime? arrestedAt = null)
    {
        Arrest arrest;
        await using (var db = CreateDb())
            arrest = await db.Arrests.SingleAsync(a => a.Id == arrestId);
        await Send(Versioned(new SaveArrestPageCommand(arrestId, arrest.NameId!.Value, arrestedAt ?? arrest.ArrestedAt, null, arrest.ArrestNum,
            ChargeIdsToAdd: add, ChargeIdsToRemove: remove, Charges: charges)));
    }

    private Task<IReadOnlyList<RecordChargeDto>> LinesAsync(Guid arrestId) => Send(new GetChargesByArrestQuery(arrestId));

    private async Task<Guid?> VersionAsync(Guid arrestId)
    {
        await using var db = CreateDb();
        return await db.Arrests.Where(a => a.Id == arrestId).Select(a => a.ContentVersion).SingleAsync();
    }

    private static string Text(RecordChargeDto c) =>
        $"{c.ArrestLine!.Sequence} {c.OffenseName} x{c.ArrestLine.Counts} {c.ArrestLine.OffenseDate:yyyy-MM-dd} {c.ArrestLine.FamilyViolence}".TrimEnd();

    [Fact]
    public async Task The_whole_list_keeps_its_order_and_what_each_line_says()
    {
        var arrestId = await ArrestAsync();
        var theft = await ChargeAsync("THEFT");
        var assault = await ChargeAsync("ASSAULT");

        await SaveAsync(arrestId,
        [
            new(theft, Counts: 3, OffenseDate: new DateOnly(2026, 6, 1)),
            new(theft, OffenseDate: new DateOnly(2026, 6, 2)),
            new(assault, FamilyViolence: true),
        ]);

        var lines = await LinesAsync(arrestId);
        Assert.Equal(["1 THEFT x3 2026-06-01", "2 THEFT x1 2026-06-02", "3 ASSAULT x1  True"], lines.Select(Text));

        // Reordered, one changed, one gone, one new: the lines that stay keep their ids.
        await SaveAsync(arrestId,
        [
            new(assault, lines[2].ArrestLine!.LineId, 1, null, false),
            new(theft, lines[1].ArrestLine!.LineId, 2, new DateOnly(2026, 6, 2)),
        ]);

        var after = await LinesAsync(arrestId);
        Assert.Equal(["1 ASSAULT x1  False", "2 THEFT x2 2026-06-02"], after.Select(Text));
        Assert.Equal([lines[2].ArrestLine!.LineId, lines[1].ArrestLine!.LineId], after.Select(l => l.ArrestLine!.LineId));
    }

    [Fact]
    public async Task The_same_list_again_leaves_the_arrest_as_it_was()
    {
        var arrestId = await ArrestAsync();
        await SaveAsync(arrestId, [new(await ChargeAsync("THEFT"), Counts: 2), new(await ChargeAsync("ASSAULT"))]);
        var lines = await LinesAsync(arrestId);
        var version = await VersionAsync(arrestId);

        await SaveAsync(arrestId, lines.Select(l => new ArrestChargeInput(l.ChargeId, l.ArrestLine!.LineId, l.ArrestLine.Counts)).ToList());
        // Sent without their line ids too: the arrest's own lines, not new ones.
        await SaveAsync(arrestId, lines.Select(l => new ArrestChargeInput(l.ChargeId, null, l.ArrestLine!.Counts)).ToList());

        Assert.Equal(version, await VersionAsync(arrestId));
        Assert.Equal(lines.Select(l => l.ArrestLine), (await LinesAsync(arrestId)).Select(l => l.ArrestLine));

        await SaveAsync(arrestId, null);
        Assert.Equal(version, await VersionAsync(arrestId));
    }

    [Fact]
    public async Task Charges_from_before_lines_had_a_place_come_back_in_the_order_they_are_shown_and_change_nothing()
    {
        var arrestId = await ArrestAsync();
        Guid dwi = await ChargeAsync("DWI"), disorderly = await ChargeAsync("Disorderly conduct");
        await using (var db = CreateDb())
        {
            db.AddRange(new ArrestChargeLink(JurisdictionId, arrestId, disorderly, UserA), new ArrestChargeLink(JurisdictionId, arrestId, dwi, UserA));
            await db.SaveChangesAsync();
        }
        // The page's first save fills in what a bare arrest lacks; from here only the charges could change it.
        await SaveAsync(arrestId, null);
        var lines = await LinesAsync(arrestId);
        var version = await VersionAsync(arrestId);

        await SaveAsync(arrestId, lines.Select(l => new ArrestChargeInput(l.ChargeId, l.ArrestLine!.LineId, l.ArrestLine.Counts)).ToList());

        Assert.Equal(version, await VersionAsync(arrestId));
        Assert.All(await LinesAsync(arrestId), l => Assert.Null(l.ArrestLine!.Sequence));
    }

    [Fact]
    public async Task A_line_sent_without_its_id_never_takes_over_the_numbers_of_another_offense()
    {
        var arrestId = await ArrestAsync();
        var theft = await ChargeAsync("THEFT");
        DateOnly first = new(2026, 6, 1), second = new(2026, 6, 2);
        await SaveAsync(arrestId, [new(theft, OffenseDate: first)]);
        var line = Assert.Single(await LinesAsync(arrestId)).ArrestLine!.LineId;
        await SaveNumbersAsync(arrestId, null, charges: (line, ["A001"]));

        // The one of another day comes first, and the arrest's own is still the line that says what it said.
        await SaveAsync(arrestId, [new(theft, OffenseDate: second), new(theft, OffenseDate: first)]);
        var lines = await LinesAsync(arrestId);
        Assert.Equal(["1 THEFT x1 2026-06-02", "2 THEFT x1 2026-06-01"], lines.Select(Text));
        Assert.Equal(line, lines[1].ArrestLine!.LineId);
        Assert.Equal(line, Assert.Single((await Send(new GetArrestTrackingQuery(arrestId)))!.ChargeNumbers!).LineId);

        // Left out, it goes with its number, which no line that stays inherits.
        await SaveAsync(arrestId, [new(theft, OffenseDate: new DateOnly(2026, 6, 3))]);
        Assert.NotEqual(line, Assert.Single(await LinesAsync(arrestId)).ArrestLine!.LineId);
        Assert.Empty((await Send(new GetArrestTrackingQuery(arrestId)))!.ChargeNumbers!);
    }

    [Fact]
    public async Task Two_lines_of_one_charge_may_trade_offense_dates()
    {
        var arrestId = await ArrestAsync();
        var theft = await ChargeAsync("THEFT");
        DateOnly first = new(2026, 6, 1), second = new(2026, 6, 2);
        await SaveAsync(arrestId, [new(theft, OffenseDate: first), new(theft, OffenseDate: second)]);
        var lines = await LinesAsync(arrestId);

        await SaveAsync(arrestId, [new(theft, lines[0].ArrestLine!.LineId, 1, second), new(theft, lines[1].ArrestLine!.LineId, 1, first)]);

        Assert.Equal(["1 THEFT x1 2026-06-02", "2 THEFT x1 2026-06-01"], (await LinesAsync(arrestId)).Select(Text));
    }

    [Fact]
    public async Task Charges_added_and_removed_by_id_keep_working_beside_lines()
    {
        var arrestId = await ArrestAsync();
        Guid theft = await ChargeAsync("THEFT"), assault = await ChargeAsync("ASSAULT"), zeta = await ChargeAsync("ZETA");
        await using (var db = CreateDb())
        {
            // As the image before this one linked them: no place, one count.
            db.ArrestChargeLinks.AddRange(new ArrestChargeLink(JurisdictionId, arrestId, zeta, UserA), new ArrestChargeLink(JurisdictionId, arrestId, theft, UserA));
            await db.SaveChangesAsync();
        }
        Assert.Equal([" THEFT x1", " ZETA x1"], (await LinesAsync(arrestId)).Select(Text));

        // Added last, and every line gets its place, those there first in the order they were shown.
        await SaveAsync(arrestId, null, add: [assault, theft]);
        Assert.Equal(["1 THEFT x1", "2 ZETA x1", "3 ASSAULT x1"], (await LinesAsync(arrestId)).Select(Text));

        // Every line of a removed charge goes, and the rest close up.
        await SaveAsync(arrestId, [new(theft, OffenseDate: ArrestDay), new(zeta), new(theft)]);
        await SaveAsync(arrestId, null, remove: [theft]);
        Assert.Equal(["1 ZETA x1"], (await LinesAsync(arrestId)).Select(Text));

        await SaveAsync(arrestId, [new(zeta, OffenseDate: ArrestDay), new(zeta)]);
        await Send(new UnlinkChargeFromArrestCommand(arrestId, zeta));
        Assert.Empty(await LinesAsync(arrestId));
    }

    [Fact]
    public async Task A_charge_is_in_effect_on_its_offense_date_not_the_arrests()
    {
        var arrestId = await ArrestAsync();
        await ChargeAsync("EARLIER LIST ROW", new DateOnly(2019, 1, 1));
        var june = await ChargeAsync("IN FORCE FROM JUNE", new DateOnly(2026, 6, 1));

        var refused = await Assert.ThrowsAsync<DomainException>(() => SaveAsync(arrestId, [new(june, OffenseDate: new DateOnly(2026, 5, 31))]));
        Assert.Equal("charge.not-in-effect", refused.Code);
        Assert.Contains("2026-05-31, the date of the offense", refused.Message);

        await SaveAsync(arrestId, [new(june)]);
        var line = Assert.Single(await LinesAsync(arrestId)).ArrestLine!;
        // Moving a line's offense date asks again; changing its counts alone does not.
        Assert.Equal("charge.not-in-effect", (await Assert.ThrowsAsync<DomainException>(() =>
            SaveAsync(arrestId, [new(june, line.LineId, 1, new DateOnly(2026, 5, 31))]))).Code);
        await SaveAsync(arrestId, [new(june, line.LineId, 4)]);
        Assert.Equal(4, Assert.Single(await LinesAsync(arrestId)).ArrestLine!.Counts);

        // In force on the offense's date and no longer on the arrest's: its date may not be taken away again.
        var may = await ChargeAsync("IN FORCE TO MAY");
        await using (var db = CreateDb())
            await db.Charges.Where(c => c.Id == may).ExecuteUpdateAsync(s => s.SetProperty(c => c.EffectiveTo, new DateOnly(2026, 5, 31)));
        await SaveAsync(arrestId, [new(may, OffenseDate: new DateOnly(2026, 5, 20))]);
        var dated = Assert.Single(await LinesAsync(arrestId)).ArrestLine!;
        Assert.Equal("charge.not-in-effect", (await Assert.ThrowsAsync<DomainException>(() => SaveAsync(arrestId, [new(may, dated.LineId)]))).Code);
    }

    [Fact]
    public async Task An_arrest_moved_before_an_offense_on_it_is_refused()
    {
        var arrestId = await ArrestAsync();
        var theft = await ChargeAsync("THEFT");
        await SaveAsync(arrestId, [new(theft, OffenseDate: new DateOnly(2026, 6, 10))]);

        Assert.Equal(ArrestChargeLines.OffenseAfterArrestCode,
            (await Assert.ThrowsAsync<DomainException>(() => SaveAsync(arrestId, null, arrestedAt: new DateTime(2026, 6, 9, 12, 0, 0)))).Code);
        // Taking the charge off, or changing its date, in the same save is the way through.
        await SaveAsync(arrestId, null, remove: [theft], arrestedAt: new DateTime(2026, 6, 9, 12, 0, 0));
        Assert.Empty(await LinesAsync(arrestId));
    }

    [Fact]
    public async Task What_a_list_may_not_say_is_named_on_its_line()
    {
        var arrestId = await ArrestAsync();
        var theft = await ChargeAsync("THEFT");
        var line = Guid.NewGuid();

        var refused = await Assert.ThrowsAsync<ValidationException>(() => SaveAsync(arrestId,
        [
            new(theft, line, Counts: 0),
            new(theft, line, OffenseDate: new DateOnly(2026, 6, 16)),
            new(theft),
            new(Guid.Empty, Counts: 100),
        ]));
        Assert.Equal(["Charges[0].Counts", "Charges[1].LineId", "Charges[1].OffenseDate", "Charges[2].ChargeId", "Charges[3].ChargeId"],
            refused.Errors.Select(e => e.PropertyName).Order(StringComparer.Ordinal));
        Assert.Contains(refused.Errors, e => e.ErrorMessage.Contains("more counts", StringComparison.Ordinal));

        await Assert.ThrowsAsync<ValidationException>(() => SaveAsync(arrestId, [new(theft)], add: [theft]));
        await Assert.ThrowsAsync<ValidationException>(() => SaveAsync(arrestId, Enumerable.Range(0, 101).Select(_ => new ArrestChargeInput(Guid.NewGuid())).ToList()));
        Assert.Equal(ArrestChargeLines.UnknownLineCode,
            (await Assert.ThrowsAsync<DomainException>(() => SaveAsync(arrestId, [new(theft, Guid.NewGuid())]))).Code);
        Assert.Empty(await LinesAsync(arrestId));
    }

    [Fact]
    public async Task Another_agencys_charge_is_not_found_and_the_list_needs_the_charge_permission()
    {
        var arrestId = await ArrestAsync();
        var theft = await ChargeAsync("THEFT");
        await SaveAsync(arrestId, [new(theft)]);

        var other = await ChargeAsync("OTHER AGENCY'S", agency: AgencyB);
        Assert.Equal("One or more charges were not found.", (await Assert.ThrowsAsync<InvalidOperationException>(() => SaveAsync(arrestId, [new(other)]))).Message);

        // A user who cannot see the arrest's charges cannot drop them by leaving them out of the list.
        ActWith(Permissions.All.Except([Permissions.ChargeRead]).ToHashSet());
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => SaveAsync(arrestId, []));
        ActWith(null);
        Assert.Single(await LinesAsync(arrestId));
    }

    [Fact]
    public async Task A_new_arrest_takes_its_lines_in_order()
    {
        var nameId = await CreateNameAsync("LINESNEW", "PAT", new DateTime(1980, 1, 1));
        Guid theft = await ChargeAsync("THEFT"), assault = await ChargeAsync("ASSAULT");

        var number = await Send(new CreateArrestCommand(nameId, ArrestedAt, [], "A26-0999",
            Charges: [new(theft, Counts: 2, OffenseDate: ArrestDay), new(assault, FamilyViolence: true)]));

        Guid arrestId;
        await using (var db = CreateDb())
            arrestId = await db.Arrests.Where(a => a.RecordNumber == number).Select(a => a.Id).SingleAsync();
        Assert.Equal(["1 THEFT x2 2026-06-15", "2 ASSAULT x1  True"], (await LinesAsync(arrestId)).Select(Text));

        await Assert.ThrowsAsync<ValidationException>(() => Send(new CreateArrestCommand(nameId, ArrestedAt, [], "A26-1000", ChargeIds: [theft], Charges: [new(theft)])));
        await Assert.ThrowsAsync<ValidationException>(() => Send(new CreateArrestCommand(nameId, ArrestedAt, [], "A26-1000", Charges: [new(theft, Guid.NewGuid())])));
        await Assert.ThrowsAsync<ValidationException>(() => Send(new CreateArrestCommand(nameId, ArrestedAt, [], "A26-1000",
            Charges: [new(theft, OffenseDate: ArrestDay.AddDays(1))])));
    }

    private Task SaveNumbersAsync(Guid arrestId, Guid? version, string? trn = Trn, string? sid = "5123456", string? booking = "118",
        params (Guid Line, string[] Numbers)[] charges) =>
        Send(new SaveArrestTrackingCommand(arrestId, version, booking, trn, sid,
            charges.Select(c => new ArrestChargeNumbersInput(c.Line, c.Numbers)).ToList()));

    [Fact]
    public async Task The_numbers_are_recorded_on_a_closed_arrest_without_its_lock_and_change_nothing_it_says()
    {
        var arrestId = await ArrestAsync();
        await SaveAsync(arrestId, [new(await ChargeAsync("THEFT"), Counts: 2)]);
        var line = Assert.Single(await LinesAsync(arrestId)).ArrestLine!.LineId;
        await using (var db = CreateDb())
            await db.Arrests.Where(a => a.Id == arrestId).ExecuteUpdateAsync(s => s.SetProperty(a => a.Status, RecordStatus.Closed));
        var version = await VersionAsync(arrestId);

        ActAs(UserB, AgencyA);
        await SaveNumbersAsync(arrestId, null, charges: (line, ["A001", "A002"]));
        ActAs(UserA, AgencyA);

        var numbers = (await Send(new GetArrestTrackingQuery(arrestId)))!;
        Assert.Equal(("118", Trn, "05123456"), (numbers.BookingNumber, numbers.StateTrackingNumber, numbers.StateIdNumber));
        Assert.Equal(["A001", "A002"], Assert.Single(numbers.ChargeNumbers!).Numbers);
        Assert.Equal("Tracking number (TRN)", numbers.Labels.StateTrackingNumber);
        Assert.Empty(numbers.SameNumber);
        Assert.Equal(version, await VersionAsync(arrestId));
        await using (var db = CreateDb())
        {
            Assert.Empty(await db.ArrestContributors.Where(c => c.ArrestId == arrestId && c.UserId == UserB).ToListAsync());
            // Nor does typing a number let them see the arrest if it is restricted later.
            Assert.Empty(await db.RecordAccessGrants.IgnoreQueryFilters().Where(g => g.RecordId == arrestId && g.UserId == UserB).ToListAsync());
        }

        // Made from older numbers: refused. From these: saved, while the report waits for its review and someone else works on it.
        await Assert.ThrowsAsync<RecordVersionConflictException>(() => SaveNumbersAsync(arrestId, null, booking: "119"));
        await using (var db = CreateDb())
            await db.Arrests.Where(a => a.Id == arrestId).ExecuteUpdateAsync(s => s.SetProperty(a => a.Status, RecordStatus.Open)
                .SetProperty(a => a.ReviewStatus, ReviewStatuses.Pending).SetProperty(a => a.LockedByUserId, UserB).SetProperty(a => a.LockedAtUtc, DateTime.UtcNow));
        await SaveNumbersAsync(arrestId, numbers.Version, booking: "119", charges: (line, ["A002"]));
        await using (var db = CreateDb())
            Assert.Equal((ReviewStatuses.Pending, (Guid?)UserB),
                await db.Arrests.Where(a => a.Id == arrestId).Select(a => ValueTuple.Create(a.ReviewStatus, a.LockedByUserId)).SingleAsync());
        Assert.Equal(["A002"], Assert.Single((await Send(new GetArrestTrackingQuery(arrestId)))!.ChargeNumbers!).Numbers);

        await using (var db = CreateDb())
            await db.Arrests.Where(a => a.Id == arrestId).ExecuteUpdateAsync(s => s.SetProperty(a => a.Status, RecordStatus.Archived));
        var current = (await Send(new GetArrestTrackingQuery(arrestId)))!.Version;
        Assert.Equal(SaveArrestTrackingHandler.ArchivedCode, (await Assert.ThrowsAsync<DomainException>(() => SaveNumbersAsync(arrestId, current))).Code);
    }

    [Fact]
    public async Task Two_charges_may_trade_suffixes_and_a_line_taken_off_takes_its_own()
    {
        var arrestId = await ArrestAsync();
        await SaveAsync(arrestId, [new(await ChargeAsync("THEFT")), new(await ChargeAsync("ASSAULT"))]);
        var lines = (await LinesAsync(arrestId)).Select(l => (l.ChargeId, l.ArrestLine!.LineId)).ToList();
        await SaveNumbersAsync(arrestId, null, charges: [(lines[0].LineId, ["A001"]), (lines[1].LineId, ["A002"])]);

        var version = (await Send(new GetArrestTrackingQuery(arrestId)))!.Version;
        await SaveNumbersAsync(arrestId, version, charges: [(lines[0].LineId, ["A002"]), (lines[1].LineId, ["A001"])]);
        await SaveAsync(arrestId, [new(lines[1].ChargeId, lines[1].LineId)]);

        var left = Assert.Single((await Send(new GetArrestTrackingQuery(arrestId)))!.ChargeNumbers!);
        Assert.Equal((lines[1].LineId, "A001"), (left.LineId, Assert.Single(left.Numbers)));
    }

    [Fact]
    public async Task Two_saves_of_the_numbers_at_once_end_in_a_conflict_not_a_fault()
    {
        var arrestId = await ArrestAsync();
        await SaveNumbersAsync(arrestId, null);

        // As the second of two that both found no numbers writes its own.
        await using var db = CreateDb();
        db.Add(new ArrestTracking(JurisdictionId, AgencyA, arrestId));
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => db.SaveChangesAsync());
    }

    [Fact]
    public async Task An_offense_date_from_the_persons_childhood_makes_the_arrest_a_juveniles()
    {
        // Eighteen at the arrest (15 June 2026), sixteen on 1 June 2024; no incident is linked to say so.
        var nameId = await CreateNameAsync("LINESYOUNG", "PAT", new DateTime(2008, 1, 1));
        Guid theft = await ChargeAsync("THEFT"), arrestId;
        await using (var db = CreateDb())
        {
            var arrest = new Arrest(JurisdictionId, AgencyA, nameId, ArrestedAt, "A26-0930", null);
            db.Arrests.Add(arrest);
            await db.SaveChangesAsync();
            arrestId = arrest.Id;
        }
        await SaveAsync(arrestId, [new(theft)]);
        Assert.Equal(RecordRestrictions.None, await FlagsAsync());
        Assert.DoesNotContain("JUVENILE", Printed(await Send(new PrintArrestReportCommand(arrestId))));

        await SaveAsync(arrestId, [new(theft), new(theft, OffenseDate: new DateOnly(2024, 6, 1))]);
        Assert.Equal(RecordRestrictions.Juvenile, await FlagsAsync());
        Assert.Contains("(JUVENILE)", Printed(await Send(new PrintArrestReportCommand(arrestId))));
        // Withheld from the files too, by the date itself: the restriction is taken away here so that only the date can say so.
        await using (var db = CreateDb())
        {
            await db.Set<RestrictedRecord>().IgnoreQueryFilters().Where(r => r.RecordId == arrestId).ExecuteDeleteAsync();
            Assert.Equal([arrestId], await ExportJuveniles.ArrestsAsync(db, [(arrestId, ArrestDay)], new HashSet<Guid>(), TimeZoneInfo.Utc, 17, default));
        }
        var export = await Send(new ExportArrestListCommand(new GetArrestsPageQuery()));
        Assert.Equal((0, 1), (export.RowCount, export.WithheldCount));

        // Taking the charge off by itself, without the arrest's page, is seen too.
        await Send(new UnlinkChargeFromArrestCommand(arrestId, theft));
        Assert.Equal(RecordRestrictions.None, await FlagsAsync());

        async Task<RecordRestrictions> FlagsAsync()
        {
            await using var db = CreateDb();
            return await db.RestrictedRecords.Where(r => r.RecordId == arrestId).Select(r => r.Flags).SingleOrDefaultAsync();
        }
    }

    [Fact]
    public async Task The_same_tracking_number_on_another_arrest_is_shown_only_to_who_may_see_it()
    {
        Guid first = await ArrestAsync("A26-0911"), second = await ArrestAsync("A26-0912");
        await SaveNumbersAsync(first, null);
        await SaveNumbersAsync(second, null);

        Assert.Equal("A26-0911", Assert.Single((await Send(new GetArrestTrackingQuery(second)))!.SameNumber).ArrestNum);

        ActAs(UserB, AgencyB);
        Assert.Null(await Send(new GetArrestTrackingQuery(second)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => SaveNumbersAsync(second, null));
        ActAs(UserA, AgencyA);

        // Restricted as sensitive, it is not shown to who may not see it, though the number is the same.
        ActWith(Permissions.All.ToHashSet());
        await Send(new RestrictRecordCommand(RestrictableRecordTypes.Arrest, first, RestrictionCategories.Sensitive, "Informant."));
        ActAs(UserB, AgencyA);
        ActWith(Permissions.All.Except([Permissions.RestrictedSensitive, Permissions.RecordRestrict]).ToHashSet());
        Assert.Empty((await Send(new GetArrestTrackingQuery(second)))!.SameNumber);
        ActWith(Permissions.All.ToHashSet());
        Assert.Single((await Send(new GetArrestTrackingQuery(second)))!.SameNumber);
        ActWith(null);
        ActAs(UserA, AgencyA);

        // A deleted one is not shown.
        await using (var db = CreateDb())
            await db.Arrests.Where(a => a.Id == first).ExecuteUpdateAsync(s => s.SetProperty(a => a.IsDeleted, true));
        Assert.Empty((await Send(new GetArrestTrackingQuery(second)))!.SameNumber);
    }

    [Fact]
    public async Task Each_charges_number_needs_the_charge_permission()
    {
        var arrestId = await ArrestAsync();
        await SaveAsync(arrestId, [new(await ChargeAsync("THEFT"))]);
        var line = Assert.Single(await LinesAsync(arrestId)).ArrestLine!.LineId;
        await SaveNumbersAsync(arrestId, null, charges: (line, ["A001"]));

        ActWith(Permissions.All.Except([Permissions.ChargeRead]).ToHashSet());
        var seen = (await Send(new GetArrestTrackingQuery(arrestId)))!;
        Assert.Null(seen.ChargeNumbers);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => SaveNumbersAsync(arrestId, seen.Version));
        // Without them the rest is saved, and the charges' numbers stay.
        await Send(new SaveArrestTrackingCommand(arrestId, seen.Version, "120", Trn, null));
        ActWith(null);

        var after = (await Send(new GetArrestTrackingQuery(arrestId)))!;
        Assert.Equal(("120", null, "A001"), (after.BookingNumber, after.StateIdNumber, Assert.Single(Assert.Single(after.ChargeNumbers!).Numbers)));
    }

    [Fact]
    public async Task Another_states_agency_gets_plain_names_and_no_check_digit()
    {
        await using (var db = CreateDb())
        {
            db.AgencyConfigurations.Add(new AgencyConfiguration(JurisdictionId, AgencyA, ConfigurationKeys.AgencyState, "OK"));
            await db.SaveChangesAsync();
        }
        var arrestId = await ArrestAsync();

        await SaveNumbersAsync(arrestId, null, trn: "OK-2026-17", sid: "17");

        var numbers = (await Send(new GetArrestTrackingQuery(arrestId)))!;
        Assert.Equal(("OK-2026-17", "17", "State tracking number"), (numbers.StateTrackingNumber, numbers.StateIdNumber, numbers.Labels.StateTrackingNumber));
        var printed = Printed(await Send(new PrintArrestReportCommand(arrestId)));
        Assert.Contains("State tracking number: OK-2026-17", printed);
        Assert.DoesNotContain("TRN", printed);
    }

    [Fact]
    public async Task The_arrest_print_shows_the_numbers_and_what_each_line_says()
    {
        var arrestId = await ArrestAsync();
        await SaveAsync(arrestId, [new(await ChargeAsync("THEFT"), Counts: 2, OffenseDate: new DateOnly(2026, 6, 1)), new(await ChargeAsync("ASSAULT"), FamilyViolence: true)]);
        // Before the numbers are in, the print has no line or column for them.
        Assert.DoesNotContain("TR", Printed(await Send(new PrintArrestReportCommand(arrestId))));

        var line = (await LinesAsync(arrestId))[0].ArrestLine!.LineId;
        await SaveNumbersAsync(arrestId, null, charges: (line, ["A001", "A002"]));

        var printed = Printed(await Send(new PrintArrestReportCommand(arrestId)));
        Assert.Contains("Booking number: 118", printed);
        Assert.Contains("Tracking number (TRN): 123456789X", printed);
        // The SID identifies the person: it is in the filing packet and a court order's return package, not on the report.
        Assert.DoesNotContain("5123456", printed);
        Assert.Contains("Charge|Statute|Level|DPS code|Counts|Offense date|TRS", printed);
        Assert.Matches(@"THEFT\|.*\|2\|06/01/2026\|A001, A002", printed);
        Assert.Matches(@"ASSAULT \(family violence\)\|.*\|1\|\|", printed);
    }

    private static string Printed(RecordReport report) => string.Join("\n", report.Sections.SelectMany(s => s.Blocks).SelectMany(b => b switch
    {
        ReportFields f => f.Fields.Select(x => $"{x.Label}: {x.Value}"),
        ReportTable t => t.Rows.Select(r => string.Join("|", r)).Prepend(string.Join("|", t.Headers)),
        _ => [],
    }));
}
