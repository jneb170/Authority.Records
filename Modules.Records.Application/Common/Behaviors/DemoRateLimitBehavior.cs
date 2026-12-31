using System.Text.Json;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Exceptions;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.Lookups;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities.Evidence;
using Modules.Records.Domain.Entities.Lookups;

namespace Modules.Records.Application.Common.Behaviors;

/// <summary>
/// Abuse limits for public "Try the demo" accounts (the shared demo account and the per-visitor
/// accounts created by "Explore the live demo"). Real users are never affected. Limits, all
/// configurable via <see cref="DemoRateLimitOptions"/>:
/// <list type="bullet">
/// <item>a per-write size cap (caps how much a single save can stuff into the
/// unbounded narrative/description fields); and</item>
/// <item>a rolling per-window cap on how many records the account may create; and</item>
/// <item>a rolling per-window cap on how many records all demo visitors together may create in the
/// jurisdiction, so fresh per-visitor quotas can't be used to flood the demo. Only records created
/// by demo accounts count toward it (<see cref="IDemoAccountDirectory"/>), so an Admin's bulk
/// run or the demo seeder doesn't use up the visitors' allowance (#131).</item>
/// </list>
/// Simulated lookups of the state system have a daily limit of their own (<see cref="DemoRateLimitOptions.MaxLookupsPerDay"/>).
/// And one thing no visitor does at all, whatever their role holds: change a court order
/// (<see cref="CourtOrderRules.ChangesCourtOrder"/>).
/// </summary>
public sealed class DemoRateLimitBehavior<TRequest, TResponse>
    : IPipelineBehavior<TRequest, TResponse>
    where TRequest : notnull
{
    private readonly ICurrentUserContext _currentUser;
    private readonly ITenantProvider _tenantProvider;
    private readonly IApplicationDbContext _db;
    private readonly IDemoAccountDirectory _demoAccounts;
    private readonly DemoRateLimitOptions _options;

    public DemoRateLimitBehavior(
        ICurrentUserContext currentUser,
        ITenantProvider tenantProvider,
        IApplicationDbContext db,
        IDemoAccountDirectory demoAccounts,
        IOptions<DemoRateLimitOptions> options)
    {
        _currentUser = currentUser;
        _tenantProvider = tenantProvider;
        _db = db;
        _demoAccounts = demoAccounts;
        _options = options.Value;
    }

    public async Task<TResponse> Handle(
        TRequest request,
        RequestHandlerDelegate<TResponse> next,
        CancellationToken cancellationToken)
    {
        if (!_currentUser.IsDemoUser)
            return await next();

        if (CourtOrderRules.ChangesCourtOrder(typeof(TRequest)))
            throw new DomainException(CourtOrderRules.DemoCode, CourtOrderRules.DemoMessage);

        EnforceWriteSize(request);

        if (request is IRateLimitedCommand)
            await EnforceCreateRateAsync(cancellationToken);

        if (request is IDailyLimitedLookup)
            await EnforceLookupsAsync(cancellationToken);

        return await next();
    }

    /// <summary>Lookups are no records: they have a limit of their own, over a day, and leave the visitor's records alone.</summary>
    private async Task EnforceLookupsAsync(CancellationToken cancellationToken)
    {
        var limit = _options.MaxLookupsPerDay;
        if (limit <= 0)
            return;
        var (userId, since) = (_tenantProvider.GetUserId(), DateTime.UtcNow.AddDays(-1));
        // In every agency the visitor works in: the limit is the visitor's. A refused one counts too: it is a row that stays in the log.
        var run = await _db.Lookups.IgnoreQueryFilters([QueryFilterNames.Agency])
            .CountAsync(l => l.AskedByUserId == userId && l.AskedAtUtc > since, cancellationToken);
        if (run >= limit)
            throw new DemoLimitExceededException($"The demo allows {limit} simulated lookups in 24 hours. Please try again later.");
    }

    private void EnforceWriteSize(TRequest request)
    {
        var limit = _options.MaxBytesPerWrite;
        if (limit <= 0)
            return;

        // Commands carrying legitimate large binary (e.g. image uploads) enforce
        // their own size limit and are exempt from this text-calibrated cap.
        if (request is IExemptFromDemoWriteSizeLimit)
            return;

        int bytes;
        try
        {
            bytes = JsonSerializer.SerializeToUtf8Bytes(request, request.GetType()).Length;
        }
        catch
        {
            // If a request can't be serialized we can't measure it; let it
            // through rather than block on a measurement failure. The create
            // rate cap still applies.
            return;
        }

        if (bytes > limit)
            throw new DemoLimitExceededException(
                $"This demo submission is too large ({bytes / 1024} KB). Demo accounts are limited to " +
                $"{limit / 1024} KB per save. Please shorten the entry and try again.");
    }

    private async Task EnforceCreateRateAsync(CancellationToken cancellationToken)
    {
        var limit = _options.MaxCreatesPerWindow;
        if (limit <= 0)
            return;

        var userId = _tenantProvider.GetUserId();
        var cutoff = DateTime.UtcNow.AddMinutes(-Math.Max(1, _options.WindowMinutes));

        // Count across every aggregate the demo account can create. IgnoreQueryFilters
        // so soft-deleted junk still counts — deleting doesn't reclaim storage.
        var created = await DemoCreates.CountSinceAsync(_db, userId, cutoff, cancellationToken);

        if (created >= limit)
            throw new DemoLimitExceededException(
                $"Demo accounts are limited to {limit} new records per {_options.WindowMinutes} minutes. " +
                "Please wait a little while before creating more.");

        var sharedLimit = _options.MaxCreatesPerWindowAllVisitors;
        if (sharedLimit <= 0)
            return;

        // Count the window's records per creator, then keep only the creators that are demo
        // accounts (#131): records made by an Admin's bulk-made run, the seeder or real users
        // are not visitor traffic and must not lock visitors out.
        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        var perCreator = new Dictionary<Guid, int>();
        await AddCountsByCreator(_db.Incidents, jurisdictionId, cutoff, perCreator, cancellationToken);
        await AddCountsByCreator(_db.Arrests, jurisdictionId, cutoff, perCreator, cancellationToken);
        await AddCountsByCreator(_db.Citations, jurisdictionId, cutoff, perCreator, cancellationToken);
        await AddCountsByCreator(_db.Names, jurisdictionId, cutoff, perCreator, cancellationToken);
        await AddCountsByCreator(_db.Locations, jurisdictionId, cutoff, perCreator, cancellationToken);
        await AddCountsByCreator(_db.Mugshots, jurisdictionId, cutoff, perCreator, cancellationToken);
        await AddCountsByCreator(_db.PropertyItems, jurisdictionId, cutoff, perCreator, cancellationToken);
        await AddCountsByCreator(_db.Vehicles, jurisdictionId, cutoff, perCreator, cancellationToken);
        await AddCountsByCreator(_db.ProtectionOrders, jurisdictionId, cutoff, perCreator, cancellationToken);
        await AddCountsByCreator(_db.Warrants, jurisdictionId, cutoff, perCreator, cancellationToken);
        await AddCountsByCreator(_db.FieldContacts, jurisdictionId, cutoff, perCreator, cancellationToken);
        await AddCountsByCreator(_db.FieldContactDisposals, jurisdictionId, cutoff, perCreator, cancellationToken);
        await AddCountsByCreator(_db.ReleaseRequests, jurisdictionId, cutoff, perCreator, cancellationToken);
        await AddCountsByCreator(_db.ReleaseCopies, jurisdictionId, cutoff, perCreator, cancellationToken);
        await AddCountsByCreator(_db.ReleaseLetters, jurisdictionId, cutoff, perCreator, cancellationToken);
        foreach (var row in await _db.ReleaseFeeStatements.IgnoreQueryFilters([QueryFilterNames.Agency])
                     .Where(s => s.JurisdictionId == jurisdictionId && s.CreatedAtUtc >= cutoff)
                     .GroupBy(s => s.CreatedByUserId).Select(g => new { CreatedBy = g.Key, Count = g.Count() }).ToListAsync(cancellationToken))
            perCreator[row.CreatedBy] = perCreator.GetValueOrDefault(row.CreatedBy) + row.Count;
        foreach (var row in await _db.ReleasePayments.IgnoreQueryFilters([QueryFilterNames.Agency])
                     .Where(p => p.JurisdictionId == jurisdictionId && p.CreatedAtUtc >= cutoff)
                     .GroupBy(p => p.CreatedByUserId).Select(g => new { CreatedBy = g.Key, Count = g.Count() }).ToListAsync(cancellationToken))
            perCreator[row.CreatedBy] = perCreator.GetValueOrDefault(row.CreatedBy) + row.Count;
        await AddCountsByCreator(_db.VictimPseudonyms, jurisdictionId, cutoff, perCreator, cancellationToken);
        await AddCountsByCreator(_db.NibrsSubmissions, jurisdictionId, cutoff, perCreator, cancellationToken);
        await AddCountsByCreator(_db.EvidenceItems, jurisdictionId, cutoff, perCreator, cancellationToken);
        await AddCountsByCreator(_db.EvidenceInventories, jurisdictionId, cutoff, perCreator, cancellationToken);
        await AddCountsByCreator(_db.DigitalEvidenceReferences, jurisdictionId, cutoff, perCreator, cancellationToken);
        await AddCountsByCreator(_db.EvidenceHolds, jurisdictionId, cutoff, perCreator, cancellationToken);
        await AddCountsByCreator(_db.EvidenceHoldReleases, jurisdictionId, cutoff, perCreator, cancellationToken);
        await AddCountsByCreator(_db.EvidenceDispositionRequests, jurisdictionId, cutoff, perCreator, cancellationToken);
        await AddCountsByCreator(_db.Attachments, jurisdictionId, cutoff, perCreator, cancellationToken);
        await AddCountsByCreator(_db.ArrestAffidavits, jurisdictionId, cutoff, perCreator, cancellationToken);
        await AddAffidavitPrintsByPrinter(jurisdictionId, cutoff, perCreator, cancellationToken);
        await AddResponsesByLoader(jurisdictionId, cutoff, perCreator, cancellationToken);
        await AddScansByRecorder(jurisdictionId, cutoff, perCreator, cancellationToken);
        await AddContactHoldsByPlacer(jurisdictionId, cutoff, perCreator, cancellationToken);

        // Under the cap even counting everyone: no need to ask who the creators are.
        if (perCreator.Values.Sum() < sharedLimit)
            return;

        var demoCreators = await _demoAccounts.FindDemoAccountsAsync(perCreator.Keys, cancellationToken);
        var createdByVisitors = perCreator
            .Where(p => demoCreators.Contains(p.Key))
            .Sum(p => p.Value);

        if (createdByVisitors >= sharedLimit)
            throw new DemoLimitExceededException(
                $"The demo is busy: visitors have created {sharedLimit} records in the last {_options.WindowMinutes} minutes. " +
                "Please try again a little later.");
    }

    private static async Task AddCountsByCreator<T>(
        DbSet<T> set, Guid jurisdictionId, DateTime cutoff, Dictionary<Guid, int> perCreator,
        CancellationToken cancellationToken)
        where T : Domain.Common.Primitives.AggregateRoot, IMultiTenant
    {
        // IgnoreQueryFilters so soft-deleted records still count, as in the per-account cap.
        var rows = await set.IgnoreQueryFilters()
            .Where(e => e.JurisdictionId == jurisdictionId && e.CreatedAt >= cutoff)
            .GroupBy(e => e.CreatedBy)
            .Select(g => new { CreatedBy = g.Key, Count = g.Count() })
            .ToListAsync(cancellationToken);

        foreach (var row in rows)
            perCreator[row.CreatedBy] = perCreator.GetValueOrDefault(row.CreatedBy) + row.Count;
    }

    /// <summary>
    /// The responses to NIBRS submissions, by who loaded them (roadmap 1.15): each stores the file, so each is a create, though not an
    /// aggregate. Read through the tenant and agency filters, the active agency's rows (a removed one still counts).
    /// </summary>
    private async Task AddResponsesByLoader(Guid jurisdictionId, DateTime cutoff, Dictionary<Guid, int> perCreator, CancellationToken cancellationToken)
    {
        var rows = await _db.NibrsSubmissionResponses
            .Where(r => r.JurisdictionId == jurisdictionId && r.LoadedAtUtc >= cutoff)
            .GroupBy(r => r.LoadedByUserId)
            .Select(g => new { CreatedBy = g.Key, Count = g.Count() })
            .ToListAsync(cancellationToken);
        foreach (var row in rows)
            perCreator[row.CreatedBy] = perCreator.GetValueOrDefault(row.CreatedBy) + row.Count;
    }

    /// <summary>
    /// The lines that scans added to evidence counts, by who recorded them (roadmap 1.11, D19), a full batch of them as one create: they are never
    /// deleted and need no item, so nothing else bounds them. Read through the tenant and agency filters, as the responses are.
    /// </summary>
    private async Task AddScansByRecorder(Guid jurisdictionId, DateTime cutoff, Dictionary<Guid, int> perCreator, CancellationToken cancellationToken)
    {
        var rows = await _db.EvidenceInventoryLines
            .Where(l => l.JurisdictionId == jurisdictionId && l.RecordedAtUtc >= cutoff && l.ScannedLocationId != null)
            .GroupBy(l => l.RecordedByUserId)
            .Select(g => new { RecordedBy = g.Key, Count = g.Count() })
            .ToListAsync(cancellationToken);
        foreach (var row in rows)
            perCreator[row.RecordedBy] = perCreator.GetValueOrDefault(row.RecordedBy) + row.Count / EvidenceInventory.MaxScans;
    }

    /// <summary>
    /// The holds on field contacts, by who placed them (roadmap 1.17, D19): each is a row with a typed reason, kept when it is released, and
    /// nothing else bounds how many one contact has. Read through the tenant and agency filters, as the responses are.
    /// </summary>
    private async Task AddContactHoldsByPlacer(Guid jurisdictionId, DateTime cutoff, Dictionary<Guid, int> perCreator, CancellationToken cancellationToken)
    {
        var rows = await _db.FieldContactHolds
            .Where(h => h.JurisdictionId == jurisdictionId && h.PlacedAtUtc >= cutoff)
            .GroupBy(h => h.PlacedByUserId)
            .Select(g => new { PlacedBy = g.Key, Count = g.Count() })
            .ToListAsync(cancellationToken);
        foreach (var row in rows)
            perCreator[row.PlacedBy] = perCreator.GetValueOrDefault(row.PlacedBy) + row.Count;
    }

    private async Task AddAffidavitPrintsByPrinter(Guid jurisdictionId, DateTime cutoff, Dictionary<Guid, int> perCreator, CancellationToken cancellationToken)
    {
        var rows = await _db.ArrestAffidavitFiles
            .Where(f => f.JurisdictionId == jurisdictionId && f.CreatedAtUtc >= cutoff)
            .GroupBy(f => f.PrintedByUserId)
            .Select(g => new { PrintedBy = g.Key, Count = g.Count() })
            .ToListAsync(cancellationToken);
        foreach (var row in rows)
            perCreator[row.PrintedBy] = perCreator.GetValueOrDefault(row.PrintedBy) + row.Count;
    }
}

