using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Cases;
using Modules.Records.Application.Cases.Filing;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Reports.Facts;

/// <summary>
/// Writes one record's report fact rows from the record as it stands now (roadmap 1.21, D33): an incident's
/// <see cref="IncidentFact"/>, <see cref="OffenseFact"/>, <see cref="VictimFact"/> and <see cref="ClearanceFact"/> rows,
/// an arrest's <see cref="ArrestFact"/> and <see cref="ArrestChargeFact"/> rows, a citation's <see cref="CitationFact"/>
/// and <see cref="ViolationFact"/> rows, a case's <see cref="CaseFact"/>, and the first three's <see cref="ReportFactArea"/> rows. The projector and the worker's fill and
/// refresh call the same builder, so the two cannot disagree; the event that asked is used only to find the record.
/// <para>
/// A record that is not reportable (a draft, a voided incident, an arrest still in Draft, a citation not issued, a deleted
/// record, a case whose incident is removed: D2) has no rows, and one that no longer exists has none either. Its rows are
/// replaced in place in one save: those that no longer hold are removed, the others rewritten where a column differs, so
/// a report never reads a record half-written and the tables are never emptied.
/// </para>
/// <para>
/// It writes as <see cref="RecordReadModelSync"/> writes a read model. After the save the record is read and built again:
/// if it no longer builds to what was written (a user saved it, or an arrest linked to it, while this build ran), the build
/// runs again. So a worker that read a record before a user saved it never leaves its older rows behind the fresher ones.
/// A save that fails because another build of the same record wrote first runs again on the rows as they are now.
/// </para>
/// <para>
/// Every read is jurisdiction-wide past the agency filter, and in system mode, so the rows follow the record whoever's
/// save raised the event (an arrest of one agency linked to another's incident).
/// </para>
/// </summary>
internal static class ReportFactBuilder
{
    /// <summary>
    /// The version of what the builder writes. Raise it with any change to the columns or to how a value is derived: the
    /// worker then queues every agency whose state row was built with another (<see cref="ReportFactsState.BuilderVersion"/>),
    /// so the stored rows are rebuilt without anybody saving the records (D34). A new column on a fact table needs it.
    /// </summary>
    /// <remarks>
    /// 2: the offense rows' weapon and criminal activity codes (1.28, the spec's Review, PR 3 item 17). 3: the hundred block of a
    /// location whose street number was typed into its street name (1.21 PR 9, the spec's Review, PR 3 item 12). 4: an incident
    /// with no occurred time counts on the date it was reported, before the date it was entered (post-MVP item 2). 5: an
    /// intersection's masked location is its two streets (1.12 PR 2, D24). 6: the area of each of the agency's layers an incident, an
    /// arrest or a citation is in (1.12 PR 6b, D24).
    /// </remarks>
    public const int Version = 6;

    /// <summary>Builds the rows of one record of <paramref name="recordType"/> (one of <see cref="ReportFactRecordTypes.Records"/>).</summary>
    /// <returns>Whether anything was written.</returns>
    public static Task<bool> BuildAsync(IApplicationDbContext db, string recordType, Guid recordId, CancellationToken cancellationToken) =>
        recordType switch
        {
            ReportFactRecordTypes.Incident => BuildIncidentAsync(db, recordId, cancellationToken),
            ReportFactRecordTypes.Arrest => BuildArrestAsync(db, recordId, cancellationToken),
            ReportFactRecordTypes.Citation => BuildCitationAsync(db, recordId, cancellationToken),
            ReportFactRecordTypes.Case => BuildCaseAsync(db, recordId, cancellationToken),
            _ => throw new ArgumentOutOfRangeException(nameof(recordType), recordType, "Not a record type the facts are built from."),
        };

    public static async Task<bool> BuildIncidentAsync(IApplicationDbContext db, Guid incidentId, CancellationToken cancellationToken)
    {
        using var system = SystemAccess.Begin();
        return await RunAsync(db,
            ct => ReadIncidentAsync(db, incidentId, ct),
            async (rows, touched, ct) =>
                await StageAsync(db, db.IncidentFacts, f => f.IncidentId == incidentId, rows.Incident, f => f.IncidentId, touched, ct)
                | await StageAsync(db, db.OffenseFacts, f => f.IncidentId == incidentId, rows.Offenses, f => (f.IncidentId, f.OffenseCode), touched, ct)
                | await StageAsync(db, db.VictimFacts, f => f.IncidentId == incidentId, rows.Victims, f => (f.VictimId, f.OffenseCode), touched, ct)
                | await StageAsync(db, db.ClearanceFacts, f => f.IncidentId == incidentId, rows.Clearances, f => (f.IncidentId, f.SourceId), touched, ct)
                | await StageAreasAsync(db, incidentId, rows.Areas, touched, ct),
            cancellationToken);
    }

    public static async Task<bool> BuildArrestAsync(IApplicationDbContext db, Guid arrestId, CancellationToken cancellationToken)
    {
        using var system = SystemAccess.Begin();
        return await RunAsync(db,
            ct => ReadArrestAsync(db, arrestId, ct),
            async (rows, touched, ct) =>
                await StageAsync(db, db.ArrestFacts, f => f.ArrestId == arrestId, rows.Arrest, f => f.ArrestId, touched, ct)
                | await StageAsync(db, db.ArrestChargeFacts, f => f.ArrestId == arrestId, rows.Charges, f => (f.ArrestId, f.ChargeId), touched, ct)
                | await StageAreasAsync(db, arrestId, rows.Areas, touched, ct),
            cancellationToken);
    }

    public static async Task<bool> BuildCitationAsync(IApplicationDbContext db, Guid citationId, CancellationToken cancellationToken)
    {
        using var system = SystemAccess.Begin();
        return await RunAsync(db,
            ct => ReadCitationAsync(db, citationId, ct),
            async (rows, touched, ct) =>
                await StageAsync(db, db.CitationFacts, f => f.CitationId == citationId, rows.Citation, f => f.CitationId, touched, ct)
                | await StageAsync(db, db.ViolationFacts, f => f.CitationId == citationId, rows.Violations, f => (f.CitationId, f.ChargeId), touched, ct)
                | await StageAreasAsync(db, citationId, rows.Areas, touched, ct),
            cancellationToken);
    }

    public static async Task<bool> BuildCaseAsync(IApplicationDbContext db, Guid caseId, CancellationToken cancellationToken)
    {
        using var system = SystemAccess.Begin();
        return await RunAsync(db,
            ct => ReadCaseAsync(db, caseId, ct),
            (rows, touched, ct) => StageAsync(db, db.CaseFacts, f => f.CaseId == caseId, rows.Case, f => f.CaseId, touched, ct),
            cancellationToken);
    }

    // ---------------------------------------------------------------------------------------------
    // The write loop
    // ---------------------------------------------------------------------------------------------

    /// <summary>
    /// Tests only: run once, after a build's first read and before its write, in the build's own call chain, so a test
    /// can save the record in between (a worker that read a record before a user saved it). Null in production.
    /// </summary>
    internal static readonly AsyncLocal<Func<CancellationToken, Task>?> AfterReadForTests = new();

