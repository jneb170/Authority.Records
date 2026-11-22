using Modules.Records.Domain.Common;

namespace Modules.Records.Domain.Matching;

/// <summary>
/// Scores how likely an existing name is to be the person or business being entered, for
/// "search before create" (LEITSC section 2). Pure and deterministic: it compares two
/// profiles and returns evidence. It never merges, links or decides; a person reviews the
/// ranked candidates.
/// <para>
/// Signals and strengths follow the rms-data-entry skill (references/master-indices.md).
/// Not yet covered, and planned for phase 2: aliases and additional dates of birth, the
/// nickname table (William, Bill, Billy), SID numbers, and an unidentified-person flag.
/// </para>
/// </summary>
public static class NameMatcher
{
    public static NameMatchResult Compare(NameMatchProfile probe, NameMatchProfile candidate)
    {
        ArgumentNullException.ThrowIfNull(probe);
        ArgumentNullException.ThrowIfNull(candidate);

        if (!string.Equals(probe.NameType, candidate.NameType, StringComparison.Ordinal))
            return NameMatchResult.None;

        var evidence = new List<MatchEvidence>();
        AddIdentifierEvidence(probe, candidate, evidence);

        var nameRelated = probe.NameType == NameTypes.Business
            ? AddBusinessNameEvidence(probe, candidate, evidence)
            : AddPersonNameEvidence(probe, candidate, evidence);

        if (nameRelated)
            AddContactEvidence(probe, candidate, evidence);

        if (probe.NameType != NameTypes.Business
            && probe.SexId is { } sexA && candidate.SexId is { } sexB && sexA != sexB)
            evidence.Add(NameMatchEvidence.DifferentSex);

        // Conflicts only matter on a candidate that something points to.
        if (!evidence.Any(e => e.Points > 0))
            return NameMatchResult.None;

        var ordered = evidence
            .OrderByDescending(e => e.Strength)
            .ThenByDescending(e => e.Points)
            .ToList();

        var score = Math.Clamp(ordered.Sum(e => e.Points), 0, 100);
        var strength = ordered.Where(e => e.Points > 0).Max(e => e.Strength);
        return new NameMatchResult(score, strength, ordered);
    }

    private static void AddIdentifierEvidence(NameMatchProfile probe, NameMatchProfile candidate, List<MatchEvidence> evidence)
    {
        var fbiA = MatchNormalizer.Identifier(probe.FbiNumber);
        var fbiB = MatchNormalizer.Identifier(candidate.FbiNumber);
        if (fbiA.Length > 0 && fbiB.Length > 0)
            evidence.Add(fbiA == fbiB ? NameMatchEvidence.SameFbiNumber : NameMatchEvidence.DifferentFbiNumber);

        var dlA = MatchNormalizer.Identifier(probe.DriversLicenseNumber);
        var dlB = MatchNormalizer.Identifier(candidate.DriversLicenseNumber);
        if (dlA.Length > 0 && dlA == dlB)
        {
            // The same number in two different states is two different licences. With the state
            // missing on either record it may be the same one, which a person should look at.
            if (probe.DriversLicenseStateId is not { } stateA || candidate.DriversLicenseStateId is not { } stateB)
                evidence.Add(NameMatchEvidence.SameDriversLicenseStateUnknown);
            else if (stateA == stateB)
                evidence.Add(NameMatchEvidence.SameDriversLicense);
        }

        var ssnA = MatchNormalizer.Digits(probe.SocialSecurityNumber);
        var ssnB = MatchNormalizer.Digits(candidate.SocialSecurityNumber);
        if (ssnA.Length == 9 && ssnA == ssnB)
            evidence.Add(NameMatchEvidence.SameSocialSecurityNumber);
    }

