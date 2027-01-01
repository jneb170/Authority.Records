using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Picklists.Ncic;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.History;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Matching;

namespace Modules.Records.Application.Vehicles;

/// <summary>What one pass of the citation vehicle indexer did over a jurisdiction, for its log. Counts only: no plate (D21).</summary>
public sealed record CitationVehicleIndexPass(
    int Linked,
    int VehiclesMade,
    int Ambiguous,
    int NotIndexable,
    int Failed,
    int Off,
    int VehiclesRetired,
    int Skipped,
    IReadOnlyList<CitationVehicleIndexFailure> Failures)
{
    public int Reached => Linked + Ambiguous + NotIndexable + Failed + Off + Skipped;
}

/// <summary>A citation the indexer could not index, recorded as <see cref="CitationVehicleLinkStates.Failed"/> where it could be.</summary>
public sealed record CitationVehicleIndexFailure(Guid CitationId, Exception Error);

/// <summary>
/// One pass of the citation vehicle indexer over one jurisdiction (roadmap 1.9, D16 and D17), in system mode: every agency's
/// issued citations, each saved on its own. Its first pass is the backfill. A citation is taken when its vehicle row has no
/// link; when the indexer made its link from values that no longer match the row (a corrected plate); when a user handed it
/// back (<see cref="CitationVehicleLinkStates.Pending"/>); or when its link is <see cref="CitationVehicleLinkStates.Off"/> and
/// the agency has switched the indexer back on. A draft, a citation whose lock is held, and a user's link are left alone.
/// <para>The citation is only read: not its row, not its vehicle row, not anything printed or returned changes (D16). No
/// required fields (D9), duplicate checks (D10) or demo quota apply: the indexer links only the unambiguous case and leaves
/// the rest to a person.</para>
/// </summary>
public static class CitationVehicleIndexer
{
    public const int BatchSize = 100;

    public static async Task<CitationVehicleIndexPass> RunAsync(
        IApplicationDbContext db, Guid jurisdictionId, CancellationToken cancellationToken)
    {
        using var system = SystemAccess.Begin();

        var agencies = await db.Citations.AsNoTracking()
            .Where(c => c.JurisdictionId == jurisdictionId && c.IsIssued)
            .Select(c => c.AgencyId)
            .Distinct()
            .ToListAsync(cancellationToken);
        var onAgencies = new List<Guid>();
        foreach (var agencyId in agencies)
            if (await IsOnAsync(db, agencyId, cancellationToken))
                onAgencies.Add(agencyId);

        // The work as it stands when the pass begins, by id: what is queued meanwhile waits for the next pass, and a citation
        // whose save fails is not taken again in this one, so a pass always ends.
        var work = await WorkQuery(db, jurisdictionId, onAgencies).ToListAsync(cancellationToken);

        var tally = new Tally();
        foreach (var chunk in work.Chunk(BatchSize))
        {
            foreach (var citationId in chunk)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    await IndexOneAsync(db, jurisdictionId, citationId, onAgencies, tally, cancellationToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    db.DetachAllTracked();
                    tally.Failures.Add(new CitationVehicleIndexFailure(citationId, ex));
                    // A database that failed the save (a conflict, a timeout, a dropped connection) is tried again next pass;
                    // anything else is a fault in the citation's values or the code, left to a person as Failed.
                    if (!IsDatabaseFailure(ex))
                        await RecordFailureAsync(db, jurisdictionId, citationId, tally, cancellationToken);
                }
                finally
                {
                    db.DetachAllTracked();
                }
            }
        }

