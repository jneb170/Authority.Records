using Modules.Records.Domain.Common;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// The parts only a juvenile's custody record has (post-MVP item 6, <c>Documents/specs/juvenile-custody.md</c>): the juvenile processing
/// office and the time spent there, the parent told, the juvenile court's office told, the magistrate's warnings before a statement, whom
/// the juvenile was released to, and what became of the case. In the same row as the rest, so one save and one version say where the
/// juvenile is. The names here are of people who are not on the report, so the event and what the audit log says of the
/// change name only the part. The old and new names are among the entry's values, for who may open the arrest (roadmap 1.4).
/// </summary>
public sealed partial class ArrestCustody
{
    public const int MaxAdultNameLength = 100;
    public const int MaxParentNoteLength = 500;

    /// <summary>Where the juvenile was processed, an item of the agency's <see cref="PicklistTypes.JuvenileProcessingOffice"/> list.</summary>
    public Guid? ProcessingOfficeId { get; private set; }

    public DateTime? ProcessingInAtUtc { get; private set; }
    public DateTime? ProcessingOutAtUtc { get; private set; }

    /// <summary>The parent, guardian or adult the juvenile lives with who was told, or whom the officer tried to reach.</summary>
    public string? ParentName { get; private set; }

    /// <summary>One of <see cref="JuvenileAdults.MustBeTold"/>.</summary>
    public string? ParentRelation { get; private set; }

    /// <summary>When they were told of the custody and the reason for it.</summary>
    public DateTime? ParentToldAtUtc { get; private set; }

    public string? ParentNote { get; private set; }

    /// <summary>When the office the juvenile court takes notice through (in Texas, the one the juvenile board designates) was told.</summary>
    public DateTime? CourtOfficeToldAtUtc { get; private set; }

    /// <summary>When a magistrate gave the juvenile the warnings a statement needs (in Texas, Family Code 51.095).</summary>
    public DateTime? StatementWarnedAtUtc { get; private set; }

    public string? StatementWarnedBy { get; private set; }

    public string? ReleasedToName { get; private set; }

    /// <summary>One of <see cref="JuvenileAdults"/>.</summary>
    public string? ReleasedToRelation { get; private set; }

    /// <summary>Whether that adult promised to bring the juvenile to court; null while nobody has answered.</summary>
    public bool? ReturnPromised { get; private set; }

    /// <summary>The detention or intake facility, an item of the agency's <see cref="PicklistTypes.JuvenileFacility"/> list.</summary>
    public Guid? JuvenileFacilityId { get; private set; }

    /// <summary>One of <see cref="JuvenileCaseHandlings"/>, with <see cref="CaseHandledAtUtc"/>.</summary>
    public string? CaseHandling { get; private set; }

    public DateTime? CaseHandledAtUtc { get; private set; }

    private JuvenileCustodyEntry? JuvenileEntry
    {
        get
        {
            var entry = new JuvenileCustodyEntry(
                ProcessingOfficeId, Utc(ProcessingInAtUtc), Utc(ProcessingOutAtUtc), ParentName, ParentRelation, Utc(ParentToldAtUtc), ParentNote,
                Utc(CourtOfficeToldAtUtc), Utc(StatementWarnedAtUtc), StatementWarnedBy, ReleasedToName, ReleasedToRelation, ReturnPromised,
                JuvenileFacilityId, CaseHandling, Utc(CaseHandledAtUtc));
            return entry == JuvenileCustodyEntry.Empty ? null : entry;
        }
    }

    private void SetJuvenile(JuvenileCustodyEntry entry)
    {
        ProcessingOfficeId = entry.ProcessingOfficeId;
        ProcessingInAtUtc = entry.ProcessingInAtUtc;
        ProcessingOutAtUtc = entry.ProcessingOutAtUtc;
        ParentName = entry.ParentName;
        ParentRelation = entry.ParentRelation;
        ParentToldAtUtc = entry.ParentToldAtUtc;
        ParentNote = entry.ParentNote;
        CourtOfficeToldAtUtc = entry.CourtOfficeToldAtUtc;
        StatementWarnedAtUtc = entry.StatementWarnedAtUtc;
        StatementWarnedBy = entry.StatementWarnedBy;
        ReleasedToName = entry.ReleasedToName;
        ReleasedToRelation = entry.ReleasedToRelation;
        ReturnPromised = entry.ReturnPromised;
        JuvenileFacilityId = entry.FacilityId;
        CaseHandling = entry.CaseHandling;
        CaseHandledAtUtc = entry.CaseHandledAtUtc;
    }

    private static JuvenileCustodyEntry? Normalized(JuvenileCustodyEntry? typed)
    {
        if (typed is null)
            return null;
        var entry = typed with
        {
            ParentName = Text(typed.ParentName), ParentRelation = Text(typed.ParentRelation), ParentNote = Text(typed.ParentNote),
            StatementWarnedBy = Text(typed.StatementWarnedBy), ReleasedToName = Text(typed.ReleasedToName),
            ReleasedToRelation = Text(typed.ReleasedToRelation), CaseHandling = Text(typed.CaseHandling),
        };
        return entry == JuvenileCustodyEntry.Empty ? null : entry;
    }

