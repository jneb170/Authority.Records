using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Nibrs;

namespace Modules.Records.Domain.Common;

/// <summary>
/// The exceptional clearance a case closure asks for (<see cref="CaseDispositions.ClearedExceptionally"/>):
/// the NIBRS DE 4 reason, A to E, and the DE 5 date, agency-local. Applied to the incident when the
/// case closes (<see cref="Entities.Incident.ClearExceptionally"/>), which checks the date and the
/// four conditions.
/// </summary>
public sealed record CaseExceptionalClearance(string Code, DateOnly Date)
{
    /// <summary>The clearance with its code in capitals; refused when the code is not A to E.</summary>
    public static CaseExceptionalClearance Create(string code, DateOnly date)
    {
        var normalized = code?.Trim().ToUpperInvariant();
        if (normalized is null || !NibrsCodes.ClearedExceptionally.Contains(normalized))
            throw new DomainException("case.close.clearance-code", "Choose how the incident was cleared exceptionally: A to E.");
        return new CaseExceptionalClearance(normalized, date);
    }
}