/// <summary>
/// How many records one demo account has made in the window, as <see cref="DemoRateLimitBehavior{TRequest, TResponse}"/> counts
/// them for its per-account cap. Written once, so the request that saves a whole new report (roadmap 4.13, entry by type, E24)
/// asks the same number before it saves anything.
/// </summary>
internal static class DemoCreates
{
    public static async Task<int> CountSinceAsync(IApplicationDbContext db, Guid userId, DateTime cutoff, CancellationToken cancellationToken)
    {
        return
            await CountSince(db.Incidents, userId, cutoff, cancellationToken)
            + await CountSince(db.Arrests, userId, cutoff, cancellationToken)
            + await CountSince(db.Citations, userId, cutoff, cancellationToken)
            + await CountSince(db.Names, userId, cutoff, cancellationToken)
            + await CountSince(db.Locations, userId, cutoff, cancellationToken)
            + await CountSince(db.Mugshots, userId, cutoff, cancellationToken)
            + await CountSince(db.PropertyItems, userId, cutoff, cancellationToken)
            + await CountSince(db.Vehicles, userId, cutoff, cancellationToken)
            + await CountSince(db.ProtectionOrders, userId, cutoff, cancellationToken)
            + await CountSince(db.Warrants, userId, cutoff, cancellationToken)
            + await CountSince(db.FieldContacts, userId, cutoff, cancellationToken)
            + await CountSince(db.FieldContactDisposals, userId, cutoff, cancellationToken)
            + await CountSince(db.ReleaseRequests, userId, cutoff, cancellationToken)
            + await CountSince(db.ReleaseCopies, userId, cutoff, cancellationToken)
            + await CountSince(db.ReleaseLetters, userId, cutoff, cancellationToken)
            // A request's cost statements and payments (3.4) are not aggregate roots: counted by their own creator and time,
            // in whichever agency of the jurisdiction they were made (neither is ever deleted).
            + await db.ReleaseFeeStatements.IgnoreQueryFilters([QueryFilterNames.Agency]).CountAsync(s => s.CreatedByUserId == userId && s.CreatedAtUtc >= cutoff, cancellationToken)
            + await db.ReleasePayments.IgnoreQueryFilters([QueryFilterNames.Agency]).CountAsync(p => p.CreatedByUserId == userId && p.CreatedAtUtc >= cutoff, cancellationToken)
            + await CountSince(db.VictimPseudonyms, userId, cutoff, cancellationToken)
            + await CountSince(db.NibrsSubmissions, userId, cutoff, cancellationToken)
            + await CountSince(db.EvidenceItems, userId, cutoff, cancellationToken)
            + await CountSince(db.EvidenceInventories, userId, cutoff, cancellationToken)
            + await CountSince(db.DigitalEvidenceReferences, userId, cutoff, cancellationToken)
            + await CountSince(db.EvidenceHolds, userId, cutoff, cancellationToken)
            + await CountSince(db.EvidenceHoldReleases, userId, cutoff, cancellationToken)
            + await CountSince(db.EvidenceDispositionRequests, userId, cutoff, cancellationToken)
            + await CountSince(db.Attachments, userId, cutoff, cancellationToken)
            + await CountSince(db.ArrestAffidavits, userId, cutoff, cancellationToken)
            + await AffidavitPrintsKeptSince(db, userId, cutoff, cancellationToken)
            + await ResponsesLoadedSince(db, userId, cutoff, cancellationToken)
            + await ScansRecordedSince(db, userId, cutoff, cancellationToken)
            + await ContactHoldsPlacedSince(db, userId, cutoff, cancellationToken);
    }

