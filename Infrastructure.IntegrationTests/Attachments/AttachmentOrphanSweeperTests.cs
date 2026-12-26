using System.Threading.Channels;
using Infrastructure.IntegrationTests.CourtOrderRegister;
using Infrastructure.IntegrationTests.MasterIndices;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Shared.Infrastructure.Attachments;

namespace Infrastructure.IntegrationTests.Attachments;

/// <summary>
/// The daily sweep for attachment files that no record names (roadmap 1.8 PR 3b, D15), with nobody signed in, as the host runs it:
/// what a crash left is set aside and never deleted, a database that lacks many rows stops the sweep, what came back is put back,
/// and one file that cannot be moved stops no other. What a court order still has to delete is in
/// <see cref="CourtOrderSetAsideFileTests"/>; the disk is in <c>AttachmentOrphanSweeperHostTests</c>.
/// </summary>
public sealed class AttachmentOrphanSweeperTests : MasterIndexHarness
{
    private static readonly TimeSpan Old = TimeSpan.FromHours(24);

    private readonly MemoryRecordFileStore _store = new();
    private readonly HashSet<string> _new = new(StringComparer.Ordinal);
    private readonly CourtOrderExecutorServices.RecordingLogger<AttachmentOrphanSweeper> _log = new([]);

    public AttachmentOrphanSweeperTests() =>
        _store.AgeOf = key => _new.Contains(key) ? Old - TimeSpan.FromSeconds(1) : Old;

    protected override void ConfigureServices(IServiceCollection services) => services.AddSingleton<IRecordFileStore>(_store);

