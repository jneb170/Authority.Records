namespace Modules.Records.Domain.Common;

/// <summary>
/// The <see cref="PicklistTypes.NameAddressType"/> default values the code names. An agency may relabel them; the value stays.
/// </summary>
public static class NameAddressTypes
{
    /// <summary>
    /// Where an organization operates (roadmap 1.13, D7): with its primary and secondary location, its premises while the
    /// row has not ended. Matching, the location's organizations and the required fields read it, so an agency may relabel
    /// it but never switch it off (A8, <see cref="Entities.PicklistItem.IsAlwaysOn"/>).
    /// </summary>
    public const string Premises = "Premises";
}
