using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Domain.Entities;

/// <summary>The kind of entry of a report an answer that may be filled in is on.</summary>
public enum FilledAnswerEntry
{
    /// <summary>The report itself.</summary>
    Report,
    Offense,
    Victim,

    /// <summary>The report's unknown offender (00), and no other offender.</summary>
    UnknownOffender,

    /// <summary>A charge's link to the report, which is saved beside the report: the handler that makes the link lists it.</summary>
    ChargeLink,
}

/// <summary>One answer the entry page may fill in (roadmap 4.13, entry by type, E12, E13 and E16).</summary>
/// <param name="Answer">The NIBRS data element's number, or <see cref="IncidentFilledAnswer.Offense"/> or <see cref="IncidentFilledAnswer.Charge"/>.</param>
/// <param name="On">The kind of entry it is on.</param>
/// <param name="Kinds">The kinds of fill it may be.</param>
/// <param name="Follows">Whether an untouched one follows a later entry (<see cref="Incident.FollowFilledAnswer"/>).</param>
/// <param name="OnlyValue">The one value it is ever filled in with, where there is only one.</param>
public sealed record FillableAnswer(string Answer, FilledAnswerEntry On, IReadOnlyList<FilledAnswerKind> Kinds, bool Follows, string? OnlyValue = null);

/// <summary>
/// The answers the entry page may fill in, and no others (roadmap 4.13, entry by type, E12 to E16): a closed list, with a test
/// for each row. Never on it: bias (8A) and anything of the family violence section, which are always asked (E15); a person's
/// age, sex and race (26 to 28, 37 to 39), which the save of a victim or an offender copies from the name record and nobody
/// lists; and any answer on a property entry.
/// </summary>
public static class FilledAnswerRules
{
    /// <summary>DE 2A, the report's cargo theft answer: a usual answer (E16), and only "not a cargo theft".</summary>
    public const string CargoTheft = "2A";

    /// <summary>DE 8, offender suspected of using: a usual answer (E16), only N, and only where nobody saw anyone.</summary>
    public const string SuspectedOfUsing = "8";

    /// <summary>DE 24, the offenses a victim is connected to.</summary>
    public const string VictimOffenses = "24";

    /// <summary>DE 35, a victim's relationships to the offenders (stored with DE 34, the offender's number).</summary>
    public const string VictimRelationships = "35";

    /// <summary>DE 36, the offender's number: listed only for the unknown offender, 00.</summary>
    public const string OffenderNumber = "36";

    private static readonly FilledAnswerKind[] FromTypeOrEntries = [FilledAnswerKind.FromType, FilledAnswerKind.FromEntries];
    private static readonly FilledAnswerKind[] FromEntries = [FilledAnswerKind.FromEntries];
    private static readonly FilledAnswerKind[] Usual = [FilledAnswerKind.Usual];

    public static IReadOnlyList<FillableAnswer> All { get; } =
    [
        new(IncidentFilledAnswer.Offense, FilledAnswerEntry.Offense, FromTypeOrEntries, Follows: false),
        new("7", FilledAnswerEntry.Offense, FromTypeOrEntries, Follows: true),
        new(SuspectedOfUsing, FilledAnswerEntry.Offense, Usual, Follows: true, OnlyValue: "N"),
        new("9", FilledAnswerEntry.Offense, FromEntries, Follows: true),
        new("11", FilledAnswerEntry.Offense, FromEntries, Follows: true),
        new("13", FilledAnswerEntry.Offense, FromEntries, Follows: true),
        new("14", FilledAnswerEntry.Offense, FromEntries, Follows: true),
        new(VictimOffenses, FilledAnswerEntry.Victim, FromEntries, Follows: true),
        new("25", FilledAnswerEntry.Victim, FromTypeOrEntries, Follows: true),
        new("33", FilledAnswerEntry.Victim, FromEntries, Follows: true),
        new(VictimRelationships, FilledAnswerEntry.Victim, FromEntries, Follows: true),
        new(OffenderNumber, FilledAnswerEntry.UnknownOffender, FromEntries, Follows: false, OnlyValue: "00"),
        new(CargoTheft, FilledAnswerEntry.Report, Usual, Follows: true, OnlyValue: "N"),
        new(IncidentFilledAnswer.Charge, FilledAnswerEntry.ChargeLink, [FilledAnswerKind.FromType], Follows: false),
    ];