    private static async Task<bool> RunAsync<TRows>(
        IApplicationDbContext db,
        Func<CancellationToken, Task<TRows>> read,
        Func<TRows, List<object>, CancellationToken, Task<bool>> stage,
        CancellationToken cancellationToken)
        where TRows : IFactRows<TRows>
    {
        var wrote = false;
        for (var attempt = 1; ; attempt++)
        {
            var rows = await read(cancellationToken);
            if (attempt == 1 && AfterReadForTests.Value is { } afterRead)
            {
                // Cleared first, so the builds the hook's own save runs do not run it again.
                AfterReadForTests.Value = null;
                await afterRead(cancellationToken);
            }
            var touched = new List<object>();
            try
            {
                if (await stage(rows, touched, cancellationToken))
                {
                    await db.SaveChangesAsync(cancellationToken);
                    wrote = true;
                }
            }
            catch (DbUpdateException) when (attempt < RecordReadModelSync.MaxAttempts)
            {
                // Another build of the same record added, rewrote or removed one of these rows first. Nothing of this
                // save was written: forget it and build again on the rows as they are now.
                Forget(db, touched);
                continue;
            }
            finally
            {
                // The rows are not kept tracked between builds: the next build of the record reads them afresh.
                Forget(db, touched);
            }

            // The second look: the record, and everything its rows are made from, read and built again.
            var again = await read(cancellationToken);
            if (again.SameAs(rows))
                return wrote;
            if (attempt >= RecordReadModelSync.MaxAttempts)
            {
                throw new ReportFactsUnsettledException(
                    $"The record changed during each of {RecordReadModelSync.MaxAttempts} builds of its report facts; it is left to be built again.");
            }
        }
    }

    /// <summary>
    /// Stages one table's rows of the record: rows that should not be there are removed, rows that should are added or
    /// rewritten in place. Returns false, staging nothing, when the table already holds exactly the rows wanted.
    /// </summary>
    private static async Task<bool> StageAsync<TFact>(
        IApplicationDbContext db,
        DbSet<TFact> set,
        System.Linq.Expressions.Expression<Func<TFact, bool>> ofRecord,
        IReadOnlyList<TFact> wanted,
        Func<TFact, object> key,
        List<object> touched,
        CancellationToken cancellationToken)
        where TFact : class
    {
        var existing = await set.IgnoreQueryFilters([QueryFilterNames.Agency]).Where(ofRecord).ToListAsync(cancellationToken);
        touched.AddRange(existing);
        if (existing.Count == wanted.Count && existing.ToHashSet().SetEquals(wanted))
            return false;

        var byKey = existing.ToDictionary(key);
        foreach (var row in wanted)
        {
            if (byKey.Remove(key(row), out var current))
            {
                db.CopyValues(current, row);
            }
            else
            {
                set.Add(row);
                touched.Add(row);
            }
        }
        foreach (var stale in byKey.Values)
            set.Remove(stale);
        return true;
    }

    private static Task<bool> StageAreasAsync(
        IApplicationDbContext db, Guid recordId, IReadOnlyList<ReportFactArea> wanted, List<object> touched, CancellationToken cancellationToken) =>
        StageAsync(db, db.ReportFactAreas, f => f.RecordId == recordId, wanted, f => f.LayerId, touched, cancellationToken);

    private static void Forget(IApplicationDbContext db, List<object> touched)
    {
        foreach (var row in touched)
            db.Detach(row);
        touched.Clear();
    }

    // ---------------------------------------------------------------------------------------------
    // Incidents
    // ---------------------------------------------------------------------------------------------

