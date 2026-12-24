using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Arrests.Custody;
using Modules.Records.Application.Attachments;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Incidents.Nibrs;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Incidents.FamilyViolence;

/// <summary>
/// What the family violence section is read with, one rule for its screen, its save, its print and the check before a report is submitted
/// (post-MVP item 7).
/// </summary>
internal static class FamilyViolenceSections
{
    /// <summary>A person on the incident.</summary>
    /// <param name="Hidden">Their name record is one the reader may not see, so the report's people leave them out, and so does the section.</param>
    /// <param name="IsSuspect">The entry is a suspect's (<see cref="FamilyViolenceCall.IsSuspectRole"/>), so it is no victim's.</param>
    /// <param name="IsVictim">The entry's role is the report's own "Victim" (<see cref="FamilyViolenceCall.IsVictimRole"/>).</param>
    internal sealed record Person(
        Guid InvolvementId, Guid NameId, Guid RoleId, int SequenceNumber, bool IsPerson, bool Hidden, bool IsSuspect, bool IsVictim)
    {
        /// <summary>Whether the section shows and counts what is recorded of them.</summary>
        public bool IsShown => !Hidden && !IsSuspect;
    }

    /// <summary>The people on the incident now: one taken off the report, or given another role, has no entry of the old id.</summary>
    public static async Task<IReadOnlyList<Person>> PeopleAsync(IApplicationDbContext db, Guid incidentId, CancellationToken cancellationToken)
    {
        var entries = await db.NameInvolvements.AsNoTracking()
            .Where(x => x.OwnerType == InvolvementOwnerTypes.Incident && x.OwnerId == incidentId)
            .Select(x => new { x.Id, x.NameId, x.RoleId, x.SequenceNumber })
            .ToListAsync(cancellationToken);
        var nameIds = entries.Select(x => x.NameId).Distinct().ToList();
        // As the report's people are read (GetReportPersonsHandler): a deleted name stays on the report, one the reader may not see does not.
        var names = nameIds.Count == 0 ? [] : await db.Names.AsNoTracking().IgnoreQueryFilters([QueryFilterNames.SoftDelete])
            .Where(n => nameIds.Contains(n.Id)).Select(n => new { n.Id, n.NameType }).ToDictionaryAsync(n => n.Id, n => n.NameType, cancellationToken);
        var roleIds = entries.Select(x => x.RoleId).Distinct().ToList();
        var roles = roleIds.Count == 0 ? [] : await db.PicklistItems.AsNoTracking().IgnoreQueryFilters([QueryFilterNames.SoftDelete])
                .Where(p => roleIds.Contains(p.Id)).Select(p => new { p.Id, p.Value }).ToDictionaryAsync(p => p.Id, p => p.Value, cancellationToken);
        return [.. entries.Select(x => new Person(x.Id, x.NameId, x.RoleId, x.SequenceNumber,
            names.GetValueOrDefault(x.NameId) == NameTypes.Person, !names.ContainsKey(x.NameId),
            FamilyViolenceCall.IsSuspectRole(roles.GetValueOrDefault(x.RoleId)), FamilyViolenceCall.IsVictimRole(roles.GetValueOrDefault(x.RoleId))))];
    }

    public static async Task<IReadOnlyList<StatuteSection>> ChargesAsync(IApplicationDbContext db, Guid incidentId, CancellationToken cancellationToken) =>
        [.. (await (
                from link in db.IncidentChargeLinks.AsNoTracking()
                where link.IncidentId == incidentId
                join charge in db.Charges.AsNoTracking() on link.ChargeId equals charge.Id
                select new { charge.State, charge.StatuteCode, charge.StatuteCitation })
            .ToListAsync(cancellationToken)).Select(c => new StatuteSection(c.State, c.StatuteCode, c.StatuteCitation))];

    /// <summary>
    /// Whether an arrest on the incident has a charge that is family violence: an officer marked it so, or, where nobody has said, its own
    /// statute does, as on the incident's own charges. A charge marked as not family violence is none. Asked only of arrests the reader may
    /// see, so that being asked the section never tells them of one they may not. A voided arrest says nothing.
    /// </summary>
    public static async Task<bool> ArrestShowsAsync(IApplicationDbContext db, Guid incidentId, CancellationToken cancellationToken) =>
        (await (
                from link in db.IncidentArrestLinks.AsNoTracking()
                where link.IncidentId == incidentId
                join arrest in db.Arrests.AsNoTracking().WhereVisibleTo(db.Access) on link.ArrestId equals arrest.Id
                where arrest.Status != RecordStatus.Voided
                join line in db.ArrestChargeLinks.AsNoTracking() on arrest.Id equals line.ArrestId
                where line.FamilyViolence != false
                from charge in db.Charges.AsNoTracking().Where(c => c.Id == line.ChargeId).DefaultIfEmpty()
                select new
                {
                    line.FamilyViolence,
                    State = charge == null ? null : charge.State,
                    Code = charge == null ? null : charge.StatuteCode,
                    Citation = charge == null ? null : charge.StatuteCitation,
                })
            .ToListAsync(cancellationToken))
        .Any(l => l.FamilyViolence == true || FamilyViolenceCall.IsFamilyViolence(new StatuteSection(l.State, l.Code, l.Citation)));