    /// <summary>The rule of that answer, or null for one that is never filled in.</summary>
    public static FillableAnswer? Find(string? answer) =>
        All.FirstOrDefault(a => string.Equals(a.Answer, answer?.Trim(), StringComparison.Ordinal));

    /// <summary>Whether that answer may be filled in as that kind with that value, whatever entry it is on.</summary>
    public static bool Allows(FillableAnswer rule, FilledAnswerKind kind, string? value) =>
        rule.Kinds.Contains(kind) && (rule.OnlyValue is null || string.Equals(rule.OnlyValue, value?.Trim(), StringComparison.Ordinal));

    /// <summary>
    /// Why a usual answer (E16) is not one on a report with that offender and those offenses, or null where it is, and for every
    /// other answer: "not suspected of using" only where nobody saw anyone, "not a cargo theft" only beside an offense that asks it.
    /// </summary>
    public static string? WhyNotUsual(FillableAnswer rule, bool isOffenderUnknown, IEnumerable<string> offenseCodes) => rule.Answer switch
    {
        SuspectedOfUsing when !isOffenderUnknown =>
            "\"Not suspected of using\" is filled in only on a report whose offender is unknown (00). Where someone was seen, it is asked.",
        CargoTheft when !NibrsOffenseFields.UsesCargoTheft(offenseCodes) =>
            "\"Not a cargo theft\" is filled in only on a report with an offense that asks about cargo theft.",
        _ => null,
    };
}

/// <summary>What became of one answer a follow was asked for (roadmap 4.13, entry by type, E13).</summary>
public enum FilledAnswerFollowOutcome
{
    /// <summary>The answer was untouched and now holds the new value, or is empty; the list went with it.</summary>
    Followed,

    /// <summary>The answer already held that value.</summary>
    Unchanged,

    /// <summary>The answer is not on the list: the officer chose or changed it, or it was never filled in. Nothing changed.</summary>
    NotListed,

    /// <summary>The answer is listed and does not hold the listed value, which nothing in the application leaves. Nothing changed, and it stays listed.</summary>
    Differs,

    /// <summary>
    /// The answer is listed, and the new value would erase what the officer entered beside it: the drug types not seized, which
    /// only an offense whose property answer (14) is None has. Nothing changed, and it stays listed.
    /// </summary>
    Kept,
}

/// <summary>One answer of a follow, and what became of it.</summary>
/// <param name="Was">The value before, for one that was followed.</param>
/// <param name="Now">The value after; null when the answer was emptied.</param>
public sealed record FilledAnswerFollow(string Answer, Guid EntryId, FilledAnswerFollowOutcome Outcome, string? Was = null, string? Now = null);

/// <summary>
/// The rules of the list of filled-in answers (roadmap 4.13, entry by type, E13 and E14).
/// <para>
/// <b>A listed answer is one nobody chose, whether or not it still holds the listed value.</b> An answer leaves the list only
/// when the officer's own save changes it, or when its entry leaves the report. Where the report itself changes a listed answer
/// (a victim's offenses when an offense is removed or reclassified or the type changed, a victim's relationships when an
/// offender is removed) the listed value goes with it, and so it does where a court order edits the stored rows without the report
/// (<c>CourtOrderRemoval</c>). A row whose value did not match all the same would still be listed: nothing reads it as the officer's own.
/// </para>
/// <para>Two answers of several codes are the same answer in whatever order the codes were ticked (<see cref="IsSameAnswer"/>).</para>
/// </summary>
public sealed partial class Incident
{
    /// <summary>The refusal of an answer that is never filled in, or not as that kind or with that value.</summary>
    public const string FilledAnswerNotFillableCode = "incident.filled-answer.not-fillable";

    /// <summary>The refusal to list an answer the report does not hold with that value.</summary>
    public const string FilledAnswerDiffersCode = "incident.filled-answer.differs";

