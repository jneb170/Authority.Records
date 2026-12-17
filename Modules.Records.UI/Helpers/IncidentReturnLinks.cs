namespace Modules.Records.UI.Helpers;

/// <summary>
/// Where an arrest or citation page opened under an incident (<c>/incidents/{n}/arrests/{m}</c>) sends the user back to
/// after a delete. Only a reader of incidents goes back to the incident: to anyone else it reads as not found (roadmap
/// 1.3), so they go to the list instead. The incident is the React screen, found by its number (classic retirement B4).
/// </summary>
public static class IncidentReturnLinks
{
    /// <summary>The incident's screen when the user came from it and can read it, otherwise <paramref name="otherwise"/>.</summary>
    public static string Or(long? incidentRecordNumber, bool canReadIncidents, string otherwise) =>
        incidentRecordNumber is { } number && canReadIncidents ? $"/app/incidents/by-number/{number}" : otherwise;
}