    private static async Task<IncidentRows> ReadIncidentAsync(IApplicationDbContext db, Guid incidentId, CancellationToken cancellationToken)
    {
        // Deleted ones included, so their rows are removed; the jurisdiction filter stays on.
        var incident = await db.Incidents
            .IgnoreQueryFilters([QueryFilterNames.SoftDelete, QueryFilterNames.Agency])
            .AsNoTracking()
            .FirstOrDefaultAsync(i => i.Id == incidentId, cancellationToken);
        if (incident is null || !ReportableRecords.IsReportable(incident))
            return IncidentRows.None;

        var agency = await AgencyFacts.ReadAsync(db, incident.AgencyId, cancellationToken);
        var place = await FactPlace.ReadAsync(db, incident.LocationId, cancellationToken);

        // D3: occurred in the incident's own zone (the agency's when none is recorded); when unknown, the date it was
        // reported (post-MVP item 2), else the date it was entered.
        var entered = AgencyLocal(incident.CreatedAt, agency.TimeZone);
        var occurredLocal = OccurredLocal(incident.OccurredOn, incident.OccurredOnOffsetMinutes, incident.TimeZoneId, agency.TimeZone);
        var occurred = occurredLocal is { } o ? ReportDate.Of(o)
            : OccurredLocal(incident.ReportedOnUtc, incident.ReportedOnOffsetMinutes, incident.TimeZoneId, agency.TimeZone) is { } reported
                ? ReportDate.Of(reported)
                : entered.Date;

        // D3: the day it first left Draft; for one opened before that was recorded, its first approval, else its creation.
        var approvedAtUtc = incident.FirstOpenedAtUtc
            ?? incident.Reviews.Where(r => r.Outcome == ReviewOutcomes.Approved && r.DecidedAtUtc != null)
                .OrderBy(r => r.DecidedAtUtc).Select(r => r.DecidedAtUtc).FirstOrDefault()
            ?? incident.CreatedAt;
        var approved = AgencyLocal(approvedAtUtc, agency.TimeZone);

        var offenses = incident.Offenses
            .GroupBy(o => o.OffenseCode, StringComparer.Ordinal)
            .Select(g => g.First())
            .OrderBy(o => o.OffenseCode, StringComparer.Ordinal)
            .ToList();
        var familyViolence = agency.State.HasTexasNibrsAddendum
            ? TexasFamilyViolence.Evaluate(incident).Effective == true
            // Elsewhere too the officer's own yes or no in the family violence section goes before the relationships (post-MVP item 7), and as
            // there a yes counts only beside an offense that family violence is decided for.
            : incident.FamilyViolenceAnswer switch
            {
                FamilyViolenceAnswers.Yes => offenses.Any(o => NibrsOffenseGroups.IsPersonCrimeOrRobbery(o.OffenseCode)),
                FamilyViolenceAnswers.No => false,
                _ => NibrsOffenseGroups.IsFamilyViolence(
                    offenses.Select(o => o.OffenseCode),
                    incident.Victims.SelectMany(v => v.RelationshipList).Select(r => r.Code)),
            };
        var clearanceDate = incident.ExceptionalClearanceDate is { } cleared ? ReportDate.Of(cleared) : (ReportDate?)null;

        var columns = new IncidentColumnsTemplate
        {
            IncidentId = incident.Id,
            JurisdictionId = incident.JurisdictionId,
            AgencyId = incident.AgencyId,
            RecordNumber = incident.RecordNumber,
            OwningUnitId = incident.OwningUnitId,
            Status = incident.Status.ToString(),
            AwaitingReview = ReviewStatuses.AwaitsApproval(incident.ReviewStatus),
            OccurredDate = occurred.Date,
            OccurredYear = occurred.Year,
            OccurredMonth = occurred.Month,
            OccurredDay = occurred.Day,
            // An exact local midnight is a date entered without a time, as NIBRS DE 3 reads it (IncidentNibrsContext):
            // no hour, so hour-of-day breakdowns get no false spike at 00:00.
            OccurredHour = occurredLocal is { } atHour && !RecordTimeZone.IsTimeNotEntered(atHour) ? atHour.Hour : null,
            OccurredEstimated = occurredLocal is null,
            OccurredAtUtc = incident.OccurredOn is { } at ? AsUtc(at) : null,
            EnteredDate = entered.Date.Date,
            EnteredYear = entered.Date.Year,
            EnteredMonth = entered.Date.Month,
            EnteredDay = entered.Date.Day,
            EnteredHour = entered.Hour,
            EnteredAtUtc = AsUtc(incident.CreatedAt),
            ApprovedDate = approved.Date.Date,
            ApprovedYear = approved.Date.Year,
            ApprovedMonth = approved.Date.Month,
            ApprovedDay = approved.Date.Day,
            ApprovedHour = approved.Hour,
            ApprovedAtUtc = AsUtc(approvedAtUtc),
            LocationId = incident.LocationId,
            AreaZip = place.Zip,
            AreaCity = place.City,
            HundredBlock = place.HundredBlock,
            FamilyViolence = familyViolence,
            ExceptionalClearance = incident.ExceptionalClearance,
            ExceptionalClearanceDate = clearanceDate?.Date,
            ExceptionalClearanceYear = clearanceDate?.Year,
            ExceptionalClearanceMonth = clearanceDate?.Month,
            ExceptionalClearanceDay = clearanceDate?.Day,
        };

        var incidentRow = columns.Apply(new IncidentFact
        {
            ReviewStatus = incident.ReviewStatus,
            HasGroupAOffense = offenses.Any(o => !IsUnfounded(o) && IsGroupA(o.OffenseCode)),
            AllOffensesUnfounded = offenses.Count > 0 && offenses.All(IsUnfounded),
            BiasMotivation = offenses.Any(HasBias),
            FirearmUsed = offenses.Any(UsedFirearm),
            HasCfsNumber = !string.IsNullOrWhiteSpace(incident.CFSNum),
            SourceVersion = incident.Version,
            SourceContentVersion = incident.ContentVersion,
        });

        var offenseRows = offenses
            .Select(o => columns.Apply(new OffenseFact
            {
                OffenseCode = o.OffenseCode,
                FbiCategory = NibrsOffenseGroups.CategoryOf(o.OffenseCode),
                CrimeAgainst = NibrsOffenseGroups.CrimeAgainstOf(o.OffenseCode) ?? string.Empty,
                Attempted = o.AttemptedCompleted == "A",
                Unfounded = IsUnfounded(o),
                LocationType = o.LocationType,
                MethodOfEntry = o.MethodOfEntry,
                FirearmUsed = UsedFirearm(o),
                BiasMotivation = HasBias(o),
                Weapons = Codes(o.WeaponList.Select(w => w.Code)),
                CriminalActivities = Codes(o.CriminalActivityCodes),
            }))
            .ToList();

        var offenseByCode = offenses.ToDictionary(o => o.OffenseCode, StringComparer.Ordinal);
        var victimRows = incident.Victims
            .OrderBy(v => v.Id)
            .SelectMany(v => v.OffenseCodeList
                .Distinct(StringComparer.Ordinal)
                .Where(offenseByCode.ContainsKey)
                .OrderBy(c => c, StringComparer.Ordinal)
                .Select(code => columns.Apply(new VictimFact
                {
                    VictimId = v.Id,
                    OffenseCode = code,
                    FbiCategory = NibrsOffenseGroups.CategoryOf(code),
                    CrimeAgainst = NibrsOffenseGroups.CrimeAgainstOf(code) ?? string.Empty,
                    Attempted = offenseByCode[code].AttemptedCompleted == "A",
                    Unfounded = IsUnfounded(offenseByCode[code]),
                    VictimType = v.VictimType,
                    AgeBand = ReportAgeBands.Of(v.ParsedAge?.Years),
                    Sex = v.Sex,
                    Race = v.Race,
                    Ethnicity = v.Ethnicity,
                    ResidentStatus = v.ResidentStatus,
                    InjuryPresent = v.InjuryCodes.Any(c => c != "N"),
                    RelationshipCategory = ReportRelationshipCategories.Of(v.RelationshipList.Select(r => r.Code)),
                })))
            .ToList();

        var clearanceRows = await ReadClearancesAsync(db, incident, cancellationToken);
        return new IncidentRows(
            [incidentRow], offenseRows, victimRows, clearanceRows, await ReadAreasAsync(db, ReportFactRecordTypes.Incident, incidentId, cancellationToken));
    }

    /// <summary>
    /// D7: one row for each reportable arrest or citation whose link reports it as this incident's arrestee, dated by
    /// that record's own date (DE 42 for an arrest, the issue date for a citation).
    /// </summary>
    private static async Task<List<ClearanceFact>> ReadClearancesAsync(IApplicationDbContext db, Incident incident, CancellationToken cancellationToken)
    {
        var arrests = await (
                from link in db.IncidentArrestLinks.AsNoTracking()
                where link.IncidentId == incident.Id && link.ReportAsArrestee
                join arrest in db.Arrests.IgnoreQueryFilters([QueryFilterNames.SoftDelete, QueryFilterNames.Agency]).AsNoTracking()
                    on link.ArrestId equals arrest.Id
                where !arrest.IsDeleted && arrest.Status != RecordStatus.Draft && arrest.Status != RecordStatus.Voided
                select new { arrest.Id, arrest.ArrestedAt, arrest.ArrestedAtUtc, arrest.ArrestedAtOffsetMinutes, arrest.TimeZoneId })
            .ToListAsync(cancellationToken);
        var citations = await (
                from link in db.IncidentCitationLinks.AsNoTracking()
                where link.IncidentId == incident.Id && link.ReportAsArrestee
                join citation in db.Citations.IgnoreQueryFilters([QueryFilterNames.SoftDelete, QueryFilterNames.Agency]).AsNoTracking()
                    on link.CitationId equals citation.Id
                where !citation.IsDeleted && citation.IsIssued
                select new { citation.Id, citation.IssueDate, citation.IssuedAtUtc, citation.IssuedAtOffsetMinutes, citation.TimeZoneId })
            .ToListAsync(cancellationToken);

        ClearanceFact Row(Guid sourceId, string sourceType, DateTime local)
        {
            var date = ReportDate.Of(local);
            return new ClearanceFact
            {
                IncidentId = incident.Id,
                SourceId = sourceId,
                SourceType = sourceType,
                JurisdictionId = incident.JurisdictionId,
                AgencyId = incident.AgencyId,
                OwningUnitId = incident.OwningUnitId,
                ClearedDate = date.Date,
                ClearedYear = date.Year,
                ClearedMonth = date.Month,
                ClearedDay = date.Day,
            };
        }

        return arrests
            .DistinctBy(a => a.Id)
            .Select(a => Row(a.Id, ReportFactRecordTypes.Arrest, OwnZoneLocal(a.ArrestedAt, a.ArrestedAtUtc, a.ArrestedAtOffsetMinutes, a.TimeZoneId)))
            .Concat(citations
                .DistinctBy(c => c.Id)
                .Select(c => Row(c.Id, ReportFactRecordTypes.Citation, OwnZoneLocal(c.IssueDate, c.IssuedAtUtc, c.IssuedAtOffsetMinutes, c.TimeZoneId))))
            .OrderBy(r => r.SourceId)
            .ToList();
    }