    /// <summary>
    /// The answer as the report stores it, several codes joined with commas (<see cref="NibrsCodeRules.Join"/>), or null where
    /// it is empty, the entry is not of the answer's kind, or the answer is not one that may be filled in.
    /// </summary>
    public string? StoredAnswer(string answer, Guid entryId)
    {
        if (FilledAnswerRules.Find(answer) is not { } rule)
            return null;
        var stored = rule.On switch
        {
            FilledAnswerEntry.Report when entryId == Id => CargoTheft switch { true => "Y", false => "N", _ => null },
            FilledAnswerEntry.Offense when _offenses.FirstOrDefault(o => o.Id == entryId) is { } offense => rule.Answer switch
            {
                IncidentFilledAnswer.Offense => offense.OffenseCode,
                "7" => offense.AttemptedCompleted,
                FilledAnswerRules.SuspectedOfUsing => offense.OffenderSuspectedOfUsing,
                "9" => offense.LocationType,
                "11" => offense.MethodOfEntry,
                "13" => offense.Weapons,
                "14" => offense.PropertyLoss,
                _ => null,
            },
            FilledAnswerEntry.Victim when _victims.FirstOrDefault(v => v.Id == entryId) is { } victim => rule.Answer switch
            {
                FilledAnswerRules.VictimOffenses => victim.OffenseCodes,
                "25" => victim.VictimType,
                "33" => victim.Injuries,
                FilledAnswerRules.VictimRelationships => victim.Relationships,
                _ => null,
            },
            FilledAnswerEntry.UnknownOffender when _offenders.FirstOrDefault(o => o.Id == entryId) is { IsUnknown: true } unknown => unknown.SequenceLabel,
            _ => null,
        };
        return string.IsNullOrEmpty(stored) ? null : stored;
    }

    /// <summary>
    /// Lists an answer the entry page says it filled in (E13), only where it may be filled in at all (<see cref="FilledAnswerRules"/>)
    /// and the report holds that value: the page's word alone lists nothing. A charge's link is listed by the handler
    /// that makes it (<see cref="NoteFilledAnswer"/>).
    /// </summary>
    public IncidentFilledAnswer ListFilledAnswer(string answer, Guid entryId, string value, FilledAnswerKind kind, IModificationContext context)
    {
        EnsureDraftForEntry(context, "Answers are filled in only while a report is a draft.");
        var rule = FilledAnswerRules.Find(answer);
        if (rule is null || rule.On == FilledAnswerEntry.ChargeLink || !FilledAnswerRules.Allows(rule, kind, value))
            throw new DomainException(FilledAnswerNotFillableCode,
                $"\"{answer}\" is not an answer the entry page fills in as {kind}, or not with that value.");
        // E16: a usual answer is one only on the reports the ruling is about.
        if (FilledAnswerRules.WhyNotUsual(rule, _offenders.Any(o => o.IsUnknown), _offenses.Select(o => o.OffenseCode)) is { } reason)
            throw new DomainException(FilledAnswerNotFillableCode, reason);
        if (StoredAnswer(rule.Answer, entryId) is not { } stored || !IsSameAnswer(stored, value?.Trim()))
            throw new DomainException(FilledAnswerDiffersCode,
                $"The report does not hold that value for answer {rule.Answer} on that entry, so it is not listed as filled in.");
        return NoteFilledAnswer(rule.Answer, entryId, stored, kind, context);
    }

