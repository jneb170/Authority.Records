using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Incidents.Nibrs;
using Modules.Records.Application.Nibrs.Reports;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Shared.Infrastructure.Persistence;

namespace Modules.Records.UI.Demo;

/// <summary>
/// NIBRS report states on seeded incidents (roadmap 1.2 PR 9), so the NIBRS work queue has work in it and the incident
/// pages' Report status panels show each status. It records what a records clerk would have recorded by hand (1.2's manual
/// acceptance, for reports keyed into the state's portal; a report a 1.15 submission sends is accepted from the state's
/// answer instead), dated from the seeding day:
/// <list type="bullet">
/// <item>the Lantern Hill Park narcotics report, accepted as it stands (Accepted, so not in the queue);</item>
/// <item>the Cottonbell Pharmacy burglary, accepted before its method of entry was corrected to forced (the Offense segment
/// changed: resubmit);</item>
/// <item>the Brass Finch Pub assault, accepted before the victim's laceration was recorded (the Victim segment changed:
/// resubmit);</item>
/// <item>the Cedar Elm Library trespass, first classified as a burglary (staff took the man who stayed in the building
/// after closing for someone hiding to steal) and accepted so, then reclassified as criminal trespass, a Group B offense,
/// once the officer found he meant no theft: the incident reports no Group A offense, and the state must be asked to
/// delete its report (deletion needed).</item>
/// </list>
/// Each accepted report is the incident's report as the projection builds it now, with the one difference its story
/// names, and its status comes from the domain (<see cref="NibrsReportState.ApplyCurrent"/>), as the tracker sets it.
/// No record is changed: only the report states are added.
/// <para>
/// Runs on every start and is idempotent, so a database seeded before it (a manual deploy does not reset the demo) gets
/// the states too: an incident that has a report state already, of any status, is left alone, so a visitor's recorded
/// acceptance or deletion is kept until the nightly reset; so is an incident whose data no longer fits its story (a
/// visitor's edit) and one that is not there.
/// </para>
/// </summary>
internal static class DemoNibrsReports
{
    /// <summary>One incident's report as the state accepted it.</summary>
    /// <param name="AcceptedDaysAgo">The agency date the state accepted it, in days before the seeding day.</param>
    /// <param name="ChangedAgo">When the record changed since, before the seeding time (null when it has not).</param>
    /// <param name="Accepted">The report as accepted, from the incident's current one; null when the incident no longer fits.</param>
    private sealed record Story(
        string IncidentNum,
        int AcceptedDaysAgo,
        TimeSpan? ChangedAgo,
        Func<Seeding, Incident, NibrsCheckContext, NibrsReportAssessment, Task<NibrsIncidentReport?>> Accepted);

    /// <summary>The narcotics report's acceptance, in days before the seeding day: the day the state answered the demo's first submission (<see cref="DemoNibrsSubmissions"/>).</summary>
    internal const int NarcoticsAcceptedDaysAgo = 12;

    private static readonly Story[] Stories =
    [
        new("26-004102", AcceptedDaysAgo: NarcoticsAcceptedDaysAgo, ChangedAgo: null, (_, _, _, current) => Task.FromResult(AsSeeded(current))),
        new("26-004512", AcceptedDaysAgo: 1, ChangedAgo: TimeSpan.FromHours(6), (_, _, _, current) => Task.FromResult(BeforeEntryCorrected(current))),
        new("26-004530", AcceptedDaysAgo: 2, ChangedAgo: TimeSpan.FromHours(5), (_, _, _, current) => Task.FromResult(BeforeInjuryRecorded(current))),
        new("26-004421", AcceptedDaysAgo: 7, ChangedAgo: TimeSpan.FromDays(2), (seeding, incident, context, current) => seeding.BeforeReclassifiedAsync(incident, context, current)),
    ];

    public static async Task EnsureSafelyAsync(IServiceProvider sp, AppDbContext db, Guid jurisdictionId, Guid agencyId, ILogger logger)
    {
        Guid userId;
        try
        {
            userId = sp.GetRequiredService<ITenantProvider>().GetUserId();
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Demo dataset: no acting user for the NIBRS report states.");
            return;
        }

        var seeding = new Seeding(db, jurisdictionId, agencyId, userId);
        foreach (var story in Stories)
        {
            try
            {
                await seeding.AcceptAsync(story);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Demo dataset: could not record the NIBRS report state of incident {IncidentNum}.", story.IncidentNum);
            }
            finally
            {
                db.ChangeTracker.Clear();
            }
        }
    }

    /// <summary>The narcotics report as it stands, while it still reports the seeded marijuana and pipe (35A, 35B) only.</summary>
    private static NibrsIncidentReport? AsSeeded(NibrsReportAssessment current) =>
        current.Report is NibrsIncidentReport now && now.Offenses.Select(o => o.OffenseCode).SequenceEqual(["35A", "35B"])
            ? now
            : null;

    /// <summary>The burglary's report before its method of entry (DE 11) was corrected from no force to forced.</summary>
    private static NibrsIncidentReport? BeforeEntryCorrected(NibrsReportAssessment current) =>
        current.Report is NibrsIncidentReport now && now.Offenses.Any(o => o.OffenseCode == "220" && o.MethodOfEntry == "F")
            ? now with { Offenses = now.Offenses.Select(o => o.OffenseCode == "220" ? o with { MethodOfEntry = "N" } : o).ToList() }
            : null;