    private static bool IsUnfounded(IncidentOffense offense) => offense.AttemptedCompleted == "U";

    private static bool IsGroupA(string code) => NibrsOffenses.Find(code)?.Group == NibrsOffenseGroup.GroupA;

    /// <summary>A bias motivation other than 88 (none) or 99 (unknown), DE 8A.</summary>
    private static bool HasBias(IncidentOffense offense) => offense.BiasMotivationCodes.Any(c => c is not "88" and not "99");

    /// <summary>NIBRS codes as an offense row keeps them: space-separated, each once, in the order entered; null for none.</summary>
    private static string? Codes(IEnumerable<string> codes)
    {
        var list = codes.Where(c => !string.IsNullOrWhiteSpace(c)).Select(c => c.Trim()).Distinct(StringComparer.Ordinal).ToList();
        return list.Count == 0 ? null : string.Join(' ', list);
    }

    /// <summary>A firearm among DE 13's weapons: 11 to 15.</summary>
    private static bool UsedFirearm(IncidentOffense offense) => offense.WeaponList.Any(w => w.Code is "11" or "12" or "13" or "14" or "15");

    private static DateTime? OccurredLocal(DateTime? occurredOn, short? offsetMinutes, string? timeZoneId, TimeZoneInfo agencyZone)
    {
        if (occurredOn is not { } occurred)
            return null;
        // The offset recorded with the time (#134) rebuilds the wall clock the officer saw; a row not yet backfilled is
        // read in its own zone, or the agency's when it has none, as the 1.7 print reads it.
        if (AgencyLocalTime.FromStored(occurred, offsetMinutes, timeZoneId) is { } stored)
            return stored.Local;
        var zone = RecordTimeZone.Resolve(timeZoneId, agencyZone) ?? agencyZone;
        return AgencyLocalTime.FromUtc(occurred, zone).Local;
    }

    /// <summary>
    /// The date an incident's facts count it on (D3): when it occurred, in its own zone (the agency's for one with none
    /// recorded), else the date it was reported, in the same zone (post-MVP item 2), else the agency-local date it was
    /// entered. For an incident with no facts yet, a draft, so a rule about what its facts will say reads the date they
    /// will give it (the owner's ruling of 4 December: public tables only for a period whose blotters have all closed,
    /// <c>PublicPeriods</c>).
    /// </summary>
    internal static DateOnly OccurredDateOf(
        DateTime? occurredOn, short? offsetMinutes, DateTime? reportedOn, short? reportedOffsetMinutes, string? timeZoneId,
        DateTime createdAt, TimeZoneInfo agencyZone) =>
        OccurredLocal(occurredOn, offsetMinutes, timeZoneId, agencyZone) is { } local ? ReportDate.Of(local).Date
        : OccurredLocal(reportedOn, reportedOffsetMinutes, timeZoneId, agencyZone) is { } reported ? ReportDate.Of(reported).Date
        : AgencyLocal(createdAt, agencyZone).Date.Date;

    /// <summary>The date an arrest's facts count it on (D3): its date in its own zone (#134), as <see cref="OccurredDateOf"/> for an incident.</summary>
    internal static DateOnly ArrestDateOf(DateTime arrestedAt, DateTime? arrestedAtUtc, short? offsetMinutes, string? timeZoneId, TimeZoneInfo agencyZone) =>
        ReportDate.Of(OwnZoneTime(arrestedAt, arrestedAtUtc, offsetMinutes, timeZoneId, timeUnknown: false, agencyZone).Local).Date;

    /// <summary>The date a citation's facts count it on (D3): the one it was issued on, read as an arrest's is.</summary>
    internal static DateOnly IssueDateOf(DateTime issueDate, DateTime? issuedAtUtc, short? offsetMinutes, string? timeZoneId, TimeZoneInfo agencyZone) =>
        ArrestDateOf(issueDate, issuedAtUtc, offsetMinutes, timeZoneId, agencyZone);

    // ---------------------------------------------------------------------------------------------
    // Arrests
    // ---------------------------------------------------------------------------------------------

