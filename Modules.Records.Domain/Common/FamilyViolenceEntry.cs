namespace Modules.Records.Domain.Common;

/// <summary>Which questions an agency asks beside the ones every agency does.</summary>
/// <param name="ByStateLaw">The foster home and the military, which only a state's law asks (<see cref="StateProfile.FamilyViolenceLawOn"/>).</param>
/// <param name="Lethality">The lethality assessment (<see cref="ConfigurationKeys.FamilyViolenceLethality"/>).</param>
public sealed record FamilyViolenceQuestions(bool ByStateLaw, bool Lethality);

/// <summary>What a save of the section is refused for.</summary>
/// <param name="Field">One of <see cref="FamilyViolenceFields"/>.</param>
/// <param name="VictimIndex">Which of the save's victims it is about; null for the rest of the section.</param>
public sealed record FamilyViolenceProblem(string Field, int? VictimIndex, string Message);

/// <summary>One victim of the section, as a save gives them.</summary>
/// <param name="InvolvementId">The person's entry on the incident.</param>
public sealed record FamilyViolenceVictimEntry(
    Guid InvolvementId,
    DateTime? NoticeGivenAtUtc = null,
    string? NoticeNotGiven = null,
    bool? BreathingImpeded = null,
    string? Injury = null,
    bool? InjuriesPhotographed = null,
    string? Lethality = null)
{
    /// <summary>The notice was given, or it is said why it was not.</summary>
    public bool NoticeAnswered => NoticeGivenAtUtc is not null || NoticeNotGiven is not null;
}

