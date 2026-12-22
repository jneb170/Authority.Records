using System.Text.Json;
using Authority.Records.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Names.Commands.AcquireNameLock;
using Modules.Records.Application.Names.Commands.CreateName;
using Modules.Records.Application.Names.Commands.SaveNameAlias;
using Modules.Records.Application.Names.Commands.SaveNameIdentifier;
using Modules.Records.Application.Names.Commands.SoftDeleteName;
using Modules.Records.Application.Names.Commands.UpdateNameDetails;
using Modules.Records.Application.Names.Duplicates.Commands.DismissNameDuplicate;
using Modules.Records.Application.Names.Duplicates.Commands.ReopenNameDuplicate;
using Modules.Records.Application.Names.Duplicates.Commands.ScanNameDuplicates;
using Modules.Records.Application.Names.Duplicates.Queries.GetNameDuplicateCandidates;
using Modules.Records.Application.Names.Nicknames.Commands.AddNickname;
using Modules.Records.Application.Names.Nicknames.Commands.LoadStandardNicknames;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Matching;
using Shared.Infrastructure.Names;

namespace Infrastructure.IntegrationTests.MasterIndices;

/// <summary>
/// The background duplicate scan and its review queue (phase 2b): pairs found through the same
/// search as "search before create", kept up to date as names change, and reviewers' "not the
/// same" decisions respected by later scans.
/// </summary>
public sealed class NameDuplicateScanFlowTests : MasterIndexHarness
{
    private static readonly DateTime Dob = new(1985, 3, 7);

    private Task<NameDuplicateScanResult> Scan(bool full = false) => Send(new ScanNameDuplicatesCommand(full));

    private Task<NameDuplicatePageDto> Queue(string status = NameDuplicateStatuses.Open) =>
        Send(new GetNameDuplicateCandidatesQuery(status));

    private static (Guid, Guid) Pair(Guid a, Guid b) => NameDuplicateCandidate.Order(a, b);

    private static (Guid, Guid) Pair(NameDuplicateCandidateDto dto) => (dto.First.NameId, dto.Second.NameId);

    [Fact]
    public async Task Scan_QueuesLikelyDuplicates_WithTheirEvidence()
    {
        var a = await CreateNameAsync("Carter", "Marcus", Dob);
        var b = await CreateNameAsync("Carter", "Marcus", Dob);
        var c = await CreateNameAsync("Smith", "John", new DateTime(1990, 1, 1));
        var d = await CreateNameAsync("Okafor", "Daniel", new DateTime(1975, 6, 1));
        await CreateNameAsync("Unrelated", "Person", Dob);
        await CreateNameAsync("Carter", "Marcus"); // same name, no date of birth: too weak for the queue

        var sid = await RoleAsync(PicklistTypes.NameIdentifierType, "SID");
        await Send(new SaveNameIdentifierCommand(c, null, sid, "0123456", "TX"));
        await SendPastDuplicateCheckAsync(new SaveNameIdentifierCommand(d, null, sid, "0123456", "TX"),
            (cmd, ids, reason) => cmd with { ReviewedMatchNameIds = ids, NotDuplicateReason = reason });

        var result = await Scan();

        Assert.Equal(6, result.NamesScanned);
        Assert.Equal(2, result.PairsFound);
        var queue = await Queue();
        Assert.Equal(2, queue.OpenCount);
        Assert.Equal([Pair(c, d), Pair(a, b)], queue.Items.Select(Pair));

        var bySid = queue.Items[0];
        Assert.Equal(MatchStrength.Definitive, bySid.Strength);
        Assert.Equal("SID", bySid.Evidence[0].Code);
        Assert.Equal(MatchStrength.Strong, queue.Items[1].Strength);
        Assert.Equal(["NAME_DOB"], queue.Items[1].Evidence.Select(e => e.Code));
        Assert.All(queue.Items, p => Assert.True(p.First.IsAvailable && p.Second.IsAvailable));
        Assert.Equal(6, queue.LastNamesScanned);
        Assert.False(queue.LastScanCountsWithheld);
        Assert.NotNull(queue.LastScanCompletedAtUtc);
    }

