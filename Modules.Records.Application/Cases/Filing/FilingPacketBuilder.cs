using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Common;
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Locations;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Cases.Filing;

/// <summary>
/// Builds a <see cref="FilingPacket"/> from the record as it is now: the case, the filing, the
/// incident, the people on it, the narratives and log entries being disclosed, those of the report's arrests and citations among them, and the files. Called when a
/// case is filed or more is disclosed (the result is then stored), and for a draft's preview.
/// </summary>
public static class FilingPacketBuilder
{
    /// <summary>
    /// The packet's "Times shown in" line: the zone by a name that holds all year ("Central Time (America/Chicago)"),
    /// since each time carries its own CST or CDT (#134). The standard-time name alone was wrong for summer times.
    /// </summary>
    private static string ZoneName(TimeZoneInfo zone)
    {
        var name = zone.StandardName.Replace(" Standard Time", " Time", StringComparison.Ordinal);
        var iana = AgencyTimeZone.IanaId(zone);
        return string.Equals(name, iana, StringComparison.Ordinal) ? name : $"{name} ({iana})";
    }

    /// <summary>
    /// A record's time as printed on the packet: its own wall-clock time and zone label (#134), on the agency's
    /// 24- or 12-hour clock (<paramref name="dateTimePattern"/>).
    /// </summary>
    private static string RecordTimeText(AgencyLocalTime time, bool timeUnknown, string dateTimePattern) => timeUnknown
        ? $"{time.Local.ToString(DateFormat, CultureInfo.InvariantCulture)} (time unknown)"
        : $"{time.Local.ToString(dateTimePattern, CultureInfo.InvariantCulture)} {time.ZoneLabel}";

    private const string DateFormat = "MM/dd/yyyy";

    /// <summary>Beside an arrest or a citation in the list of a later disclosure, so that the prosecutor sees which one it brings.</summary>
    private const string NotSentBefore = "Newly listed";

    /// <summary>An officer the report does not name, as the prints say it.</summary>
    private const string NotNamed = "Not named";

