using System.Globalization;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Locations;
using Modules.Records.Application.Locations.Queries.GetLocationById;
using Modules.Records.Application.Printing.Commands;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

using Modules.Records.Application.Configurations.Settings;

namespace Modules.Records.Application.Printing.Reports;

/// <summary>
/// What every record print shares (1.7): the sections asked for and those the viewer may see, the agency's header,
/// logo and marking, times in the agency's zone with their abbreviation, and the output log. A print command reads
/// the record and its sections through MediatR (so each section query's own permission and visibility apply), then
/// calls <see cref="LogAsync"/> and <see cref="Header"/>; nothing is handed out unrecorded.
/// </summary>
internal sealed class ReportPrinter(
    IApplicationDbContext db,
    ITenantProvider tenant,
    ICurrentUserContext currentUser,
    IAgencyTimeZoneProvider timeZones,
    ICaseAssigneeDirectory directory,
    IUserLookupService users,
    IMugshotStorageService storage)
{
    private PrintSettings? _settings;
    private string _dateTimePattern = "MM/dd/yyyy HH:mm";

    public TimeZoneInfo Zone { get; private set; } = TimeZoneInfo.Utc;
    public int AdultCriminalAge { get; private set; } = StateProfile.CommonAdultCriminalAge;
    public StateProfile State { get; private set; } = StateProfile.Unknown;
    public PrintSettings Settings => _settings ?? throw new InvalidOperationException("Call LoadAsync first.");

    /// <summary>Reads the agency's settings, once: a print of several records reads them for the first.</summary>
    public async Task LoadAsync(CancellationToken cancellationToken)
    {
        if (_settings is not null)
            return;
        var agencyId = tenant.GetAgencyId();
        _settings = await PrintSettings.ReadAsync(db, directory, agencyId, cancellationToken);
        Zone = timeZones.GetTimeZone(agencyId);
        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        AdultCriminalAge = settings.EffectiveInt(ConfigurationKeys.AdultCriminalAge);
        State = settings.State;
        _dateTimePattern = TimeDisplayFormats.DateTimePattern(settings.Effective(ConfigurationKeys.TimeDisplayFormat));
    }

    /// <summary>
    /// The victims with a pseudonym in force on <paramref name="incidentIds"/> (roadmap 1.19 PR 6, D26), read to decide
    /// whatever the printer can read.
    /// </summary>
    /// <param name="asking"><inheritdoc cref="PrintPseudonyms.LoadAsync" path="/param[@name='asking']"/></param>
    public async Task<PseudonymSubstitution> PseudonymsAsync(
        IEnumerable<Guid?> incidentIds, CancellationToken cancellationToken, IEnumerable<Guid?>? asking = null)
    {
        var ids = incidentIds.ToList();
        return (await PrintPseudonyms.LoadAsync(db, ids, cancellationToken, asking)).For(ids);
    }

    /// <summary>
    /// What was typed about a place is printed as recorded, whoever prints it: for a court order's return package, which gives the court the whole record, and for a
    /// sealed record printed under an inspection order, which gives the inspector the whole of it (3.3, D19). Any other
    /// print gives a name there that its own report does not protect only to somebody whose screens show it (roadmap 1.12, 1.27).
    /// </summary>
    public bool PlacesAsRecorded { get; init; }

    /// <summary>
    /// Records linked to the one printed that this paper says nothing of, as if they were not linked: a sealed record printed for an inspection leaves out the
    /// sealed records beside it that the court's order does not list (roadmap 1.20; 3.3, D19). None on any other print.
    /// </summary>
    public IReadOnlySet<Guid> LeavesOut { get; init; } = new HashSet<Guid>();

    /// <summary>Those of the linked <paramref name="records"/> that the paper names (<see cref="LeavesOut"/>).</summary>
    public IReadOnlyList<T> Named<T>(IEnumerable<T> records, Func<T, Guid> id) => records.Where(r => !LeavesOut.Contains(id(r))).ToList();

    /// <summary>
    /// The place a report names, as it prints it: the names its own incidents protect are replaced, and then the place is as the screens show it to whoever
    /// prints (<see cref="PlaceWords"/>). Null when there is none, or none the printer may read.
    /// </summary>
    public async Task<string?> PlaceCellAsync(ISender sender, Guid? locationId, PseudonymSubstitution pseudonyms, CancellationToken cancellationToken)
    {
        if (locationId is not { } id || !Can(Permissions.LocationRead)
            || await sender.Send(new GetLocationByIdQuery(id) { AsRecorded = true }, cancellationToken) is not { } place)
            return null;
        var recorded = PrintedPlace.Of(place);
        var cell = pseudonyms.PlaceCell(id, recorded);
        if (PlacesAsRecorded)
            return cell;
        var words = await ScreenPseudonyms.ForPlacesAsync(db, currentUser, [PlaceTyped.Of(place)], cancellationToken);
        // The place's next name, given where the first is hidden from whoever prints, can be that of somebody the report protects.
        return cell == recorded.Text ? pseudonyms.PlaceCell(id, PrintedPlace.Of(LocationAddressFormatter.Shown(place, words))) : words.Address(id, cell);
    }

    /// <summary>The addresses copied with a report's people, likewise: what is left of one after the names its own incidents protect are replaced.</summary>
    /// <param name="copies">Each person and the address their copy holds.</param>
    /// <returns>For a person and that address, what is printed of what is left of it.</returns>
    public async Task<Func<Guid?, string?, string?, string?>> CopiedAddressesAsync(
        IEnumerable<(Guid? NameId, string? Address)> copies, CancellationToken cancellationToken) =>
        PlacesAsRecorded ? (_, _, left) => left : await ScreenPseudonyms.ForCopiedAddressesAsync(db, currentUser, copies, cancellationToken);

    /// <summary>
    /// The note a print carries when a victim's pseudonym replaced their name on it: the fixed line, then the agency's
    /// notice (<see cref="ConfigurationKeys.PseudonymPrintNotice"/>). Null when no pseudonym the printer may see was printed.
    /// </summary>
    public async Task<ReportNote?> PseudonymNoteAsync(PseudonymSubstitution pseudonyms, CancellationToken cancellationToken) =>
        pseudonyms.ShowsPseudonym ? await PseudonymNoteAsync(cancellationToken) : null;

    /// <summary>The same note, for a print that decides itself whether it carries one.</summary>
    public async Task<ReportNote> PseudonymNoteAsync(CancellationToken cancellationToken)
    {
        var settings = await AgencySettings.ReadAsync(db, tenant.GetAgencyId(), cancellationToken);
        var notice = settings.Effective(ConfigurationKeys.PseudonymPrintNotice)?.Trim();
        return new ReportNote(string.IsNullOrEmpty(notice) ? ConfigurationKeys.PseudonymPrintLine : $"{ConfigurationKeys.PseudonymPrintLine} {notice}");
    }

    /// <summary>
    /// The optional sections to print: those asked for (or the agency's defaults), in the report's order. Each one the
    /// viewer lacks a permission for is dropped and named in <paramref name="notIncluded"/>.
    /// </summary>
    public IReadOnlyList<string> Sections(
        IReadOnlyList<string>? asked, IReadOnlyList<string> defaults, IReadOnlyList<string> all,
        IReadOnlyDictionary<string, string[]> needs, List<string> notIncluded)
    {
        var wanted = asked is null ? defaults : all.Where(code => asked.Contains(code, StringComparer.OrdinalIgnoreCase)).ToList();
        var allowed = new List<string>();
        foreach (var code in wanted)
        {
            if (needs.TryGetValue(code, out var permissions) && !permissions.All(currentUser.HasPermission))
                notIncluded.Add($"{PrintSections.Label(code)} (no permission)");
            else
                allowed.Add(code);
        }
        return allowed;
    }

    public bool Can(string permission) => currentUser.HasPermission(permission);

    /// <summary>A UTC instant in the agency's zone, with the abbreviation in force then: "11/26/2026 10:15 CST".</summary>
    public string Time(DateTime utc)
    {
        var instant = DateTime.SpecifyKind(utc, DateTimeKind.Utc);
        return $"{TimeZoneInfo.ConvertTimeFromUtc(instant, Zone).ToString(_dateTimePattern, CultureInfo.InvariantCulture)} {AgencyTimeZone.Abbreviation(Zone, instant)}";
    }

    /// <summary>As <see cref="Time"/>, with the zone's offset from UTC then as well, for a paper that has to stand by itself: "11/26/2026 10:15 CST (UTC-06:00)".</summary>
    public string TimeWithOffset(DateTime utc)
    {
        var offset = Zone.GetUtcOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc));
        return $"{Time(utc)} (UTC{(offset < TimeSpan.Zero ? '-' : '+')}{offset.ToString("hh\\:mm", CultureInfo.InvariantCulture)})";
    }

    /// <summary>A record's own local time (stored with its zone, #134), e.g. an incident's occurred time.</summary>
    public string RecordTime(DateTime utc, short? offsetMinutes, string? timeZoneId)
    {
        var local = RecordTimes.Incident(DateTime.SpecifyKind(utc, DateTimeKind.Utc), offsetMinutes, timeZoneId, Zone);
        return $"{local.Local.ToString(_dateTimePattern, CultureInfo.InvariantCulture)} {local.ZoneLabel}";
    }

    /// <summary>
    /// An incident's occurred time (post-MVP item 2): its start, or "start to end" when an end was entered, each as
    /// <see cref="RecordTime"/> gives it; <paramref name="none"/> with no start.
    /// </summary>
    public string OccurredSpan(IncidentDto incident, string none = "Not recorded") =>
        incident.OccurredOn is not { } from ? none
        : incident.OccurredTo is { } to
            ? $"{RecordTime(from, incident.OccurredOnOffsetMinutes, incident.OccurredOnTimeZoneId)} to {RecordTime(to, incident.OccurredToOffsetMinutes, incident.OccurredOnTimeZoneId)}"
            : RecordTime(from, incident.OccurredOnOffsetMinutes, incident.OccurredOnTimeZoneId);

    /// <summary>When an incident was reported to the agency (post-MVP item 2), as <see cref="RecordTime"/> gives it.</summary>
    public string ReportedOn(IncidentDto incident, string none = "Not recorded") =>
        incident.ReportedOn is { } on ? RecordTime(on, incident.ReportedOnOffsetMinutes, incident.OccurredOnTimeZoneId) : none;

    /// <summary>The calendar date of a record's own local time (an incident's occurred date, in its zone).</summary>
    public DateTime LocalDate(DateTime utc, short? offsetMinutes, string? timeZoneId) =>
        RecordTimes.Incident(DateTime.SpecifyKind(utc, DateTimeKind.Utc), offsetMinutes, timeZoneId, Zone).Local.Date;

    /// <summary>The calendar date of a UTC instant in the agency's zone.</summary>
    public string AgencyDate(DateTime utc) =>
        Date(TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), Zone));

    /// <summary>
    /// A wall-clock time stored with its zone label (arrests, citations). A row whose label is not yet backfilled
    /// (#134) is labelled in the agency's zone, as the record's page labels it.
    /// </summary>
    public string WallClock(DateTime wallClock, string? zoneLabel, bool timeUnknown = false) =>
        timeUnknown
            ? wallClock.ToString("MM/dd/yyyy", CultureInfo.InvariantCulture)
            : $"{wallClock.ToString(_dateTimePattern, CultureInfo.InvariantCulture)} {zoneLabel ?? AgencyZoneLabel(wallClock)}".TrimEnd();

    private string AgencyZoneLabel(DateTime agencyLocal)
    {
        try
        {
            var local = DateTime.SpecifyKind(agencyLocal, DateTimeKind.Unspecified);
            return AgencyTimeZone.Abbreviation(Zone, TimeZoneInfo.ConvertTimeToUtc(local, Zone));
        }
        catch (ArgumentException)
        {
            return ""; // a wall-clock time in the spring-forward gap: printed without a label
        }
    }

    /// <summary>
    /// A person as a record copied them ("Last, First Middle", or a business name), else the name record's current
    /// name, else "Unknown": an arrest or citation prints the person it was made against.
    /// </summary>
    public static string PersonName(DTOs.NameSnapshotDto? copy, string? current) =>
        copy is null || string.IsNullOrWhiteSpace(copy.LastOrBusinessName) ? (string.IsNullOrWhiteSpace(current) ? "Unknown" : current)
        : copy.NameType == NameTypes.Business || string.IsNullOrWhiteSpace(copy.FirstName) ? copy.LastOrBusinessName
        : $"{copy.LastOrBusinessName}, {string.Join(" ", new[] { copy.FirstName, copy.MiddleName }.Where(x => !string.IsNullOrWhiteSpace(x)))}";

    /// <summary>A coded cell with no code, as the filing packet prints it (a charge row with no DPS code).</summary>
    public const string NoCode = "\u2014";

    public static string Date(DateTime? value) => value?.ToString("MM/dd/yyyy", CultureInfo.InvariantCulture) ?? "";

    public async Task<IReadOnlyDictionary<Guid, string>> NamesAsync(IEnumerable<Guid> userIds, CancellationToken cancellationToken)
    {
        var ids = userIds.Where(id => id != Guid.Empty).Distinct().ToList();
        return ids.Count == 0 ? new Dictionary<Guid, string>() : await users.GetDisplayNamesAsync(ids, cancellationToken);
    }

    /// <summary>Records the print in the output log and saves it; returns the reservation for the header.</summary>
    public async Task<RecordOutputLog.Reservation> LogAsync(
        string outputType, string subjectRecordType, Guid subjectId, long subjectRecordNumber,
        IReadOnlyList<string> sections, string? recipient, CancellationToken cancellationToken)
    {
        var log = new RecordOutputLog(db, tenant, timeZones);
        var reservation = await log.ReserveAsync(cancellationToken);
        log.AddPrint(reservation, outputType, RecordOutputs.Pdf, subjectRecordType, subjectId, subjectRecordNumber,
            [PrintSections.Front, .. sections], recipient);
        await db.SaveChangesAsync(cancellationToken);
        return reservation;
    }

    /// <summary>Logs the print of one record's <paramref name="body"/> and hands it out with its header and output number.</summary>
    public async Task<RecordReport> FinishAsync(RecordReportBody body, string? recipient, CancellationToken cancellationToken)
    {
        var outputType = body.OutputType ?? throw new InvalidOperationException($"A {body.RecordType} has no print of its own.");
        var reservation = await LogAsync(outputType, body.RecordType, body.RecordId, body.RecordNumber,
            body.Printed, recipient, cancellationToken);
        var header = await HeaderAsync(reservation, recipient, body.ContainsJuvenile, cancellationToken,
            restricted: await NondisclosureMarking.ForRecordAsync(db, body.RecordId, cancellationToken));
        return new RecordReport(header, body.Title, body.RecordLabel, body.Watermark, body.Sections, body.NotIncluded) { AlsoNames = body.AlsoNames ?? [] };
    }

    /// <summary>The page header and footer of a print logged under <paramref name="reservation"/>.</summary>
    /// <param name="marking">The handling line in place of the agency's internal-copy marking: a return package is the court's.</param>
    /// <param name="restricted">What the print says of a record under an order of nondisclosure that it holds (<see cref="NondisclosureMarking"/>), or null.</param>
    public async Task<ReportHeader> HeaderAsync(
        RecordOutputLog.Reservation reservation, string? recipient, bool containsJuvenile, CancellationToken cancellationToken,
        string? marking = null, string? restricted = null)
    {
        var logo = await GetAgencyPrintLogoHandler.ReadAsync(db, storage, reservation.AgencyId, cancellationToken);
        var printedBy = await users.GetDisplayNameAsync(reservation.UserId, cancellationToken) ?? "Unknown user";
        var line = NondisclosureMarking.After(marking ?? Settings.Marking, restricted);
        return new ReportHeader(Settings.HeaderText, logo?.Content, containsJuvenile ? $"{line} Contains juvenile information." : line, reservation.DisplayNumber, printedBy,
            Time(reservation.AtUtc), string.IsNullOrWhiteSpace(recipient) ? null : recipient.Trim(), containsJuvenile);
    }

    /// <summary>
    /// The page header and footer of a public release copy (roadmap 1.19, D20): the agency and its logo, the public
    /// marking in place of the internal-copy line, the agency (not a staff member) as the one who printed it, the
    /// request it answers as the recipient, and never a juvenile marking (a copy concerning a juvenile is refused).
    /// </summary>
    public async Task<ReportHeader> PublicHeaderAsync(
        RecordOutputLog.Reservation reservation, string marking, string recipient, CancellationToken cancellationToken)
    {
        var logo = await GetAgencyPrintLogoHandler.ReadAsync(db, storage, reservation.AgencyId, cancellationToken);
        return new ReportHeader(Settings.HeaderText, logo?.Content, marking, reservation.DisplayNumber, Settings.HeaderText,
            Time(reservation.AtUtc), recipient, ContainsJuvenile: false);
    }

    /// <summary>
    /// True when the person was under the adult age at the time: by their age then, else an estimated range by its top,
    /// else by a lone lower bound (someone entered as "about 12").
    /// </summary>
    public bool IsJuvenile(int? ageAtTime, int? estimatedLow, int? estimatedHigh) =>
        (ageAtTime ?? estimatedHigh ?? estimatedLow) is { } age && age < AdultCriminalAge;
}
