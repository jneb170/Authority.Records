using Modules.Records.Domain.Common;

namespace Modules.Records.Domain.Matching;

/// <summary>
/// Scores how likely an existing name is to be the person or business being entered, for
/// "search before create" (LEITSC section 2). Pure and deterministic: it compares two
/// profiles and returns evidence. It never merges, links or decides; a person reviews the
/// ranked candidates.
/// <para>
/// Signals and strengths follow the rms-data-entry skill (references/master-indices.md).
/// Aliases and additional dates of birth are matched with the same weight as the primary
/// values: every name on one record is compared with every name on the other, and every date
/// of birth with every date of birth, and the best combination counts. A note says when an
/// alias or another date of birth made the match.
/// </para>
/// <para>
/// A name flagged unidentified ("John Doe") has a placeholder name, so on either side only
/// identifiers count: two unidentified entries never match each other on name, and an
/// unidentified entry never matches a real person called Doe.
/// </para>
/// </summary>
public static class NameMatcher
{
    /// <summary>Evidence that compared a date of birth, so a note can say another one matched.</summary>
    private static readonly HashSet<string> DateOfBirthEvidenceCodes = new(StringComparer.Ordinal)
    {
        NameMatchEvidence.SameNameAndDateOfBirth.Code,
        NameMatchEvidence.NicknameAndDateOfBirth.Code,
        NameMatchEvidence.SoundAlikeNameAndDateOfBirth.Code,
        NameMatchEvidence.SameNameDateOfBirthOneDigit.Code,
        NameMatchEvidence.SameNameDateOfBirthTransposed.Code,
        NameMatchEvidence.SameNameDateOfBirthDayMonthSwapped.Code,
        NameMatchEvidence.SameLastNameAndDateOfBirth.Code
    };