    /// <param name="disclosure">The disclosure being sent; null for a draft's preview.</param>
    /// <param name="items">What this disclosure carries: everything at filing, the new and changed items later.</param>
    /// <param name="onCase">Everything the filing sends as it is now (<see cref="CaseDisclosableItems.ReadForAsync"/>): its files are all listed, those an earlier disclosure sent too, and what it leaves out is said.</param>
    public static async Task<FilingPacket> BuildAsync(
        IApplicationDbContext db,
        ICaseAssigneeDirectory directory,
        IUserLookupService users,
        ICurrentUserContext currentUser,
        Case caseRecord,
        CaseFiling filing,
        CaseFilingDisclosure? disclosure,
        CaseDisclosableSet items,
        CaseDisclosableSet onCase,
        Guid actingUserId,
        DateTime nowUtc,
        CancellationToken cancellationToken)
    {
        var clock = await CaseCommandSupport.GetClockAsync(db, caseRecord.AgencyId, nowUtc, cancellationToken);
        var zone = clock.TimeZone;
        var settings = await AgencySettings.ReadAsync(db, caseRecord.AgencyId, cancellationToken);
        // Juvenile age and the disclosure law cited depend on the agency's state.
        var state = AgencyStateSettings.From(settings);
        var adultAge = state.AdultCriminalAge;
        // Times are written on the agency's 24- or 12-hour clock, as its screens show them.
        var dateTimePattern = TimeDisplayFormats.DateTimePattern(settings.Effective(ConfigurationKeys.TimeDisplayFormat));
        // Every printed time carries the abbreviation in force at that instant (#134), so a packet whose times span a
        // daylight-saving change shows CST and CDT where each applies; "Times shown in" alone cannot say which.
        string Local(DateTime utc)
        {
            var instant = CaseCommandSupport.AsUtc(utc);
            return $"{TimeZoneInfo.ConvertTimeFromUtc(instant, zone).ToString(dateTimePattern, CultureInfo.InvariantCulture)} {AgencyTimeZone.Abbreviation(zone, instant)}";
        }

        // The packet prints the incident's facts, people and narratives: a reader of the case who may not see its incident
        // (covered only by the unit the case is assigned to) is refused, never handed them.
        await CaseVisibility.EnsureIncidentSeenAsync(db, caseRecord.IncidentId,
            "Filing a case, disclosing to the prosecutor or exporting the filing packet", cancellationToken);
        var incident = await db.Incidents.AsNoTracking()
            .IgnoreQueryFilters([QueryFilterNames.SoftDelete])
            .FirstAsync(i => i.Id == caseRecord.IncidentId, cancellationToken);

        var involvements = await db.NameInvolvements.AsNoTracking()
            .Where(i => i.OwnerType == InvolvementOwnerTypes.Incident && i.OwnerId == incident.Id && i.UnlinkedAtUtc == null)
            .OrderBy(i => i.SequenceNumber)
            .ToListAsync(cancellationToken);

        var arrest = filing.ArrestId is { } arrestId
            ? await db.Arrests.AsNoTracking().FirstOrDefaultAsync(a => a.Id == arrestId, cancellationToken)
            : null;
        // The packet is what the prosecutor is given, so it is never built without an arrest it names: a user who
        // cannot read arrests (roadmap 1.3), or this arrest (restricted, or outside their arrest read scope, PR 5), is
        // refused rather than handed a packet that silently leaves it out. Whether a live arrest stands behind the filing is
        // read to decide, and never shown.
        if ((arrest is not null && !db.Access.CanReadArrests)
            || (arrest is null && filing.ArrestId is { } namedArrest
                && await db.Arrests.AsNoTracking().ReadToDecide(db.Access).AnyAsync(a => a.Id == namedArrest && !a.IsDeleted, cancellationToken)))
            throw new InvalidOperationException(CaseFilingSupport.HiddenArrest);

        // Likewise for the rest of what it carries: the case and its incident (reading cases needs incident.read), the
        // people on the report and their places, and the incident's narratives in full (records.read, as the narrative
        // queries ask). The commands need only case.work, so a role an agency edits to lack one of these is refused
        // rather than shown what its roles do not let it read.
        var access = db.Access;
        if (!access.CanReadCases || !access.CanReadNames || !access.CanReadLocations
            || !currentUser.HasPermission(Permissions.RecordsRead))
            throw new InvalidOperationException(CaseFilingSupport.HiddenRecords);

        // Post-MVP item 5: what ties the filing to the arrest's report to the state, and the officers of record (item 1).
        var arrestNumbers = arrest is null ? null : await db.ArrestTrackings.AsNoTracking().FirstOrDefaultAsync(t => t.ArrestId == arrest.Id, cancellationToken);
        var arrestLines = arrest is null ? []
            : await db.ArrestChargeLinks.AsNoTracking().Where(l => l.ArrestId == arrest.Id)
                .OrderBy(l => l.Sequence == null).ThenBy(l => l.Sequence).ToListAsync(cancellationToken);
        var arrestingOfficer = arrest is null ? null
            : Named(await OfficersOfRecordReader.ForArrestAsync(db, arrest.Id, cancellationToken), OfficerOfRecordRoles.Arresting);
        var reportingOfficer = Named(await OfficersOfRecordReader.ForIncidentAsync(db, incident.Id, cancellationToken), OfficerOfRecordRoles.Reporting);
        static string? Named(IReadOnlyList<OfficerOfRecordDto> officers, string role) =>
            officers.FirstOrDefault(o => o.Role == role) is { } named ? OfficerOfRecord.Describe(named.Name, named.BadgeNumber, named.OtherAgency) : null;

        // The report's other arrests and citations, whether or not they have something to send: whose each is, when, where and for what.
        var otherRecords = await OtherRecordsAsync(db, onCase.Listed.Where(r => r.Id != filing.ArrestId).ToList(), cancellationToken);

        var nameIds = involvements.Select(i => i.NameId).Append(filing.DefendantNameId).Concat(otherRecords.Select(r => r.Record.PersonNameId).OfType<Guid>()).Distinct().ToList();
        var names = await db.Names.AsNoTracking()
            .IgnoreQueryFilters([QueryFilterNames.SoftDelete])
            .Where(n => nameIds.Contains(n.Id))
            .ToDictionaryAsync(n => n.Id, cancellationToken);

        var locationIds = names.Values.Select(n => n.PrimaryLocationId)
            .Append(incident.LocationId)
            .Append(arrest?.LocationId)
            .Concat(otherRecords.Select(r => r.LocationId))
            .Where(id => id is not null).Select(id => id!.Value).Distinct().ToList();
        var locations = await db.Locations.AsNoTracking()
            .IgnoreQueryFilters([QueryFilterNames.SoftDelete])
            .Where(l => locationIds.Contains(l.Id))
            .ToDictionaryAsync(l => l.Id, cancellationToken);

        var picklistIds = names.Values.SelectMany(n => new[] { n.SexId, n.RaceId, n.DriversLicenseStateId })
            .Concat(locations.Values.SelectMany(l => new[]
            {
                l.PreDirectionId, l.StreetTypeId, l.PostDirectionId, l.CrossPreDirectionId, l.CrossStreetTypeId, l.CrossPostDirectionId,
            }))
            .Where(id => id is not null).Select(id => id!.Value)
            .Concat(involvements.Select(i => i.RoleId))
            .Append(filing.ProsecutorOfficeId)
            .Distinct().ToList();
        var labels = await db.PicklistItems.AsNoTracking()
            .IgnoreQueryFilters([QueryFilterNames.SoftDelete])
            .Where(p => picklistIds.Contains(p.Id))
            .ToDictionaryAsync(p => p.Id, p => new { p.Label, p.Value }, cancellationToken);
        string? LabelOf(Guid? id) => id is { } x && labels.TryGetValue(x, out var l) ? l.Label : null;
        // An address leaves the agency with the stored code of its direction and street type, not the
        // label the agency shows on screen, which it may reword (issue #135).
        string? CodeOf(Guid? id) => id is { } x && labels.TryGetValue(x, out var l) ? l.Value : null;
        // The prosecutor of this case is told the name a place has for this case's own protected victim. For somebody else's, only that a name is withheld.
        var words = await ScreenPseudonyms.ForFilingAsync(db, incident.Id, locations.Values, cancellationToken);
        string Address(Location l) => FormatLocation(l, words, CodeOf);

        var activityTypes = await db.PicklistItems.AsNoTracking()
            .Where(p => p.AgencyId == caseRecord.AgencyId && p.PicklistType == PicklistTypes.CaseActivityType)
            .Select(p => new { p.Value, p.Label })
            .ToListAsync(cancellationToken);
        string TypeLabel(string code) => activityTypes.FirstOrDefault(t => t.Value == code)?.Label ?? code;

        var userIds = new[] { actingUserId }
            .Concat(caseRecord.PrimaryInvestigatorUserId is { } pi ? [pi] : [])
            .Concat(filing.FiledByUserId is { } fb ? [fb] : [])
            .Concat(items.Narratives.Select(n => n.AuthorUserId))
            .Concat(items.Activities.SelectMany(a => new[] { a.Entry.PerformedByUserId, a.Entry.StruckByUserId ?? Guid.Empty }))
            .Concat(onCase.Files.Select(f => f.File.CreatedBy))
            .Concat(onCase.Photos.Select(p => p.AddedBy))
            .Where(id => id != Guid.Empty)
            .Distinct();
        var userNames = await users.GetDisplayNamesAsync(userIds, cancellationToken);
        string UserName(Guid? id) => id is { } x && userNames.TryGetValue(x, out var n) ? n : "Unknown user";

        var agencyName = await directory.GetAgencyNameAsync(caseRecord.AgencyId, cancellationToken) ?? "Agency";
        // #134: the offense time in the zone the incident was entered in, with its stored offset, so a later change
        // to the agency's zone does not move the offense date (and the ages measured on it).
        AgencyLocalTime? offenseTime = incident.OccurredOn is { } occurredUtc
            ? RecordTimes.Incident(occurredUtc, incident.OccurredOnOffsetMinutes, incident.TimeZoneId, zone)
            : null;
        DateTime? offenseDate = offenseTime?.Local;
        // The defendant is judged on the offense dates of their own arrests and citations sent too: an earlier one can be of their childhood.
        var arrestsSent = onCase.Listed.Where(r => r.Kind == FilingRecordKinds.Arrest && r.PersonNameId == filing.DefendantNameId).Select(r => r.Id).ToList();
        var earliest = arrestsSent.Count == 0 ? null
            : await db.ArrestChargeLinks.AsNoTracking().Where(l => arrestsSent.Contains(l.ArrestId)).MinAsync(l => l.OffenseDate, cancellationToken);
        DateTime? cited = otherRecords.Where(r => r.Record.Kind == FilingRecordKinds.Citation && r.Record.PersonNameId == filing.DefendantNameId).Min(r => (DateTime?)r.At);
        var arrestOffense = new[] { new[] { arrestLines.Min(l => l.OffenseDate), earliest }.Min()?.ToDateTime(TimeOnly.MinValue), cited }.Min();
        var notices = new List<string>();

        FilingPacketPerson Person(Guid nameId, string role, bool isProtected)
        {
            if (!names.TryGetValue(nameId, out var n))
                return new FilingPacketPerson(role, "Unknown person", null, null, null, null, null, null, null, null, null, isProtected, false);

            var juvenile = n.NameType != NameTypes.Business && n.DateOfBirth is { } dob
                && new[] { offenseDate, nameId == filing.DefendantNameId ? arrestOffense : null }.Any(d => d is { } on && AgeOn(dob, on) < adultAge);
            var identifiers = string.Join("; ", new[]
                {
                    string.IsNullOrWhiteSpace(n.FbiNumber) ? null : $"FBI {n.FbiNumber}",
                    string.IsNullOrWhiteSpace(n.LocalNumber) ? null : $"Local {n.LocalNumber}",
                    // Last, always: the export's audit row reads it back (FilingPacketPerson.NameRecordNumber).
                    $"{FilingPacketPerson.NameRecordPrefix}{n.RecordNumber}",
                }.Where(x => x is not null));
            return new FilingPacketPerson(
                role,
                FormatName(n),
                n.DateOfBirth?.ToString(DateFormat, CultureInfo.InvariantCulture),
                LabelOf(n.SexId),
                LabelOf(n.RaceId),
                n.HeightInches is { } h ? $"{h / 12}'{h % 12}\"" : null,
                n.WeightLbs is { } w ? $"{w} lb" : null,
                string.IsNullOrWhiteSpace(n.DriversLicenseNumber) ? null : $"{n.DriversLicenseNumber} {LabelOf(n.DriversLicenseStateId)}".Trim(),
                identifiers,
                n.PrimaryLocationId is { } loc && locations.TryGetValue(loc, out var l) ? Address(l) : null,
                string.IsNullOrWhiteSpace(n.PrimaryPhone) ? null : n.PrimaryPhone,
                isProtected,
                juvenile);
        }

        var defendant = Person(filing.DefendantNameId, "Defendant", isProtected: false);

        var persons = involvements
            .Select(i =>
            {
                var role = labels.TryGetValue(i.RoleId, out var r) ? r : null;
                var isVictim = role?.Value == "Victim";
                return Person(i.NameId, $"{role?.Label ?? "Involved"} {i.SequenceNumber}", isVictim);
            })
            .ToList();

        if (persons.Any(p => p.IsProtected))
            notices.Add("Victim contact details are given to the prosecutor and are not for release.");
        if (persons.Any(p => p.IsJuvenile) || defendant.IsJuvenile)
            notices.Add($"Contains information about a person under {adultAge} on the offense date: juvenile information is handled under its own confidentiality rules.");
        var toFollow = FilingLeftOut.ToFollow(filing);
        if (toFollow.Count > 0)
            notices.Add($"To follow: {string.Join("; ", toFollow)}.");
        var unanswered = filing.UnansweredChecklistItems.ToList();
        if (unanswered.Count > 0)
            notices.Add($"Checklist items not answered: {string.Join("; ", unanswered.Select(p => p.Label))}.");

        // What the packet does not hold is said to the prosecutor on its cover, and excepted in the statement the officer signs.
        var leftOut = onCase.LeftOut;
        var replacedOn = items.WithDetailsReplaced;
        notices.AddRange(leftOut.Notices(replacedOn));

        var charges = filing.FiledCharges
            .Select(c => new FilingPacketCharge(c.Sequence, "As filed", c.OffenseName, c.StatuteCitation, c.OffenseLevel, c.DpsOffenseCode, c.Counts,
                FilingArrestLines.Describe(arrestLines.Where(l => l.ChargeId == c.ChargeId), arrestNumbers, state.State.ArrestTracking)))
            .Concat(filing.AcceptedCharges.Select(c => new FilingPacketCharge(c.Sequence, "As accepted", c.OffenseName, c.StatuteCitation, c.OffenseLevel, c.DpsOffenseCode, c.Counts)))
            .ToList();

        var officers = new List<FilingPacketOfficer> { new("Reporting officer", reportingOfficer ?? NotNamed) };
        if (caseRecord.PrimaryInvestigatorUserId is { } investigator)
            officers.Add(new FilingPacketOfficer("Investigator", UserName(investigator)));
        if (arrest is not null)
            officers.Add(new FilingPacketOfficer("Arresting officer", arrestingOfficer ?? NotNamed));
        var filingOfficer = disclosure?.CertifiedByUserId ?? actingUserId;
        officers.Add(new FilingPacketOfficer(disclosure?.IsSupplemental == true ? "Disclosing officer" : "Filing officer", UserName(filingOfficer)));

        string? ChangeNote(string type, Guid id, string fingerprint)
        {
            if (disclosure is not { IsSupplemental: true })
                return null;
            var earlier = filing.DisclosedItems
                .Where(i => i.ItemType == type && i.ItemId == id && i.DisclosureNumber < disclosure.Number)
                .MaxBy(i => i.DisclosureNumber);
            return earlier is null ? null : $"Changed since disclosure {earlier.DisclosureNumber}";
        }

        var narratives = items.Narratives
            .Select(n => new FilingPacketNarrative(
                n.RecordNumber,
                n.PacketTitle,
                UserName(n.AuthorUserId),
                Local(n.WrittenAtUtc),
                n.LastChangedAtUtc is { } changed ? Local(changed) : null,
                n.Content,
                ChangeNote(CaseFilings.NarrativeItem, n.Id, n.Fingerprint),
                n.Record is { } on ? new FilingPacketRecordRef(on.Id, on.Kind, on.Number) : null,
                n.Id,
                n.Kind))
            .ToList();

        var activities = items.Activities
            .Select(a => new FilingPacketActivity(
                Local(a.Entry.PerformedOnUtc),
                TypeLabel(a.Entry.TypeCode),
                UserName(a.Entry.PerformedByUserId),
                a.Entry.Summary,
                a.Entry.StruckOnUtc is { } struck
                    ? $"Struck {Local(struck)} by {UserName(a.Entry.StruckByUserId)}: {a.Entry.StrikeReason}"
                    : null,
                ChangeNote(CaseFilings.ActivityItem, a.Entry.Id, a.Fingerprint)))
            .ToList();

        var files = await FilingPacketFiles.IndexAsync(
            db, caseRecord.AgencyId, filing, disclosure, items, onCase, UserName, Local, cancellationToken);

        var office = LabelOf(filing.ProsecutorOfficeId) ?? "Prosecutor";
        FilingPacketStatement? statement = null;
        if (disclosure is not null)
        {
            var officer = UserName(disclosure.CertifiedByUserId);
            var heldThen = disclosure.IsSupplemental
                ? await CaseDisclosableItems.HeldAtFilingAsync(db, caseRecord, items, filing, cancellationToken)
                : [];
            var text = disclosure.IsSupplemental
                ? $"I, {officer}, an employee of {agencyName} with knowledge of this case, acknowledge that the documents, items and information sent with this supplemental disclosure were {items.SinceFiling(filing.FiledAtUtc, heldThen, agencyName, $"filing {filing.Number} of case {incident.IncidentNum}")}, and are being disclosed to the {office}."
                : $"I, {officer}, an employee of {agencyName} with knowledge of this case, acknowledge that all documents, items and information in the possession of {agencyName} that are required to be disclosed to the defendant{(state.DisclosureLaw is { } law ? $" under {law}," : "")} have been disclosed to the {office} with this filing{leftOut.Except(replacedOn, toFollow)}.";
            statement = new FilingPacketStatement(text, officer, Local(disclosure.DisclosedAtUtc), state.FilingStatementAuthority);
        }

        // A packet is read outside the agency: it does not name the filing before it where a court has sealed that one's arrest since (3.3 B15 g).
        var refiles = filing.RefilesFilingId is { } refId
            ? await db.CaseFilings.AsNoTracking().WhereArrestNotSealed(db).Where(f => f.Id == refId).Select(f => (int?)f.Number).FirstOrDefaultAsync(cancellationToken)
            : null;

        var title = disclosure switch
        {
            null => $"Filing {filing.Number} – draft preview",
            { IsSupplemental: true } => $"Filing {filing.Number} – supplemental disclosure {disclosure.Number}",
            _ => $"Filing {filing.Number}",
        };

        return new FilingPacket(
            FilingPacket.CurrentSchemaVersion,
            title,
            agencyName,
            incident.IncidentNum,
            incident.RecordNumber,
            filing.Number,
            disclosure?.Number,
            IsPreview: disclosure is null,
            IsSupplemental: disclosure?.IsSupplemental == true,
            Local(nowUtc),
            ZoneName(zone),
            office,
            filing.ProsecutorCaseNumber,
            filing.FiledAtUtc is { } filedAt ? Local(filedAt) : null,
            filing.FiledByUserId is { } filedBy ? UserName(filedBy) : null,
            filing.FilingMethod is { } method ? CaseFilings.MethodLabel(method) : null,
            refiles,
            defendant,
            CaseFilings.CustodyLabel(filing.CustodyStatus),
            arrest is null
                ? null
                : new FilingPacketArrest(
                    arrest.ArrestNum,
                    // #134: printed in the zone the arrest was entered in, with that zone's label, which may differ
                    // from the packet's zone after a change to the agency's setting.
                    RecordTimeText(RecordTimes.Read(arrest.ArrestedAtUtc, arrest.ArrestedAtOffsetMinutes, arrest.TimeZoneId, arrest.ArrestedAt, zone), arrest.ArrestedAtTimeUnknown, dateTimePattern),
                    onCase.Told.GetValueOrDefault(arrest.Id)?.Place is { } toldPlace ? toldPlace
                        : onCase.Unplaced.Contains(arrest.Id) ? PseudonymText.Withheld
                        : arrest.LocationId is { } al && locations.TryGetValue(al, out var arrestLocation) ? Address(arrestLocation) : null,
                    arrestingOfficer,
                    FilingArrestLines.Numbers(arrestNumbers, state.State.ArrestTracking)),
            charges,
            new FilingPacketOffense(
                offenseTime is { } offense ? RecordTimeText(offense, timeUnknown: false, dateTimePattern) : null,
                incident.LocationId is { } il && locations.TryGetValue(il, out var incidentLocation) ? Address(incidentLocation) : null,
                incident.Description,
                // Post-MVP item 2: the end and the report time, each in the incident's own zone as the start is.
                incident.OccurredToUtc is { } until
                    ? RecordTimeText(RecordTimes.Incident(until, incident.OccurredToOffsetMinutes, incident.TimeZoneId, zone), timeUnknown: false, dateTimePattern)
                    : null,
                incident.ReportedOnUtc is { } told
                    ? RecordTimeText(RecordTimes.Incident(told, incident.ReportedOnOffsetMinutes, incident.TimeZoneId, zone), timeUnknown: false, dateTimePattern)
                    : null),
            officers,
            persons,
            narratives,
            activities,
            filing.Checklist
                .OrderBy(c => c.Sequence)
                .Select(c => new FilingPacketChecklistItem(c.Label, CaseFilings.ChecklistAnswerLabel(c.Answer), c.Note))
                .ToList(),
            statement,
            notices)
        {
            Attachments = files,
            LeftOut = leftOut.Records.Count == 0 ? null : leftOut.Records,
            OtherRecords = otherRecords.Count == 0 ? null : otherRecords.Select(r =>
            {
                var told = onCase.Told.GetValueOrDefault(r.Record.Id);
                var person = !onCase.Unnamed.Contains(r.Record.Id) && r.Record.PersonNameId is { } id ? names.GetValueOrDefault(id) : null;
                return new FilingPacketRecord(
                    r.Record.Id, r.Record.Kind, r.Record.Number,
                    told?.Person ?? (onCase.Unnamed.Contains(r.Record.Id) ? PseudonymText.Withheld : person is null ? "Not named" : FormatName(person)),
                    told?.NameRecordNumber ?? person?.RecordNumber,
                    RecordTimeText(RecordTimes.Read(r.AtUtc, r.OffsetMinutes, r.TimeZoneId, r.At, zone), r.IsTimeUnknown, dateTimePattern),
                    told?.Place ?? (onCase.Unplaced.Contains(r.Record.Id) ? PseudonymText.Withheld
                        : r.LocationId is { } place && locations.TryGetValue(place, out var at) ? Address(at) : null),
                    r.Officer, r.Charges,
                    disclosure is { IsSupplemental: true } && items.Records.Any(x => x.Id == r.Record.Id) ? NotSentBefore : null);
            }).ToList(),
        };
    }

