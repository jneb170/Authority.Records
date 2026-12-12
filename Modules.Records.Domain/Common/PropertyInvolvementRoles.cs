using Modules.Records.Domain.Common.Nibrs;

namespace Modules.Records.Domain.Common;

/// <summary>
/// How a property involvement's role maps to NIBRS (roadmap 1.10, D2 and D3). The role picklist
/// (<see cref="PicklistTypes.PropertyInvolvementRole"/>) is the agency's, but an item whose value
/// is one of the six official DE 14 codes from 2 to 7 is that type of loss; any other value is a
/// local role that NIBRS does not see. None (1) and Unknown (8) describe a segment with no item
/// and are never item roles.
/// </summary>
public static class PropertyInvolvementRoles
{
    /// <summary>The DE 14 codes an item role may carry, with the label the defaults give them.</summary>
    public static readonly IReadOnlySet<string> OfficialLossTypes = new HashSet<string>(
        [NibrsCodes.LossBurned, NibrsCodes.LossCounterfeited, NibrsCodes.LossDamaged,
         NibrsCodes.LossRecovered, NibrsCodes.LossSeized, NibrsCodes.LossStolen],
        StringComparer.Ordinal);

    /// <summary>DE 14 codes that describe property not involved at all, refused as item roles.</summary>
    public static readonly IReadOnlySet<string> NotItemRoles = new HashSet<string>(
        [NibrsCodes.LossNone, NibrsCodes.LossUnknown], StringComparer.Ordinal);

    /// <summary>The NIBRS DE 14 code a role value stands for, or null for a local role.</summary>
    public static string? LossTypeOf(string? roleValue) =>
        roleValue is not null && OfficialLossTypes.Contains(roleValue) ? roleValue : null;

    public static bool IsRecovered(string? roleValue) => roleValue == NibrsCodes.LossRecovered;

    public static bool IsStolen(string? roleValue) => roleValue == NibrsCodes.LossStolen;

    /// <summary>The value of the default local role "Lost" (not a NIBRS loss type).</summary>
    public const string Lost = "LOST";

    /// <summary>
    /// A stolen or lost entry describes an item the agency does not have, so it is never taken into evidence (roadmap 1.11, D2):
    /// the item is taken in through the entry that recovered, seized or found it.
    /// </summary>
    public static bool DescribesItemNotHeld(string? roleValue) => IsStolen(roleValue) || roleValue == Lost;
}
