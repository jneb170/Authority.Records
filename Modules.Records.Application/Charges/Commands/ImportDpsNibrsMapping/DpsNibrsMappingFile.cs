using System.Text.RegularExpressions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Charges.Commands.ImportDpsNibrsMapping;

/// <summary>
/// One row of the "TX Code Table" sheet of the DPS Texas UCR Offense Code Table, as published. The first
/// five columns repeat the offense code list; <see cref="NibrsText"/> is the raw "NIBRS Offense Code" cell,
/// such as <c>13A, 13B</c>, <c>999 - see information tab</c> or <c>LAD - see information tab</c>.
/// </summary>
public sealed record DpsNibrsMappingRow(
    int RowNumber,
    string Code,
    string Literal,
    string Citation,
    string Statute,
    string LevelDegree,
    string NibrsText);

/// <param name="SheetName">The sheet the rows came from; DPS puts the revision in it ("TX Code Table 12.2025").</param>
public sealed record DpsNibrsMappingFile(string SheetName, IReadOnlyList<DpsNibrsMappingRow> Rows);

/// <summary>Reads the Texas UCR Offense Code Table workbook (<c>txucroffensecodetable.xlsx</c>).</summary>
public interface IDpsNibrsMappingFileReader
{
    /// <exception cref="ImportDpsOffenseCodes.DpsOffenseCodeFileException">The file is not a readable code table.</exception>
    DpsNibrsMappingFile Read(Stream content);
}

/// <summary>A parsed "NIBRS Offense Code" cell.</summary>
public sealed record DpsNibrsMapping(NibrsMappingKind Kind, IReadOnlyList<string> Codes, string Text);

/// <summary>
/// Parses the "NIBRS Offense Code" cell of the Texas UCR Offense Code Table. The legend on the workbook's
/// Information sheet defines the special values: <c>999</c> is not reportable under UCR guidelines,
/// <c>LAD</c> (Class C rows) is a local agency decision, and <c>LOTR</c> marks a Group B lesser offense
/// reported only when no higher offense is. The cells are typed by hand, so separators vary
/// (<c>64A,64B/40A</c>, <c>26A, 26C 90Z</c>, a trailing comma) and codes may be lower case.
/// </summary>
public static partial class DpsNibrsMappingText
{
    public static bool TryParse(string? cell, out DpsNibrsMapping mapping, out string problem)
    {
        mapping = null!;
        problem = string.Empty;

        var text = (cell ?? string.Empty).Trim();
        if (text.Length == 0)
        {
            problem = "the NIBRS offense code is empty";
            return false;
        }

        var upper = text.ToUpperInvariant();

        // A rule rather than a list, such as "Victim Age > 17 = 999 / Victim Age < 17 = 11A, 11B, 11C or 11D".
        if (upper.Contains("VICTIM AGE", StringComparison.Ordinal))
        {
            var ruleCodes = CodeLike().Matches(upper).Select(m => m.Value).Where(NibrsOffenses.IsKnown).Distinct().ToList();
            mapping = new DpsNibrsMapping(NibrsMappingKind.Conditional, ruleCodes, text);
            return true;
        }

        var codes = new List<string>();
        bool notReportable = false, localDecision = false;
        foreach (var raw in Separators().Split(SeeInformationTab().Replace(upper, " ")))
        {
            var token = raw.Trim('-', ' ');
            if (token.Length == 0 || token == "LOTR")
                continue;
            if (token == "999")
                notReportable = true;
            else if (token == "LAD")
                localDecision = true;
            else if (NibrsOffenses.Find(token) is { } offense)
            {
                if (!codes.Contains(offense.Code))
                    codes.Add(offense.Code);
            }
            else
            {
                problem = $"'{token}' in \"{text}\" is not a current NIBRS offense code";
                return false;
            }
        }

        NibrsMappingKind kind;
        if (codes.Count > 0)
            kind = notReportable || localDecision ? NibrsMappingKind.Conditional : NibrsMappingKind.Reportable;
        else if (notReportable && !localDecision)
            kind = NibrsMappingKind.NotReportable;
        else if (localDecision && !notReportable)
            kind = NibrsMappingKind.LocalAgencyDecision;
        else
        {
            problem = $"\"{text}\" names no NIBRS offense code";
            return false;
        }

        mapping = new DpsNibrsMapping(kind, codes, text);
        return true;
    }

    [GeneratedRegex(@"\(?\s*-?\s*SEE\s+INFORMATION\s+TAB\s*\)?")]
    private static partial Regex SeeInformationTab();

    [GeneratedRegex(@"[,/\s]+")]
    private static partial Regex Separators();

    [GeneratedRegex(@"\b[0-9]{2}[0-9A-Z]\b")]
    private static partial Regex CodeLike();
}