    [Fact]
    public async Task A_file_no_attachment_names_is_set_aside_whole_and_every_other_stays()
    {
        var shown = await AttachmentAsync(AgencyA);
        var removed = await AttachmentAsync(AgencyA, removed: true);
        var anotherAgencys = await AttachmentAsync(AgencyB);
        var uploading = await FileAsync();
        _new.Add(uploading);
        var leftover = await FileAsync();
        var partOfOne = await FileAsync($"{leftover[..leftover.LastIndexOf('/')]}/.put-{Guid.NewGuid():N}");
        var anotherKind = await FileAsync("mug/2026/12/photo"); // not an attachment's
        var before = _store.Files;

        Assert.Equal(new AttachmentOrphanSweep(Leftover: 2, SetAside: 2, PutBack: 0, StoodDown: false), await SweepAsync());

        var after = _store.Files;
        Assert.Equal(before.Keys.Except([leftover, partOfOne]).Concat([SetAside(leftover), SetAside(partOfOne)]).Order(StringComparer.Ordinal),
            after.Keys.Order(StringComparer.Ordinal));
        Assert.All([shown, removed, anotherAgencys, uploading, anotherKind], key => Assert.Same(before[key], after[key]));
        Assert.Same(before[leftover], after[SetAside(leftover)]);
        var line = Assert.Single(_log.Lines);
        Assert.Equal(LogLevel.Warning, line.Level);
        Assert.StartsWith("Set aside 2 attachment files", line.Message, StringComparison.Ordinal);

        // The next sweep finds nothing to do, and leaves what is set aside to a person.
        Assert.Equal(new AttachmentOrphanSweep(0, 0, 0, StoodDown: false), await SweepAsync());
        Assert.Equal(after.Keys.Order(StringComparer.Ordinal), _store.Files.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(LogLevel.Warning, _log.Lines[^1].Level);
        Assert.StartsWith("2 attachment files", _log.Lines[^1].Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Nothing_is_moved_while_the_database_has_no_attachment_at_all()
    {
        var file = await FileAsync();

        Assert.Equal(new AttachmentOrphanSweep(1, 0, 0, StoodDown: true), await SweepAsync());

        Assert.Equal([file], _store.Files.Keys);
        var line = Assert.Single(_log.Lines);
        Assert.Equal(LogLevel.Critical, line.Level);
        Assert.Contains("no attachment at all", line.Message, StringComparison.Ordinal);

        // The line says how many there are, those not yet a day old too: a person judges a restore by it.
        var uploading = await FileAsync();
        _new.Add(uploading);
        Assert.Equal(new AttachmentOrphanSweep(2, 0, 0, StoodDown: true), await SweepAsync());
        Assert.StartsWith("The file store has 2 attachment files", _log.Lines[^1].Message, StringComparison.Ordinal);
        await _store.DeleteAsync(uploading, CancellationToken.None);
        _log.Lines.Clear();

        // A new agency's first upload, still under way, is no sign of anything.
        _new.Add(file);
        Assert.Equal(new AttachmentOrphanSweep(0, 0, 0, StoodDown: false), await SweepAsync());
        Assert.Empty(_log.Lines);
    }

    [Fact]
    public async Task Ten_files_without_a_row_are_set_aside_and_eleven_are_a_restored_database()
    {
        await AttachmentAsync(AgencyA);
        var files = new List<string>();
        for (var i = 0; i < 11; i++)
            files.Add(await FileAsync());

        Assert.Equal(new AttachmentOrphanSweep(11, 0, 0, StoodDown: true), await SweepAsync());

        Assert.All(files, key => Assert.Contains(key, _store.Files.Keys));
        var line = Assert.Single(_log.Lines);
        Assert.Equal(LogLevel.Critical, line.Level);
        Assert.StartsWith("11 attachment files have no attachment", line.Message, StringComparison.Ordinal);

        // One that is not a day old makes no difference to that, but it is in the count.
        var uploading = await FileAsync();
        _new.Add(uploading);
        Assert.Equal(new AttachmentOrphanSweep(12, 0, 0, StoodDown: true), await SweepAsync());
        Assert.StartsWith("12 attachment files have no attachment", _log.Lines[^1].Message, StringComparison.Ordinal);

        await _store.DeleteAsync(uploading, CancellationToken.None);
        await _store.DeleteAsync(files[0], CancellationToken.None);
        Assert.Equal(new AttachmentOrphanSweep(10, 10, 0, StoodDown: false), await SweepAsync());
        Assert.All(files.Skip(1), key => Assert.Contains(SetAside(key), _store.Files.Keys));
    }

    /// <summary>What a restored database lacks turns a day old one file after another, and the first ones would pass for leftovers.</summary>
    [Fact]
    public async Task Newer_files_without_a_row_count_and_none_of_them_is_moved()
    {
        await AttachmentAsync(AgencyA);
        var old = await FileAsync();
        for (var i = 0; i < 10; i++)
            _new.Add(await FileAsync());

        Assert.Equal(new AttachmentOrphanSweep(11, 0, 0, StoodDown: true), await SweepAsync());
        Assert.Contains(old, _store.Files.Keys);

        await _store.DeleteAsync(_new.First(), CancellationToken.None);
        Assert.Equal(new AttachmentOrphanSweep(1, 1, 0, StoodDown: false), await SweepAsync());
        Assert.Equal([SetAside(old)], _store.Files.Keys.Where(k => k.StartsWith(RecordFileQuarantine.Leftovers, StringComparison.Ordinal)));
    }

    [Fact]
    public async Task A_sweep_that_stands_down_still_says_that_files_wait_for_a_person()
    {
        await AttachmentAsync(AgencyA);
        await FileAsync();
        Assert.Equal(new AttachmentOrphanSweep(1, 1, 0, StoodDown: false), await SweepAsync());
        for (var i = 0; i < 11; i++)
            await FileAsync();
        _log.Lines.Clear();

        Assert.Equal(new AttachmentOrphanSweep(11, 0, 0, StoodDown: true), await SweepAsync());

        Assert.Equal([LogLevel.Critical, LogLevel.Warning], _log.Lines.Select(l => l.Level));
        Assert.StartsWith("1 attachment files that no attachment names are set aside", _log.Lines[1].Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Every_file_is_counted_however_many_there_are()
    {
        await AttachmentAsync(AgencyA);
        for (var i = 0; i < (2 * AttachmentOrphanSweeper.BatchSize) + 1; i++)
            await FileAsync();

        Assert.Equal(new AttachmentOrphanSweep((2 * AttachmentOrphanSweeper.BatchSize) + 1, 0, 0, StoodDown: true), await SweepAsync());

        Assert.DoesNotContain(_store.Files.Keys, key => key.StartsWith(RecordFileQuarantine.Leftovers, StringComparison.Ordinal));
    }

    /// <summary>A backup older than an upload was restored, and later one that has its row: the record's file is there again.</summary>
    [Fact]
    public async Task A_file_set_aside_is_put_back_once_the_database_names_it_again()
    {
        await AttachmentAsync(AgencyA);
        using var older = BackUpSqlite();
        var file = await AttachmentAsync(AgencyA);
        var bytes = _store.Files[file];
        using var newer = BackUpSqlite();
        var leftover = await FileAsync();
        RestoreSqlite(older);
        Assert.Equal(new AttachmentOrphanSweep(2, 2, 0, StoodDown: false), await SweepAsync());
        Assert.DoesNotContain(file, _store.Files.Keys);

        RestoreSqlite(newer);
        _new.UnionWith(_store.Files.Keys); // however new the file is
        Assert.Equal(new AttachmentOrphanSweep(0, 0, PutBack: 1, StoodDown: false), await SweepAsync());

        Assert.Same(bytes, _store.Files[file]);
        Assert.DoesNotContain(SetAside(file), _store.Files.Keys);
        Assert.Contains(SetAside(leftover), _store.Files.Keys);
        Assert.Contains(_log.Lines, l => l.Level == LogLevel.Warning && l.Message.StartsWith("Put back 1 attachment file", StringComparison.Ordinal));
        Assert.Equal(new AttachmentOrphanSweep(0, 0, 0, StoodDown: false), await SweepAsync());
    }

    /// <summary>
    /// The newer database that is put in place lacks many rows too: nothing is set aside, but a file it names is put back, or its record
    /// would say that the file is missing for as long as the sweep stands down.
    /// </summary>
    [Fact]
    public async Task A_file_the_database_names_again_is_put_back_also_when_the_sweep_stands_down()
    {
        await AttachmentAsync(AgencyA);
        using var older = BackUpSqlite();
        var file = await AttachmentAsync(AgencyA);
        using var newer = BackUpSqlite();
        RestoreSqlite(older);
        Assert.Equal(new AttachmentOrphanSweep(1, 1, 0, StoodDown: false), await SweepAsync());

        RestoreSqlite(newer);
        var lost = new List<string>();
        for (var i = 0; i < 11; i++)
            lost.Add(await FileAsync());
        Assert.Equal(new AttachmentOrphanSweep(11, 0, PutBack: 1, StoodDown: true), await SweepAsync());

        Assert.All([file, .. lost], key => Assert.Contains(key, _store.Files.Keys));
        Assert.DoesNotContain(_store.Files.Keys, key => key.StartsWith(RecordFileQuarantine.Leftovers, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("InitialDelay", "-00:00:01")]
    [InlineData("InitialDelay", "60.00:00:00")]
    [InlineData("Interval", "00:00:00")]
    [InlineData("Interval", "60.00:00:00")]
    [InlineData("Interval", "48:00:00")] // .NET reads 48 days
    public void A_time_that_would_end_the_sweeps_or_never_rest_is_refused_at_the_start(string setting, string value)
    {
        using var provider = Registered(new() { [$"AttachmentOrphanSweeper:{setting}"] = value });

        var refused = Assert.Throws<OptionsValidationException>(() => provider.GetRequiredService<IStartupValidator>().Validate());
        Assert.Contains($"AttachmentOrphanSweeper:{setting}", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void It_sweeps_an_hour_after_the_start_and_then_daily_unless_the_host_says_otherwise()
    {
        using var unset = Registered([]);
        using var set = Registered(new()
        {
            ["AttachmentOrphanSweeper:Enabled"] = "false",
            ["AttachmentOrphanSweeper:InitialDelay"] = "00:05:00",
            ["AttachmentOrphanSweeper:Interval"] = "06:00:00",
        });

        Assert.Equal((true, TimeSpan.FromHours(1), TimeSpan.FromDays(1)), Settings(unset));
        Assert.Equal((false, TimeSpan.FromMinutes(5), TimeSpan.FromHours(6)), Settings(set));

        static (bool, TimeSpan, TimeSpan) Settings(ServiceProvider provider)
        {
            provider.GetRequiredService<IStartupValidator>().Validate();
            var options = provider.GetRequiredService<IOptions<AttachmentOrphanSweeperOptions>>().Value;
            return (options.Enabled, options.InitialDelay, options.Interval);
        }
    }

    [Fact]
    public async Task It_runs_by_itself_after_the_first_wait_and_again_after_each_interval()
    {
        await AttachmentAsync(AgencyA);
        ActAs(Guid.Empty, Guid.Empty);
        var time = new Waits();
        using var sweeper = Sweeper(new AttachmentOrphanSweeperOptions(), time);
        await sweeper.StartAsync(CancellationToken.None);

        var file = await FileAsync();
        var first = await time.NextAsync();
        Assert.Equal((TimeSpan.FromHours(1), true), (first.Length, _store.Files.ContainsKey(file)));

        first.End();
        var second = await time.NextAsync(); // it waits again once it has swept
        Assert.Equal((TimeSpan.FromDays(1), true), (second.Length, _store.Files.ContainsKey(SetAside(file))));

        file = await FileAsync();
        second.End();
        await time.NextAsync();
        Assert.Contains(SetAside(file), _store.Files.Keys);
        await sweeper.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Turned_off_it_ends_before_it_looks_at_a_file()
    {
        await AttachmentAsync(AgencyA);
        var file = await FileAsync();
        ActAs(Guid.Empty, Guid.Empty);
        var time = new Waits();
        using var sweeper = Sweeper(new AttachmentOrphanSweeperOptions { Enabled = false, InitialDelay = TimeSpan.Zero }, time);

        await sweeper.StartAsync(CancellationToken.None);
        await sweeper.ExecuteTask!.WaitAsync(Waits.Guard); // running, it would now wait for the next day

        Assert.Contains(file, _store.Files.Keys);
        Assert.Empty(_log.Lines);
    }

    [Fact]
    public async Task A_file_set_aside_for_another_reason_is_not_put_back()
    {
        var file = await AttachmentAsync(AgencyA);
        Assert.True(await _store.MoveAsync(file, $"quarantine/infected/{file}", CancellationToken.None));

        Assert.Equal(new AttachmentOrphanSweep(0, 0, 0, StoodDown: false), await SweepAsync());

        Assert.Equal([$"quarantine/infected/{file}"], _store.Files.Keys.Where(k => k.EndsWith(file, StringComparison.Ordinal)));
    }

    [Fact]
    public async Task A_file_whose_row_comes_while_the_sweep_runs_stays()
    {
        await AttachmentAsync(AgencyA);
        var (first, second) = (Row(AgencyA), Row(AgencyA));
        await FileAsync(first.StorageKey);
        await FileAsync(second.StorageKey);
        // Both were counted as leftovers; before the first is moved, the other's row is saved.
        var saved = "";
        _store.BeforeMove = async to =>
        {
            if (saved.Length > 0)
                return;
            var other = to == SetAside(first.StorageKey) ? second : first;
            saved = other.StorageKey;
            await SaveAsync(other);
        };

        Assert.Equal(new AttachmentOrphanSweep(2, 1, 0, StoodDown: false), await SweepAsync());

        Assert.Contains(saved, _store.Files.Keys);
        Assert.DoesNotContain(SetAside(saved), _store.Files.Keys);
    }

    [Fact]
    public async Task A_file_that_cannot_be_moved_stops_no_other_and_is_tried_again()
    {
        await AttachmentAsync(AgencyA);
        var stuck = await FileAsync();
        var other = await FileAsync();
        await FileAsync(SetAside(stuck)); // the same file, brought back from a copy of the uploads after it was set aside

        Assert.Equal(new AttachmentOrphanSweep(2, 1, 0, StoodDown: false), await SweepAsync());

        Assert.Contains(stuck, _store.Files.Keys);
        Assert.Contains(SetAside(stuck), _store.Files.Keys);
        Assert.Contains(SetAside(other), _store.Files.Keys);
        Assert.Contains(_log.Lines, l => l.Level == LogLevel.Error && l.Message.Contains("could not be moved", StringComparison.Ordinal));

        await _store.DeleteAsync(SetAside(stuck), CancellationToken.None);
        Assert.Equal(new AttachmentOrphanSweep(1, 1, 0, StoodDown: false), await SweepAsync());
    }

    [Fact]
    public async Task A_sweep_that_fails_says_so_and_moves_nothing()
    {
        await AttachmentAsync(AgencyA);
        var file = await FileAsync();
        await using (var db = CreateDb())
            await db.Database.ExecuteSqlRawAsync("ALTER TABLE \"Attachments\" RENAME TO \"AttachmentsAway\"");

        Assert.Null(await SweepAsync());

        Assert.Contains(file, _store.Files.Keys);
        Assert.Equal(LogLevel.Error, Assert.Single(_log.Lines).Level);
    }

    private static string SetAside(string key) => RecordFileQuarantine.LeftoverKeyOf(key);

    private static ServiceProvider Registered(Dictionary<string, string?> settings) =>
        new ServiceCollection().AddAttachmentOrphanSweeper(new ConfigurationBuilder().AddInMemoryCollection(settings).Build()).BuildServiceProvider();

    /// <summary>One sweep with nobody signed in: asking for the user or the agency then fails, as in the host.</summary>
    private async Task<AttachmentOrphanSweep?> SweepAsync()
    {
        var (userId, agencyId, _) = Acting;
        ActAs(Guid.Empty, Guid.Empty);
        try
        {
            using var sweeper = Sweeper(new AttachmentOrphanSweeperOptions(), TimeProvider.System);
            return await sweeper.RunOnceAsync(CancellationToken.None);
        }
        finally
        {
            ActAs(userId, agencyId);
        }
    }

    private AttachmentOrphanSweeper Sweeper(AttachmentOrphanSweeperOptions options, TimeProvider time) =>
        new(Provider.GetRequiredService<IServiceScopeFactory>(), _store, Options.Create(options), time, _log);

    /// <summary>A clock whose waits end when the test says so.</summary>
    private sealed class Waits : TimeProvider
    {
        /// <summary>Against a test that hangs: no wait here takes any time.</summary>
        public static readonly TimeSpan Guard = TimeSpan.FromMinutes(2);

        private readonly Channel<Wait> _waits = Channel.CreateUnbounded<Wait>();

        /// <summary>The next wait that begins.</summary>
        public Task<Wait> NextAsync() => _waits.Reader.ReadAsync().AsTask().WaitAsync(Guard);

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var wait = new Wait(dueTime, () => callback(state));
            Assert.True(_waits.Writer.TryWrite(wait));
            return wait;
        }

        public sealed record Wait(TimeSpan Length, Action End) : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period) => true;
            public void Dispose() { }
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }

    /// <summary>A file in the store with no row; its key.</summary>
    private async Task<string> FileAsync(string? key = null)
    {
        key ??= Attachment.StorageKeyFor(JurisdictionId, AgencyA, new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc), Guid.NewGuid());
        await _store.PutAsync(key, new MemoryStream(Guid.NewGuid().ToByteArray()), CancellationToken.None);
        return key;
    }

    /// <summary>An attachment of an agency with its file; the file's key.</summary>
    private async Task<string> AttachmentAsync(Guid agencyId, bool removed = false)
    {
        var attachment = Row(agencyId);
        if (removed)
            attachment.Remove("Added to the wrong case.", UserA);
        await SaveAsync(attachment);
        return await FileAsync(attachment.StorageKey);
    }

    private Attachment Row(Guid agencyId) => new AttachmentFactory().Create(
        JurisdictionId, agencyId, AttachmentOwnerTypes.Case, Guid.NewGuid(), 1, new AttachmentDetails(null, "Front door", null, null),
        new AttachmentFile("door.jpg", "image/jpeg", 16, new string('a', 64)), AttachmentScanStatuses.NotScanned, UserA);

    private async Task SaveAsync(Attachment attachment)
    {
        using var system = SystemAccess.Begin(); // either agency's
        await using var db = CreateDb();
        db.Attachments.Add(attachment);
        await db.SaveChangesAsync();
    }
}