    private static async Task<bool> IsSignaledAsync(IApplicationDbContext db, Incident incident, StateProfile state, CancellationToken cancellationToken) =>
        FamilyViolenceCall.IsSignaled(
            incident, await ChargesAsync(db, incident.Id, cancellationToken), await ArrestShowsAsync(db, incident.Id, cancellationToken), state);

    /// <summary>The state's law as numbered on the day of the report.</summary>
    public static FamilyViolenceLaw? LawOf(Incident incident, AgencySettings settings) => settings.State.FamilyViolenceLawOn(
        DateOnly.FromDateTime(IncidentNibrsSupport.ReportDate(incident, ArrestsHeld.AgencyZone(settings))));

    public static FamilyViolenceQuestions QuestionsOf(FamilyViolenceLaw? law, AgencySettings settings) => new(
        ByStateLaw: law is not null,
        Lethality: settings.Effective(ConfigurationKeys.FamilyViolenceLethality) == AttachmentSettingValues.On);

    public static TimeZoneInfo ZoneOf(Incident incident, AgencySettings settings)
    {
        var agencyZone = ArrestsHeld.AgencyZone(settings);
        return RecordTimeZone.Resolve(incident.TimeZoneId, agencyZone) ?? agencyZone;
    }

    /// <summary>
    /// What the points are worked out from, with <paramref name="listed"/> the name records of the victims the section lists. A victim whose
    /// name record the reader may not see is not counted, listed or not, so the count never says that somebody is kept from them.
    /// </summary>
    public static async Task<FamilyViolenceFacts> FactsAsync(
        IApplicationDbContext db, Incident incident, StateProfile state, IReadOnlySet<Guid> listed, CancellationToken cancellationToken)
    {
        var family = incident.Victims.Where(v => v.RelationshipList.Any(r => FamilyViolenceCall.IsFamily(r.Code, state))).ToList();
        var unlisted = family.Where(v => v.NameId is { } name && !listed.Contains(name)).Select(v => v.NameId!.Value).ToList();
        if (unlisted.Count > 0)
        {
            var seen = await db.Names.AsNoTracking().IgnoreQueryFilters([QueryFilterNames.SoftDelete])
                .Where(n => unlisted.Contains(n.Id)).Select(n => n.Id).ToListAsync(cancellationToken);
            unlisted.RemoveAll(id => !seen.Contains(id));
        }
        return new FamilyViolenceFacts(
            await IsSignaledAsync(db, incident, state, cancellationToken),
            family.Count > 0,
            // A victim linked to nobody cannot be told from one listed, so nothing is said of them.
            unlisted.Count,
            DateTime.SpecifyKind(incident.ReportedOnUtc ?? incident.CreatedAt, DateTimeKind.Utc));
    }

    /// <summary>
    /// Whether the report owes its family violence section (<see cref="IncidentReportRequirements.FamilyViolence"/>): it shows signs of family
    /// violence and nobody has answered, or it is or may be family violence and the victims or a notice are missing. A person hidden from the
    /// reader counts for nothing, as in their read of the section: a report that is complete only for a victim they are not shown would say
    /// that there is one.
    /// </summary>
    public static async Task<bool> IsIncompleteAsync(IApplicationDbContext db, Incident incident, AgencySettings settings, CancellationToken cancellationToken)
    {
        if (incident.FamilyViolenceAnswer is null)
            return await IsSignaledAsync(db, incident, settings.State, cancellationToken);
        if (!FamilyViolenceAnswers.Concerns(incident.FamilyViolenceAnswer))
            return false;
        var section = await db.IncidentFamilyViolences.AsNoTracking().FirstOrDefaultAsync(s => s.IncidentId == incident.Id, cancellationToken);
        var people = (await PeopleAsync(db, incident.Id, cancellationToken)).Where(p => p.IsShown).Select(p => p.InvolvementId).ToHashSet();
        return section is null || !On(section.Entry(incident.FamilyViolenceAnswer), people).IsComplete;
    }

    /// <summary>The section with the victims who are still on the report as one: a person taken off it, or who is a suspect now, is not in it.</summary>
    public static FamilyViolenceEntry On(FamilyViolenceEntry section, IReadOnlySet<Guid> people) =>
        section with { Victims = [.. section.VictimList.Where(v => people.Contains(v.InvolvementId))] };

    /// <summary>
    /// Keeps what the section says of a person whose role on the report changes: their entry is made anew
    /// (<see cref="InvolvementLink.MoveToRole"/>), and the section follows it. That of a suspect is followed too, and not shown
    /// (<see cref="Person.IsShown"/>): a role chosen by mistake and put right brings back what was recorded, until a save of the section leaves it out.
    /// Saved with the change of role.
    /// </summary>
    public static async Task FollowAsync(IApplicationDbContext db, InvolvementLink from, InvolvementLink to, CancellationToken cancellationToken)
    {
        if (from is not NameInvolvement { OwnerType: InvolvementOwnerTypes.Incident })
            return;
        var section = await db.IncidentFamilyViolences.FirstOrDefaultAsync(s => s.IncidentId == from.OwnerId, cancellationToken);
        section?.FollowVictim(from.Id, to.Id);
    }
}
