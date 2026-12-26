using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Persistence;

namespace Shared.Infrastructure.Attachments;

/// <summary>
/// Settings for <see cref="AttachmentOrphanSweeper"/>, section <c>AttachmentOrphanSweeper</c>. A time out of its range stops the start
/// and says so: <see cref="Task.Delay(TimeSpan)"/> refuses a negative or a very long one, and the sweep would then end for good behind one
/// line in the log, with the app running on.
/// </summary>
public sealed class AttachmentOrphanSweeperOptions
{
    public const string SectionName = "AttachmentOrphanSweeper";

    /// <summary>Off for as long as somebody works on a restored database or its files.</summary>
    public bool Enabled { get; init; } = true;

    /// <summary>Wait after start-up before the first sweep, so that whoever restored a backup has looked at it first.</summary>
    public TimeSpan InitialDelay { get; init; } = TimeSpan.FromHours(1);

    /// <summary>Time between sweeps.</summary>
    public TimeSpan Interval { get; init; } = TimeSpan.FromDays(1);
}

public static class AttachmentOrphanSweeperRegistration
{
    /// <summary>Starts <see cref="AttachmentOrphanSweeper"/> with the host, with the settings of its section.</summary>
    public static IServiceCollection AddAttachmentOrphanSweeper(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<AttachmentOrphanSweeperOptions>()
            .Bind(configuration.GetSection(AttachmentOrphanSweeperOptions.SectionName))
            .Validate(o => o.InitialDelay >= TimeSpan.Zero && o.InitialDelay <= TimeSpan.FromDays(7),
                "AttachmentOrphanSweeper:InitialDelay must be a time span from 00:00:00 to 7.00:00:00, such as 01:00:00 for an hour.")
            .Validate(o => o.Interval >= TimeSpan.FromMinutes(1) && o.Interval <= TimeSpan.FromDays(7),
                "AttachmentOrphanSweeper:Interval must be a time span from 00:01:00 to 7.00:00:00, such as 1.00:00:00 for a day.")
            .ValidateOnStart();
        return services.AddHostedService<AttachmentOrphanSweeper>();
    }
}

/// <summary>What one sweep did.</summary>
/// <param name="Leftover">Files a day old or more that nothing in the database names; where the sweep stood down, newer ones too.</param>
/// <param name="SetAside">How many of them were set aside.</param>
/// <param name="PutBack">Files set aside before that the database names again, put back in their place.</param>
/// <param name="StoodDown">No leftover was set aside, since what the sweep found is not what a crash leaves.</param>
public sealed record AttachmentOrphanSweep(int Leftover, int SetAside, int PutBack, bool StoodDown);