    /// <summary>The assault's report before the victim's apparent minor injury (DE 33 M) was recorded: none (N).</summary>
    private static NibrsIncidentReport? BeforeInjuryRecorded(NibrsReportAssessment current) =>
        current.Report is NibrsIncidentReport now && now.Victims.Any(v => v.SequenceNumber == 1 && v.Injuries.SequenceEqual(["M"]))
            ? now with { Victims = now.Victims.Select(v => v.SequenceNumber == 1 ? v with { Injuries = ["N"] } : v).ToList() }
            : null;

    private sealed class Seeding(AppDbContext db, Guid jurisdictionId, Guid agencyId, Guid userId)
    {
        private readonly DateTime _now = DateTime.UtcNow;

        public async Task AcceptAsync(Story story)
        {
            var incident = await db.Incidents.AsNoTracking()
                .FirstOrDefaultAsync(i => i.JurisdictionId == jurisdictionId && i.AgencyId == agencyId && i.IncidentNum == story.IncidentNum);
            if (incident is null)
                return;

            // A row of any status is the demo's or a visitor's: leave it. The unique index covers soft-deleted rows too.
            if (await db.NibrsReportStates.AsNoTracking().IgnoreQueryFilters([QueryFilterNames.SoftDelete])
                    .AnyAsync(s => s.AgencyId == agencyId && s.SourceKind == NibrsReportSourceKind.Incident && s.SourceId == incident.Id
                                   && s.ReportType == NibrsReportType.GroupAIncident))
                return;

            var (context, _, settings) = await IncidentNibrsContext.BuildWithArrestsAsync(db, incident, CancellationToken.None);
            var current = NibrsReportSources.Assess(incident, context);
            if (await story.Accepted(this, incident, context, current) is not { } accepted)
                return;

            var today = settings.Today(_now);
            var acceptedOn = today.AddDays(-story.AcceptedDaysAgo);
            // Recorded on the afternoon the state accepted it, in the agency's zone.
            var recordedAtUtc = TimeZoneInfo.ConvertTimeToUtc(acceptedOn.ToDateTime(new TimeOnly(16, 0)), settings.TimeZone);
            var state = new NibrsReportStateFactory().Accept(
                jurisdictionId, agencyId, NibrsReportSourceKind.Incident, incident.Id, incident.RecordNumber, accepted,
                NibrsReportFingerprint.Of(accepted), acceptedOn, reference: null, today, userId, recordedAtUtc);

            // What the tracker sets for the record as it stands: unchanged, changed since, or deletion needed.
            state.ApplyCurrent(current, story.ChangedAgo is { } ago ? _now - ago : _now);
            db.NibrsReportStates.Add(state);
            await db.SaveChangesAsync();
        }

        /// <summary>
        /// The trespass's report while it was still classified as a burglary (220): an entry of the library to steal, by
        /// staying inside after closing, as staff first reported it. Completed, no force (DE 11 N), a government or public
        /// building (DE 9 11), the government as the victim and Raymond Hollis, whom the officer identified, as the
        /// offender. Only while the incident reports no Group A offense now (a visitor may have added one).
        /// </summary>
        public async Task<NibrsIncidentReport?> BeforeReclassifiedAsync(Incident incident, NibrsCheckContext context, NibrsReportAssessment current)
        {
            if (current.NotReported?.Reason != NibrsNotReportedReason.NoGroupAOffense)
                return null;

            var built = NibrsIncidentReport.Build(incident, context);
            var hollis = await NameAsync("Hollis", "Raymond");
            var offender = hollis is null
                ? new NibrsOffenderSegment(0, null, null, null, null)
                : await OffenderAsync(incident, hollis.Value);

            return built with
            {
                // DE 2A: a burglary is a cargo theft offense, and none happened here.
                Administrative = built.Administrative with { CargoTheft = context.ReportsCargoTheft ? "N" : null },
                Offenses = [new NibrsOffenseSegment("220", "C", ["N"], ["88"], "11", null, "N", [], [])],
                Victims = [new NibrsVictimSegment(1, ["220"], "G", null, null, null, null, null, null, null, null, [], null, [], [])],
                Offenders = [offender],
            };
        }

        /// <summary>Offender 1 with the person's descriptors as of the incident date, as linking the offender to the name gives them.</summary>
        private async Task<NibrsOffenderSegment> OffenderAsync(Incident incident, Guid nameId)
        {
            var details = await IncidentNibrsSupport.PrefillAsync(db, incident, new IncidentOffenderDetails { NameId = nameId }, CancellationToken.None);
            return new NibrsOffenderSegment(1, details.Age, details.Sex, details.Race, details.Ethnicity);
        }

        private async Task<Guid?> NameAsync(string last, string first) =>
            await db.Names.AsNoTracking()
                .Where(n => n.JurisdictionId == jurisdictionId && n.MergedIntoNameId == null)
                .Where(n => n.LastOrBusinessName == last.ToUpper() || n.LastOrBusinessName == last)
                .Where(n => n.FirstName == first.ToUpper() || n.FirstName == first)
                .OrderBy(n => n.RecordNumber) // the seeded person, not a visitor's later namesake
                .Select(n => (Guid?)n.Id)
                .FirstOrDefaultAsync();
    }
}
