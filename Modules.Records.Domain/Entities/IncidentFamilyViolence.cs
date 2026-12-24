using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Primitives;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// The family violence section of an incident (post-MVP item 7, <c>Documents/specs/family-violence.md</c>): what an officer on a family
/// violence call must do and a sergeant and a prosecutor check every time. One row per incident, made by the first save that answers
/// whether it is family violence; the answer itself is the incident's (<see cref="Incident.FamilyViolenceAnswer"/>).
/// <para>
/// A row of its own and not one of the incident's own collections, which every read of an incident loads. It is part of what the report
/// says all the same: saved under the incident's lock, amendment and review freeze (<see cref="Set"/>).
/// </para>
/// <para>
/// It holds codes, times and yes or no, never text: a victim is the report's own entry for the person, so nothing here can name somebody
/// whose name the report withholds (roadmap 1.27).
/// </para>
/// </summary>
public sealed class IncidentFamilyViolence : AggregateRoot, IMultiTenant, IAgencyOwned
{
    public const string CodePrefix = "incident.family-violence.";

    private readonly List<IncidentFamilyViolenceVictim> _victims = [];

    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }
    public Guid IncidentId { get; private set; }

    /// <summary>Whether children were there; null while nobody has answered, as for every yes or no here.</summary>
    public bool? ChildrenPresent { get; private set; }

    /// <summary>Whether a deadly weapon was used or shown, which makes the emergency order mandatory where the state's law is Texas's.</summary>
    public bool? DeadlyWeapon { get; private set; }

    /// <summary>One of <see cref="FamilyViolenceHistory"/>.</summary>
    public string? EarlierViolence { get; private set; }

    /// <summary>One of <see cref="EmergencyOrderRequesters"/>.</summary>
    public string? OrderRequestedBy { get; private set; }

    /// <summary>Whether the address, or that of a person involved, is a foster home's by the state's list; asked where the state's law asks it.</summary>
    public bool? FosterHome { get; private set; }

    /// <summary>When the department that places the children was told.</summary>
    public DateTime? FosterHomeReportedAtUtc { get; private set; }

    /// <summary>Whether the suspect is in the state's military forces or on active duty; asked where the state's law asks it.</summary>
    public bool? SuspectMilitary { get; private set; }

    /// <summary>When the written notice went to the military.</summary>
    public DateTime? MilitaryNoticeAtUtc { get; private set; }

    public IReadOnlyList<IncidentFamilyViolenceVictim> Victims => _victims;

    /// <summary>What a save names to say which section it read, so that a save over a newer one is refused.</summary>
    public Guid SectionVersion { get; private set; }

    private IncidentFamilyViolence() { } // EF

    public IncidentFamilyViolence(Incident incident)
    {
        Id = Guid.NewGuid();
        JurisdictionId = incident.JurisdictionId;
        AgencyId = incident.AgencyId;
        IncidentId = incident.Id;
    }

    /// <summary>Refuses a save made from another section than this; null is the version of an incident that has none.</summary>
    public static void EnsureVersion(IncidentFamilyViolence? stored, Guid? expected)
    {
        if (stored?.SectionVersion != expected)
            throw new RecordVersionConflictException("incident's family violence section");
    }

    /// <summary>What the section says now, as a save gives it.</summary>
    /// <param name="answer">The incident's answer (<see cref="Incident.FamilyViolenceAnswer"/>).</param>
    public FamilyViolenceEntry Entry(string? answer) => new(
        answer, ChildrenPresent, DeadlyWeapon, EarlierViolence, OrderRequestedBy, FosterHome, Utc(FosterHomeReportedAtUtc), SuspectMilitary,
        Utc(MilitaryNoticeAtUtc), [.. _victims.Select(v => v.Entry)]);

    /// <summary>
    /// Sets the whole section, the incident's answer with it. The incident refuses it first where it may not be edited
    /// (<see cref="Incident.EnsureFamilyViolenceEditable"/>), so a report that waits for review says so before anything else.
    /// </summary>
    /// <param name="unseen">
    /// The victims' entries whose person the user may not see. They stay as recorded and nothing is refused for them, not even where the new
    /// answer does not go with them, so the save never says that there is somebody.
    /// </param>
    /// <returns>False when nothing changed.</returns>
    public bool Set(
        Incident incident, FamilyViolenceEntry typed, FamilyViolenceQuestions asked, DateTime nowUtc, IModificationContext context, IReadOnlySet<Guid>? unseen = null)
    {
        if (incident.Id != IncidentId)
            throw new InvalidOperationException("The family violence section is another incident's.");
        incident.EnsureFamilyViolenceEditable(context);

        var entry = typed.Normalized();
        bool IsUnseen(Guid involvementId) => unseen?.Contains(involvementId) == true;
        var before = Entry(incident.FamilyViolenceAnswer) with { Victims = [.. _victims.Where(v => !IsUnseen(v.InvolvementId)).Select(v => v.Entry)] };
        if (FamilyViolenceEntry.Problems(before, entry, asked, incident.OccurredOn, nowUtc) is [var problem, ..])
            throw new DomainException(CodePrefix + problem.Field, problem.Message);
        var changed = FamilyViolenceEntry.Changes(before, entry);
        if (changed.Count == 0)
            return false;

        ChildrenPresent = entry.ChildrenPresent;
        DeadlyWeapon = entry.DeadlyWeapon;
        EarlierViolence = entry.EarlierViolence;
        OrderRequestedBy = entry.OrderRequestedBy;
        FosterHome = entry.FosterHome;
        FosterHomeReportedAtUtc = entry.FosterHomeReportedAtUtc;
        SuspectMilitary = entry.SuspectMilitary;
        MilitaryNoticeAtUtc = entry.MilitaryNoticeAtUtc;

        _victims.RemoveAll(v => !IsUnseen(v.InvolvementId) && entry.VictimList.All(e => e.InvolvementId != v.InvolvementId));
        foreach (var victim in entry.VictimList)
        {
            var row = _victims.FirstOrDefault(v => v.InvolvementId == victim.InvolvementId);
            if (row is null)
                _victims.Add(row = new IncidentFamilyViolenceVictim(this, victim.InvolvementId));
            row.Apply(victim);
        }

        SectionVersion = Guid.NewGuid();
        incident.NoteFamilyViolence(entry.Answer, FamilyViolenceFields.ChangeLabels(changed), context);
        return true;
    }

    /// <summary>
    /// Follows a person whose role on the report changed: the report gives them a new entry, and what was recorded of them here stays theirs.
    /// </summary>
    public void FollowVictim(Guid fromInvolvementId, Guid toInvolvementId)
    {
        if (_victims.FirstOrDefault(v => v.InvolvementId == fromInvolvementId) is not { } victim)
            return;
        victim.Follow(toInvolvementId);
        SectionVersion = Guid.NewGuid();
    }

    private static DateTime? Utc(DateTime? value) => value is { } at ? DateTime.SpecifyKind(at, DateTimeKind.Utc) : null;
}