/// <summary>
/// Sets aside the attachment files that no record names (roadmap 1.8, D15). An upload stores its file before it saves the
/// attachment's row, so a crash between the two, or a file that could not be deleted after a save failed, leaves a file nobody can
/// see that is still criminal justice information. Once a day each such file goes to <see cref="RecordFileQuarantine.Leftovers"/>,
/// where a person deals with it (the runbook, "Leftover attachment files"). The sweep never deletes a file (D31).
/// </summary>
/// <remarks>
/// <para>It is system upkeep over every agency's files, removed attachments' among them: a removed row still names its file. Register it
/// in one host only (the UI host), so that two processes never move one file.</para>
/// <para>A file without a row is not always a leftover:</para>
/// <list type="bullet">
/// <item>An upload under way has none yet, so only files at least <see cref="MinimumAge"/> old count.</item>
/// <item>A database restored, reset or connected by mistake lacks the rows of many files, or all: then nothing is set aside, and a
/// critical line says so. A few files without a row after a restore are set aside, and put back once a database that names them is there.</item>
/// <item>A file a court order removes loses its row first (roadmap 1.20, D31) and is <see cref="CourtOrderPendingFile"/>'s until it is
/// deleted. Set aside, it would be out of the order's sight, and the order carried out with the file still there.</item>
/// </list>
/// </remarks>
public sealed class AttachmentOrphanSweeper(
    IServiceScopeFactory scopes,
    IRecordFileStore store,
    IOptions<AttachmentOrphanSweeperOptions> options,
    TimeProvider time,
    ILogger<AttachmentOrphanSweeper> logger) : BackgroundService
{
    /// <summary>How old a file must be to count.</summary>
    internal static readonly TimeSpan MinimumAge = TimeSpan.FromHours(24);

    /// <summary>The most files without a row, of any age, that crashes are taken to have left. With more, the database is what is wrong.</summary>
    internal const int MostAtOnce = 10;

    /// <summary>How many files the database is asked about at a time.</summary>
    internal const int BatchSize = 500;

    /// <summary>The beginning of every attachment's key (<see cref="Attachment.StorageKeyFor"/>).</summary>
    private const string Attachments = "att/";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.Enabled)
            return;
        try
        {
            await Task.Delay(options.Value.InitialDelay, time, stoppingToken);
            while (!stoppingToken.IsCancellationRequested)
            {
                await RunOnceAsync(stoppingToken);
                await Task.Delay(options.Value.Interval, time, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutting down.
        }
    }

    /// <summary>One sweep, or null when it failed: that is logged, and the next one starts afresh.</summary>
    public async Task<AttachmentOrphanSweep?> RunOnceAsync(CancellationToken cancellationToken)
    {
        try
        {
            // Nobody is signed in: system mode first, before anything asks who is.
            using var system = SystemAccess.Begin();
            return await SweepAsync(cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogError(exception, "The sweep for leftover attachment files did not finish. It runs again at the next interval.");
            return null;
        }
    }

    private async Task<AttachmentOrphanSweep> SweepAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        // First, and also when the sweep stands down below: a file goes only to where an attachment looks for it.
        var (putBack, waiting) = await PutBackAsync(db, cancellationToken);
        if (putBack > 0)
            logger.LogWarning("Put back {Count} attachment files that had been set aside: the database names them again.", putBack);

        // Every file is looked at before the first is moved: how many there are says whether any may be.
        var (leftover, toSetAside) = await NotInUseAsync(db, MinimumAge, cancellationToken);
        // After a restore the newest files are what lacks a row, and the first of them turn a day old before the others do. So those count too.
        if (leftover > 0)
            (leftover, _) = await NotInUseAsync(db, TimeSpan.Zero, cancellationToken);

        var setAside = 0;
        var stoodDown = true;
        if (leftover > 0 && !await db.Attachments.IgnoreQueryFilters().AnyAsync(cancellationToken))
        {
            logger.LogCritical(
                "The file store has {Count} attachment files, and the database has no attachment at all: it was restored, reset or is the "
                + "wrong one. None was set aside. See the runbook, \"Leftover attachment files\".", leftover);
        }
        else if (leftover > MostAtOnce)
        {
            logger.LogCritical(
                "{Count} attachment files have no attachment in the database, more than crashes leave ({Most}): the database was restored, or is "
                + "the wrong one. None was set aside. See the runbook, \"Leftover attachment files\".", leftover, MostAtOnce);
        }
        else
        {
            stoodDown = false;
            leftover = toSetAside.Count;
            foreach (var key in toSetAside)
                // Asked again at the last moment, since this file's row may have come while the others were looked at.
                if (await MovedAsync(key, RecordFileQuarantine.LeftoverKeyOf(key),
                        async () => (await InUseAsync(db, [key], cancellationToken)).Count == 0, cancellationToken))
                    setAside++;
        }
        waiting += setAside;

        if (setAside > 0)
            logger.LogWarning(
                "Set aside {Count} attachment files that no attachment in the database names; {Waiting} are set aside in all. None was deleted: a person "
                + "decides. See the runbook, \"Leftover attachment files\".", setAside, waiting);
        else if (waiting > 0)
            // A warning each day too, also when the sweep stands down: production logs nothing less, and only the log says that a person has
            // something to do.
            logger.LogWarning("{Waiting} attachment files that no attachment names are set aside, waiting for a person.", waiting);
        return new AttachmentOrphanSweep(leftover, setAside, putBack, stoodDown);
    }

    /// <summary>How many files of this age or more nothing in the database names, and the first <see cref="MostAtOnce"/> of them.</summary>
    private async Task<(int Count, List<string> First)> NotInUseAsync(AppDbContext db, TimeSpan age, CancellationToken cancellationToken)
    {
        var count = 0;
        var first = new List<string>();
        await foreach (var keys in BatchesAsync(Attachments, age, cancellationToken))
        {
            var used = await InUseAsync(db, keys, cancellationToken);
            foreach (var key in keys.Where(key => !used.Contains(key)))
            {
                count++;
                if (first.Count < MostAtOnce)
                    first.Add(key);
            }
        }
        return (count, first);
    }

    /// <summary>
    /// Puts back what was set aside while its row was not there: the database had been restored from a backup older than the file, and
    /// one that has the row is in its place now. Without it, the record would say that its file is missing. Answers how many were put
    /// back, and how many are still set aside.
    /// </summary>
    private async Task<(int PutBack, int Waiting)> PutBackAsync(AppDbContext db, CancellationToken cancellationToken)
    {
        // The whole list first: a file is not moved in a folder that is still being read.
        var waiting = new List<string>();
        await foreach (var keys in BatchesAsync(RecordFileQuarantine.Leftovers, TimeSpan.Zero, cancellationToken))
            waiting.AddRange(keys.Select(RecordFileQuarantine.KeyBefore));

        var putBack = 0;
        foreach (var keys in waiting.Chunk(BatchSize))
            foreach (var key in await NamedAsync(db, keys, cancellationToken))
                if (await MovedAsync(RecordFileQuarantine.LeftoverKeyOf(key), key,
                        async () => (await NamedAsync(db, [key], cancellationToken)).Count == 1, cancellationToken))
                    putBack++;
        return (putBack, waiting.Count - putBack);
    }

    /// <summary>
    /// Moves one file if <paramref name="still"/> says that it is still to go. One that cannot be moved, such as one whose new place
    /// is taken, stays where it is, is logged, and stops no other.
    /// </summary>
    private async Task<bool> MovedAsync(string from, string to, Func<Task<bool>> still, CancellationToken cancellationToken)
    {
        try
        {
            return await still() && await store.MoveAsync(from, to, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogError(exception, "The attachment file {Key} could not be moved to {To}. The next sweep tries again.", from, to);
            return false;
        }
    }

    /// <summary>
    /// Those of the files that an attachment names, or that a court order has still to delete. The attachments are asked first: an order
    /// deletes the row and lists the file in one transaction, so a file whose row is gone by then is on the list by the second question,
    /// or deleted already.
    /// </summary>
    private static async Task<HashSet<string>> InUseAsync(AppDbContext db, IReadOnlyCollection<string> keys, CancellationToken cancellationToken)
    {
        var used = await NamedAsync(db, keys, cancellationToken);
        var rest = keys.Where(key => !used.Contains(key)).ToList();
        if (rest.Count > 0)
            used.UnionWith(await db.CourtOrderPendingFiles.IgnoreQueryFilters().AsNoTracking()
                .Where(f => f.Store == CourtOrderPendingFile.RecordFileStore && rest.Contains(f.Key))
                .Select(f => f.Key).ToListAsync(cancellationToken));
        return used;
    }

    /// <summary>Those of the files that an attachment names: any agency's, and removed ones, whose files are kept (D8).</summary>
    private static async Task<HashSet<string>> NamedAsync(AppDbContext db, IReadOnlyCollection<string> keys, CancellationToken cancellationToken) =>
        (await db.Attachments.IgnoreQueryFilters().AsNoTracking()
            .Where(a => keys.Contains(a.StorageKey))
            .Select(a => a.StorageKey).ToListAsync(cancellationToken)).ToHashSet(StringComparer.Ordinal);

    private async IAsyncEnumerable<List<string>> BatchesAsync(
        string prefix, TimeSpan age, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var keys = new List<string>(BatchSize);
        await foreach (var key in store.ListOlderThanAsync(prefix, age, cancellationToken))
        {
            keys.Add(key);
            if (keys.Count < BatchSize)
                continue;
            yield return keys;
            keys = new List<string>(BatchSize);
        }
        if (keys.Count > 0)
            yield return keys;
    }
}