    [Fact]
    public async Task Scan_FindsPairsThroughAliases()
    {
        var a = await CreateNameAsync("Carter", "Marcus", Dob);
        var b = await CreateNameAsync("Smith", "John", Dob);
        await Send(new SaveNameAliasCommand(b, null, null, "Carter", "Marcus", null));

        await Scan();

        var pair = Assert.Single((await Queue()).Items);
        Assert.Equal(Pair(a, b), Pair(pair));
        Assert.Equal(["NAME_DOB", "ALIAS"], pair.Evidence.Select(e => e.Code));
    }

    [Fact]
    public async Task LaterScans_OnlyLookAtChangedNames()
    {
        await CreateNameAsync("Carter", "Marcus", Dob);
        var b = await CreateNameAsync("Carter", "Marcus", Dob);
        await Scan();

        // Each scan reaches back a minute past the previous one's start, so names saved in the
        // last minute are looked at again; push the watermark back to see only real changes.
        await using (var db = CreateDb())
        {
            await db.Names.ExecuteUpdateAsync(n => n.SetProperty(x => x.CreatedAt, DateTime.UtcNow.AddHours(-1))
                                                     .SetProperty(x => x.ModifiedAt, DateTime.UtcNow.AddHours(-1)));
        }
        Assert.Equal(0, (await Scan()).NamesScanned);
        // A quiet scan's zeros, to a reviewer from whom a name may be hidden (the administrator does not hold
        // restricted.juvenile), may be withheld counts: the queue says only when it ran. To one who sees every name, they
        // are counts (classic retirement B9). Neither depends on whether a hidden name exists.
        var quiet = await Queue();
        Assert.Equal((0, 0, 0), (quiet.LastNamesScanned, quiet.LastPairsFound, quiet.LastPairsClosed));
        Assert.True(quiet.LastScanCountsWithheld);
        ActWith(new HashSet<string>(RolePermissions.For(RoleNames.Admin)) { Permissions.RestrictedJuvenile });
        Assert.True((await Queue()).LastScanCountsWithheld); // a name held for a court order may be hidden from them (1.20, D29)
        ActWith(new HashSet<string>(RolePermissions.For(RoleNames.Admin)) { Permissions.RestrictedJuvenile, Permissions.CourtOrderCarryOut });
        Assert.False((await Queue()).LastScanCountsWithheld);
        ActWith(null);

        await Send(new SaveNameAliasCommand(b, null, null, "Smith", "John", null));
        var third = await Scan();
        Assert.Equal(1, third.NamesScanned);
        Assert.Equal(0, third.PairsFound); // already queued

        Assert.Equal(2, (await Scan(full: true)).NamesScanned);
        Assert.Single((await Queue()).Items);
    }

    [Fact]
    public async Task ANewNicknamePair_MakesTheNextScanCheckEveryName()
    {
        await Send(new LoadStandardNicknamesCommand());
        var a = await CreateNameAsync("Garza", "Guillermo", Dob);
        var b = await CreateNameAsync("Garza", "Memo", Dob);
        await Scan();
        Assert.Empty((await Queue()).Items);

        await Send(new AddNicknameCommand("Guillermo", "Memo"));
        var result = await Scan();

        Assert.Equal(2, result.NamesScanned);
        var pair = Assert.Single((await Queue()).Items);
        Assert.Equal(Pair(a, b), Pair(pair));
        Assert.Equal("NICKNAME_DOB", pair.Evidence[0].Code);
    }

    [Fact]
    public async Task NotTheSame_StaysDismissed_ThroughLaterScans_AndCanBeReopened()
    {
        var a = await CreateNameAsync("Carter", "Marcus", Dob);
        var b = await CreateNameAsync("Carter", "Marcus", Dob);
        await Scan();
        var pairId = Assert.Single((await Queue()).Items).Id;

        await Send(new DismissNameDuplicateCommand(pairId));
        await Scan(full: true);

        Assert.Empty((await Queue()).Items);
        var dismissed = Assert.Single((await Queue(NameDuplicateStatuses.Dismissed)).Items);
        Assert.Equal(Pair(a, b), Pair(dismissed));
        Assert.NotNull(dismissed.ReviewedAtUtc);

        await Send(new ReopenNameDuplicateCommand(pairId));
        Assert.Equal(pairId, Assert.Single((await Queue()).Items).Id);

        // Only the reviewers' decisions are events: two outbox messages, ids only.
        await using var db = CreateDb();
        var outbox = await db.OutboxMessages.Where(o => o.AggregateId == pairId).Select(o => o.Type).ToListAsync();
        Assert.Equal(2, outbox.Count);
        var audit = await db.AuditLogReadModels.Where(x => x.AggregateId == pairId).OrderBy(x => x.OccurredOnUtc).Select(x => x.Message).ToListAsync();
        Assert.Equal(["Possible duplicate names marked as not the same.", "Possible duplicate names put back on the review queue."], audit);
    }