/// <summary>A whole family violence section, as a save gives it: a part left out is cleared.</summary>
public sealed record FamilyViolenceEntry(
    string? Answer = null,
    bool? ChildrenPresent = null,
    bool? DeadlyWeapon = null,
    string? EarlierViolence = null,
    string? OrderRequestedBy = null,
    bool? FosterHome = null,
    DateTime? FosterHomeReportedAtUtc = null,
    bool? SuspectMilitary = null,
    DateTime? MilitaryNoticeAtUtc = null,
    IReadOnlyList<FamilyViolenceVictimEntry>? Victims = null)
{
    public static FamilyViolenceEntry Empty { get; } = new();

    public IReadOnlyList<FamilyViolenceVictimEntry> VictimList => Victims ?? [];

    /// <summary>
    /// A deadly weapon was used or shown, or a victim has serious bodily injury: the two facts that make a magistrate's emergency order
    /// mandatory in Texas (Code of Criminal Procedure art. 17.292(b)). Worked out, never stored, so it cannot disagree with them.
    /// </summary>
    public bool OrderMandatory => DeadlyWeapon == true || VictimList.Any(v => v.Injury == FamilyViolenceInjuries.Serious);

    /// <summary>
    /// The section says what a finished report must (<see cref="IncidentReportRequirements.FamilyViolence"/>): whether it is family
    /// violence, and where it is or may be, who the victims are and that each was given the notice or why not.
    /// </summary>
    public bool IsComplete => Answer is not null
        && (!FamilyViolenceAnswers.Concerns(Answer) || (VictimList.Count > 0 && VictimList.All(v => v.NoticeAnswered)));

    /// <summary>The entry with blank codes read as none.</summary>
    public FamilyViolenceEntry Normalized() => this with
    {
        Answer = Code(Answer),
        EarlierViolence = Code(EarlierViolence),
        OrderRequestedBy = Code(OrderRequestedBy),
        Victims = [.. VictimList.Select(v => v with { NoticeNotGiven = Code(v.NoticeNotGiven), Injury = Code(v.Injury), Lethality = Code(v.Lethality) })],
    };

    /// <summary>Everything a save of <paramref name="entry"/> over <paramref name="before"/> is refused for, both normalized.</summary>
    /// <param name="occurredOnUtc">When the incident happened, which nothing here came before; null where the report does not say.</param>
    public static IReadOnlyList<FamilyViolenceProblem> Problems(
        FamilyViolenceEntry before, FamilyViolenceEntry entry, FamilyViolenceQuestions asked, DateTime? occurredOnUtc, DateTime nowUtc)
    {
        var problems = new List<FamilyViolenceProblem>();
        void Refuse(string field, string message, int? victim = null) => problems.Add(new(field, victim, message));
        void KnownCode(string? code, IReadOnlyList<FamilyViolenceChoice> choices, string field, int? victim = null)
        {
            if (code is not null && choices.All(c => c.Code != code))
                Refuse(field, $"\"{FamilyViolenceFields.Label(field)}\" is not one of the answers.", victim);
        }
        // A time saved before is not measured again: the incident's own time may have been corrected since, and a save of something else
        // must not be stopped by it.
        void Time(DateTime? at, DateTime? was, string field, int? victim = null)
        {
            if (at is not { } time || at == was)
                return;
            if (time > nowUtc)
                Refuse(field, $"\"{FamilyViolenceFields.Label(field)}\" cannot be in the future.", victim);
            else if (occurredOnUtc is { } occurred && time < Minute(occurred))
                Refuse(field, $"\"{FamilyViolenceFields.Label(field)}\" cannot be before the incident happened.", victim);
        }

        KnownCode(entry.Answer, FamilyViolenceAnswers.All, FamilyViolenceFields.Answer);
        KnownCode(entry.EarlierViolence, FamilyViolenceHistory.All, FamilyViolenceFields.EarlierViolence);
        KnownCode(entry.OrderRequestedBy, EmergencyOrderRequesters.All, FamilyViolenceFields.OrderRequestedBy);

        if (entry.Answer is null && (entry with { Victims = null }) is var rest && (rest != Empty || entry.VictimList.Count > 0))
        {
            // Taking the answer back takes the section back, so a section always says whether it is family violence.
            Refuse(FamilyViolenceFields.Answer, "Say whether this is family violence first.");
            return problems;
        }

        // Under a "no" only the notice is kept: one is owed on any call that may involve family violence, whatever the officer then finds.
        if (entry.Answer == FamilyViolenceAnswers.No)
        {
            void NotAsked(bool given, string field, int? victim = null)
            {
                if (given)
                    Refuse(field, $"\"{FamilyViolenceFields.Label(field)}\" is asked only where this is or may be family violence. Clear it, or change the answer.", victim);
            }
            NotAsked(entry.ChildrenPresent is not null, FamilyViolenceFields.ChildrenPresent);
            NotAsked(entry.DeadlyWeapon is not null, FamilyViolenceFields.DeadlyWeapon);
            NotAsked(entry.EarlierViolence is not null, FamilyViolenceFields.EarlierViolence);
            NotAsked(entry.OrderRequestedBy is not null, FamilyViolenceFields.OrderRequestedBy);
            NotAsked(entry.FosterHome is not null, FamilyViolenceFields.FosterHome);
            NotAsked(entry.SuspectMilitary is not null, FamilyViolenceFields.SuspectMilitary);
            foreach (var (v, i) in entry.VictimList.Select((v, i) => (v, i)))
            {
                NotAsked(v.BreathingImpeded is not null, FamilyViolenceFields.BreathingImpeded, i);
                NotAsked(v.Injury is not null, FamilyViolenceFields.Injury, i);
                NotAsked(v.Lethality is not null, FamilyViolenceFields.Lethality, i);
            }
        }

        // What only one state's law asks stays where it was answered before the agency's state was corrected, until somebody clears it.
        if (!asked.ByStateLaw)
        {
            if (entry.FosterHome is not null && entry.FosterHome != before.FosterHome)
                Refuse(FamilyViolenceFields.FosterHome, $"\"{FamilyViolenceFields.Label(FamilyViolenceFields.FosterHome)}\" is asked only where the state's law asks it.");
            if (entry.SuspectMilitary is not null && entry.SuspectMilitary != before.SuspectMilitary)
                Refuse(FamilyViolenceFields.SuspectMilitary, $"\"{FamilyViolenceFields.Label(FamilyViolenceFields.SuspectMilitary)}\" is asked only where the state's law asks it.");
        }
        if (entry.FosterHomeReportedAtUtc is not null && entry.FosterHome != true)
            Refuse(FamilyViolenceFields.FosterHomeReportedAt, "The report to Family and Protective Services is for a foster home only.");
        if (entry.MilitaryNoticeAtUtc is not null && entry.SuspectMilitary != true)
            Refuse(FamilyViolenceFields.MilitaryNoticeAt, "The notice to the military is for a suspect in the military only.");
        Time(entry.FosterHomeReportedAtUtc, before.FosterHomeReportedAtUtc, FamilyViolenceFields.FosterHomeReportedAt);
        Time(entry.MilitaryNoticeAtUtc, before.MilitaryNoticeAtUtc, FamilyViolenceFields.MilitaryNoticeAt);

        for (var i = 0; i < entry.VictimList.Count; i++)
        {
            var victim = entry.VictimList[i];
            var was = before.VictimList.FirstOrDefault(v => v.InvolvementId == victim.InvolvementId);
            if (entry.VictimList.Take(i).Any(v => v.InvolvementId == victim.InvolvementId))
                Refuse(FamilyViolenceFields.Person, "This person is already listed as a victim here.", i);
            KnownCode(victim.NoticeNotGiven, FamilyViolenceNoticeReasons.All, FamilyViolenceFields.NoticeNotGiven, i);
            KnownCode(victim.Injury, FamilyViolenceInjuries.All, FamilyViolenceFields.Injury, i);
            KnownCode(victim.Lethality, LethalityResults.All, FamilyViolenceFields.Lethality, i);
            if (victim is { NoticeGivenAtUtc: not null, NoticeNotGiven: not null })
                Refuse(FamilyViolenceFields.NoticeNotGiven, "Give the time the notice was given, or why it was not, but not both.", i);
            if (victim.InjuriesPhotographed is not null && !FamilyViolenceInjuries.IsInjury(victim.Injury))
                Refuse(FamilyViolenceFields.InjuriesPhotographed, "Say what the injury is before whether it was photographed.", i);
            if (!asked.Lethality && victim.Lethality is not null && victim.Lethality != was?.Lethality)
                Refuse(FamilyViolenceFields.Lethality, "This agency does not record lethality assessments.", i);
            Time(victim.NoticeGivenAtUtc, was?.NoticeGivenAtUtc, FamilyViolenceFields.NoticeGivenAt, i);
        }

        return problems;
    }

    /// <summary>The fields that differ (<see cref="FamilyViolenceFields"/>), a victim's by the field's own name.</summary>
    public static IReadOnlyList<string> Changes(FamilyViolenceEntry before, FamilyViolenceEntry after)
    {
        var changed = new List<string>();
        void Compare<T>(string field, T was, T now)
        {
            if (!EqualityComparer<T>.Default.Equals(was, now) && !changed.Contains(field))
                changed.Add(field);
        }
        Compare(FamilyViolenceFields.Answer, before.Answer, after.Answer);
        Compare(FamilyViolenceFields.ChildrenPresent, before.ChildrenPresent, after.ChildrenPresent);
        Compare(FamilyViolenceFields.DeadlyWeapon, before.DeadlyWeapon, after.DeadlyWeapon);
        Compare(FamilyViolenceFields.EarlierViolence, before.EarlierViolence, after.EarlierViolence);
        Compare(FamilyViolenceFields.OrderRequestedBy, before.OrderRequestedBy, after.OrderRequestedBy);
        Compare(FamilyViolenceFields.FosterHome, before.FosterHome, after.FosterHome);
        Compare(FamilyViolenceFields.FosterHomeReportedAt, before.FosterHomeReportedAtUtc, after.FosterHomeReportedAtUtc);
        Compare(FamilyViolenceFields.SuspectMilitary, before.SuspectMilitary, after.SuspectMilitary);
        Compare(FamilyViolenceFields.MilitaryNoticeAt, before.MilitaryNoticeAtUtc, after.MilitaryNoticeAtUtc);

        foreach (var id in before.VictimList.Concat(after.VictimList).Select(v => v.InvolvementId).Distinct())
        {
            var was = before.VictimList.FirstOrDefault(v => v.InvolvementId == id);
            var now = after.VictimList.FirstOrDefault(v => v.InvolvementId == id);
            Compare(FamilyViolenceFields.Victims, was is null, now is null);
            Compare(FamilyViolenceFields.NoticeGivenAt, was?.NoticeGivenAtUtc, now?.NoticeGivenAtUtc);
            Compare(FamilyViolenceFields.NoticeNotGiven, was?.NoticeNotGiven, now?.NoticeNotGiven);
            Compare(FamilyViolenceFields.BreathingImpeded, was?.BreathingImpeded, now?.BreathingImpeded);
            Compare(FamilyViolenceFields.Injury, was?.Injury, now?.Injury);
            Compare(FamilyViolenceFields.InjuriesPhotographed, was?.InjuriesPhotographed, now?.InjuriesPhotographed);
            Compare(FamilyViolenceFields.Lethality, was?.Lethality, now?.Lethality);
        }
        return changed;
    }

    /// <summary>The minute a time falls in: a typed time has no seconds, so one in the incident's own minute is not before it.</summary>
    private static DateTime Minute(DateTime utc) => utc.AddTicks(-(utc.Ticks % TimeSpan.TicksPerMinute));

    private static string? Code(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
