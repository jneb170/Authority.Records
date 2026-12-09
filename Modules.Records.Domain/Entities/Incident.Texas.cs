using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// The Texas DPS NIBRS addendum on an incident (roadmap 1.2, specification section 3): the family
/// violence indicator's override and the drug seizure data (Segment 8; the drug seizure is roadmap 1.10N's
/// D17) and the sexual assault lines (Segment 9). Edited under
/// the NIBRS segments' lock and lifecycle rules. Whether the agency may use them is the application
/// layer's gate (its state profile); data already stored is kept if the state changes.
/// </summary>
public sealed partial class Incident
{
    private readonly List<IncidentTexasSexOffense> _texasSexOffenses = new();
    private readonly List<IncidentTexasPrecursor> _texasPrecursors = new();

    /// <summary>
    /// Family violence (DPS data element T2) as the officer set it, overriding the indicator derived
    /// from the relationships (<see cref="TexasFamilyViolence"/>); null to use the derived value.
    /// </summary>
    public bool? TexasFamilyViolenceOverride { get; private set; }

    public IReadOnlyList<IncidentTexasSexOffense> TexasSexOffenses =>
        _texasSexOffenses.OrderBy(l => l.VictimSequenceNumber).ThenBy(l => l.OffenderSequenceNumber).ToList();

    public void SetTexasFamilyViolence(bool? familyViolence, IModificationContext context)
    {
        EnsureCanEditNibrs(context);
        if (TexasFamilyViolenceOverride == familyViolence)
            return;

        TexasFamilyViolenceOverride = familyViolence;
        // The audit trail names the change, not the answer (specification 1.2, "Audit"): whether an
        // incident is family violence is read on the incident, under its own access checks.
        var label = familyViolence is null ? "override cleared" : "override set";
        RaiseNibrsChanged(IncidentNibrsSegments.TexasFamilyViolence, Id, IncidentNibrsChanges.Updated, $"Family violence (T2) {label}", context);
    }

    /// <summary>Segment 8's T4, the type of marijuana field or garden seized (1.10N, D17); null when none was.</summary>
    public int? TexasMarijuanaFieldType { get; private set; }

    /// <summary>Segment 8's T5, how many fields or gardens were seized.</summary>
    public int? TexasMarijuanaFieldCount { get; private set; }

    /// <summary>Segment 8's T6 for each T7 drug type (spaces 259 to 264): clandestine labs seized, null when none.</summary>
    public int? TexasMethamphetamineLabs { get; private set; }
    public int? TexasAmphetamineLabs { get; private set; }
    public int? TexasP2pLabs { get; private set; }
    public int? TexasPcpLabs { get; private set; }
    public int? TexasCrackCocaineLabs { get; private set; }
    public int? TexasOtherLabs { get; private set; }

    /// <summary>Segment 8's precursor chemicals (T8 and T9), in the order they are reported.</summary>
    public IReadOnlyList<IncidentTexasPrecursor> TexasPrecursors => _texasPrecursors.OrderBy(p => p.LineNumber).ToList();

    /// <summary>The Texas drug seizure data as stored (1.10N, D17), or null when none is entered.</summary>
    public TexasDrugSeizure? TexasDrugSeizure
    {
        get
        {
            var seizure = new TexasDrugSeizure
            {
                MarijuanaFieldType = TexasMarijuanaFieldType,
                MarijuanaFieldCount = TexasMarijuanaFieldCount,
                MethamphetamineLabs = TexasMethamphetamineLabs,
                AmphetamineLabs = TexasAmphetamineLabs,
                P2pLabs = TexasP2pLabs,
                PcpLabs = TexasPcpLabs,
                CrackCocaineLabs = TexasCrackCocaineLabs,
                OtherLabs = TexasOtherLabs,
                Precursors = TexasPrecursors.Select(p => p.Chemical).ToList(),
            };
            return seizure.IsEmpty ? null : seizure;
        }
    }