    /// <summary>What a juvenile's parts must say together. Who may have them, and that no time is in the future, is checked with the rest.</summary>
    private static void CheckJuvenile(ArrestCustodyEntry whole, IReadOnlyList<string> changed)
    {
        if (whole.Juvenile is not { } entry)
            return;

        foreach (var (field, value, most) in ((string, string?, int)[])
            [
                (ArrestCustodyFields.ParentName, entry.ParentName, MaxAdultNameLength),
                (ArrestCustodyFields.ParentNote, entry.ParentNote, MaxParentNoteLength),
                (ArrestCustodyFields.StatementWarnedBy, entry.StatementWarnedBy, MaxMagistrateNameLength),
                (ArrestCustodyFields.ReleasedToName, entry.ReleasedToName, MaxAdultNameLength),
            ])
            if (value?.Length > most)
                throw Refused(field, $"\"{ArrestCustodyFields.Label(field)}\" takes at most {most} characters.");

        if (entry.ParentRelation is { } parent && !JuvenileAdults.MustBeTold.Contains(parent))
            throw Refused(ArrestCustodyFields.ParentRelation, "Say whether the person told is a parent, a guardian or the adult the juvenile lives with.");
        if (entry.ReleasedToRelation is { } adult && JuvenileAdults.All.All(a => a.Code != adult))
            throw Refused(ArrestCustodyFields.ReleasedToRelation, "Who the juvenile was released to is not one of the choices.");
        if (entry.CaseHandling is { } handling && JuvenileCaseHandlings.All.All(h => h.Code != handling))
            throw Refused(ArrestCustodyFields.CaseHandling, "What became of the case is not one of the choices.");

        if (entry.StatementWarnedBy is not null && entry.StatementWarnedAtUtc is null)
            throw Refused(ArrestCustodyFields.StatementWarnedAt, "Say when the magistrate gave the warnings.");
        if ((entry.ReleasedToName ?? entry.ReleasedToRelation) is not null && whole.ReleasedAtUtc is null)
            throw Refused(ArrestCustodyFields.ReleasedAt, "Say when the juvenile was released.");
        // The referral clock stops at the time, and what stopped it has to be known.
        if (entry.CaseHandling is not null && entry.CaseHandledAtUtc is null)
            throw Refused(ArrestCustodyFields.CaseHandledAt, "Say when the case was referred or handled.");
        if (entry.CaseHandledAtUtc is not null && entry.CaseHandling is null)
            throw Refused(ArrestCustodyFields.CaseHandling, "Say what became of the case.");

        if (entry.ProcessingOutAtUtc is { } left)
        {
            if (entry.ProcessingInAtUtc is not { } brought)
                throw Refused(ArrestCustodyFields.ProcessingInAt, "Say when the juvenile was brought to the processing office.");
            if (left < brought && (changed.Contains(ArrestCustodyFields.ProcessingInAt) || changed.Contains(ArrestCustodyFields.ProcessingOutAt)))
                throw Refused(ArrestCustodyFields.ProcessingOutAt, "The juvenile cannot leave the processing office before they were brought there.");
        }
        if (entry.ProcessingInAtUtc is { } arrived && whole.ReleasedAtUtc is { } released && released < arrived
            && (changed.Contains(ArrestCustodyFields.ProcessingInAt) || changed.Contains(ArrestCustodyFields.ReleasedAt)))
            throw Refused(ArrestCustodyFields.ReleasedAt, "The juvenile cannot be released before they were brought to the processing office.");
        if (whole.Answer == ArrestCustodyAnswers.ProcessingOffice && entry.ProcessingOutAtUtc is not null)
            throw Refused(ArrestCustodyFields.Answer, "The juvenile has left the processing office. Say where they went.");
    }

    private static (string Field, DateTime? At)[] JuvenileTimes(JuvenileCustodyEntry entry) =>
    [
        (ArrestCustodyFields.ProcessingInAt, entry.ProcessingInAtUtc),
        (ArrestCustodyFields.ProcessingOutAt, entry.ProcessingOutAtUtc),
        (ArrestCustodyFields.ParentToldAt, entry.ParentToldAtUtc),
        (ArrestCustodyFields.CourtOfficeToldAt, entry.CourtOfficeToldAtUtc),
        (ArrestCustodyFields.StatementWarnedAt, entry.StatementWarnedAtUtc),
        (ArrestCustodyFields.CaseHandledAt, entry.CaseHandledAtUtc),
    ];
}

/// <summary>A juvenile's own parts of a custody record, as a save gives them: a part left out is cleared.</summary>
public sealed record JuvenileCustodyEntry(
    Guid? ProcessingOfficeId = null,
    DateTime? ProcessingInAtUtc = null,
    DateTime? ProcessingOutAtUtc = null,
    string? ParentName = null,
    string? ParentRelation = null,
    DateTime? ParentToldAtUtc = null,
    string? ParentNote = null,
    DateTime? CourtOfficeToldAtUtc = null,
    DateTime? StatementWarnedAtUtc = null,
    string? StatementWarnedBy = null,
    string? ReleasedToName = null,
    string? ReleasedToRelation = null,
    bool? ReturnPromised = null,
    Guid? FacilityId = null,
    string? CaseHandling = null,
    DateTime? CaseHandledAtUtc = null)
{
    public static JuvenileCustodyEntry Empty { get; } = new();

    /// <summary>
    /// These parts under another answer, for a save that says nothing of them: what only the former answer asked goes, as it does for the
    /// rest of the record, and what is asked under every answer stays.
    /// </summary>
    public JuvenileCustodyEntry Under(string answer)
    {
        var asked = ArrestCustodyAnswers.FieldsOf(answer, juvenile: true);
        var released = asked.Contains(ArrestCustodyFields.ReleasedToName);
        return this with
        {
            ReleasedToName = released ? ReleasedToName : null,
            ReleasedToRelation = released ? ReleasedToRelation : null,
            ReturnPromised = released ? ReturnPromised : null,
            FacilityId = asked.Contains(ArrestCustodyFields.JuvenileFacility) ? FacilityId : null,
        };
    }
}