    // The four that are no aggregates, each as the count of all visitors has it (AddResponsesByLoader, AddScansByRecorder, AddContactHoldsByPlacer,
    // AddAffidavitPrintsByPrinter).
    private static Task<int> ResponsesLoadedSince(IApplicationDbContext db, Guid userId, DateTime cutoff, CancellationToken cancellationToken) =>
        db.NibrsSubmissionResponses.CountAsync(r => r.LoadedByUserId == userId && r.LoadedAtUtc >= cutoff, cancellationToken);

    private static async Task<int> ScansRecordedSince(IApplicationDbContext db, Guid userId, DateTime cutoff, CancellationToken cancellationToken) =>
        await db.EvidenceInventoryLines
            .CountAsync(l => l.RecordedByUserId == userId && l.RecordedAtUtc >= cutoff && l.ScannedLocationId != null, cancellationToken)
        / EvidenceInventory.MaxScans;

    private static Task<int> ContactHoldsPlacedSince(IApplicationDbContext db, Guid userId, DateTime cutoff, CancellationToken cancellationToken) =>
        db.FieldContactHolds.CountAsync(h => h.PlacedByUserId == userId && h.PlacedAtUtc >= cutoff, cancellationToken);

    /// <summary>The prints of affidavits the user made that are kept (post-MVP item 12, PR 2): each stores its PDF.</summary>
    private static Task<int> AffidavitPrintsKeptSince(IApplicationDbContext db, Guid userId, DateTime cutoff, CancellationToken cancellationToken) =>
        db.ArrestAffidavitFiles.CountAsync(f => f.PrintedByUserId == userId && f.CreatedAtUtc >= cutoff, cancellationToken);

    private static Task<int> CountSince<T>(
        DbSet<T> set, Guid userId, DateTime cutoff, CancellationToken cancellationToken)
        where T : Domain.Common.Primitives.AggregateRoot
        => set.IgnoreQueryFilters()
              .CountAsync(e => e.CreatedBy == userId && e.CreatedAt >= cutoff, cancellationToken);
}
