namespace Modules.Records.Domain.Common;

/// <summary>
/// The first question of an incident's family violence section (post-MVP item 7, <c>Documents/specs/family-violence.md</c>, D1): whether
/// the officer finds that this is family violence. "Possible" is a call that may involve it, for which the notice to the victim is owed
/// all the same.
/// </summary>
public static class FamilyViolenceAnswers
{
    public const string Yes = "Yes";
    public const string Possible = "Possible";
    public const string No = "No";

    /// <summary>The longest code of any answer of the section, as the columns hold it.</summary>
    public const int MaxLength = 20;

    public static readonly IReadOnlyList<FamilyViolenceChoice> All =
    [
        new(Yes, "Yes, this is family violence"),
        new(Possible, "It may be family violence"),
        new(No, "No"),
    ];

    /// <summary>The answers under which the section is filled in: every question is asked, and each victim is owed the notice.</summary>
    public static bool Concerns(string? answer) => answer is Yes or Possible;
}

/// <summary>Why the written notice was not given to a victim (D3), instead of the time it was. A closed list, so no name is typed here.</summary>
public static class FamilyViolenceNoticeReasons
{
    public const string Child = "Child";
    public const string NotPresent = "NotPresent";
    public const string Refused = "Refused";
    public const string Medical = "Medical";
    public const string Other = "Other";

    public static readonly IReadOnlyList<FamilyViolenceChoice> All =
    [
        new(Child, "The victim is a child"),
        new(NotPresent, "The victim was not there"),
        new(Refused, "The victim refused it"),
        new(Medical, "The victim needed medical care"),
        new(Other, "Another reason, told in the narrative"),
    ];
}

/// <summary>What the officer saw or was told of a victim's injuries (D4).</summary>
public static class FamilyViolenceInjuries
{
    public const string None = "None";
    public const string Reported = "Reported";
    public const string Visible = "Visible";
    public const string Serious = "Serious";

    public static readonly IReadOnlyList<FamilyViolenceChoice> All =
    [
        new(None, "None seen or reported"),
        new(Reported, "Reported, not visible"),
        new(Visible, "Visible"),
        new(Serious, "Serious bodily injury"),
    ];

    /// <summary>An injury there is, or may be, something to photograph of.</summary>
    public static bool IsInjury(string? code) => code is Reported or Visible or Serious;
}

/// <summary>Whether there was family violence between them before (D5): what the officer was told or found, not a conviction.</summary>
public static class FamilyViolenceHistory
{
    public const string Yes = "Yes";
    public const string No = "No";
    public const string Unknown = "Unknown";

    public static readonly IReadOnlyList<FamilyViolenceChoice> All = [new(Yes, "Yes"), new(No, "No"), new(Unknown, "Not known")];
}

/// <summary>Who asked the magistrate for an emergency protective order (D6).</summary>
public static class EmergencyOrderRequesters
{
    public const string Officer = "Officer";
    public const string Victim = "Victim";
    public const string Guardian = "Guardian";
    public const string Prosecutor = "Prosecutor";
    public const string NotRequested = "NotRequested";

    public static readonly IReadOnlyList<FamilyViolenceChoice> All =
    [
        new(Officer, "An officer"),
        new(Victim, "The victim"),
        new(Guardian, "The victim's guardian"),
        new(Prosecutor, "The prosecutor"),
        new(NotRequested, "Nobody has asked"),
    ];
}

/// <summary>The result of a lethality assessment of a victim, for an agency that makes them (D8, <see cref="ConfigurationKeys.FamilyViolenceLethality"/>).</summary>
public static class LethalityResults
{
    public const string HighDanger = "HighDanger";
    public const string NotHighDanger = "NotHighDanger";
    public const string Declined = "Declined";
    public const string NotDone = "NotDone";

    public static readonly IReadOnlyList<FamilyViolenceChoice> All =
    [
        new(HighDanger, "High danger"),
        new(NotHighDanger, "Not high danger"),
        new(Declined, "The victim declined it"),
        new(NotDone, "Not done"),
    ];
}

/// <summary>A code and what a screen or a print calls it.</summary>
public sealed record FamilyViolenceChoice(string Code, string Label);

/// <summary>
/// The parts of the section, as a refusal names them (<c>incident.family-violence.&lt;field&gt;</c>), and what the audit trail calls a
/// change to each: the part, never what was answered.
/// </summary>
public static class FamilyViolenceFields
{
    public const string Answer = "answer";
    public const string ChildrenPresent = "children-present";
    public const string DeadlyWeapon = "deadly-weapon";
    public const string EarlierViolence = "earlier-violence";
    public const string OrderRequestedBy = "order-requested-by";
    public const string FosterHome = "foster-home";
    public const string FosterHomeReportedAt = "foster-home-reported-at";
    public const string SuspectMilitary = "suspect-military";
    public const string MilitaryNoticeAt = "military-notice-at";
    public const string Victims = "victims";

    // Of one victim
    public const string Person = "person";
    public const string NoticeGivenAt = "notice-given-at";
    public const string NoticeNotGiven = "notice-not-given";
    public const string BreathingImpeded = "breathing-impeded";
    public const string Injury = "injury";
    public const string InjuriesPhotographed = "injuries-photographed";
    public const string Lethality = "lethality";

    public static string Label(string field) => field switch
    {
        Answer => "Is this family violence?",
        ChildrenPresent => "Children present",
        DeadlyWeapon => "Deadly weapon used or shown",
        EarlierViolence => "Earlier family violence between them",
        OrderRequestedBy => "Emergency protective order asked for by",
        FosterHome => "The address is a foster home, or somebody involved lives at one",
        FosterHomeReportedAt => "Told Family and Protective Services",
        SuspectMilitary => "The suspect is in the military",
        MilitaryNoticeAt => "Notice sent to the military",
        Victims => "Victims",
        Person => "Victim",
        NoticeGivenAt => "Written notice given",
        NoticeNotGiven => "Why the notice was not given",
        BreathingImpeded => "Breathing or circulation impeded",
        Injury => "Injury",
        InjuriesPhotographed => "Injuries photographed",
        Lethality => "Lethality assessment",
        _ => field,
    };

    /// <summary>
    /// What the audit trail calls the changes, in the same order whatever changed: the victims listed and their notice by name, because those
    /// are asked whatever the answer is, and everything else, the answer with it, as one part. A finer name, or the order the fields changed
    /// in, would say what was found ("breathing impeded"), or that the answer is not "no", the only one that nothing else is asked under.
    /// </summary>
    public static IReadOnlyList<string> ChangeLabels(IEnumerable<string> fields) => [.. fields.Select(ChangeLabel).Distinct().Order(StringComparer.Ordinal)];

    private static string ChangeLabel(string field) => field switch
    {
        NoticeGivenAt or NoticeNotGiven => "notice to the victim",
        Victims or Person => "victims",
        _ => "answers",
    };
}
