namespace Modules.Records.Domain.Common;

/// <summary>
/// The report types an index entry can be involved in. An involvement links a master index
/// entry (a name, a location and, in later phases, a vehicle, property item or organization)
/// to one of these reports with a role, a date and a sequence number. Every one of them is
/// agency-owned, so the involvement inherits the report's agency (issue #118).
/// </summary>
public static class InvolvementOwnerTypes
{
    public const string Incident = "Incident";
    public const string Arrest = "Arrest";
    public const string Citation = "Citation";

    public static bool IsSupported(string? ownerType) =>
        ownerType is Incident or Arrest or Citation;
}
