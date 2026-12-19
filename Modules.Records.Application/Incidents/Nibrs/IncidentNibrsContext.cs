using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations;
using Modules.Records.Application.Nibrs.Arrestees;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Incidents.Nibrs;

/// <summary>Builds the <see cref="NibrsCheckContext"/> the NIBRS check runs an incident against.</summary>
public static class IncidentNibrsContext
{
    public static async Task<NibrsCheckContext> BuildAsync(IApplicationDbContext db, Incident incident, CancellationToken cancellationToken) =>
        (await BuildWithArrestsAsync(db, incident, cancellationToken)).Context;

    /// <summary>The context, and the linked arrests and citations it took the arrestees from (roadmap 1.2).</summary>
    public static async Task<(NibrsCheckContext Context, NibrsArrestSet Arrests, AgencyNibrsSettings Settings)> BuildWithArrestsAsync(
        IApplicationDbContext db, Incident incident, CancellationToken cancellationToken)
    {
        var settings = await AgencyNibrsSettings.GetAsync(db, incident.AgencyId, cancellationToken);
        return await BuildWithArrestsAsync(db, incident, settings, cancellationToken);
    }

    /// <summary>
    /// As <see cref="BuildWithArrestsAsync(IApplicationDbContext, Incident, CancellationToken)"/>, against settings the caller
    /// read once for many incidents of the agency (roadmap 1.15: a month's preparation builds every report against the same
    /// values).
    /// </summary>
    public static async Task<(NibrsCheckContext Context, NibrsArrestSet Arrests, AgencyNibrsSettings Settings)> BuildWithArrestsAsync(
        IApplicationDbContext db, Incident incident, AgencyNibrsSettings settings, CancellationToken cancellationToken)
    {
        if (settings.AgencyId != incident.AgencyId)
            throw new ArgumentException("The settings are another agency's.", nameof(settings));

        // DE 3: when the occurrence date is unknown, the date the report was taken is reported with
        // Report Date Indicator R: its Reported on date (post-MVP item 2), or for a report from before that field the
        // date the record was created (specification, section 1).
        var local = await IncidentNibrsSupport.IncidentLocalTimeAsync(db, incident, cancellationToken);
        var occurred = local?.Date ?? IncidentNibrsSupport.ReportDate(incident, settings.TimeZone);

        var arrests = await NibrsArresteeLoader.ForIncidentAsync(db, incident, settings, cancellationToken);
        var waiting = arrests.WaitingOn(incident.Id).Select(a => a.Apprehension.Label).ToList();

        // Roadmap 1.10N PR 3 (D11, D12): the incident's property, read inside its agency whoever asks.
        var (property, localProperty, linkedRecordProperty) = await IncidentNibrsProperty.LoadAsync(db, incident, cancellationToken);

        var context = new NibrsCheckContext(
            settings.State,
            settings.Ori,
            settings.ReportsCargoTheft,
            DateOnly.FromDateTime(occurred),
            settings.Today(DateTime.UtcNow),
            arrests.ArresteesOn(incident.Id),
            waiting)
        {
            // DE 3's hour, blank when unknown: a date entered without a time is stored as local 00:00, so exactly
            // midnight is reported as unknown (specification section 1; Open questions, 1).
            IncidentHour = local is { } at && at.TimeOfDay != TimeSpan.Zero ? at.Hour : null,
            IsReportDate = local is null,
            DrugPriority = settings.DrugPriority,
            Property = property,
            LocalProperty = localProperty,
            LinkedRecordPropertyCount = linkedRecordProperty,
        };
        return (context, arrests, settings);
    }
}
