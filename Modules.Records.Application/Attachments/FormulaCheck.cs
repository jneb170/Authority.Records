using System.Text;
using System.Xml;

namespace Modules.Records.Application.Attachments;

/// <summary>
/// Reads one part of an Excel workbook for formulas that start a program or take something from outside the workbook (roadmap
/// 1.8, D9). Excel keeps its own links to other files and programs in parts of their own, which
/// <see cref="OfficeDocumentCheck"/> refuses by their relationships; this is for a formula written by other means that spells
/// the link out: <c>cmd|'/c …'!A1</c> (DDE), <c>'\\server\share\[Book.xlsx]Sheet1'!A1</c>, or a function that fetches.
/// </summary>
/// <remarks>
/// A formula is read wherever Excel keeps one: a cell, a name, a rule for formatting or for what may be typed, a table's
/// column, a chart, a button. <c>HYPERLINK</c> is left alone: it does nothing until clicked, and its address may be put
/// together by the formula, so reading it here would say little.
/// </remarks>
internal sealed class FormulaCheck
{
    /// <summary>Excel's own limit is 8,192 characters.</summary>
    private const int MaxFormula = 64 * 1024;

    private readonly StringBuilder _formula = new();

    /// <summary>The depth of the formula's element being read, or -1.</summary>
    private int _depth = -1;

    /// <summary>Takes the node the reader stands on, which may be read (a text's characters) but not moved past.</summary>
    public void Take(BoundedXmlReader reader)
    {
        var xml = reader.Xml;
        switch (xml.NodeType)
        {
            case XmlNodeType.Element:
                // A drawing's or a button's macro, which can be another workbook's. "[0]" is this workbook, which has none.
                if (xml.HasAttributes && xml.GetAttribute("macro") is { Length: > 0 } macro)
                    JudgeMacro(macro);
                if (_depth < 0 && !xml.IsEmptyElement && IsFormula(xml.LocalName))
                {
                    _depth = xml.Depth;
                    _formula.Clear();
                }
                break;
            case XmlNodeType.EndElement when xml.Depth == _depth:
                _depth = -1;
                if (xml.LocalName == "FmlaMacro")
                    JudgeMacro(_formula.ToString());
                else
                    Judge(_formula.ToString());
                break;
            case XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.Whitespace or XmlNodeType.SignificantWhitespace when _depth >= 0:
                for (var piece = reader.ReadText(); !piece.IsEmpty; piece = reader.ReadText())
                {
                    if (_formula.Length + piece.Length > MaxFormula)
                        throw new InvalidDataException("The workbook holds a formula that is too long.");
                    _formula.Append(piece);
                }
                break;
        }
    }

    private static bool IsFormula(string element) => element is
        "f" or "formula" or "formula1" or "formula2" or "definedName" or "calculatedColumnFormula" or "totalsRowFormula"
        or "oldFormula" or "FmlaMacro" or "FmlaLink" or "FmlaRange" or "FmlaGroup" or "FmlaTxbx" or "FmlaPict";

    private static void JudgeMacro(string macro)
    {
        macro = macro.Trim();
        if (macro.Length > 0 && (!macro.StartsWith("[0]!", StringComparison.Ordinal) || macro.Contains('|')))
            throw new OfficeRefusedException(RecordFileRefusal.OfficeActiveContent);
    }

    /// <summary>
    /// Reads the formula past its texts (<c>"…"</c>), its quoted names (<c>'…'</c>), where a doubled quote is a quote and reads
    /// the same as two of either in a row, and its table columns (<c>[…]</c>), whose names may hold any character.
    /// </summary>
    private static void Judge(string formula)
    {
        for (var i = 0; i < formula.Length; i++)
        {
            switch (formula[i])
            {
                case '"':
                    i = End(formula, i);
                    break;
                case '\'':
                    var end = End(formula, i);
                    // No sheet can have a slash in its name, so this is a file's.
                    if (formula.AsSpan(i, end - i).IndexOfAny('\\', '/') >= 0)
                        throw new OfficeRefusedException(RecordFileRefusal.OfficeOutsideContent);
                    i = end;
                    break;
                case '[':
                    i = ColumnEnd(formula, i);
                    break;
                // Not an operator: only a DDE link has one, between the program and what it is asked for.
                case '|':
                    throw new OfficeRefusedException(RecordFileRefusal.OfficeActiveContent);
                case '(':
                    if (IsFetchingFunction(formula, i))
                        throw new OfficeRefusedException(RecordFileRefusal.OfficeOutsideContent);
                    break;
            }
        }
    }

    private static int End(string formula, int quote)
    {
        var end = formula.IndexOf(formula[quote], quote + 1);
        return end >= 0 ? end : throw new InvalidDataException("The workbook holds a formula with a quote left open.");
    }

    /// <summary>Where a table's column ends: brackets nest, and an apostrophe makes the character after it part of the name.</summary>
    private static int ColumnEnd(string formula, int bracket)
    {
        var open = 0;
        for (var i = bracket; i < formula.Length; i++)
        {
            if (formula[i] == '\'')
                i++;
            else if (formula[i] == '[')
                open++;
            else if (formula[i] == ']' && --open == 0)
                return i;
        }

        throw new InvalidDataException("The workbook holds a formula with a bracket left open.");
    }

    /// <summary>
    /// Whether the name before the parenthesis is a function that asks a web address, a program or a library for its answer.
    /// Excel writes the newer ones with a prefix (<c>_xlfn.WEBSERVICE</c>), so the name is read back to its last full stop.
    /// </summary>
    private static bool IsFetchingFunction(string formula, int parenthesis)
    {
        var end = parenthesis;
        while (end > 0 && char.IsWhiteSpace(formula[end - 1]))
            end--;
        var start = end;
        while (start > 0 && char.IsAsciiLetterOrDigit(formula[start - 1]))
            start--;
        return formula[start..end].ToUpperInvariant() is "WEBSERVICE" or "IMAGE" or "RTD" or "CALL" or "REGISTER" or "EXEC"
               || formula[..end].EndsWith("REGISTER.ID", StringComparison.OrdinalIgnoreCase);
    }
}
