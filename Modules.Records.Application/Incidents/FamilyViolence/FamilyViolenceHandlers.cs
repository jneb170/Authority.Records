using FluentValidation;
using FluentValidation.Results;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Arrests.Custody;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Incidents.EntryTypes;
using Modules.Records.Application.Incidents.Nibrs;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Incidents.FamilyViolence;

public sealed class GetFamilyViolenceHandler(IApplicationDbContext db, ICurrentUserContext? currentUser = null, TimeProvider? clock = null)
    : IRequestHandler<GetFamilyViolenceQuery, FamilyViolenceDto?>
{
    internal static readonly FamilyViolenceChoicesDto Choices = new(
        Of(FamilyViolenceAnswers.All), Of(FamilyViolenceNoticeReasons.All), Of(FamilyViolenceInjuries.All), Of(FamilyViolenceHistory.All),
        Of(EmergencyOrderRequesters.All), Of(LethalityResults.All));

    private static IReadOnlyList<CustodyChoiceDto> Of(IReadOnlyList<FamilyViolenceChoice> choices) =>
        [.. choices.Select(c => new CustodyChoiceDto(c.Code, c.Label))];

    public async Task<FamilyViolenceDto?> Handle(GetFamilyViolenceQuery request, CancellationToken cancellationToken)
    {
        // As the incident's own read finds it: visible to the caller, and a deleted one only to whoever may see deleted incidents.
        var incident = await db.Incidents.AsNoTracking().IgnoreQueryFilters([QueryFilterNames.SoftDelete]).WhereVisibleTo(db.Access)
            .FirstOrDefaultAsync(i => i.Id == request.IncidentId, cancellationToken);
        if (incident is null)
            return null;

        var settings = await AgencySettings.ReadAsync(db, incident.AgencyId, cancellationToken);
        var stored = await db.IncidentFamilyViolences.AsNoTracking().FirstOrDefaultAsync(s => s.IncidentId == incident.Id, cancellationToken);
        // Only the people the report shows this reader: one hidden from them, or taken off the report since, is not in the section either, nor is
        // one who is a suspect now.
        var people = (await FamilyViolenceSections.PeopleAsync(db, incident.Id, cancellationToken)).Where(p => p.IsShown).ToDictionary(p => p.InvolvementId);
        var section = FamilyViolenceSections.On(
            stored?.Entry(incident.FamilyViolenceAnswer) ?? FamilyViolenceEntry.Empty with { Answer = incident.FamilyViolenceAnswer }, people.Keys.ToHashSet());
        // Who a save takes as a victim: a person listed already, or any other the report shows as a person and not as a suspect.
        // The report's other people are for whoever may read them on the report (GetReportPersonsQuery) or save the section.
        var offersOthers = currentUser is null || currentUser.HasPermission(Permissions.RecordsRead) || currentUser.HasPermission(Permissions.IncidentWrite);
        var listable = people.Values.Where(p => (offersOthers && p.IsPerson) || section.VictimList.Any(v => v.InvolvementId == p.InvolvementId)).ToList();
        var roleIds = listable.Select(p => p.RoleId).Distinct().ToList();
        var roles = roleIds.Count == 0 ? [] : await db.PicklistItems.AsNoTracking().IgnoreQueryFilters([QueryFilterNames.SoftDelete])
            .Where(p => roleIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.Label, cancellationToken);

        var law = FamilyViolenceSections.LawOf(incident, settings);
        var questions = FamilyViolenceSections.QuestionsOf(law, settings);
        var facts = await FamilyViolenceSections.FactsAsync(
            db, incident, settings.State, section.VictimList.Select(v => people[v.InvolvementId].NameId).ToHashSet(), cancellationToken);
        var zone = FamilyViolenceSections.ZoneOf(incident, settings);
        CustodyTimeDto? Time(DateTime? utc) => CustodyTimes.Dto(utc, zone);
        var nowUtc = (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime;

        return new FamilyViolenceDto(
            section.Answer, facts.Signaled, section.ChildrenPresent, section.DeadlyWeapon, section.EarlierViolence, section.OrderRequestedBy,
            // Under a "no" nothing here says so: a victim recorded before it, by whoever may see them, can still have the injury (D12).
            law is not null && FamilyViolenceAnswers.Concerns(section.Answer) && section.OrderMandatory, section.FosterHome, Time(section.FosterHomeReportedAtUtc), section.SuspectMilitary,
            Time(section.MilitaryNoticeAtUtc),
            [.. section.VictimList
                .Select(v => (Victim: v, Person: people[v.InvolvementId]))
                .OrderBy(v => roles.GetValueOrDefault(v.Person.RoleId) ?? string.Empty, StringComparer.OrdinalIgnoreCase).ThenBy(v => v.Person.SequenceNumber)
                .Select(v => new FamilyViolenceVictimDto(
                    v.Victim.InvolvementId, roles.GetValueOrDefault(v.Person.RoleId), v.Person.SequenceNumber, Time(v.Victim.NoticeGivenAtUtc),
                    v.Victim.NoticeNotGiven, v.Victim.BreathingImpeded, v.Victim.Injury, v.Victim.InjuriesPhotographed, v.Victim.Lethality))],
            [.. listable
                .OrderBy(p => roles.GetValueOrDefault(p.RoleId) ?? string.Empty, StringComparer.OrdinalIgnoreCase).ThenBy(p => p.SequenceNumber)
                .Select(p => new FamilyViolencePersonDto(p.InvolvementId, roles.GetValueOrDefault(p.RoleId), p.SequenceNumber, p.IsVictim))],
            stored?.SectionVersion, AgencyTimeZone.IanaId(zone),
            questions.ByStateLaw || section.FosterHome is not null || section.SuspectMilitary is not null,
            questions.Lethality,
            Choices,
            [.. FamilyViolencePoints.Of(section, facts, questions, law, nowUtc)
                .Select(p => new FamilyViolencePointDto(p.Code, p.State, p.Text, p.Law, p.InvolvementId, Time(p.DueAtUtc)))],
            FamilyViolenceLawDto.Of(law));
    }
}

public sealed class GetFamilyViolenceForEntryHandler(IApplicationDbContext db, ITenantProvider tenant, TimeProvider? clock = null)
    : IRequestHandler<GetFamilyViolenceForEntryQuery, FamilyViolenceForEntryDto>
{
    public async Task<FamilyViolenceForEntryDto> Handle(GetFamilyViolenceForEntryQuery request, CancellationToken cancellationToken)
    {
        var settings = await AgencySettings.ReadAsync(db, EntryTypeRules.AgencyOf(tenant), cancellationToken);
        var zone = ArrestsHeld.AgencyZone(settings);
        // The day the report is entered: one reported on another day gets the numbers of that day once it is saved.
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime((clock ?? TimeProvider.System).GetUtcNow(), zone).DateTime);
        var law = settings.State.FamilyViolenceLawOn(today);
        var questions = FamilyViolenceSections.QuestionsOf(law, settings);
        return new FamilyViolenceForEntryDto(
            AgencyTimeZone.IanaId(zone), questions.ByStateLaw, questions.Lethality, GetFamilyViolenceHandler.Choices,
            [.. NibrsCodes.Relationship.Codes.Select(c => c.Code).Where(code => FamilyViolenceCall.IsFamilyOrHousehold(code, settings.State))],
            FamilyViolenceLawDto.Of(law), settings.State.AssaultReportMilitaryLaw);
    }
}