    public static NameMatchResult Compare(NameMatchProfile probe, NameMatchProfile candidate, NicknameTable? nicknames = null)
    {
        ArgumentNullException.ThrowIfNull(probe);
        ArgumentNullException.ThrowIfNull(candidate);
        nicknames ??= NicknameTable.Empty;

        if (!string.Equals(probe.NameType, candidate.NameType, StringComparison.Ordinal))
            return NameMatchResult.None;

        var evidence = new List<MatchEvidence>();
        AddIdentifierEvidence(probe, candidate, evidence);

        if (!probe.IsUnidentified && !candidate.IsUnidentified)
        {
            var nameRelated = probe.NameType == NameTypes.Business
                ? AddBusinessNameEvidence(probe, candidate, evidence)
                : AddPersonNameEvidence(probe, candidate, nicknames, evidence);

            if (nameRelated)
                AddContactEvidence(probe, candidate, evidence);
        }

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

        AddStateIdEvidence(probe, candidate, evidence);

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

    /// <summary>
    /// A state issues one SID per person, so the same number from the same state is as good as
    /// the FBI number, and two different numbers from the same state are a conflict. The same
    /// number from two different states says nothing.
    /// </summary>
    private static void AddStateIdEvidence(NameMatchProfile probe, NameMatchProfile candidate, List<MatchEvidence> evidence)
    {
        var a = StateIds(probe);
        var b = StateIds(candidate);
        if (a.Count == 0 || b.Count == 0)
            return;

        var sameNumber = a.SelectMany(x => b.Where(y => y.Number == x.Number), (x, y) => (A: x, B: y)).ToList();
        if (sameNumber.Any(p => p.A.Issuer.Length > 0 && p.A.Issuer == p.B.Issuer))
        {
            evidence.Add(NameMatchEvidence.SameStateId);
            return;
        }

        if (sameNumber.Any(p => p.A.Issuer.Length == 0 || p.B.Issuer.Length == 0))
        {
            evidence.Add(NameMatchEvidence.SameStateIdIssuerUnknown);
            return;
        }

        var sharedIssuers = a.Select(x => x.Issuer).Where(i => i.Length > 0)
            .Intersect(b.Select(y => y.Issuer).Where(i => i.Length > 0));
        if (sharedIssuers.Any())
            evidence.Add(NameMatchEvidence.DifferentStateId);
    }

    private static List<(string Number, string Issuer)> StateIds(NameMatchProfile profile) =>
        profile.StateIds
            .Select(s => (Number: MatchNormalizer.Identifier(s.Number), Issuer: MatchNormalizer.Identifier(s.IssuingAuthority)))
            .Where(s => s.Number.Length > 0)
            .Distinct()
            .ToList();

    /// <returns>True when the names are related at all, so contact evidence can count.</returns>
    private static bool AddPersonNameEvidence(
        NameMatchProfile probe,
        NameMatchProfile candidate,
        NicknameTable nicknames,
        List<MatchEvidence> evidence)
    {
        var (dob, usedOtherDob) = BestDateOfBirth(probe, candidate);

        List<MatchEvidence>? best = null;
        var bestPoints = int.MinValue;
        var bestUsedAlias = false;

        // Primary names come first, so a tie keeps the primary name and adds no alias note.
        foreach (var a in PersonNames(probe))
        {
            foreach (var b in PersonNames(candidate))
            {
                var pairEvidence = new List<MatchEvidence>();
                if (!AddPersonNamePairEvidence(a, b, dob, nicknames, pairEvidence))
                    continue;

                var points = pairEvidence.Sum(e => e.Points);
                if (points > bestPoints)
                {
                    best = pairEvidence;
                    bestPoints = points;
                    bestUsedAlias = a.IsAlias || b.IsAlias;
                }
            }
        }

        if (best is null)
            return false;

        evidence.AddRange(best);
        if (bestUsedAlias && best.Any(e => e.Points > 0))
            evidence.Add(NameMatchEvidence.MatchedOnAlias);
        if (usedOtherDob && best.Any(e => DateOfBirthEvidenceCodes.Contains(e.Code)))
            evidence.Add(NameMatchEvidence.MatchedOnOtherDateOfBirth);
        return true;
    }

    private static bool AddPersonNamePairEvidence(
        PersonName a,
        PersonName b,
        DateOfBirthComparison dob,
        NicknameTable nicknames,
        List<MatchEvidence> evidence)
    {
        var lastA = a.LastForms;
        var lastB = b.LastForms;
        var firstA = a.First;
        var firstB = b.First;
        var sameLast = lastA.Intersect(lastB).Any();

        var sameName = sameLast && firstA.Length > 0 && firstA == firstB;
        var nickname = !sameName && sameLast && nicknames.AreEquivalent(firstA, firstB);
        var soundAlike = !sameName && !nickname
            && SoundAlike(lastA, lastB)
            && firstA.Length > 0 && firstB.Length > 0
            && Soundex.Encode(firstA) == Soundex.Encode(firstB);
        var swapped = !sameName
            && firstA.Length > 0 && firstB.Length > 0
            && lastA.Contains(firstB) && lastB.Contains(firstA);

        // Only a last name was entered (an unknown or partly identified person): the same last
        // name is weak on its own and counts for more with the same date of birth.
        if (firstA.Length == 0)
        {
            if (!sameLast)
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
            // A nickname or a sound-alike name is only evidence with the same date of birth.
            if (nickname && dob == DateOfBirthComparison.Exact)
                evidence.Add(NameMatchEvidence.NicknameAndDateOfBirth);
            if (soundAlike && dob == DateOfBirthComparison.Exact)
                evidence.Add(NameMatchEvidence.SoundAlikeNameAndDateOfBirth);
            if (swapped)
                evidence.Add(NameMatchEvidence.NamesSwapped);
            if (dob == DateOfBirthComparison.Different)
                evidence.Add(NameMatchEvidence.DifferentDateOfBirth);
        }

        return sameName || nickname || soundAlike || swapped;
    }

    /// <summary>
    /// The closest pair of dates of birth across both records' primary and additional dates.
    /// A tie keeps the primary pair, so the note about another date of birth only appears
    /// when it made the difference.
    /// </summary>
    private static (DateOfBirthComparison Comparison, bool UsedOtherDate) BestDateOfBirth(
        NameMatchProfile probe,
        NameMatchProfile candidate)
    {
        var datesA = Dates(probe);
        var datesB = Dates(candidate);
        if (datesA.Count == 0 || datesB.Count == 0)
            return (DateOfBirthComparison.Unknown, false);

        var best = DateOfBirthComparison.Different;
        var bestRank = -1;
        var usedOther = false;
        foreach (var a in datesA)
        {
            foreach (var b in datesB)
            {
                var comparison = DateOfBirthComparer.Compare(a.Date, b.Date);
                var rank = Rank(comparison);
                if (rank > bestRank)
                {
                    best = comparison;
                    bestRank = rank;
                    usedOther = a.IsOther || b.IsOther;
                }
            }
        }

        return (best, usedOther);

        static int Rank(DateOfBirthComparison c) => c switch
        {
            DateOfBirthComparison.Exact => 2,
            DateOfBirthComparison.DayMonthSwapped
                or DateOfBirthComparison.Transposed
                or DateOfBirthComparison.OneDigitDifferent => 1,
            _ => 0
        };
    }

    private static List<(DateTime Date, bool IsOther)> Dates(NameMatchProfile profile)
    {
        var dates = new List<(DateTime Date, bool IsOther)>();
        if (profile.DateOfBirth is { } primary)
            dates.Add((primary.Date, false));
        foreach (var other in profile.AdditionalDatesOfBirth)
        {
            if (!dates.Any(d => d.Date == other.Date))
                dates.Add((other.Date, true));
        }

        return dates;
    }

    private static List<PersonName> PersonNames(NameMatchProfile profile)
    {
        var names = new List<PersonName>
        {
            new(MatchNormalizer.NameForms(profile.LastOrBusinessName), MatchNormalizer.Name(profile.FirstName), false)
        };

        foreach (var alias in profile.Aliases)
        {
            var forms = MatchNormalizer.NameForms(alias.LastOrBusinessName);
            if (forms.Count > 0)
                names.Add(new PersonName(forms, MatchNormalizer.Name(alias.FirstName), true));
        }

        return names;
    }

    private static bool AddBusinessNameEvidence(NameMatchProfile probe, NameMatchProfile candidate, List<MatchEvidence> evidence)
    {
        MatchEvidence? best = null;
        var bestUsedAlias = false;

        foreach (var (a, aliasA) in BusinessNames(probe))
        {
            foreach (var (b, aliasB) in BusinessNames(candidate))
            {
                MatchEvidence? found = a == b
                    ? NameMatchEvidence.SameBusinessName
                    : Soundex.Encode(a) == Soundex.Encode(b) ? NameMatchEvidence.SoundAlikeBusinessName : null;

                if (found is not null && (best is null || found.Points > best.Points))
                {
                    best = found;
                    bestUsedAlias = aliasA || aliasB;
                }
            }
        }

        if (best is null)
            return false;

        evidence.Add(best);
        if (bestUsedAlias)
            evidence.Add(NameMatchEvidence.MatchedOnAlias);
        return true;
    }

    private static List<(string Name, bool IsAlias)> BusinessNames(NameMatchProfile profile) =>
        new[] { (Name: MatchNormalizer.Name(profile.LastOrBusinessName), IsAlias: false) }
            .Concat(profile.Aliases.Select(a => (Name: MatchNormalizer.Name(a.LastOrBusinessName), IsAlias: true)))
            .Where(n => n.Name.Length > 0)
            .ToList();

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

    private sealed record PersonName(IReadOnlyList<string> LastForms, string First, bool IsAlias);
}