    private static async Task<ArrestRows> ReadArrestAsync(IApplicationDbContext db, Guid arrestId, CancellationToken cancellationToken)
    {
        var arrest = await db.Arrests
            .IgnoreQueryFilters([QueryFilterNames.SoftDelete, QueryFilterNames.Agency])
            .AsNoTracking()
            .FirstOrDefaultAsync(a => a.Id == arrestId, cancellationToken);
        if (arrest is null || !ReportableRecords.IsReportable(arrest))
            return ArrestRows.None;

        var agency = await AgencyFacts.ReadAsync(db, arrest.AgencyId, cancellationToken);
        var place = await FactPlace.ReadAsync(db, arrest.LocationId, cancellationToken);
        var time = OwnZoneTime(arrest.ArrestedAt, arrest.ArrestedAtUtc, arrest.ArrestedAtOffsetMinutes, arrest.TimeZoneId, arrest.ArrestedAtTimeUnknown, agency.TimeZone);
        var local = time.Local;
        var date = ReportDate.Of(local);
        var dateOfBirth = await db.ArrestNameSnapshots.IgnoreQueryFilters([QueryFilterNames.Agency]).AsNoTracking()
            .Where(s => s.ArrestId == arrestId)
            .Select(s => s.DateOfBirth)
            .FirstOrDefaultAsync(cancellationToken);
        var charges = await ChargesAsync(db, db.ArrestChargeLinks.Where(l => l.ArrestId == arrestId).Select(l => l.ChargeId), agency.State, cancellationToken);
        var mostSerious = MostSerious.Of(charges, arrest.NibrsArrestOffenseCode, agency.State);

        ArrestFactColumns Fill(ArrestFactColumns row) => row with
        {
            ArrestId = arrest.Id,
            JurisdictionId = arrest.JurisdictionId,
            AgencyId = arrest.AgencyId,
            RecordNumber = arrest.RecordNumber,
            OwningUnitId = arrest.OwningUnitId,
            Status = arrest.Status.ToString(),
            ArrestDate = date.Date,
            ArrestYear = date.Year,
            ArrestMonth = date.Month,
            ArrestDay = date.Day,
            ArrestHour = time.TimeUnknown ? null : local.Hour,
            ArrestedAtUtc = time.Utc,
            ArrestType = arrest.NibrsTypeOfArrest,
            NibrsArrestOffenseCode = arrest.NibrsArrestOffenseCode,
            MostSeriousChargeId = mostSerious?.Id,
            MostSeriousLevel = mostSerious?.Level,
            MostSeriousNibrsCode = mostSerious?.NibrsCode,
            PersonNameId = arrest.NameId,
            AgeBand = AgeBandAt(dateOfBirth, local, arrest.NibrsAge),
            Sex = arrest.NibrsSex,
            Race = arrest.NibrsRace,
            Ethnicity = arrest.NibrsEthnicity,
            LocationId = arrest.LocationId,
            AreaZip = place.Zip,
            AreaCity = place.City,
            HundredBlock = place.HundredBlock,
            ChargeCount = charges.Count,
        };

        var arrestRow = (ArrestFact)Fill(new ArrestFact
        {
            SourceVersion = arrest.Version,
            SourceContentVersion = arrest.ContentVersion,
        });
        var chargeRows = charges
            .Select(c => (ArrestChargeFact)Fill(new ArrestChargeFact
            {
                ChargeId = c.Id,
                Level = c.Level,
                NibrsCode = c.NibrsCode,
                FbiCategory = c.NibrsCode is { } code ? NibrsOffenseGroups.CategoryOf(code) : null,
                CrimeAgainst = c.CrimeAgainst,
                DpsOffenseCode = agency.State.HasDpsOffenseCodeList ? c.DpsOffenseCode : null,
            }))
            .ToList();
        return new ArrestRows([arrestRow], chargeRows, await ReadAreasAsync(db, ReportFactRecordTypes.Arrest, arrestId, cancellationToken));
    }

    // ---------------------------------------------------------------------------------------------
    // Citations
    // ---------------------------------------------------------------------------------------------

    private static async Task<CitationRows> ReadCitationAsync(IApplicationDbContext db, Guid citationId, CancellationToken cancellationToken)
    {
        var citation = await db.Citations
            .IgnoreQueryFilters([QueryFilterNames.SoftDelete, QueryFilterNames.Agency])
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == citationId, cancellationToken);
        if (citation is null || !ReportableRecords.IsReportable(citation))
            return CitationRows.None;

        var agency = await AgencyFacts.ReadAsync(db, citation.AgencyId, cancellationToken);
        var place = await FactPlace.ReadAsync(db, citation.LocationId, cancellationToken);
        var time = OwnZoneTime(citation.IssueDate, citation.IssuedAtUtc, citation.IssuedAtOffsetMinutes, citation.TimeZoneId, citation.IssuedAtTimeUnknown, agency.TimeZone);
        var local = time.Local;
        var date = ReportDate.Of(local);
        var dateOfBirth = await db.CitationNameSnapshots.IgnoreQueryFilters([QueryFilterNames.Agency]).AsNoTracking()
            .Where(s => s.CitationId == citationId)
            .Select(s => s.DateOfBirth)
            .FirstOrDefaultAsync(cancellationToken);
        var officer = await db.CitationOfficerProfiles.IgnoreQueryFilters([QueryFilterNames.Agency]).AsNoTracking()
            .Where(o => o.CitationId == citationId)
            .Select(o => new { o.SourceNameId, o.BadgeOrIdentifier })
            .FirstOrDefaultAsync(cancellationToken);
        var charges = await ChargesAsync(db, db.CitationChargeLinks.Where(l => l.CitationId == citationId).Select(l => l.ChargeId), agency.State, cancellationToken);

        CitationFactColumns Fill(CitationFactColumns row) => row with
        {
            CitationId = citation.Id,
            JurisdictionId = citation.JurisdictionId,
            AgencyId = citation.AgencyId,
            RecordNumber = citation.RecordNumber,
            OwningUnitId = citation.OwningUnitId,
            Status = citation.Status.ToString(),
            IssueDate = date.Date,
            IssueYear = date.Year,
            IssueMonth = date.Month,
            IssueDay = date.Day,
            IssueHour = time.TimeUnknown ? null : local.Hour,
            IssuedAtUtc = time.Utc,
            CourtId = citation.CourtId,
            OfficerKey = OfficerKey(officer?.SourceNameId, officer?.BadgeOrIdentifier),
            PersonNameId = citation.DefendantNameId,
            AgeBand = AgeBandAt(dateOfBirth, local, citation.NibrsAge),
            Sex = citation.NibrsSex,
            Race = citation.NibrsRace,
            Ethnicity = citation.NibrsEthnicity,
            LocationId = citation.LocationId,
            AreaZip = place.Zip,
            AreaCity = place.City,
            HundredBlock = place.HundredBlock,
            ViolationCount = charges.Count,
        };