    [Fact]
    public async Task APairThatNoLongerMatches_IsTakenOffTheQueue_AndComesBackIfItMatchesAgain()
    {
        await CreateNameAsync("Carter", "Marcus", Dob);
        var b = await CreateNameAsync("Carter", "Marcus", Dob);
        await Scan();

        await UpdateAsync(b, "Whitfield", Dob);
        var closing = await Scan();
        Assert.Equal(1, closing.PairsClosed);
        Assert.Empty((await Queue()).Items);
        var closed = Assert.Single((await Queue(NameDuplicateStatuses.Closed)).Items);
        Assert.Equal("The names no longer match", closed.ClosedReason);

        await UpdateAsync(b, "Carter", Dob);
        var reopening = await Scan();
        Assert.Equal(1, reopening.PairsFound);
        Assert.Equal(closed.Id, Assert.Single((await Queue()).Items).Id);
    }

    [Fact]
    public async Task DeletingAName_TakesItsPairsOffTheQueue()
    {
        await CreateNameAsync("Carter", "Marcus", Dob);
        var b = await CreateNameAsync("Carter", "Marcus", Dob);
        await Scan();

        await Send(new SoftDeleteNameCommand(b));
        var result = await Scan();

        Assert.Equal(1, result.PairsClosed);
        var closed = Assert.Single((await Queue(NameDuplicateStatuses.Closed)).Items);
        Assert.Equal("One of the names was deleted", closed.ClosedReason);
        Assert.False(closed.Second.IsAvailable && closed.First.IsAvailable);
    }

    [Fact]
    public async Task UnidentifiedNames_AreNotQueuedAsDuplicatesOfEachOther()
    {
        for (var i = 0; i < 2; i++)
        {
            await Send(new CreateNameCommand(
                NameTypes.Person, "Doe", "John", null, null, null, Dob, null, null, null, null, null, null,
                null, null, null, null, null, false, null, IsUnidentified: true));
        }

        await Scan();

        Assert.Empty((await Queue()).Items);
    }

    [Fact]
    public async Task ThePairTable_HoldsEvidenceCodes_NeverTheSsn()
    {
        await CreateNameAsync("Carter", "Marcus", ssn: "212-55-1234");
        await CreateNameAsync("Whitfield", "Dana", ssn: "212551234");

        await Scan();

        var pair = Assert.Single((await Queue()).Items);
        Assert.Equal("SSN", pair.Evidence[0].Code);
        await using var db = CreateDb();
        var stored = JsonSerializer.Serialize(await db.NameDuplicateCandidates.ToListAsync());
        IdentifierLeakAssert.NotInJson(stored, IdentifierLeakAssert.SsnFragments("212-55-1234"));
    }

    [Fact]
    public async Task BackgroundService_ScansEveryJurisdictionWithNames()
    {
        await CreateNameAsync("Carter", "Marcus", Dob);
        await CreateNameAsync("Carter", "Marcus", Dob);

        var service = new NameDuplicateScanService(
            Provider,
            Options.Create(new NameDuplicateScanOptions()),
            NullLogger<NameDuplicateScanService>.Instance);
        await service.RunOnceAsync(CancellationToken.None);

        Assert.Single((await Queue()).Items);
    }

    private async Task UpdateAsync(Guid nameId, string last, DateTime dob)
    {
        await Send(new AcquireNameLockCommand(nameId));
        await SendPastDuplicateCheckAsync(Versioned(new UpdateNameDetailsCommand(
            nameId, NameTypes.Person, last, "Marcus", null, null, null, dob, null, null, null, null, null, null,
            null, null, null, null, null, false, null)),
            (cmd, ids, reason) => cmd with { ReviewedMatchNameIds = ids, NotDuplicateReason = reason });
    }
}
