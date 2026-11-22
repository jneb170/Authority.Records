namespace Modules.Records.Domain.Common;

/// <summary>
/// How the Texas UCR Offense Code Table maps a DPS offense code to NIBRS. Stored by name, so do not
/// rename members.
/// </summary>
public enum NibrsMappingKind
{
    /// <summary>One or more NIBRS codes. With several, the incident facts decide which one applies.</summary>
    Reportable,

    /// <summary>"999": not reportable under UCR guidelines.</summary>
    NotReportable,

    /// <summary>"LAD": Class C offense; the agency decides whether and how to report it.</summary>
    LocalAgencyDecision,

    /// <summary>The table gives NIBRS codes together with 999 or LAD, or a rule such as the victim's age.</summary>
    Conditional,
}