    /// <summary>An arrest or a citation of the report as the packet's list of them says it.</summary>
    private sealed record OtherRecord(
        DisclosableRecord Record, DateTime At, DateTime? AtUtc, short? OffsetMinutes, string? TimeZoneId, bool IsTimeUnknown, Guid? LocationId, string? Officer,
        IReadOnlyList<string> Charges);

    /// <summary>Of <paramref name="records"/>, which the filing sends, the arrests and then the citations.</summary>
    private static async Task<IReadOnlyList<OtherRecord>> OtherRecordsAsync(
        IApplicationDbContext db, IReadOnlyList<DisclosableRecord> records, CancellationToken cancellationToken)
    {
        var result = new List<OtherRecord>();
        var arrestIds = records.Where(r => r.Kind == FilingRecordKinds.Arrest).Select(r => r.Id).ToList();
        var arrests = arrestIds.Count == 0 ? [] : await db.Arrests.AsNoTracking().WhereVisibleTo(db.Access).Where(a => arrestIds.Contains(a.Id)).ToDictionaryAsync(a => a.Id, cancellationToken);
        var arrestCharges = (arrestIds.Count == 0 ? [] : await db.ArrestChargeLinks.AsNoTracking().Where(l => arrestIds.Contains(l.ArrestId))
                .Join(db.Charges.AsNoTracking(), l => l.ChargeId, c => c.Id, (l, c) => new { l.ArrestId, l.Sequence, c.OffenseName, c.StatuteCode, c.StatuteCitation, l.Counts }).ToListAsync(cancellationToken))
            .OrderBy(c => c.Sequence is null).ThenBy(c => c.Sequence).ToLookup(c => c.ArrestId);
        var officers = await OfficersOfRecordReader.ForArrestsAsync(db, arrestIds, cancellationToken);
        foreach (var record in records.Where(r => arrests.ContainsKey(r.Id)))
        {
            var arrest = arrests[record.Id];
            var charges = arrestCharges[record.Id];
            var officer = officers.GetValueOrDefault(record.Id, []).FirstOrDefault(o => o.Role == OfficerOfRecordRoles.Arresting);
            result.Add(new OtherRecord(record, arrest.ArrestedAt, arrest.ArrestedAtUtc, arrest.ArrestedAtOffsetMinutes, arrest.TimeZoneId, arrest.ArrestedAtTimeUnknown,
                arrest.LocationId, officer is null ? null : OfficerOfRecord.Describe(officer.Name, officer.BadgeNumber, officer.OtherAgency),
                charges.Select(c => Offense(c.OffenseName, c.StatuteCode, c.StatuteCitation, c.Counts)).ToList()));
        }
        var citationIds = records.Where(r => r.Kind == FilingRecordKinds.Citation).Select(r => r.Id).ToList();
        var citations = citationIds.Count == 0 ? [] : await db.Citations.AsNoTracking().WhereVisibleTo(db.Access).Where(c => citationIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, cancellationToken);
        var citationCharges = (citationIds.Count == 0 ? [] : await db.CitationChargeLinks.AsNoTracking().Where(l => citationIds.Contains(l.CitationId))
                .Join(db.Charges.AsNoTracking(), l => l.ChargeId, c => c.Id, (l, c) => new { l.CitationId, c.OffenseName, c.StatuteCode, c.StatuteCitation }).ToListAsync(cancellationToken))
            .ToLookup(c => c.CitationId);
        foreach (var record in records.Where(r => citations.ContainsKey(r.Id)))
        {
            var citation = citations[record.Id];
            var charges = citationCharges[record.Id];
            result.Add(new OtherRecord(record, citation.IssueDate, citation.IssuedAtUtc, citation.IssuedAtOffsetMinutes, citation.TimeZoneId, citation.IssuedAtTimeUnknown,
                citation.LocationId, null, charges.OrderBy(c => c.OffenseName, StringComparer.Ordinal).Select(c => Offense(c.OffenseName, c.StatuteCode, c.StatuteCitation, 1)).ToList()));
        }
        return result;

        static string Offense(string name, string? statuteCode, string? statuteCitation, int counts)
        {
            var statute = ChargeLabels.Statute(statuteCode, statuteCitation);
            return $"{name}{(string.IsNullOrWhiteSpace(statute) ? "" : $", {statute}")}{(counts > 1 ? $", {counts} counts" : "")}";
        }
    }