        var citationRow = (CitationFact)Fill(new CitationFact
        {
            SourceVersion = citation.Version,
            SourceContentVersion = citation.ContentVersion,
        });
        var violationRows = charges
            .Select(c => (ViolationFact)Fill(new ViolationFact
            {
                ChargeId = c.Id,
                Level = c.Level,
                NibrsCode = c.NibrsCode,
                FbiCategory = c.NibrsCode is { } code ? NibrsOffenseGroups.CategoryOf(code) : null,
                CrimeAgainst = c.CrimeAgainst,
                DpsOffenseCode = agency.State.HasDpsOffenseCodeList ? c.DpsOffenseCode : null,
            }))
            .ToList();
        return new CitationRows([citationRow], violationRows, await ReadAreasAsync(db, ReportFactRecordTypes.Citation, citationId, cancellationToken));
    }

    // ---------------------------------------------------------------------------------------------
    // Areas
    // ---------------------------------------------------------------------------------------------

    /// <summary>
    /// The areas the record is stamped in (roadmap 1.12, D24), one for each of the agency's layers. The save of a record stamps it before it asks for
    /// its facts, and the job that stamps records later queues them for theirs (<c>ReportStampWork</c>).
    /// </summary>
    private static async Task<List<ReportFactArea>> ReadAreasAsync(
        IApplicationDbContext db, string recordType, Guid recordId, CancellationToken cancellationToken) =>
        (await db.ReportAreaStamps.IgnoreQueryFilters([QueryFilterNames.Agency]).AsNoTracking()
            .Where(s => s.OwnerType == recordType && s.OwnerId == recordId)
            .OrderBy(s => s.LayerId)
            .Select(s => new { s.LayerId, s.JurisdictionId, s.AgencyId, s.AreaCode, s.Method, s.Retro })
            .ToListAsync(cancellationToken))
        .ConvertAll(s => new ReportFactArea
        {
            RecordId = recordId,
            LayerId = s.LayerId,
            RecordType = recordType,
            JurisdictionId = s.JurisdictionId,
            AgencyId = s.AgencyId,
            AreaCode = AreaKeys.Code(s.AreaCode),
            Method = s.Method,
            Retro = s.Retro,
        });

    /// <summary>
    /// D16: the officer's name record, else the badge or identifier trimmed and upper-cased, else null ("Not recorded").
    /// The typed name is never a key, so two spellings of one officer with one badge are one row.
    /// </summary>
    internal static string? OfficerKey(Guid? sourceNameId, string? badgeOrIdentifier)
    {
        if (sourceNameId is { } nameId)
            return "name:" + nameId.ToString("D");
        var badge = badgeOrIdentifier?.Trim().ToUpperInvariant();
        return string.IsNullOrEmpty(badge) ? null : "badge:" + badge;
    }

    // ---------------------------------------------------------------------------------------------
    // Cases
    // ---------------------------------------------------------------------------------------------

    private static async Task<CaseRows> ReadCaseAsync(IApplicationDbContext db, Guid caseId, CancellationToken cancellationToken)
    {
        var source = await db.Cases
            .IgnoreQueryFilters([QueryFilterNames.SoftDelete, QueryFilterNames.Agency])
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == caseId, cancellationToken);
        if (source is null || source.IsDeleted)
            return CaseRows.None;

        // D2: a case counts while its incident is neither voided nor deleted.
        var incident = await db.Incidents
            .IgnoreQueryFilters([QueryFilterNames.SoftDelete, QueryFilterNames.Agency])
            .AsNoTracking()
            .Where(i => i.Id == source.IncidentId)
            .Select(i => new { i.RecordNumber, i.OwningUnitId, i.IsDeleted, i.Status })
            .FirstOrDefaultAsync(cancellationToken);
        if (incident is null || incident.IsDeleted || incident.Status is RecordStatus.Voided or RecordStatus.Draft)
            return CaseRows.None;

        var agency = await AgencyFacts.ReadAsync(db, source.AgencyId, cancellationToken);
        var progress = await CaseActivityClock.ReadAsync(db, source, cancellationToken);
        var filing = await CaseFilingClock.ReadAsync(db, source, cancellationToken);
        var firstActivity = source.AssignedAtUtc is { } assignedAt
            ? await db.CaseActivities.AsNoTracking()
                .IgnoreQueryFilters([QueryFilterNames.Agency])
                .Where(a => a.CaseId == caseId && a.StruckOnUtc == null && a.PerformedOnUtc >= assignedAt)
                .OrderBy(a => a.PerformedOnUtc)
                .Select(a => (DateTime?)a.PerformedOnUtc)
                .FirstOrDefaultAsync(cancellationToken)
            : null;

        var opened = AgencyLocal(source.OpenedAtUtc, agency.TimeZone).Date;
        var assigned = source.AssignedAtUtc is { } a1 ? AgencyLocal(a1, agency.TimeZone).Date : (ReportDate?)null;
        var closed = source.ClosedAtUtc is { } c1 ? AgencyLocal(c1, agency.TimeZone).Date : (ReportDate?)null;

        var row = new CaseFact
        {
            CaseId = source.Id,
            IncidentId = source.IncidentId,
            JurisdictionId = source.JurisdictionId,
            AgencyId = source.AgencyId,
            IncidentRecordNumber = incident.RecordNumber,
            OwningUnitId = incident.OwningUnitId,
            Status = source.Status.ToString(),
            Disposition = source.Disposition,
            AssignedUnitId = source.AssignedUnitId,
            InvestigatorUserId = source.PrimaryInvestigatorUserId,
            OpenedDate = opened.Date,
            OpenedYear = opened.Year,
            OpenedMonth = opened.Month,
            OpenedDay = opened.Day,
            AssignedDate = assigned?.Date,
            AssignedYear = assigned?.Year,
            AssignedMonth = assigned?.Month,
            AssignedDay = assigned?.Day,
            ClosedDate = closed?.Date,
            ClosedYear = closed?.Year,
            ClosedMonth = closed?.Month,
            ClosedDay = closed?.Day,
            StatusChangedDate = AgencyLocal(source.StatusChangedAtUtc, agency.TimeZone).Date.Date,
            LastActivityDate = progress.LastActivityAtUtc is { } last ? AgencyLocal(last, agency.TimeZone).Date.Date : null,
            FirstActivityDate = firstActivity is { } first ? AgencyLocal(first, agency.TimeZone).Date.Date : null,
            OpenTaskCount = progress.OpenTaskCount,
            NextTaskDueOn = progress.NextTaskDueOn,
            ScreeningDecision = source.ScreeningDecision,
            SolvabilityFactorCount = string.IsNullOrWhiteSpace(progress.SolvabilityFactors)
                ? 0
                : progress.SolvabilityFactors.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Length,
            LatestFilingStatus = filing.LatestStatus,
            SourceVersion = source.Version,
        };
        return new CaseRows([row]);
    }

    // ---------------------------------------------------------------------------------------------
    // Shared reads
    // ---------------------------------------------------------------------------------------------

    /// <summary>A charge as a fact row keeps it: its level (D8) and its NIBRS mapping, never its typed text.</summary>
    internal sealed record FactCharge(Guid Id, string? Level, int? LevelRank, string? NibrsCode, string? CrimeAgainst, string? DpsOffenseCode, string OffenseName);

    private static async Task<List<FactCharge>> ChargesAsync(
        IApplicationDbContext db, IQueryable<Guid> chargeIds, StateProfile state, CancellationToken cancellationToken)
    {
        var charges = await db.Charges
            .IgnoreQueryFilters([QueryFilterNames.SoftDelete, QueryFilterNames.Agency])
            .AsNoTracking()
            .Where(c => chargeIds.Contains(c.Id))
            .Select(c => new { c.Id, c.OffenseLevel, c.ChargeLevel, c.UcrCode, c.CrimeAgainst, c.DpsOffenseCode, c.OffenseName })
            .ToListAsync(cancellationToken);
        return charges
            .Select(c => new FactCharge(
                c.Id,
                state.HasTexasOffenseLevels && c.OffenseLevel is { } level ? level.ToDpsCode() : Blank(c.ChargeLevel),
                state.HasTexasOffenseLevels && c.OffenseLevel is { } rank ? (int)rank : null,
                Blank(c.UcrCode),
                Blank(c.CrimeAgainst),
                Blank(c.DpsOffenseCode),
                c.OffenseName))
            .OrderBy(c => c.Id)
            .ToList();
    }

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    /// <summary>
    /// The age band of the person at the event (D33): their age from the record's own copy of the person's date of birth,
    /// else the NIBRS age entered on the record.
    /// </summary>
    private static string AgeBandAt(DateTime? dateOfBirth, DateTime eventLocal, string? nibrsAge)
    {
        if (PersonAge.On(dateOfBirth, eventLocal) is { } years)
            return ReportAgeBands.Of(years);
        if (!string.IsNullOrWhiteSpace(nibrsAge) && NibrsAge.TryParse(nibrsAge, allowInfantCodes: true, out var age, out _) && age is not null)
            return ReportAgeBands.Of(age.Years);
        return ReportAgeBands.Unknown;
    }

    /// <summary>A record's own wall-clock time (#134): its UTC instant and offset when recorded, else its old wall-clock column.</summary>
    private static DateTime OwnZoneLocal(DateTime wallClock, DateTime? utc, short? offsetMinutes, string? timeZoneId) =>
        AgencyLocalTime.FromStored(utc, offsetMinutes, timeZoneId)?.Local ?? DateTime.SpecifyKind(wallClock, DateTimeKind.Unspecified);

    private readonly record struct OwnTime(DateTime Local, DateTime Utc, bool TimeUnknown);

    /// <summary>
    /// An arrest's or citation's time in its own zone (#134). A row the startup backfill (<c>RecordTimeBackfill</c>) has
    /// not reached is read as the backfill will fill it: its wall clock in its own zone, else the agency's, with a
    /// midnight time "not entered". The backfill writes with <c>ExecuteUpdate</c> and raises no event, so the rows it
    /// fills must already be what a build after it writes.
    /// </summary>
    private static OwnTime OwnZoneTime(DateTime wallClock, DateTime? utc, short? offsetMinutes, string? timeZoneId, bool timeUnknown, TimeZoneInfo agencyZone)
    {
        if (utc is not null && timeZoneId is not null && AgencyLocalTime.FromStored(utc, offsetMinutes, timeZoneId) is { } stored)
            return new OwnTime(stored.Local, stored.Utc, timeUnknown);
        var read = AgencyLocalTime.FromLocal(wallClock, RecordTimeZone.Resolve(timeZoneId, agencyZone) ?? agencyZone);
        return new OwnTime(read.Local, read.Utc, RecordTimeZone.IsTimeNotEntered(wallClock));
    }

    private readonly record struct AgencyMoment(ReportDate Date, int Hour);

    private static AgencyMoment AgencyLocal(DateTime utc, TimeZoneInfo zone)
    {
        var local = AgencyLocalTime.FromUtc(AsUtc(utc), zone).Local;
        return new AgencyMoment(ReportDate.Of(local), local.Hour);
    }

    private static DateTime AsUtc(DateTime value) =>
        value.Kind == DateTimeKind.Local ? value.ToUniversalTime() : DateTime.SpecifyKind(value, DateTimeKind.Utc);

    /// <summary>The settings a fact row is shaped by: the agency's zone (agency-local dates) and its state (D5, D8).</summary>
    private sealed record AgencyFacts(TimeZoneInfo TimeZone, StateProfile State)
    {
        public static async Task<AgencyFacts> ReadAsync(IApplicationDbContext db, Guid agencyId, CancellationToken cancellationToken)
        {
            // An event raised in one agency's save can name another agency's record: settings carry no agency filter, so the
            // named agency's own are read.
            var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
            return new AgencyFacts(AgencyTimeZone.FromConfigValue(settings.Effective(ConfigurationKeys.TimeZoneId)), settings.State);
        }
    }

    /// <summary>Where a record happened, as the facts keep it (D6, D42): the area keys and the hundred block.</summary>
    private sealed record FactPlace(string? Zip, string? City, string? HundredBlock)
    {
        private static readonly FactPlace Nowhere = new(null, null, null);

        public static async Task<FactPlace> ReadAsync(IApplicationDbContext db, Guid? locationId, CancellationToken cancellationToken)
        {
            if (locationId is not { } id)
                return Nowhere;
            var location = await db.Locations.IgnoreQueryFilters([QueryFilterNames.SoftDelete]).AsNoTracking()
                .Where(l => l.Id == id)
                .Select(l => new
                {
                    l.Zip, l.City, l.StreetNumber, l.PreDirectionId, l.StreetAddress, l.StreetTypeId, l.PostDirectionId,
                    l.CrossPreDirectionId, l.CrossStreetName, l.CrossStreetTypeId, l.CrossPostDirectionId,
                })
                .FirstOrDefaultAsync(cancellationToken);
            if (location is null)
                return Nowhere;

            var labelIds = new[]
                {
                    location.PreDirectionId, location.StreetTypeId, location.PostDirectionId,
                    location.CrossPreDirectionId, location.CrossStreetTypeId, location.CrossPostDirectionId,
                }
                .OfType<Guid>()
                .Distinct()
                .ToList();
            var labels = labelIds.Count == 0
                ? new Dictionary<Guid, string>()
                : await db.PicklistItems.IgnoreQueryFilters([QueryFilterNames.Agency]).AsNoTracking()
                    .Where(p => labelIds.Contains(p.Id))
                    .ToDictionaryAsync(p => p.Id, p => p.Label, cancellationToken);
            string? Label(Guid? labelId) => labelId is { } l && labels.TryGetValue(l, out var label) ? label : null;

            // Street parts only: a place known by its name, its description or its coordinates has no masked location (1.12, D24).
            return new FactPlace(
                AreaKeys.Zip(location.Zip),
                AreaKeys.City(location.City),
                location.CrossStreetName is { } cross
                    ? Domain.Common.HundredBlock.MaskIntersection(
                        (Label(location.PreDirectionId), location.StreetAddress, Label(location.StreetTypeId), Label(location.PostDirectionId)),
                        (Label(location.CrossPreDirectionId), cross, Label(location.CrossStreetTypeId), Label(location.CrossPostDirectionId)))
                    : Domain.Common.HundredBlock.Mask(
                        location.StreetNumber, Label(location.PreDirectionId), location.StreetAddress,
                        Label(location.StreetTypeId), Label(location.PostDirectionId)));
        }
    }

    /// <summary>
    /// The incident columns every incident, offense and victim row of one incident shares, copied onto each: the rows of
    /// one incident always agree on them.
    /// </summary>
    private sealed record IncidentColumnsTemplate : IncidentFactColumns
    {
        public T Apply<T>(T row) where T : IncidentFactColumns => (T)(((IncidentFactColumns)row) with
        {
            IncidentId = IncidentId,
            JurisdictionId = JurisdictionId,
            AgencyId = AgencyId,
            RecordNumber = RecordNumber,
            OwningUnitId = OwningUnitId,
            Status = Status,
            AwaitingReview = AwaitingReview,
            OccurredDate = OccurredDate,
            OccurredYear = OccurredYear,
            OccurredMonth = OccurredMonth,
            OccurredDay = OccurredDay,
            OccurredHour = OccurredHour,
            OccurredEstimated = OccurredEstimated,
            OccurredAtUtc = OccurredAtUtc,
            EnteredDate = EnteredDate,
            EnteredYear = EnteredYear,
            EnteredMonth = EnteredMonth,
            EnteredDay = EnteredDay,
            EnteredHour = EnteredHour,
            EnteredAtUtc = EnteredAtUtc,
            ApprovedDate = ApprovedDate,
            ApprovedYear = ApprovedYear,
            ApprovedMonth = ApprovedMonth,
            ApprovedDay = ApprovedDay,
            ApprovedHour = ApprovedHour,
            ApprovedAtUtc = ApprovedAtUtc,
            LocationId = LocationId,
            AreaZip = AreaZip,
            AreaCity = AreaCity,
            HundredBlock = HundredBlock,
            FamilyViolence = FamilyViolence,
            ExceptionalClearance = ExceptionalClearance,
            ExceptionalClearanceDate = ExceptionalClearanceDate,
            ExceptionalClearanceYear = ExceptionalClearanceYear,
            ExceptionalClearanceMonth = ExceptionalClearanceMonth,
            ExceptionalClearanceDay = ExceptionalClearanceDay,
        });
    }

    // ---------------------------------------------------------------------------------------------
    // The rows of one record, compared by value
    // ---------------------------------------------------------------------------------------------

    private interface IFactRows<in TSelf>
    {
        bool SameAs(TSelf other);
    }

    private sealed record IncidentRows(
        IReadOnlyList<IncidentFact> Incident,
        IReadOnlyList<OffenseFact> Offenses,
        IReadOnlyList<VictimFact> Victims,
        IReadOnlyList<ClearanceFact> Clearances,
        IReadOnlyList<ReportFactArea> Areas) : IFactRows<IncidentRows>
    {
        public static IncidentRows None => new([], [], [], [], []);

        public bool SameAs(IncidentRows other) =>
            Incident.SequenceEqual(other.Incident) && Offenses.SequenceEqual(other.Offenses)
            && Victims.SequenceEqual(other.Victims) && Clearances.SequenceEqual(other.Clearances) && Areas.SequenceEqual(other.Areas);
    }

    private sealed record ArrestRows(
        IReadOnlyList<ArrestFact> Arrest, IReadOnlyList<ArrestChargeFact> Charges, IReadOnlyList<ReportFactArea> Areas) : IFactRows<ArrestRows>
    {
        public static ArrestRows None => new([], [], []);

        public bool SameAs(ArrestRows other) =>
            Arrest.SequenceEqual(other.Arrest) && Charges.SequenceEqual(other.Charges) && Areas.SequenceEqual(other.Areas);
    }

    private sealed record CitationRows(
        IReadOnlyList<CitationFact> Citation, IReadOnlyList<ViolationFact> Violations, IReadOnlyList<ReportFactArea> Areas) : IFactRows<CitationRows>
    {
        public static CitationRows None => new([], [], []);

        public bool SameAs(CitationRows other) =>
            Citation.SequenceEqual(other.Citation) && Violations.SequenceEqual(other.Violations) && Areas.SequenceEqual(other.Areas);
    }

    private sealed record CaseRows(IReadOnlyList<CaseFact> Case) : IFactRows<CaseRows>
    {
        public static CaseRows None => new([]);

        public bool SameAs(CaseRows other) => Case.SequenceEqual(other.Case);
    }
}