    /// <summary>
    /// Keeps an untouched answer in step with a later entry on a draft (E13): compare and set. The answer changes only while it
    /// is listed and still holds the listed value; then it takes <paramref name="value"/> (null empties it), and the listed value
    /// goes with it, or the row goes where the answer is now empty. An answer the officer chose or changed is not listed and is
    /// never changed here. A followed answer is one nobody has checked (E14). It moves the report's version, unlike the segments' own
    /// saves: an editor of the entry that was opened before still holds the old value, and its save would make that the officer's.
    /// </summary>
    public FilledAnswerFollow FollowFilledAnswer(string answer, Guid entryId, string? value, IModificationContext context)
    {
        EnsureDraftForEntry(context, "An answer follows the entries only while the report is a draft.");
        var rule = FilledAnswerRules.Find(answer);
        if (rule is null || !rule.Follows)
            throw new DomainException(FilledAnswerNotFillableCode, $"\"{answer}\" is not an answer that follows the entries.");
        if (FindFilledAnswer(rule.Answer, entryId) is not { } listed)
            return new FilledAnswerFollow(rule.Answer, entryId, FilledAnswerFollowOutcome.NotListed);
        var stored = StoredAnswer(rule.Answer, entryId);
        if (!IsSameAnswer(stored, listed.Value))
            return new FilledAnswerFollow(rule.Answer, entryId, FilledAnswerFollowOutcome.Differs);

        var next = string.IsNullOrWhiteSpace(value) ? null : IncidentFilledAnswer.CheckValue(value).ToUpperInvariant();
        if (IsSameAnswer(next, stored))
            return new FilledAnswerFollow(rule.Answer, entryId, FilledAnswerFollowOutcome.Unchanged, stored, stored);
        if (next is not null && !FilledAnswerRules.Allows(rule, listed.Kind, next))
            throw new DomainException(FilledAnswerNotFillableCode, $"Answer {rule.Answer} is never filled in with that value.");
        // The drug types not seized are the officer's own, and go with None only: another property answer would erase them unasked.
        if (rule.Answer == "14" && FindOffense(entryId).DrugTypesNotSeized is not null)
            return new FilledAnswerFollow(rule.Answer, entryId, FilledAnswerFollowOutcome.Kept);

        var label = SetFollowedAnswer(rule, entryId, next, context);
        var now = StoredAnswer(rule.Answer, entryId);
        if (now is null)
            _filledAnswers.Remove(listed);
        else
            listed.MoveTo(now);
        ForgetStateAnswersChecked();
        MarkContentChanged();
        RaiseNibrsChanged(label.Segment, entryId, IncidentNibrsChanges.Updated, $"{label.Entry}: answer {rule.Answer} followed the entries", context);
        return new FilledAnswerFollow(rule.Answer, entryId, FilledAnswerFollowOutcome.Followed, stored, now);
    }

    /// <summary>Writes a followed answer through the checks its own editor's save makes, and says which segment it is on.</summary>
    private (string Segment, string Entry) SetFollowedAnswer(FillableAnswer rule, Guid entryId, string? next, IModificationContext context)
    {
        IReadOnlyList<string> codes = NibrsCodeRules.Split(next);
        try
        {
            switch (rule.On)
            {
                case FilledAnswerEntry.Offense:
                    var offense = FindOffense(entryId);
                    if (rule.Answer == "14")
                    {
                        SetPropertyLoss(offense, next, [], context, raise: false);
                    }
                    else
                    {
                        var details = offense.Details;
                        offense.Apply(rule.Answer switch
                        {
                            "7" => details with { AttemptedCompleted = next },
                            FilledAnswerRules.SuspectedOfUsing => details with { OffenderSuspectedOfUsing = codes },
                            "9" => details with { LocationType = next },
                            "11" => details with { MethodOfEntry = next },
                            _ => details with { Weapons = [.. codes.Select(NibrsWeapon.Parse)] },
                        });
                    }
                    return (IncidentNibrsSegments.Offense, offense.OffenseCode);

                case FilledAnswerEntry.Victim:
                    var victim = FindVictim(entryId);
                    var answers = victim.Details;
                    answers = rule.Answer switch
                    {
                        FilledAnswerRules.VictimOffenses => answers with { OffenseCodes = codes },
                        "25" => answers with { VictimType = next ?? string.Empty },
                        "33" => answers with { Injuries = codes },
                        _ => answers with { Relationships = [.. codes.Select(NibrsRelationship.Parse)] },
                    };
                    CheckVictimReferences(answers, exceptVictimId: victim.Id);
                    victim.Apply(answers);
                    return (IncidentNibrsSegments.Victim, $"Victim {victim.SequenceLabel}");

                default:
                    // The report's cargo answer: only "not a cargo theft" is ever filled in, so it follows to that or to no answer.
                    CargoTheft = next is null ? null : false;
                    return (IncidentNibrsSegments.Administrative, "Cargo theft (DE 2A)");
            }
        }
        catch (Exception malformed) when (malformed is FormatException or ArgumentException or IndexOutOfRangeException)
        {
            throw new DomainException("nibrs.value.invalid", $"That is not a value answer {rule.Answer} takes.");
        }
    }