    public static string FormatName(Name n)
    {
        if (n.NameType == NameTypes.Business || string.IsNullOrWhiteSpace(n.FirstName))
            return n.LastOrBusinessName;
        var middle = string.IsNullOrWhiteSpace(n.MiddleName) ? "" : $" {n.MiddleName}";
        return $"{n.LastOrBusinessName}, {n.FirstName}{middle}";
    }

    /// <summary>
    /// What follows the street and city of a place whose name the packet leaves out (the owner's ruling of 24 December 2026): the prosecutor must be able to
    /// tell the defense that something was withheld. It says neither why nor whose name it is.
    /// </summary>
    internal const string PlaceNameWithheld = "Place name withheld. Ask the records office.";

    /// <summary>
    /// The place as one line. One with a name or other words for somebody protected on another incident is its street and city alone, and <see cref="PlaceNameWithheld"/>;
    /// one with no street its point and city where the point is all it is known by, and its point where it has no city.
    /// </summary>
    internal static string FormatLocation(Location l, PlaceWords words, Func<Guid?, string?>? codeOf = null)
    {
        var recorded = FormatLocation(l, codeOf);
        if (words.AddressShown(l.Id, recorded).Shown == recorded)
            return recorded;
        return Plain() is { Length: > 0 } plain ? $"{plain} ({PlaceNameWithheld})" : PlaceNameWithheld;

        string? Plain()
        {
            // The full address from the map, as it is used for any other place, where it has the street.
            if (words.PlainAddress(l.Id, l.Address) is { } address && AddressLines.Parts(address).Any(p => p.IsStreet))
                return address;
            var (street, city) = StreetAndCity(l, codeOf);
            // Text that is no point can hold a name.
            var point = l.Latitude is not null ? l.Coordinates : null;
            return string.Join(", ", new[] { l.Kind == LocationKinds.CoordinatesOnly ? point : null, street, city }.Where(s => !string.IsNullOrWhiteSpace(s)))
                is { Length: > 0 } text ? text : point;
        }
    }