/// <summary>
/// The area keys a fact row is grouped by (D6), the same for every spelling of one area: a ZIP code by its five digits
/// ("78701-1234", "787011234" and "78701 " are "78701"), anything else trimmed and upper-cased; a city with its spaces collapsed and
/// upper-cased ("Austin" and "AUSTIN " are "AUSTIN"); an area of a layer by its code, upper-cased (1.12, D24).
/// </summary>
internal static class AreaKeys
{
    public static string? Zip(string? zip)
    {
        var text = zip?.Trim();
        if (string.IsNullOrEmpty(text))
            return null;
        // Five digits, alone or followed by a separator, or nine digits (a ZIP+4 typed without its hyphen).
        if (text.Length >= 5 && text.Take(5).All(char.IsAsciiDigit)
            && (text.Length == 5 || !char.IsAsciiDigit(text[5]) || (text.Length == 9 && text.All(char.IsAsciiDigit))))
            return text[..5];
        return text.ToUpperInvariant();
    }

    public static string? City(string? city)
    {
        var words = city?.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) ?? [];
        return words.Length == 0 ? null : string.Join(' ', words).ToUpperInvariant();
    }

    public static string? Code(string? code) => string.IsNullOrWhiteSpace(code) ? null : code.Trim().ToUpperInvariant();
}