    /// <summary>
    /// Runs the officer's own save of one entry, and takes off the list each answer on it that the save changed to something
    /// other than the value filled in: it is theirs now (E13). One the save left as it was stays listed, and so does one the
    /// save set to the listed value or wrote with the same codes in another order.
    /// </summary>
    private void ByTheOfficer(Guid entryId, Action save)
    {
        var before = _filledAnswers.Where(a => a.EntryId == entryId).Select(a => (a.Answer, a.Value, Stored: StoredAnswer(a.Answer, entryId))).ToList();
        save();
        foreach (var (answer, listed, stored) in before)
        {
            var now = StoredAnswer(answer, entryId);
            if (now is not null && IsSameAnswer(listed, now))
                FindFilledAnswer(answer, entryId)?.MoveTo(now);
            else if (!IsSameAnswer(stored, now))
                ForgetFilledAnswers(entryId, answer);
        }
    }

    /// <summary>
    /// Changes an answer on every victim as a consequence of something else (an offense or an offender that went, a
    /// reclassification, a change of type), and moves each victim's listed value with it. Nobody chose the new value, so the
    /// answer stays listed with it; where the answer is now empty its row goes. A row that did not hold the answer's value
    /// before is left as it is: still listed. On a draft the record of the check goes too: whoever submitted it saw another value
    /// (E14). Past Draft it stays, with its time: the next submit records anew, and an agency that reviews no reports has none.
    /// </summary>
    private void OnVictimsByTheReport(string answer, Action<IncidentVictim> change)
    {
        foreach (var victim in _victims)
        {
            var before = StoredAnswer(answer, victim.Id);
            change(victim);
            var after = StoredAnswer(answer, victim.Id);
            if (string.Equals(before, after, StringComparison.Ordinal) || FindFilledAnswer(answer, victim.Id) is not { } listed
                || !IsSameAnswer(listed.Value, before))
                continue;
            if (Status == RecordStatus.Draft)
                ForgetStateAnswersChecked();
            if (after is null)
                _filledAnswers.Remove(listed);
            else
                listed.MoveTo(after);
        }
    }

    /// <summary>
    /// Records the check of the filled-in answers (E14): by the submit for review, or by the open of a draft where the agency
    /// does not review incident reports. Who and when, for a report that lists any, and again at each submit: a report that was
    /// returned and is submitted again was checked by whoever submits it now, and one that lists none any more (the officer
    /// changed each answer) has no check to record. Nothing else writes the two columns.
    /// </summary>
    private void NoteStateAnswersChecked(Guid userId)
    {
        ForgetStateAnswersChecked();
        if (_filledAnswers.Count == 0)
            return;
        StateAnswersCheckedOnUtc = Clock.UtcNow;
        StateAnswersCheckedByUserId = userId;
    }

    /// <summary>A filled-in answer now holds a value nobody has looked at, so the report is not a checked one (E14).</summary>
    private void ForgetStateAnswersChecked()
    {
        StateAnswersCheckedOnUtc = null;
        StateAnswersCheckedByUserId = null;
    }

    /// <summary>
    /// Whether two stored answers are the same one: the same codes, in whatever order. An editor writes the codes as they were
    /// ticked, and one unticked and ticked again changes no answer.
    /// </summary>
    private static bool IsSameAnswer(string? one, string? other) =>
        string.Equals(one, other, StringComparison.Ordinal)
        || (one is not null && other is not null && NibrsCodeRules.Split(one).Order(StringComparer.Ordinal)
            .SequenceEqual(NibrsCodeRules.Split(other).Order(StringComparer.Ordinal), StringComparer.Ordinal));
}
