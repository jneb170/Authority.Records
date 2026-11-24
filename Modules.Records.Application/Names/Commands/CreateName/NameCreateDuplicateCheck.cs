using Modules.Records.Domain.Matching;

namespace Modules.Records.Application.Names.Commands.CreateName;

/// <summary>How one existing name bears on creating a new one (issue #128).</summary>
public enum NameCreateMatchAction
{
    /// <summary>Shown in the possible-matches panel only; does not stop the create.</summary>
    None = 0,

    /// <summary>The user has to confirm the entry is a different person; a reason is optional.</summary>
    Confirm = 1,

    /// <summary>The user has to confirm the entry is a different person and give a reason.</summary>
    ConfirmWithReason = 2,

    /// <summary>The create is refused: the existing record has to be used.</summary>
    Block = 3
}

/// <summary>
/// The duplicate rule for creating a name (issue #128), on top of the matcher's evidence
/// (master indices specification, section 4.7). Pure, so the decision table is unit tested.
/// <list type="bullet">
/// <item>The same FBI number, SID, or driver licence number and state, with the name matching too
/// and no evidence against: <see cref="NameCreateMatchAction.Block"/>, unless the agency's
/// <c>NameDuplicateIdentifierMatch</c> setting allows a reason instead.</item>
/// <item>One of those identifiers or the same SSN, but with a different name, a conflict, or an
/// unidentified entry: <see cref="NameCreateMatchAction.ConfirmWithReason"/>. A keying error or
/// a shared or stolen number is possible, so the user may go on, but has to say why.</item>
/// <item>Any other strong match, such as the same last name, first name and date of birth:
/// <see cref="NameCreateMatchAction.Confirm"/>, or with a reason when the agency's
/// <c>NameDuplicateStrongMatch</c> setting asks for one. Twins and common names exist.</item>
/// <item>Moderate and weaker matches do not stop the create; the panel shows them.</item>
/// </list>
/// </summary>
public static class NameCreateDuplicateCheck
{
    private static readonly HashSet<string> IdentifierCodes = new(StringComparer.Ordinal)
    {
        NameMatchEvidence.SameFbiNumber.Code,
        NameMatchEvidence.SameStateId.Code,
        NameMatchEvidence.SameDriversLicense.Code
    };

    /// <summary>Evidence that the names agree, which makes an identifier match corroborated.</summary>
    private static readonly HashSet<string> NameAgreementCodes = new(StringComparer.Ordinal)
    {
        NameMatchEvidence.SameNameAndDateOfBirth.Code,
        NameMatchEvidence.NicknameAndDateOfBirth.Code,
        NameMatchEvidence.SameNameNoDateOfBirth.Code,
        NameMatchEvidence.SameLastNameAndDateOfBirth.Code,
        NameMatchEvidence.SameLastNameOnly.Code,
        NameMatchEvidence.SameNameDateOfBirthOneDigit.Code,
        NameMatchEvidence.SameNameDateOfBirthTransposed.Code,
        NameMatchEvidence.SameNameDateOfBirthDayMonthSwapped.Code
    };

    public static NameCreateMatchAction ActionFor(
        NameMatchResult match,
        bool identifierMatchBlocks,
        bool strongMatchRequiresReason)
    {
        ArgumentNullException.ThrowIfNull(match);
        if (!match.IsCandidate)
            return NameCreateMatchAction.None;

        var codes = match.Evidence.Select(e => e.Code).ToHashSet(StringComparer.Ordinal);

        if (codes.Overlaps(IdentifierCodes))
        {
            var corroborated = codes.Overlaps(NameAgreementCodes) && !match.HasConflicts;
            return corroborated && identifierMatchBlocks
                ? NameCreateMatchAction.Block
                : NameCreateMatchAction.ConfirmWithReason;
        }

        if (codes.Contains(NameMatchEvidence.SameSocialSecurityNumber.Code))
            return NameCreateMatchAction.ConfirmWithReason;

        if (match.Strength >= MatchStrength.Strong)
            return strongMatchRequiresReason ? NameCreateMatchAction.ConfirmWithReason : NameCreateMatchAction.Confirm;

        return NameCreateMatchAction.None;
    }
}