/// <summary>
/// D8: the charge an arrest is counted under. Among the charges whose NIBRS mapping is the arrest offense recorded for
/// NIBRS (DE 45), the one with the highest level; otherwise the highest level under the state's level order (Texas's
/// capital felony down to Class C); otherwise none ("Most serious not decided"). Ties at one level are broken by the
/// catalog's offense name, then the charge's id, so every build picks the same charge.
/// </summary>
internal static class MostSerious
{
    public static ReportFactBuilder.FactCharge? Of(IReadOnlyList<ReportFactBuilder.FactCharge> charges, string? nibrsArrestOffense, StateProfile state)
    {
        if (!string.IsNullOrWhiteSpace(nibrsArrestOffense))
        {
            var mapped = charges.Where(c => string.Equals(c.NibrsCode, nibrsArrestOffense, StringComparison.Ordinal)).ToList();
            if (mapped.Count == 1)
                return mapped[0];
            if (Highest(mapped) is { } chosen)
                return chosen;
        }
        return state.HasTexasOffenseLevels ? Highest(charges) : null;
    }

    /// <summary>The charge of the most serious known level (a lower <c>OffenseLevel</c> is more serious); null when no level is known.</summary>
    private static ReportFactBuilder.FactCharge? Highest(IEnumerable<ReportFactBuilder.FactCharge> charges) =>
        charges.Where(c => c.LevelRank is not null)
            .OrderBy(c => c.LevelRank)
            .ThenBy(c => c.OffenseName, StringComparer.Ordinal)
            .ThenBy(c => c.Id)
            .FirstOrDefault();
}

/// <summary>Which records the facts hold (D2): only reportable ones.</summary>
internal static class ReportableRecords
{
    /// <summary>An incident that has left Draft and is neither voided nor deleted.</summary>
    public static bool IsReportable(Incident incident) =>
        !incident.IsDeleted && incident.Status is not (RecordStatus.Draft or RecordStatus.Voided);

    /// <summary>
    /// An arrest past Draft that is neither voided nor deleted: as an incident, a voided arrest counts nowhere (no command
    /// voids one today; spec 1.21, Review, PR 3, item 18).
    /// </summary>
    public static bool IsReportable(Arrest arrest) =>
        !arrest.IsDeleted && arrest.Status is not (RecordStatus.Draft or RecordStatus.Voided);

    /// <summary>An issued citation that is not deleted.</summary>
    public static bool IsReportable(Citation citation) => !citation.IsDeleted && citation.IsIssued;
}

/// <summary>
/// A build of a record's facts gave up because the record was saved during each of its attempts. Its own type, so the
/// worker leaves the record queued and the projector's event goes to the outbox.
/// </summary>
internal sealed class ReportFactsUnsettledException(string message) : InvalidOperationException(message);