        return tally.ToPass();
    }

    /// <summary>
    /// The citations a pass takes: issued, not deleted, their lock not held, and either a vehicle row with no link or with an
    /// indexer's link that is pending, off in an agency now on, or read from values the row no longer has; or no vehicle row
    /// any more (a correction removed it) with an indexer's link still holding what it read.
    /// </summary>
    internal static IQueryable<Guid> WorkQuery(IApplicationDbContext db, Guid jurisdictionId, IReadOnlyCollection<Guid> onAgencies) =>
        from c in db.Citations.AsNoTracking()
        where c.JurisdictionId == jurisdictionId && c.IsIssued && c.LockedByUserId == null
        join v in db.CitationVehicles.AsNoTracking() on c.Id equals v.CitationId into rows
        from v in rows.DefaultIfEmpty()
        join l in db.CitationVehicleLinks.AsNoTracking() on c.Id equals l.CitationId into links
        from l in links.DefaultIfEmpty()
        where (v != null
               && (l == null
                   || (l.LinkedBy == CitationVehicleLinkers.Indexer
                       && (l.State == CitationVehicleLinkStates.Pending
                           || (l.State == CitationVehicleLinkStates.Off && onAgencies.Contains(c.AgencyId))
                           || l.PlateNumberRead != v.PlateNumber
                           || l.PlateStateIdRead != v.PlateStateId
                           || l.MakeRead != v.Make
                           || l.ModelYearRead != v.ModelYear))))
              || (v == null
                  && l != null
                  && l.LinkedBy == CitationVehicleLinkers.Indexer
                  && (l.State != CitationVehicleLinkStates.NotIndexable
                      || l.PlateNumberRead != null || l.PlateStateIdRead != null || l.MakeRead != null || l.ModelYearRead != null))
        orderby c.Id
        select c.Id;

    /// <summary>A failure of the database itself (a conflict, a timeout, a dropped connection), retried on the next pass.</summary>
    public static bool IsDatabaseFailure(Exception ex) =>
        ex is DbUpdateException or System.Data.Common.DbException or TimeoutException
        || (ex.InnerException is { } inner && IsDatabaseFailure(inner));

    private static async Task<bool> IsOnAsync(IApplicationDbContext db, Guid agencyId, CancellationToken cancellationToken)
    {
        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        return VehicleIndexFromCitationsModes.Resolve(settings.Effective(ConfigurationKeys.VehicleIndexFromCitations))
               == VehicleIndexFromCitationsModes.On;
    }

    private static async Task IndexOneAsync(
        IApplicationDbContext db, Guid jurisdictionId, Guid citationId, IReadOnlyCollection<Guid> onAgencies, Tally tally,
        CancellationToken cancellationToken)
    {
        // Read again, one at a time: a user may have taken the lock, or changed the row, since the work was listed.
        var citation = await db.Citations.AsNoTracking()
            .Where(c => c.Id == citationId && c.JurisdictionId == jurisdictionId)
            .Select(c => new { c.AgencyId, c.IssueDate, c.IsIssued, c.LockedByUserId })
            .FirstOrDefaultAsync(cancellationToken);
        var row = await db.CitationVehicles.AsNoTracking().FirstOrDefaultAsync(v => v.CitationId == citationId, cancellationToken);
        var link = await db.CitationVehicleLinks.FirstOrDefaultAsync(l => l.CitationId == citationId, cancellationToken);
        if (citation is not { IsIssued: true, LockedByUserId: null } || link is { IsUsers: true } || (row is null && link is null))
        {
            tally.Skipped++;
            return;
        }

        // A correction that removed the citation's vehicle leaves nothing to index: the indexer's link lets its vehicle go.
        var read = row is null ? new CitationVehicleValues(null, null, null, null) : CitationVehicleValues.From(row);
        var outcome = row is null
            ? Outcome.Of(CitationVehicleLinkStates.NotIndexable)
            : onAgencies.Contains(citation.AgencyId)
                ? await DecideAsync(db, jurisdictionId, citation.AgencyId, citationId, citation.IssueDate, row, null, cancellationToken)
                : Outcome.Of(CitationVehicleLinkStates.Off);

        var previousVehicleId = link?.VehicleId;

        // The vehicle the indexer made from this citation, if it still stands: the one linked, or after a hand-back (which
        // clears the link's vehicle) the one made from it by the indexer itself.
        var own = previousVehicleId
                  ?? await db.Vehicles.AsNoTracking()
                      .IgnoreQueryFilters([QueryFilterNames.Agency])
                      .Where(v => v.JurisdictionId == jurisdictionId && v.CreatedFromOwnerType == InvolvementOwnerTypes.Citation
                                  && v.CreatedFromOwnerId == citationId && v.CreatedBy == Guid.Empty)
                      .Select(v => (Guid?)v.Id)
                      .FirstOrDefaultAsync(cancellationToken);

        // A correction the vehicle made from this citation no longer fits (its make or year now conflicts, or the plate has no
        // state) would leave the citation for a person over a vehicle about to be retired: decide again without it.
        if (row is not null && own is { } ownId && outcome.VehicleId != ownId
            && outcome.State == CitationVehicleLinkStates.Ambiguous
            && await RetirableAsync(db, ownId, citationId, cancellationToken) is not null)
            outcome = await DecideAsync(db, jurisdictionId, citation.AgencyId, citationId, citation.IssueDate, row, ownId, cancellationToken);

        // A vehicle already in the index is read again, tracked, and its concurrency token moved: a delete (D19) or the loss of
        // its last identifier (D1) saved after this read makes the save a conflict, and one deleted or no longer identified
        // since the decision leaves the citation for the next pass.
        if (outcome is { State: CitationVehicleLinkStates.Linked, Made: false, VehicleId: { } linkedId } && linkedId != previousVehicleId)
        {
            var held = await db.Vehicles.IgnoreQueryFilters([QueryFilterNames.Agency])
                .FirstOrDefaultAsync(v => v.Id == linkedId, cancellationToken);
            if (held is not { IsIdentified: true })
            {
                tally.Skipped++;
                return;
            }
            db.TouchConcurrencyToken(held);
        }

        if (link is null)
            db.CitationVehicleLinks.Add(CitationVehicleLink.ByIndexer(
                jurisdictionId, citation.AgencyId, citationId, read, outcome.State, outcome.VehicleId, outcome.Reason));
        else
            link.Index(read, outcome.State, outcome.VehicleId, outcome.Reason);

        if (own is { } retiring && retiring != outcome.VehicleId
            && await RetireIfUnusedAsync(db, retiring, citationId, cancellationToken))
            tally.VehiclesRetired++;

        await db.SaveChangesAsync(cancellationToken);
        tally.Count(outcome);
    }

    /// <summary>
    /// The vehicle for a citation (D16): exactly one vehicle in the jurisdiction carrying the plate in that state on the
    /// issue date (a plate not removed, not a dealer plate, its dates covering the day, open dates counting) with no make or
    /// year conflict is linked; two or more, or a conflict, are for a person; none makes a vehicle from the citation, unless
    /// the plate is current on another vehicle.
    /// </summary>
    private static async Task<Outcome> DecideAsync(
        IApplicationDbContext db, Guid jurisdictionId, Guid agencyId, Guid citationId, DateTime issueDate, CitationVehicle row,
        Guid? setAside, CancellationToken cancellationToken)
    {
        var number = VehicleNumbers.NormalizePlate(row.PlateNumber);
        if (number is null)
            return Outcome.Of(CitationVehicleLinkStates.NotIndexable);
        if (number.Length > VehicleNumbers.PlateMaxLength)
            return Outcome.Failed(CitationVehicleLinkReasons.PlateInvalid);

        string? state = null;
        if (row.PlateStateId is { } stateId)
        {
            var value = await db.PicklistItems.AsNoTracking()
                .Where(p => p.Id == stateId && p.AgencyId == agencyId && p.PicklistType == PicklistTypes.State)
                .Select(p => p.Value)
                .FirstOrDefaultAsync(cancellationToken);
            state = string.IsNullOrWhiteSpace(value) ? null : value.Trim().ToUpperInvariant();
            if (state is null || state.Length > VehiclePlate.CodeMaxLength)
                return Outcome.Failed(CitationVehicleLinkReasons.PlateStateMissing);
        }

        var day = issueDate.Date;
        var plates =
            from p in db.VehiclePlates.AsNoTracking()
            join v in db.Vehicles.AsNoTracking() on p.VehicleId equals v.Id
            where p.JurisdictionId == jurisdictionId && v.JurisdictionId == jurisdictionId && p.Number == number && p.RemovedAtUtc == null
                  && (setAside == null || v.Id != setAside)
            select new { Plate = p, Vehicle = v };

        if (state is null)
        {
            // A plate number alone is at most a possible match: any vehicle carrying it is for a person.
            if (await plates.AnyAsync(cancellationToken))
                return Outcome.Ambiguous(CitationVehicleLinkReasons.StateUnknown);
            return await MakeAsync(db, jurisdictionId, agencyId, citationId, row, number, state: null, cancellationToken);
        }

        var candidates = await plates
            .Where(x => x.Plate.StateCode == state
                        && (x.Plate.PlateTypeCode == null || x.Plate.PlateTypeCode != VehicleMatcher.DealerPlateType)
                        && (x.Plate.FromDate == null || x.Plate.FromDate <= day)
                        && (x.Plate.ToDate == null || x.Plate.ToDate >= day))
            .Select(x => new { x.Vehicle.Id, x.Vehicle.MakeCode, x.Vehicle.ModelYear })
            .Distinct()
            .Take(2)
            .ToListAsync(cancellationToken);

        if (candidates.Count > 1)
            return Outcome.Ambiguous(CitationVehicleLinkReasons.Candidates);
        if (candidates.Count == 1)
        {
            var only = candidates[0];
            var make = await CodeForLabelAsync(db, agencyId, PicklistTypes.VehicleMake, row.Make, cancellationToken);
            return VehicleMatcher.Contradicts(make, row.ModelYear, only.MakeCode, only.ModelYear)
                ? Outcome.Ambiguous(CitationVehicleLinkReasons.Conflict)
                : Outcome.Linked(only.Id);
        }

        // Carried by none on the day, but on a vehicle now (from a later day, or in no known state): for a person.
        if (await plates.AnyAsync(x => (x.Plate.StateCode == state || x.Plate.StateCode == null) && x.Plate.ToDate == null, cancellationToken))
            return Outcome.Ambiguous(CitationVehicleLinkReasons.PlateCurrentElsewhere);

        return await MakeAsync(db, jurisdictionId, agencyId, citationId, row, number, state, cancellationToken);
    }

    /// <summary>
    /// A vehicle made from the citation (D16): the plate with no from date, its state, the plate year as the expiry year, the
    /// model year, and the make, style and colour only where the citation's text equals a label of the agency's table.
    /// </summary>
    private static async Task<Outcome> MakeAsync(
        IApplicationDbContext db, Guid jurisdictionId, Guid agencyId, Guid citationId, CitationVehicle row, string number, string? state,
        CancellationToken cancellationToken)
    {
        var today = await VehicleRules.AgencyTodayAsync(db, agencyId, cancellationToken);
        var details = new VehicleDetails
        {
            VinState = VehicleVinStates.Unknown,
            ModelYear = row.ModelYear,
            MakeCode = await CodeForLabelAsync(db, agencyId, PicklistTypes.VehicleMake, row.Make, cancellationToken),
            StyleCode = await CodeForLabelAsync(db, agencyId, PicklistTypes.VehicleStyle, row.Style, cancellationToken),
            PrimaryColorCode = await CodeForLabelAsync(db, agencyId, PicklistTypes.VehicleColor, row.Color, cancellationToken),
        };
        var plate = new VehiclePlateDetails
        {
            Number = number,
            StateCode = state,
            StateUnknown = state is null,
            ExpiryYear = row.PlateYear is { } year && year >= Vehicle.EarliestModelYear && year <= today.Year + VehiclePlate.ExpiryYearsAhead
                ? year
                : null,
        };

        Vehicle vehicle;
        try
        {
            vehicle = new Vehicle(jurisdictionId, agencyId, details, today, createdFrom: new SourceReport(InvolvementOwnerTypes.Citation, citationId));
            vehicle.RecordPlate(plate, new UserModificationContext(Guid.Empty, isSystem: true), agencyId, today);
        }
        catch (DomainException)
        {
            // A model year the index refuses, say. The citation keeps what it says; a person links it.
            return Outcome.Failed(CitationVehicleLinkReasons.VehicleRefused);
        }

        db.Vehicles.Add(vehicle);
        return Outcome.Linked(vehicle.Id, made: true);
    }

    /// <summary>
    /// The code whose label in the agency's table equals the text, after normalising; the embedded NIEM table stands in when
    /// the agency has loaded none of that table (D3). Never matched by code: <c>VW</c> and <c>MERC</c> are other makes there.
    /// Null unless exactly one code has that label.
    /// </summary>
    internal static async Task<string?> CodeForLabelAsync(
        IApplicationDbContext db, Guid agencyId, string picklistType, string? text, CancellationToken cancellationToken)
    {
        var wanted = NormalizeLabel(text);
        if (wanted is null)
            return null;

        var items = await db.PicklistItems.AsNoTracking()
            .Where(p => p.AgencyId == agencyId && p.PicklistType == picklistType)
            .Select(p => new { p.Value, p.Label, p.IsActive })
            .ToListAsync(cancellationToken);
        IEnumerable<(string Value, string Label)> table = items.Count > 0
            ? items.Where(i => i.IsActive).Select(i => (i.Value, i.Label))
            : NcicCodeTables.For(picklistType)?.Codes ?? [];

        var codes = table.Where(c => NormalizeLabel(c.Label) == wanted).Select(c => c.Value).Distinct().Take(2).ToList();
        return codes.Count == 1 ? codes[0] : null;
    }

    /// <summary>Upper case, letters and digits, one space between words.</summary>
    internal static string? NormalizeLabel(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        var words = new string(text.Select(ch => char.IsLetterOrDigit(ch) ? char.ToUpperInvariant(ch) : ' ').ToArray())
            .Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return words.Length == 0 ? null : string.Join(' ', words);
    }

    /// <summary>
    /// Soft-deletes (audited) a vehicle the indexer made from this citation alone, once a correction leaves it unused: nothing
    /// but its one plate, made by the indexer's agency, and nothing anywhere naming it (any agency's report, status entry,
    /// property item, citation link or field contact). A vehicle someone has worked on, or holds open, stays.
    /// </summary>
    private static async Task<bool> RetireIfUnusedAsync(IApplicationDbContext db, Guid vehicleId, Guid citationId, CancellationToken cancellationToken)
    {
        var vehicle = await RetirableAsync(db, vehicleId, citationId, cancellationToken);
        if (vehicle is null)
            return false;
        vehicle.SoftDelete(Guid.Empty);
        return true;
    }

    /// <summary>The vehicle, tracked, when <see cref="RetireIfUnusedAsync"/> would retire it; otherwise null.</summary>
    private static async Task<Vehicle?> RetirableAsync(IApplicationDbContext db, Guid vehicleId, Guid citationId, CancellationToken cancellationToken)
    {
        var vehicle = await db.Vehicles
            .Include(v => v.Plates)
            .Include(v => v.PersonLinks)
            .FirstOrDefaultAsync(v => v.Id == vehicleId, cancellationToken);
        if (vehicle is null
            || vehicle.CreatedFromOwnerType != InvolvementOwnerTypes.Citation || vehicle.CreatedFromOwnerId != citationId
            // Made by the indexer and never changed by a person: a user may also name a citation as a vehicle's source.
            || vehicle.CreatedBy != Guid.Empty || (vehicle.ModifiedBy is { } by && by != Guid.Empty)
            || vehicle.IsLocked
            || vehicle.VinState == VehicleVinStates.Known || vehicle.OwnerAppliedNumber is not null
            || vehicle.PersonLinks.Count > 0
            || vehicle.Plates.Count > 1 || vehicle.Plates.Any(p => p.RecordedByAgencyId != vehicle.AgencyId))
            return null;

        // Every row in the jurisdiction holds the vehicle, another agency's or a deleted one (the pass runs in system mode,
        // so the Visibility filter is already off).
        string[] everyRow = [QueryFilterNames.Agency, QueryFilterNames.SoftDelete];
        var used = await db.VehicleInvolvements.AsNoTracking().IgnoreQueryFilters(everyRow).AnyAsync(i => i.VehicleId == vehicleId, cancellationToken)
                   || await db.PropertyItems.AsNoTracking().IgnoreQueryFilters(everyRow).AnyAsync(p => p.VehicleId == vehicleId, cancellationToken)
                   || await db.VehicleStatusEntries.AsNoTracking().IgnoreQueryFilters(everyRow).AnyAsync(e => e.VehicleId == vehicleId, cancellationToken)
                   || await db.CitationVehicleLinks.AsNoTracking().IgnoreQueryFilters(everyRow)
                       .AnyAsync(l => l.VehicleId == vehicleId && l.CitationId != citationId, cancellationToken)
                   || await VehicleRules.ContactsWith(db, vehicleId).AnyAsync(cancellationToken);
        return used ? null : vehicle;
    }

    /// <summary>After an unexpected failure, records the citation <see cref="CitationVehicleLinkStates.Failed"/> so it is not retried until its row changes.</summary>
    private static async Task RecordFailureAsync(IApplicationDbContext db, Guid jurisdictionId, Guid citationId, Tally tally, CancellationToken cancellationToken)
    {
        try
        {
            var citation = await db.Citations.AsNoTracking()
                .Where(c => c.Id == citationId && c.JurisdictionId == jurisdictionId)
                .Select(c => new { c.AgencyId })
                .FirstOrDefaultAsync(cancellationToken);
            var row = await db.CitationVehicles.AsNoTracking().FirstOrDefaultAsync(v => v.CitationId == citationId, cancellationToken);
            if (citation is null || row is null)
                return;

            var read = CitationVehicleValues.From(row);
            var link = await db.CitationVehicleLinks.FirstOrDefaultAsync(l => l.CitationId == citationId, cancellationToken);
            if (link is { IsUsers: true })
                return;
            if (link is null)
                db.CitationVehicleLinks.Add(CitationVehicleLink.ByIndexer(
                    jurisdictionId, citation.AgencyId, citationId, read, CitationVehicleLinkStates.Failed, null, CitationVehicleLinkReasons.Error));
            else
                link.Index(read, CitationVehicleLinkStates.Failed, null, CitationVehicleLinkReasons.Error);
            await db.SaveChangesAsync(cancellationToken);
            tally.Failed++;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Left as it was: the next pass takes it again. The first failure is already in the pass's failures.
            _ = ex;
        }
    }

    private sealed record Outcome(string State, Guid? VehicleId, string? Reason, bool Made)
    {
        public static Outcome Of(string state) => new(state, null, null, false);
        public static Outcome Linked(Guid vehicleId, bool made = false) => new(CitationVehicleLinkStates.Linked, vehicleId, null, made);
        public static Outcome Ambiguous(string reason) => new(CitationVehicleLinkStates.Ambiguous, null, reason, false);
        public static Outcome Failed(string reason) => new(CitationVehicleLinkStates.Failed, null, reason, false);
    }

    private sealed class Tally
    {
        public int Linked, VehiclesMade, Ambiguous, NotIndexable, Failed, Off, VehiclesRetired, Skipped;
        public List<CitationVehicleIndexFailure> Failures { get; } = [];

        public void Count(Outcome outcome)
        {
            switch (outcome.State)
            {
                case CitationVehicleLinkStates.Linked: Linked++; if (outcome.Made) VehiclesMade++; break;
                case CitationVehicleLinkStates.Ambiguous: Ambiguous++; break;
                case CitationVehicleLinkStates.NotIndexable: NotIndexable++; break;
                case CitationVehicleLinkStates.Failed: Failed++; break;
                case CitationVehicleLinkStates.Off: Off++; break;
            }
        }

        public CitationVehicleIndexPass ToPass() =>
            new(Linked, VehiclesMade, Ambiguous, NotIndexable, Failed, Off, VehiclesRetired, Skipped, Failures);
    }
}