    /// <summary>
    /// Replaces the incident's Texas drug seizure data (roadmap 1.10N, D17 and D16), or clears it with null or nothing
    /// entered, refusing what Segment 8 cannot hold (<see cref="Entities.TexasDrugSeizure.Normalized"/>). What the report
    /// says, so edited as a segment is (the lock, the lifecycle rules and the review freeze); whether the agency may use it
    /// is the application layer's gate (its state profile). Precursor rows are kept by measurement, so a row's measurement
    /// never changes.
    /// </summary>
    public void SetTexasDrugSeizure(TexasDrugSeizure? seizure, IModificationContext context)
    {
        EnsureCanEditNibrs(context);
        var normalized = seizure?.Normalized();
        var before = TexasDrugSeizure;
        if (normalized is null ? before is null : normalized.SameAs(before))
            return;

        TexasMarijuanaFieldType = normalized?.MarijuanaFieldType;
        TexasMarijuanaFieldCount = normalized?.MarijuanaFieldCount;
        TexasMethamphetamineLabs = normalized?.MethamphetamineLabs;
        TexasAmphetamineLabs = normalized?.AmphetamineLabs;
        TexasP2pLabs = normalized?.P2pLabs;
        TexasPcpLabs = normalized?.PcpLabs;
        TexasCrackCocaineLabs = normalized?.CrackCocaineLabs;
        TexasOtherLabs = normalized?.OtherLabs;

        var precursors = normalized?.Precursors ?? [];
        _texasPrecursors.RemoveAll(p => precursors.All(c => c.Measurement != p.Measurement));
        for (var i = 0; i < precursors.Count; i++)
        {
            var chemical = precursors[i];
            var row = _texasPrecursors.FirstOrDefault(p => p.Measurement == chemical.Measurement);
            if (row is null)
            {
                row = new IncidentTexasPrecursor(Id, chemical.Measurement);
                _texasPrecursors.Add(row);
            }

            row.Apply(i + 1, chemical.Quantity);
        }

        // The audit trail names the change, not what was seized (events hold no quantity or drug type).
        var change = before is null ? IncidentNibrsChanges.Added : normalized is null ? IncidentNibrsChanges.Removed : IncidentNibrsChanges.Updated;
        RaiseNibrsChanged(IncidentNibrsSegments.TexasDrugSeizure, Id, change, "Texas drug seizure (Segment 8)", context);
    }

    public IncidentTexasSexOffense AddTexasSexOffense(TexasSexOffenseLine line, IModificationContext context)
    {
        EnsureCanEditNibrs(context);
        var normalized = IncidentTexasSexOffense.Normalize(line);
        EnsureTexasLineUnique(normalized, exceptId: null);

        var entry = new IncidentTexasSexOffense(Id, context.UserId, Clock.UtcNow);
        entry.Apply(normalized);
        _texasSexOffenses.Add(entry);

        RaiseNibrsChanged(IncidentNibrsSegments.TexasSexualAssault, entry.Id, IncidentNibrsChanges.Added, entry.Label, context);
        return entry;
    }

    public void UpdateTexasSexOffense(Guid lineId, TexasSexOffenseLine line, IModificationContext context)
    {
        EnsureCanEditNibrs(context);
        var entry = FindTexasSexOffense(lineId);
        var normalized = IncidentTexasSexOffense.Normalize(line);
        EnsureTexasLineUnique(normalized, exceptId: lineId);

        entry.Apply(normalized);
        RaiseNibrsChanged(IncidentNibrsSegments.TexasSexualAssault, entry.Id, IncidentNibrsChanges.Updated, entry.Label, context);
    }

    public void RemoveTexasSexOffense(Guid lineId, IModificationContext context)
    {
        EnsureCanEditNibrs(context);
        var entry = FindTexasSexOffense(lineId);
        _texasSexOffenses.Remove(entry);
        RaiseNibrsChanged(IncidentNibrsSegments.TexasSexualAssault, entry.Id, IncidentNibrsChanges.Removed, entry.Label, context);
    }

    /// <summary>One line per victim and offender combination (T-930).</summary>
    private void EnsureTexasLineUnique(TexasSexOffenseLine line, Guid? exceptId)
    {
        if (_texasSexOffenses.Any(l => l.Id != exceptId && l.VictimSequenceNumber == line.VictimSequenceNumber
                                       && l.OffenderSequenceNumber == line.OffenderSequenceNumber))
        {
            throw new DomainException("nibrs.texas.duplicate-line",
                $"Victim {line.VictimSequenceNumber:000} and offender {line.OffenderSequenceNumber:00} already have a Texas sexual assault line (T-930). Change that line instead.");
        }
    }

    /// <summary>The refusal of a line id that is not on this incident (a 404 over HTTP).</summary>
    public const string TexasSexOffenseNotFoundCode = "nibrs.texas.line-not-found";

    private IncidentTexasSexOffense FindTexasSexOffense(Guid lineId) =>
        _texasSexOffenses.FirstOrDefault(l => l.Id == lineId)
        ?? throw new DomainException(TexasSexOffenseNotFoundCode, "That Texas sexual assault line is not on this incident.");
}
