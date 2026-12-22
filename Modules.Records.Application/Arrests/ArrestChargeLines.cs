using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Charges;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Arrests;

/// <summary>One charge of an arrest as a save sends it (post-MVP item 5, D1 of <c>Documents/specs/arrest-to-court.md</c>).</summary>
/// <param name="ChargeId">The catalog charge.</param>
/// <param name="LineId">The line it already is on the arrest; null for a new one.</param>
/// <param name="Counts">How many counts, 1 to 99.</param>
/// <param name="OffenseDate">When the offense happened, not after the arrest's date; null when it is not known.</param>
/// <param name="FamilyViolence">Whether the offense involves family violence; null when it was not answered.</param>
public sealed record ArrestChargeInput(
    Guid ChargeId, Guid? LineId = null, int Counts = 1, DateOnly? OffenseDate = null, bool? FamilyViolence = null);

/// <summary>What one list of an arrest's charges must be, whichever command sends it.</summary>
internal static class ArrestChargeInputRules
{
    /// <summary>The most lines one arrest takes: far past any real arrest, so one request cannot write without end.</summary>
    public const int MaxLines = 100;

    public static void ArrestCharges<T>(this AbstractValidator<T> validator, Func<T, IReadOnlyList<ArrestChargeInput>?> charges, Func<T, DateTime> arrestedAt)
    {
        validator.RuleFor(x => x).Custom((command, context) =>
        {
            if (charges(command) is not { } lines)
                return;
            if (lines.Count > MaxLines)
            {
                context.AddFailure("Charges", $"An arrest takes at most {MaxLines} charges.");
                return;
            }

            var arrested = DateOnly.FromDateTime(arrestedAt(command));
            var seen = new HashSet<(Guid, DateOnly?, bool?)>();
            var named = new HashSet<Guid>();
            for (var i = 0; i < lines.Count; i++)
            {
                if (lines[i] is not { } line || line.ChargeId == Guid.Empty)
                {
                    context.AddFailure($"Charges[{i}].ChargeId", "Choose a charge.");
                    continue;
                }
                if (line.LineId is { } id && !named.Add(id))
                    context.AddFailure($"Charges[{i}].LineId", "The same line of the arrest is sent twice.");
                if (line.Counts is < 1 or > ArrestChargeLink.MaxCounts)
                    context.AddFailure($"Charges[{i}].Counts", $"Each charge has from 1 to {ArrestChargeLink.MaxCounts} counts.");
                if (line.OffenseDate > arrested)
                    context.AddFailure($"Charges[{i}].OffenseDate", "The offense date cannot be after the date of the arrest.");
                if (!seen.Add((line.ChargeId, line.OffenseDate, line.FamilyViolence)))
                    context.AddFailure($"Charges[{i}].ChargeId",
                        "This charge is already on the arrest with the same offense date. Give it more counts, or a different offense date.");
            }
        });
    }
}

/// <summary>
/// Writes an arrest's charges, from the whole ordered list (<see cref="SetAsync"/>) or from the charges to add and remove
/// (<see cref="AddAndRemoveAsync"/>, as before charges had lines). Both give every line its place when anything changes, and
/// neither touches a list that is already as sent. The caller holds the arrest's lock and saves.
/// </summary>
internal sealed class ArrestChargeLines
{
    public const string UnknownLineCode = "arrest.charge.line";
    public const string OffenseAfterArrestCode = "arrest.charge.offense-after-arrest";

    private readonly IApplicationDbContext _db;
    private readonly Arrest _arrest;
    private readonly Guid _agencyId;
    private readonly Guid _userId;
    private readonly DateOnly? _earliestOffense;
    private IReadOnlyList<ArrestChargeLink> _stored;

    private ArrestChargeLines(IApplicationDbContext db, Arrest arrest, Guid agencyId, Guid userId, IReadOnlyList<ArrestChargeLink> stored)
    {
        _db = db;
        _arrest = arrest;
        _agencyId = agencyId;
        _userId = userId;
        _stored = stored;
        _earliestOffense = stored.Min(l => l.OffenseDate);
    }

    /// <summary>
    /// What a save did to the charges: whether anything changed, the catalog charges now on the arrest that were not, or no longer,
    /// and whether its earliest offense date, which the juvenile rule reads, is another.
    /// </summary>
    public sealed record Change(bool Any, IReadOnlyCollection<Guid> Added, IReadOnlyCollection<Guid> Removed, bool EarliestOffenseMoved)
    {
        public static readonly Change None = new(false, [], [], false);
    }

