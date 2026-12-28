using System.Text.Json;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Exceptions;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities.Evidence;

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

        return await next();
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
        var created =
            await CountSince(_db.Incidents, userId, cutoff, cancellationToken)
            + await CountSince(_db.Arrests, userId, cutoff, cancellationToken)
            + await CountSince(_db.Citations, userId, cutoff, cancellationToken)
            + await CountSince(_db.Names, userId, cutoff, cancellationToken)
            + await CountSince(_db.Locations, userId, cutoff, cancellationToken)
            + await CountSince(_db.Mugshots, userId, cutoff, cancellationToken)
            + await CountSince(_db.PropertyItems, userId, cutoff, cancellationToken)
            + await CountSince(_db.Vehicles, userId, cutoff, cancellationToken)
            + await CountSince(_db.ProtectionOrders, userId, cutoff, cancellationToken)
            + await CountSince(_db.Warrants, userId, cutoff, cancellationToken)
            + await CountSince(_db.FieldContacts, userId, cutoff, cancellationToken)
            + await CountSince(_db.FieldContactDisposals, userId, cutoff, cancellationToken)
            + await CountSince(_db.ReleaseRequests, userId, cutoff, cancellationToken)
            + await CountSince(_db.ReleaseCopies, userId, cutoff, cancellationToken)
            + await CountSince(_db.ReleaseLetters, userId, cutoff, cancellationToken)
            // A request's cost statements and payments (3.4) are not aggregate roots: counted by their own creator and time,
            // in whichever agency of the jurisdiction they were made (neither is ever deleted).
            + await _db.ReleaseFeeStatements.IgnoreQueryFilters([QueryFilterNames.Agency]).CountAsync(s => s.CreatedByUserId == userId && s.CreatedAtUtc >= cutoff, cancellationToken)
            + await _db.ReleasePayments.IgnoreQueryFilters([QueryFilterNames.Agency]).CountAsync(p => p.CreatedByUserId == userId && p.CreatedAtUtc >= cutoff, cancellationToken)
            + await CountSince(_db.VictimPseudonyms, userId, cutoff, cancellationToken)
            + await CountSince(_db.NibrsSubmissions, userId, cutoff, cancellationToken)
            + await CountSince(_db.EvidenceItems, userId, cutoff, cancellationToken)
            + await CountSince(_db.EvidenceInventories, userId, cutoff, cancellationToken)
            + await CountSince(_db.DigitalEvidenceReferences, userId, cutoff, cancellationToken)
            + await CountSince(_db.EvidenceHolds, userId, cutoff, cancellationToken)
            + await CountSince(_db.EvidenceHoldReleases, userId, cutoff, cancellationToken)
            + await CountSince(_db.EvidenceDispositionRequests, userId, cutoff, cancellationToken)
            + await CountSince(_db.Attachments, userId, cutoff, cancellationToken)
            + await ResponsesLoadedSince(userId, cutoff, cancellationToken)
            + await ScansRecordedSince(userId, cutoff, cancellationToken)
            + await ContactHoldsPlacedSince(userId, cutoff, cancellationToken);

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
    /// A NIBRS submission's responses the user loaded (roadmap 1.15): each stores the file, so each is a create, though not an
    /// aggregate. Read through the tenant and agency filters, the user's own agency's rows (a removed one still counts).
    /// </summary>
    private Task<int> ResponsesLoadedSince(Guid userId, DateTime cutoff, CancellationToken cancellationToken) =>
        _db.NibrsSubmissionResponses.CountAsync(r => r.LoadedByUserId == userId && r.LoadedAtUtc >= cutoff, cancellationToken);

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
    /// The lines the user's scans added to evidence counts (roadmap 1.11, D19), a full batch of them as one create: they are never
    /// deleted and need no item, so nothing else bounds them. Read through the tenant and agency filters, as the responses are.
    /// </summary>
    private async Task<int> ScansRecordedSince(Guid userId, DateTime cutoff, CancellationToken cancellationToken) =>
        await _db.EvidenceInventoryLines
            .CountAsync(l => l.RecordedByUserId == userId && l.RecordedAtUtc >= cutoff && l.ScannedLocationId != null, cancellationToken)
        / EvidenceInventory.MaxScans;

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
    /// The holds the user placed on field contacts (roadmap 1.17, D19): each is a row with a typed reason, kept when it is released, and
    /// nothing else bounds how many one contact has. Read through the tenant and agency filters, as the responses are.
    /// </summary>
    private Task<int> ContactHoldsPlacedSince(Guid userId, DateTime cutoff, CancellationToken cancellationToken) =>
        _db.FieldContactHolds.CountAsync(h => h.PlacedByUserId == userId && h.PlacedAtUtc >= cutoff, cancellationToken);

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

    private static Task<int> CountSince<T>(
        DbSet<T> set, Guid userId, DateTime cutoff, CancellationToken cancellationToken)
        where T : Domain.Common.Primitives.AggregateRoot
        => set.IgnoreQueryFilters()
              .CountAsync(e => e.CreatedBy == userId && e.CreatedAt >= cutoff, cancellationToken);
}