    /// <returns>True when the names are related at all, so contact evidence can count.</returns>
    private static bool AddPersonNameEvidence(NameMatchProfile probe, NameMatchProfile candidate, List<MatchEvidence> evidence)
    {
        var lastA = MatchNormalizer.NameForms(probe.LastOrBusinessName);
        var lastB = MatchNormalizer.NameForms(candidate.LastOrBusinessName);
        var firstA = MatchNormalizer.Name(probe.FirstName);
        var firstB = MatchNormalizer.Name(candidate.FirstName);

        var sameName = lastA.Intersect(lastB).Any() && firstA.Length > 0 && firstA == firstB;
        var soundAlike = !sameName
            && SoundAlike(lastA, lastB)
            && firstA.Length > 0 && firstB.Length > 0
            && Soundex.Encode(firstA) == Soundex.Encode(firstB);
        var swapped = !sameName
            && firstA.Length > 0 && firstB.Length > 0
            && lastA.Contains(firstB) && lastB.Contains(firstA);

        var dob = DateOfBirthComparer.Compare(probe.DateOfBirth, candidate.DateOfBirth);

        // Only a last name was entered (an unknown or partly identified person): the same last
        // name is weak on its own and counts for more with the same date of birth.
        if (firstA.Length == 0)
        {
            if (!lastA.Intersect(lastB).Any())
                return false;

            evidence.Add(dob == DateOfBirthComparison.Exact
                ? NameMatchEvidence.SameLastNameAndDateOfBirth
                : NameMatchEvidence.SameLastNameOnly);
            if (dob == DateOfBirthComparison.Different)
                evidence.Add(NameMatchEvidence.DifferentDateOfBirth);
            return true;
        }

        if (sameName)
        {
            evidence.Add(dob switch
            {
                DateOfBirthComparison.Exact => NameMatchEvidence.SameNameAndDateOfBirth,
                DateOfBirthComparison.DayMonthSwapped => NameMatchEvidence.SameNameDateOfBirthDayMonthSwapped,
                DateOfBirthComparison.Transposed => NameMatchEvidence.SameNameDateOfBirthTransposed,
                DateOfBirthComparison.OneDigitDifferent => NameMatchEvidence.SameNameDateOfBirthOneDigit,
                DateOfBirthComparison.Unknown => NameMatchEvidence.SameNameNoDateOfBirth,
                _ => NameMatchEvidence.DifferentDateOfBirth
            });
        }
        else
        {
            if (soundAlike && dob == DateOfBirthComparison.Exact)
                evidence.Add(NameMatchEvidence.SoundAlikeNameAndDateOfBirth);
            if (swapped)
                evidence.Add(NameMatchEvidence.NamesSwapped);
            if (dob == DateOfBirthComparison.Different)
                evidence.Add(NameMatchEvidence.DifferentDateOfBirth);
        }

        return sameName || soundAlike || swapped;
    }

    private static bool AddBusinessNameEvidence(NameMatchProfile probe, NameMatchProfile candidate, List<MatchEvidence> evidence)
    {
        var a = MatchNormalizer.Name(probe.LastOrBusinessName);
        var b = MatchNormalizer.Name(candidate.LastOrBusinessName);
        if (a.Length == 0 || b.Length == 0)
            return false;

        if (a == b)
        {
            evidence.Add(NameMatchEvidence.SameBusinessName);
            return true;
        }

        if (Soundex.Encode(a) == Soundex.Encode(b))
        {
            evidence.Add(NameMatchEvidence.SoundAlikeBusinessName);
            return true;
        }

        return false;
    }

    private static void AddContactEvidence(NameMatchProfile probe, NameMatchProfile candidate, List<MatchEvidence> evidence)
    {
        var phonesA = probe.Phones.Select(MatchNormalizer.Phone).Where(p => p.Length > 0).ToHashSet();
        if (candidate.Phones.Select(MatchNormalizer.Phone).Any(phonesA.Contains))
            evidence.Add(NameMatchEvidence.SameNameAndPhone);

        if (probe.LocationIds.Any(id => id != Guid.Empty && candidate.LocationIds.Contains(id)))
            evidence.Add(NameMatchEvidence.SameNameAndAddress);
    }

    private static bool SoundAlike(IReadOnlyList<string> formsA, IReadOnlyList<string> formsB)
    {
        var codesA = formsA.Select(Soundex.Encode).Where(c => c.Length > 0).ToHashSet();
        return formsB.Select(Soundex.Encode).Any(codesA.Contains);
    }
}
