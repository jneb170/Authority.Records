namespace Modules.Records.Domain.Common;

/// <summary>
/// The laws a victim pseudonym rests on (roadmap 1.19, decision D13). Texas: the four subchapters of Code of Criminal
/// Procedure chapter 58 that let a victim choose a pseudonym (read 2026-11-27). Elsewhere: the state's law, which the
/// agency cites by hand.
/// </summary>
public static class VictimPseudonyms
{
    /// <summary>A victim of a sex offense (CCP ch. 58, subch. C, arts. 58.101 to 58.107).</summary>
    public const string SexOffense = "SexOffense";

    /// <summary>A victim of stalking, invasive visual recording or indecent assault (subch. D, arts. 58.151 to 58.157).</summary>
    public const string StalkingRecordingIndecentAssault = "StalkingRecordingIndecentAssault";

    /// <summary>A victim of family violence (subch. E, arts. 58.201 to 58.208).</summary>
    public const string FamilyViolence = "FamilyViolence";

    /// <summary>A victim of trafficking of persons (subch. F, arts. 58.251 to 58.256).</summary>
    public const string Trafficking = "Trafficking";

    /// <summary>Another state's law, cited by the agency in <c>BasisCitation</c>.</summary>
    public const string StateLaw = "StateLaw";

    public static readonly IReadOnlyList<string> Texas = [SexOffense, StalkingRecordingIndecentAssault, FamilyViolence, Trafficking];

    /// <summary>The bases an agency under <paramref name="state"/> may record.</summary>
    public static IReadOnlyList<string> For(StateProfile state) => state.HasPublicInformationAct ? Texas : [StateLaw];

    public static string Label(string basis) => basis switch
    {
        SexOffense => "Sex offense victim (CCP ch. 58, subch. C)",
        StalkingRecordingIndecentAssault => "Stalking, invasive visual recording or indecent assault victim (CCP ch. 58, subch. D)",
        FamilyViolence => "Family violence victim (CCP ch. 58, subch. E)",
        Trafficking => "Trafficking victim (CCP ch. 58, subch. F)",
        StateLaw => "State law",
        _ => basis,
    };

    // ---- Duties the basis brings (D13; Texas text read 2026-11-27) ----

    /// <summary>The prosecutor was notified of the pseudonym (CCP arts. 58.153(c)(2), 58.203(c)(2), 58.253(c)(2)).</summary>
    public const string ProsecutorNotified = "ProsecutorNotified";

    /// <summary>A copy of the form went to each other agency or office investigating or prosecuting (art. 58.103(b)).</summary>
    public const string FormCopySent = "FormCopySent";

    /// <summary>The victim was given a copy of the completed form showing it was returned (art. 58.153(c)(3)).</summary>
    public const string VictimGivenCopy = "VictimGivenCopy";

    public static readonly IReadOnlyList<string> Duties = [ProsecutorNotified, FormCopySent, VictimGivenCopy];

    /// <summary>The duties a pseudonym under <paramref name="basis"/> brings.</summary>
    public static IReadOnlyList<string> DutiesFor(string basis) => basis switch
    {
        SexOffense => [FormCopySent],
        StalkingRecordingIndecentAssault => [ProsecutorNotified, VictimGivenCopy],
        FamilyViolence or Trafficking => [ProsecutorNotified],
        _ => [],
    };

    public static string DutyLabel(string duty) => duty switch
    {
        ProsecutorNotified => "Prosecutor notified of the pseudonym",
        FormCopySent => "Copy of the form sent to each other agency or office investigating or prosecuting",
        VictimGivenCopy => "Victim given a copy of the completed form",
        _ => duty,
    };

    /// <summary>
    /// The roles that are not an offender's (decisions D12(a) and D13): a pseudonym is recorded only on a person in one of
    /// these, and a juvenile in any other role, an agency's own roles included, makes a report unreleasable. An allow-list,
    /// so a role this item does not know is treated as an offender's.
    /// </summary>
    public static readonly IReadOnlySet<string> NonOffenderRoles = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "Victim", "ReportingParty", "Witness", "ParentGuardian", "Owner", "Driver", "Passenger", "Deceased", "MissingPerson",
    };

    /// <summary>
    /// The words of a pseudonym that would give the true name away: any word of two or more letters that is one of the
    /// person's recorded names, middle names or aliases (case and accents aside), or the whole pseudonym written as one of
    /// their names. Initials ("J.D.") pass, as the law expects (CCP art. 58.001(2)).
    /// </summary>
    public static bool RevealsName(string pseudonym, IEnumerable<string?> recordedNames)
    {
        var names = recordedNames.Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n!).ToList();
        var whole = Normalise(pseudonym);
        if (names.Any(n => Normalise(n) == whole))
            return true;
        // Each name's words, and each name written without its apostrophes, hyphens and spaces ("OBrien", "AnnLee").
        var nameWords = names.SelectMany(Words).Concat(names.Select(n => string.Concat(Words(n))))
            .Where(w => w.Length >= 2).ToHashSet();
        return Words(pseudonym).Any(nameWords.Contains) || nameWords.Contains(string.Concat(Words(pseudonym)));
    }

    private static string Normalise(string value) => string.Join(' ', Words(value));

    private static IEnumerable<string> Words(string value)
    {
        var folded = new string(value.Normalize(System.Text.NormalizationForm.FormD)
            .Where(c => System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.NonSpacingMark)
            .ToArray()).ToUpperInvariant();
        var word = new System.Text.StringBuilder();
        foreach (var c in folded.Append(' '))
        {
            if (char.IsLetterOrDigit(c))
                word.Append(c);
            else if (word.Length > 0)
            {
                yield return word.ToString();
                word.Clear();
            }
        }
    }

    public const int PseudonymMaxLength = 100;
    public const int CitationMaxLength = 200;
    public const int ReasonMaxLength = 500;
}
