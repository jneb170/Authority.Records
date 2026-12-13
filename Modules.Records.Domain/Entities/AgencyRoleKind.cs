namespace Modules.Records.Domain.Entities;

/// <summary>
/// Whether an agency's role is one of the code's defaults or one the agency made (roadmap 1.3R, R1 and R2). Set when the row
/// is created and never changed: a row stored before 1.3R is a default role's.
/// </summary>
public enum AgencyRoleKind
{
    /// <summary>One of the code's default roles, keyed by its name (<c>Officer</c>, <c>Supervisor</c>…).</summary>
    Default = 0,

    /// <summary>A role the agency made, keyed <c>custom-</c> and twelve letters and digits; it never follows a default (R2).</summary>
    Custom = 1,
}