    /// <summary>The arrest's lines in the order it shows them: by their place, then those with none by the charge's name.</summary>
    /// <param name="agencyId">The agency whose catalog new charges come from: the one the user works in (D32).</param>
    public static async Task<ArrestChargeLines> LoadAsync(
        IApplicationDbContext db, Arrest arrest, Guid agencyId, Guid userId, CancellationToken cancellationToken)
    {
        var rows = await (
            from link in db.ArrestChargeLinks
            join charge in db.Charges on link.ChargeId equals charge.Id into charges
            from charge in charges.DefaultIfEmpty()
            where link.ArrestId == arrest.Id
            select new { Link = link, Name = charge == null ? null : charge.OffenseName, Code = charge == null ? null : charge.UcrCode })
            .ToListAsync(cancellationToken);
        return new ArrestChargeLines(db, arrest, agencyId, userId,
            [.. rows.OrderBy(r => r.Link.Sequence ?? int.MaxValue).ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ThenBy(r => r.Code, StringComparer.Ordinal)
                .Select(r => r.Link)]);
    }

    /// <summary>The checks of an arrest that is being created, before its number is taken.</summary>
    public static Task EnsureLinkableToNewArrestAsync(
        IApplicationDbContext db, Guid jurisdictionId, Guid agencyId, IReadOnlyCollection<ArrestChargeInput> lines, DateOnly arrested,
        CancellationToken cancellationToken) =>
        EnsureLinkableAsync(db, jurisdictionId, agencyId, arrested, lines, [], cancellationToken);

    /// <summary>Adds a new arrest's charges, checked by <see cref="EnsureLinkableToNewArrestAsync"/>, in the order sent.</summary>
    public static void AddToNew(IApplicationDbContext db, Arrest arrest, IReadOnlyList<ArrestChargeInput> lines, Guid userId) =>
        db.ArrestChargeLinks.AddRange(lines.Select((line, i) => new ArrestChargeLink(
            arrest.JurisdictionId, arrest.Id, line.ChargeId, userId, i + 1, line.Counts, line.OffenseDate, line.FamilyViolence)));

    /// <summary>
    /// Makes the arrest's charges the lines sent, in that order: a line that names one of the arrest's changes it, a line
    /// that names none is new (or is the arrest's line that already says the same: charge, offense date and family violence), and a line of the
    /// arrest that is not in the list goes.
    /// </summary>
    public async Task<Change> SetAsync(IReadOnlyList<ArrestChargeInput> lines, CancellationToken cancellationToken)
    {
        var free = _stored.Where(l => lines.All(i => i.LineId != l.Id)).ToList();
        var wanted = new List<ArrestChargeLink?>();
        foreach (var input in lines)
        {
            var line = input.LineId is { } id
                ? _stored.FirstOrDefault(l => l.Id == id && l.ChargeId == input.ChargeId)
                    ?? throw new DomainException(UnknownLineCode, "One of the charges sent is no longer on this arrest. Read the arrest again, then make your change.")
                // Never a line that says anything else: its tracking numbers would pass to another offense.
                : free.FirstOrDefault(l => l.ChargeId == input.ChargeId && l.OffenseDate == input.OffenseDate && l.FamilyViolence == input.FamilyViolence);
            if (line is not null)
                free.Remove(line);
            wanted.Add(line);
        }

        // Each new line's charge is one the page's picker offers. Its statute, and that of a line whose offense date changes, was in
        // force on that date, or on the arrest's when the line has none or has lost it (D2).
        var fresh = lines.Where((_, i) => wanted[i] is null).ToList();
        var redated = lines.Where((input, i) => wanted[i] is { } line && line.OffenseDate != input.OffenseDate).ToList();
        await EnsureLinkableAsync(_db, _arrest.JurisdictionId, _agencyId, DateOnly.FromDateTime(_arrest.ArrestedAt), fresh, redated, cancellationToken);

        var changed = false;
        for (var i = 0; i < lines.Count; i++)
        {
            var input = lines[i];
            if (wanted[i] is { } line)
                changed |= line.Change(input.Counts, input.OffenseDate, input.FamilyViolence, _userId);
            else
                wanted[i] = new ArrestChargeLink(_arrest.JurisdictionId, _arrest.Id, input.ChargeId, _userId,
                    counts: input.Counts, offenseDate: input.OffenseDate, familyViolence: input.FamilyViolence);
        }

        return Write(wanted.OfType<ArrestChargeLink>().ToList(), changed);
    }

