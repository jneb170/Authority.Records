namespace Modules.Records.UI.Helpers;

/// <summary>
/// Where an arrest or citation page opened under an incident (<c>/incidents/{n}/arrests/create</c>,
/// <c>/incidents/{n}/arrests/{m}</c>) sends the user back to. Only a reader of incidents goes back to the incident: to
/// anyone else it reads as not found (roadmap 1.3), so they go to the record or the list instead.
/// </summary>
public static class IncidentReturnLinks
{
    /// <summary>The incident's page when the user came from it and can read it, otherwise <paramref name="otherwise"/>.</summary>
    public static string Or(long? incidentRecordNumber, bool canReadIncidents, string otherwise) =>
        incidentRecordNumber is { } number && canReadIncidents ? $"/incidents/{number}" : otherwise;

    /// <summary>True when the page should treat itself as opened from an incident the user can read.</summary>
    public static bool FromReadableIncident(long? incidentRecordNumber, bool canReadIncidents) =>
        incidentRecordNumber.HasValue && canReadIncidents;
}