public sealed class SaveFamilyViolenceHandler(
    IApplicationDbContext db, ITenantProvider tenant, IModificationContext context, ILocalTimeEntryPolicyProvider? entryPolicies = null, TimeProvider? clock = null)
    : IRequestHandler<SaveFamilyViolenceCommand>
{
    private const string NotOnReport = "Choose a person who is on this report.";
    private const string Suspect = "A suspect is not listed as a victim. If they are also a victim, put them on the report as a victim too, and choose that entry.";

    public async Task Handle(SaveFamilyViolenceCommand request, CancellationToken cancellationToken)
    {
        var incident = await IncidentNibrsSupport.LoadAsync(db, tenant, request.IncidentId, cancellationToken);
        // The incident's own refusals first: a deleted or closed report, another's lock, one waiting for review.
        incident.EnsureFamilyViolenceEditable(context);

        var stored = await db.IncidentFamilyViolences.FirstOrDefaultAsync(s => s.IncidentId == incident.Id, cancellationToken);
        IncidentFamilyViolence.EnsureVersion(stored, request.ExpectedVersion);

        var typed = request.Section;
        var victims = typed.Victims ?? [];
        var people = (await FamilyViolenceSections.PeopleAsync(db, incident.Id, cancellationToken)).ToDictionary(p => p.InvolvementId);
        // A victim the caller was not shown stays as recorded, and nothing they are told depends on one.
        var unseen = people.Values.Where(p => p.Hidden).Select(p => p.InvolvementId).ToHashSet();
        var before = stored?.Entry(incident.FamilyViolenceAnswer) ?? FamilyViolenceEntry.Empty with { Answer = incident.FamilyViolenceAnswer };
        before = before with { Victims = [.. before.VictimList.Where(v => !unseen.Contains(v.InvolvementId))] };
        var failures = new List<ValidationFailure>();
        for (var i = 0; i < victims.Count; i++)
        {
            // The same answer for a person of another report, one taken off this one, an organization, and one the caller may not see.
            if (!people.TryGetValue(victims[i].InvolvementId, out var person) || person.Hidden || !person.IsPerson)
                failures.Add(Failure(FamilyViolenceFields.Person, i, NotOnReport));
            else if (person.IsSuspect)
                failures.Add(Failure(FamilyViolenceFields.Person, i, Suspect));
        }
        if (failures.Count > 0)
            throw new ValidationException(failures);

        var settings = await AgencySettings.ReadAsync(db, incident.AgencyId, cancellationToken);
        var zone = EntryTimeZone.Resolve(request.EntryTimeZoneId, () => null) ?? FamilyViolenceSections.ZoneOf(incident, settings);
        // As the incident's own times are read: in the zone the screen showed, by the agency's rule for a time that happens twice or never.
        // A time sent back as it was shown is the one stored.
        DateTime? Read(CustodyTime? time, DateTime? was, string property) =>
            time is null ? null
            : was is { } kept && time.Choice is null && AgencyLocalTime.FromUtc(kept, zone).Local == time.At ? kept
            : EnteredRecordTime.Read(time.At, zone, time.Choice, entryPolicies, incident.AgencyId, property)?.Utc;

        var entry = new FamilyViolenceEntry(
            typed.Answer, typed.ChildrenPresent, typed.DeadlyWeapon, typed.EarlierViolence, typed.OrderRequestedBy, typed.FosterHome,
            Read(typed.FosterHomeReportedAt, before.FosterHomeReportedAtUtc, nameof(typed.FosterHomeReportedAt)),
            typed.SuspectMilitary,
            Read(typed.MilitaryNoticeAt, before.MilitaryNoticeAtUtc, nameof(typed.MilitaryNoticeAt)),
            [
                .. victims.Select((v, i) => new FamilyViolenceVictimEntry(
                    v.InvolvementId,
                    Read(v.NoticeGivenAt, before.VictimList.FirstOrDefault(b => b.InvolvementId == v.InvolvementId)?.NoticeGivenAtUtc,
                        PropertyOf(FamilyViolenceFields.NoticeGivenAt, i)),
                    v.NoticeNotGiven, v.BreathingImpeded, v.Injury, v.InjuriesPhotographed, v.Lethality)),
            ]);
        entry = entry.Normalized();

        var questions = FamilyViolenceSections.QuestionsOf(FamilyViolenceSections.LawOf(incident, settings), settings);
        var nowUtc = (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime;
        var problems = FamilyViolenceEntry.Problems(before, entry, questions, incident.OccurredOn, nowUtc);
        if (problems.Count > 0)
            throw new ValidationException(problems.Select(p => Failure(p.Field, p.VictimIndex, p.Message)));

        var section = stored ?? new IncidentFamilyViolence(incident);
        if (!section.Set(incident, entry, questions, nowUtc, context, unseen))
            return;
        if (stored is null)
            db.IncidentFamilyViolences.Add(section);
        await db.SaveChangesAsync(cancellationToken);
    }

    private static ValidationFailure Failure(string field, int? victim, string message) =>
        new(PropertyOf(field, victim), message) { ErrorCode = IncidentFamilyViolence.CodePrefix + field };

    /// <summary>The save's property a field of the section is (<c>Victims[0].NoticeGivenAt</c>), so a refusal shows beside it.</summary>
    private static string PropertyOf(string field, int? victim)
    {
        var name = field switch
        {
            FamilyViolenceFields.Answer => nameof(FamilyViolenceInput.Answer),
            FamilyViolenceFields.ChildrenPresent => nameof(FamilyViolenceInput.ChildrenPresent),
            FamilyViolenceFields.DeadlyWeapon => nameof(FamilyViolenceInput.DeadlyWeapon),
            FamilyViolenceFields.EarlierViolence => nameof(FamilyViolenceInput.EarlierViolence),
            FamilyViolenceFields.OrderRequestedBy => nameof(FamilyViolenceInput.OrderRequestedBy),
            FamilyViolenceFields.FosterHome => nameof(FamilyViolenceInput.FosterHome),
            FamilyViolenceFields.FosterHomeReportedAt => nameof(FamilyViolenceInput.FosterHomeReportedAt),
            FamilyViolenceFields.SuspectMilitary => nameof(FamilyViolenceInput.SuspectMilitary),
            FamilyViolenceFields.MilitaryNoticeAt => nameof(FamilyViolenceInput.MilitaryNoticeAt),
            FamilyViolenceFields.Victims => nameof(FamilyViolenceInput.Victims),
            FamilyViolenceFields.Person => nameof(FamilyViolenceVictimInput.InvolvementId),
            FamilyViolenceFields.NoticeGivenAt => nameof(FamilyViolenceVictimInput.NoticeGivenAt),
            FamilyViolenceFields.NoticeNotGiven => nameof(FamilyViolenceVictimInput.NoticeNotGiven),
            FamilyViolenceFields.BreathingImpeded => nameof(FamilyViolenceVictimInput.BreathingImpeded),
            FamilyViolenceFields.Injury => nameof(FamilyViolenceVictimInput.Injury),
            FamilyViolenceFields.InjuriesPhotographed => nameof(FamilyViolenceVictimInput.InjuriesPhotographed),
            FamilyViolenceFields.Lethality => nameof(FamilyViolenceVictimInput.Lethality),
            _ => throw new ArgumentOutOfRangeException(nameof(field), field, null),
        };
        return victim is { } index ? $"{nameof(FamilyViolenceInput.Victims)}[{index}].{name}" : name;
    }
}