/// <summary>One victim in the section: the report's entry for the person, and what was found and done for them.</summary>
public sealed class IncidentFamilyViolenceVictim
{
    public Guid Id { get; private set; }
    public Guid SectionId { get; private set; }

    /// <summary>The person's entry on the incident (<see cref="NameInvolvement"/>), never their name record.</summary>
    public Guid InvolvementId { get; private set; }

    /// <summary>When the victim was given the written notice.</summary>
    public DateTime? NoticeGivenAtUtc { get; private set; }

    /// <summary>One of <see cref="FamilyViolenceNoticeReasons"/>, instead of a time.</summary>
    public string? NoticeNotGiven { get; private set; }

    public bool? BreathingImpeded { get; private set; }

    /// <summary>One of <see cref="FamilyViolenceInjuries"/>.</summary>
    public string? Injury { get; private set; }

    public bool? InjuriesPhotographed { get; private set; }

    /// <summary>One of <see cref="LethalityResults"/>.</summary>
    public string? Lethality { get; private set; }

    private IncidentFamilyViolenceVictim() { } // EF

    internal IncidentFamilyViolenceVictim(IncidentFamilyViolence section, Guid involvementId)
    {
        Id = Guid.NewGuid();
        SectionId = section.Id;
        InvolvementId = involvementId;
    }

    internal FamilyViolenceVictimEntry Entry => new(
        InvolvementId, NoticeGivenAtUtc is { } at ? DateTime.SpecifyKind(at, DateTimeKind.Utc) : null, NoticeNotGiven, BreathingImpeded, Injury,
        InjuriesPhotographed, Lethality);

    internal void Apply(FamilyViolenceVictimEntry entry)
    {
        NoticeGivenAtUtc = entry.NoticeGivenAtUtc;
        NoticeNotGiven = entry.NoticeNotGiven;
        BreathingImpeded = entry.BreathingImpeded;
        Injury = entry.Injury;
        InjuriesPhotographed = entry.InjuriesPhotographed;
        Lethality = entry.Lethality;
    }

    internal void Follow(Guid involvementId) => InvolvementId = involvementId;
}
