using Modules.Records.Domain.Common.Nibrs;

namespace Modules.Records.Domain.Tests.Nibrs;

/// <summary>Builds arrests and citations as NIBRS reads them, and classifies them, for the arrestee tests.</summary>
internal static class NibrsTestArrest
{
    public static readonly DateOnly ArrestDate = new(2026, 6, 16);
    public static readonly DateTime ArrestedAtUtc = new(2026, 6, 16, 15, 0, 0, DateTimeKind.Utc);

    /// <summary>Complete arrestee fields: on view, aggravated assault, unarmed, 30, male, white.</summary>
    public static NibrsArresteeDetails Details(
        string? type = "O",
        string? offense = "13A",
        string[]? armed = null,
        string? age = "30",
        string? sex = "M",
        string? race = "W",
        string? disposition = null) => new()
    {
        TypeOfArrest = type,
        ArrestOffenseCode = offense,
        ArmedWith = (armed ?? ["01"]).Select(NibrsWeapon.Parse).ToList(),
        Age = age,
        Sex = sex,
        Race = race,
        JuvenileDisposition = disposition,
    };

    public static NibrsArrestRecord Arrest(
        NibrsArresteeDetails? details = null,
        Guid? person = null,
        string number = "AR-2026-000001",
        DateOnly? date = null,
        DateTime? atUtc = null,
        bool reportable = true,
        IReadOnlyList<Guid>? incidents = null,
        Guid? primaryIncident = null,
        IReadOnlyList<string>? charges = null,
        long recordNumber = 10000) =>
        new(NibrsArrestSourceKind.Arrest, Guid.NewGuid(), recordNumber, number, person ?? Guid.NewGuid(), atUtc ?? ArrestedAtUtc, date ?? ArrestDate,
            reportable, details ?? Details(), charges ?? [], incidents ?? [], primaryIncident);

    public static NibrsArrestRecord Citation(
        NibrsArresteeDetails? details = null,
        Guid? person = null,
        string number = "CT-2026-000001",
        DateOnly? date = null,
        DateTime? atUtc = null,
        bool reportable = true,
        IReadOnlyList<Guid>? incidents = null,
        IReadOnlyList<string>? charges = null,
        long recordNumber = 10000) =>
        new(NibrsArrestSourceKind.Citation, Guid.NewGuid(), recordNumber, number, person ?? Guid.NewGuid(), atUtc ?? ArrestedAtUtc, date ?? ArrestDate,
            reportable, details ?? Details(type: null), charges ?? [], incidents ?? [], null);

    public static NibrsLinkedIncident Incident(Guid id, bool groupA = true, DateOnly? date = null, long recordNumber = 1, string number = "26-000100") =>
        new(id, recordNumber, number, groupA, date ?? new DateOnly(2026, 6, 15));

    /// <summary>Groups and classifies <paramref name="records"/> against <paramref name="incidents"/>.</summary>
    public static IReadOnlyList<(NibrsApprehension Apprehension, NibrsArrestReport Report)> Classify(
        IEnumerable<NibrsArrestRecord> records, params NibrsLinkedIncident[] incidents)
    {
        var byId = incidents.ToDictionary(i => i.Id);
        return NibrsApprehensions.Group(records).Select(a => (a, NibrsApprehensions.Classify(a, byId))).ToList();
    }

    /// <summary>The Arrestee Segments <paramref name="records"/> give <paramref name="incidentId"/>, a Group A incident.</summary>
    public static IReadOnlyList<NibrsArrestee> ArresteesOn(Guid incidentId, params NibrsArrestRecord[] records) =>
        NibrsApprehensions.ArresteesOn(incidentId, Classify(records, Incident(incidentId)));
}