    /// <summary>
    /// Links the charges to add after the arrest's others, one count each, and takes every line of those to remove off it. A
    /// charge the arrest has already is left as it is, even one since retired.
    /// </summary>
    public async Task<Change> AddAndRemoveAsync(
        IReadOnlyCollection<Guid> chargeIdsToAdd, IReadOnlyCollection<Guid> chargeIdsToRemove, CancellationToken cancellationToken)
    {
        if (chargeIdsToAdd.Count == 0 && chargeIdsToRemove.Count == 0)
            return Change.None;

        var kept = _stored.Where(l => !chargeIdsToRemove.Contains(l.ChargeId)).ToList();
        var fresh = chargeIdsToAdd.Distinct().Where(id => _stored.All(l => l.ChargeId != id)).Select(id => new ArrestChargeInput(id)).ToList();
        await EnsureLinkableAsync(_db, _arrest.JurisdictionId, _agencyId, DateOnly.FromDateTime(_arrest.ArrestedAt), fresh, [], cancellationToken);
        return Write([.. kept, .. fresh.Select(i => new ArrestChargeLink(_arrest.JurisdictionId, _arrest.Id, i.ChargeId, _userId))], changed: false);
    }

    /// <summary>A save that moves the arrest's date and sends no charges: none may be left with a later offense date.</summary>
    public void EnsureOffensesNotAfterArrest()
    {
        var arrested = DateOnly.FromDateTime(_arrest.ArrestedAt);
        if (_stored.Any(l => l.OffenseDate > arrested))
            throw new DomainException(OffenseAfterArrestCode, "A charge on this arrest has an offense date after that arrest date. Change the offense date in the same save.");
    }

    private static async Task EnsureLinkableAsync(
        IApplicationDbContext db, Guid jurisdictionId, Guid agencyId, DateOnly arrested,
        IReadOnlyCollection<ArrestChargeInput> fresh, IReadOnlyCollection<ArrestChargeInput> redated, CancellationToken cancellationToken)
    {
        if (fresh.Count == 0 && redated.Count == 0)
            return;

        // The agency's own catalog only (roadmap 1.3, D32): another agency's charge counts as not found.
        var ids = fresh.Concat(redated).Select(i => i.ChargeId).ToHashSet();
        var charges = await db.Charges.AsNoTracking()
            .Where(c => ids.Contains(c.Id) && c.JurisdictionId == jurisdictionId)
            .ToDictionaryAsync(c => c.Id, cancellationToken);
        var added = fresh.Select(i => charges.GetValueOrDefault(i.ChargeId)).ToList();
        if (added.Any(c => c is null || c.AgencyId != agencyId))
            throw new InvalidOperationException("One or more charges were not found.");
        if (added.Any(c => !c!.IsActive))
            throw new InvalidOperationException("Only active charges can be linked.");
        await ChargeAvailability.EnsureOfferedAsync(db, agencyId, added.OfType<Charge>().Distinct().ToList(), cancellationToken);

        foreach (var group in fresh.Concat(redated).GroupBy(i => i.OffenseDate))
        {
            await ChargeAvailability.EnsureInEffectAsync(db, agencyId,
                group.Select(i => charges.GetValueOrDefault(i.ChargeId)).OfType<Charge>().Distinct().ToList(),
                group.Key ?? arrested, group.Key is null ? "arrest" : "offense", cancellationToken);
        }
    }

    private Change Write(IReadOnlyList<ArrestChargeLink> lines, bool changed)
    {
        if (!changed && lines.SequenceEqual(_stored))
            return Change.None;

        foreach (var gone in _stored.Except(lines).ToList())
        {
            gone.Unlink(_userId);
            _db.ArrestChargeLinks.Remove(gone);
        }
        for (var i = 0; i < lines.Count; i++)
            lines[i].PlaceAt(i + 1);
        _db.ArrestChargeLinks.AddRange(lines.Except(_stored));

        var before = _stored.Select(l => l.ChargeId).ToHashSet();
        var now = lines.Select(l => l.ChargeId).ToHashSet();
        _stored = lines;
        return new Change(true, now.Except(before).ToList(), before.Except(now).ToList(), lines.Min(l => l.OffenseDate) != _earliestOffense);
    }
}