    /// <summary>
    /// The address as one line. A full address from the map is used as it was returned; otherwise it
    /// is built from the parts, with the direction and street type written by <paramref name="codeOf"/>
    /// (the packet passes the stored picklist code). Without it they are left out.
    /// </summary>
    public static string FormatLocation(Location l, Func<Guid?, string?>? codeOf = null)
    {
        // A place that is not found by its street (roadmap 1.12) is named or described first; an address says it all by itself.
        var place = LocationAddressFormatter.PlaceText(l.Kind, l.CommonPlaceName, l.PlaceDescription, l.Coordinates);
        if (!string.IsNullOrWhiteSpace(l.Address))
            return place is null || l.Address.StartsWith(place, StringComparison.OrdinalIgnoreCase) ? l.Address : $"{place}, {l.Address}";
        var (street, city) = StreetAndCity(l, codeOf);
        var parts = new[] { l.CommonPlaceName, l.Kind == LocationKinds.NamedPlace ? null : place, street, city }.Where(s => !string.IsNullOrWhiteSpace(s));
        return string.Join(", ", parts);
    }

    /// <summary>Its street or streets with the unit, and its city with the ZIP code, from the parts recorded.</summary>
    private static (string Street, string City) StreetAndCity(Location l, Func<Guid?, string?>? codeOf)
    {
        string? Code(Guid? id) => codeOf?.Invoke(id);
        var street = LocationAddressFormatter.Intersection(
            LocationAddressFormatter.StreetLine(l.StreetNumber, Code(l.PreDirectionId), l.StreetAddress, Code(l.StreetTypeId), Code(l.PostDirectionId)),
            LocationAddressFormatter.StreetLine(null, Code(l.CrossPreDirectionId), l.CrossStreetName, Code(l.CrossStreetTypeId), Code(l.CrossPostDirectionId)));
        var apt = string.IsNullOrWhiteSpace(l.AptSuite) ? ""
            : string.IsNullOrWhiteSpace(l.UnitType) ? $" #{l.AptSuite}"
            : $" {LocationAddressFormatter.Unit(l.UnitType, l.AptSuite)}";
        return (street + apt, string.Join(" ", new[] { l.City, l.Zip }.Where(s => !string.IsNullOrWhiteSpace(s))));
    }

    private static int AgeOn(DateTime dateOfBirth, DateTime on)
    {
        var age = on.Year - dateOfBirth.Year;
        if (on.Date < dateOfBirth.Date.AddYears(age))
            age--;
        return age;
    }
}
