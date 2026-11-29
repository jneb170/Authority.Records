using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// The Texas DPS NIBRS addendum on an incident (roadmap 1.2, specification section 3): the family
/// violence indicator's override (Segment 8) and the sexual assault lines (Segment 9). Edited under
/// the NIBRS segments' lock and lifecycle rules. Whether the agency may use them is the application
/// layer's gate (its state profile); data already stored is kept if the state changes.
/// </summary>
public sealed partial class Incident
{
    private readonly List<IncidentTexasSexOffense> _texasSexOffenses = new();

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
