using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Names.Organizations;

/// <summary>
/// The type an organization's name suggests (roadmap 1.13, D20, A9), shown beside an organization whose type is not recorded
/// so a person can accept it. Never written by itself: existing data is classified by a person, one save at a time.
/// <para>
/// Whole words only, ignoring case and punctuation, from a short table: a phrase must appear as consecutive words. Words
/// that name a place or a shop as often as an institution (ACADEMY, DEPARTMENT, TEMPLE) are not in it, so "Academy Sports"
/// and "Temple Plumbing" suggest nothing. Where words of two types appear, the more specific wins: law enforcement before a
/// school or a government ("City of Plano Police"), then school, health care, financial institution, religious and last
/// government. Any state: TOWN, VILLAGE, TOWNSHIP and BOROUGH stand beside CITY, COUNTY and STATE; ISD is kept, a word used
/// in Texas that means nothing else elsewhere.
/// </para>
/// </summary>
public static class OrganizationTypeSuggester
{
    private static readonly (string Type, string[][] Phrases)[] Table =
    [
        (OrganizationTypes.LawEnforcementAgency, [["POLICE"], ["SHERIFF"], ["SHERIFFS"], ["CONSTABLE"]]),
        (OrganizationTypes.School, [["ISD"], ["SCHOOL"], ["COLLEGE"], ["UNIVERSITY"]]),
        (OrganizationTypes.HealthCare, [["HOSPITAL"], ["CLINIC"]]),
        (OrganizationTypes.FinancialInstitution, [["BANK"], ["CREDIT", "UNION"]]),
        (OrganizationTypes.Religious, [["CHURCH"], ["MOSQUE"], ["SYNAGOGUE"]]),
        (OrganizationTypes.Government,
        [
            ["CITY", "OF"], ["COUNTY", "OF"], ["STATE", "OF"],
            ["TOWN", "OF"], ["VILLAGE", "OF"], ["TOWNSHIP", "OF"], ["BOROUGH", "OF"],
        ]),
    ];

    /// <summary>The suggested <see cref="OrganizationTypes"/> code for <paramref name="name"/>, or null when nothing fits.</summary>
    public static string? Suggest(string? name)
    {
        var words = Words(name);
        if (words.Count == 0)
            return null;

        foreach (var (type, phrases) in Table)
        {
            if (phrases.Any(phrase => Contains(words, phrase)))
                return type;
        }

        return null;
    }

    /// <summary>Upper-case words of letters and digits; an apostrophe joins (MACY'S is MACYS), anything else separates.</summary>
    private static List<string> Words(string? name)
    {
        var words = new List<string>();
        if (string.IsNullOrWhiteSpace(name))
            return words;

        var current = new System.Text.StringBuilder();
        foreach (var c in name)
        {
            if (char.IsLetterOrDigit(c))
                current.Append(char.ToUpperInvariant(c));
            else if (c is '\'' or '\u2019')
                continue;
            else if (current.Length > 0)
            {
                words.Add(current.ToString());
                current.Clear();
            }
        }
        if (current.Length > 0)
            words.Add(current.ToString());
        return words;
    }

    private static bool Contains(List<string> words, string[] phrase)
    {
        for (var start = 0; start + phrase.Length <= words.Count; start++)
        {
            var all = true;
            for (var i = 0; i < phrase.Length && all; i++)
                all = string.Equals(words[start + i], phrase[i], StringComparison.Ordinal);
            if (all)
                return true;
        }
        return false;
    }
}
