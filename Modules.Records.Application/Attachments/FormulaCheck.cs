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
/// column, a chart, a button, and the few it keeps in attributes. One with an element inside it is unreadable: Excel leaves
/// out an element the workbook says it may ignore, so a quote in one would hide what follows. <c>HYPERLINK</c> and
/// <c>INDIRECT</c> are left alone: the first does nothing until clicked, the second reads open workbooks only, and the address
/// of either may be put together by the formula, so reading it here would say little.
/// </remarks>
internal sealed class FormulaCheck
{
    /// <summary>Excel's own limit is 8,192 characters.</summary>
    private const int MaxFormula = 64 * 1024;

    /// <summary>A formula that is being read, and the depth of its element.</summary>
    private readonly record struct Open(int Depth, StringBuilder Text);

    /// <summary>A newer rule holds its formula one element further in, so two may be open: <c>formula1</c> and <c>f</c>.</summary>
    private readonly Stack<Open> _formulas = new();

    /// <summary>Takes the node the reader stands on, which may be read (a text's characters) but not moved past.</summary>
    public void Take(BoundedXmlReader reader)
    {
        var xml = reader.Xml;
        switch (xml.NodeType)
        {
            case XmlNodeType.Element:
                var isFormula = IsFormula(xml);
                if (_formulas.Count > 0 && (_formulas.Count > 1 || !isFormula))
                    throw new InvalidDataException("The workbook holds a formula with something else in it.");
                if (!xml.IsEmptyElement && isFormula)
                    _formulas.Push(new Open(xml.Depth, new StringBuilder()));
                if (xml.HasAttributes)
                    TakeAttributes(xml);
                break;
            case XmlNodeType.EndElement when _formulas.TryPeek(out var open) && open.Depth == xml.Depth:
                _formulas.Pop();
                if (xml.LocalName == "FmlaMacro")
                    JudgeMacro(open.Text.ToString());
                else
                    Judge(open.Text.ToString());
                break;
            case XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.Whitespace or XmlNodeType.SignificantWhitespace when _formulas.TryPeek(out var open):
                for (var piece = reader.ReadText(); !piece.IsEmpty; piece = reader.ReadText())
                {
                    if (open.Text.Length + piece.Length > MaxFormula)
                        throw new InvalidDataException("The workbook holds a formula that is too long.");
                    open.Text.Append(piece);
                }
                break;
        }
    }

    private static void TakeAttributes(XmlReader xml)
    {
        var isThreshold = xml.LocalName == "cfvo";
        while (xml.MoveToNextAttribute())
        {
            switch (xml.LocalName)
            {
                // A drawing's or a button's macro, which can be another workbook's. "[0]" is this workbook, which has none.
                case "macro" or "fmlaMacro":
                    JudgeMacro(xml.Value);
                    break;
                // A shape's text and a control's cells, and the threshold of a colour scale.
                case "textlink" or "fmlaLink" or "fmlaRange" or "fmlaGroup" or "fmlaTxbx" or "fmlaPict"
                    or "linkedCell" or "listFillRange":
                case "val" when isThreshold:
                    Judge(xml.Value);
                    break;
                // A pivot table's calculated field or item, which works on the table's own columns: 'Cleared/Closed' * 2.
                case "formula":
                    Judge(xml.Value, namesAreColumns: true);
                    break;
            }
        }

        xml.MoveToElement();
    }

    private static bool IsFormula(XmlReader element) => element.LocalName is
        "f" or "formula" or "formula1" or "formula2" or "definedName" or "calculatedColumnFormula" or "totalsRowFormula"
        or "oldFormula" or "FmlaMacro" or "FmlaLink" or "FmlaRange" or "FmlaGroup" or "FmlaTxbx" or "FmlaPict"
        // A fraction in an equation written in a text box is an "f" too.
        && element.NamespaceURI is not ("http://schemas.openxmlformats.org/officeDocument/2006/math" or "http://purl.oclc.org/ooxml/officeDocument/math");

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
    /// <param name="formula">The formula.</param>
    /// <param name="namesAreColumns">Whether a quoted name is a column's, which may hold a slash, and not a sheet's or a file's.</param>
    private static void Judge(string formula, bool namesAreColumns = false)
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
                    // No sheet can have a slash or a bracket in its name, so this is a file's.
                    if (!namesAreColumns && formula.AsSpan(i, end - i).IndexOfAny('\\', '/', '[') >= 0)
                        throw new OfficeRefusedException(RecordFileRefusal.OfficeOutsideContent);
                    i = end;
                    break;
                case '[':
                    var last = ColumnEnd(formula, i);
                    // With no table's name in front and a sheet's or a name's behind, it is a file: [Book2.xlsx]Sheet1!A1. Excel gives
                    // files a number, and refers to this one as [0]; the part a number stands for is refused by its relationship.
                    if ((i == 0 || !IsNameCharacter(formula[i - 1])) && last + 1 < formula.Length
                        && (IsNameCharacter(formula[last + 1]) || formula[last + 1] == '!' || !char.IsAscii(formula[last + 1]))
                        && formula.AsSpan(i + 1, last - i - 1).IndexOfAnyExceptInRange('0', '9') >= 0)
                        throw new OfficeRefusedException(RecordFileRefusal.OfficeOutsideContent);
                    i = last;
                    break;
                // Not an operator: only a DDE link has one, between the program and what it is asked for.
                case '|':
                    throw new OfficeRefusedException(RecordFileRefusal.OfficeActiveContent);
                case '(':
                    var name = i;
                    while (name > 0 && char.IsWhiteSpace(formula[name - 1]))
                        name--;
                    JudgeFunction(formula, name);
                    break;
                // A function handed to another by its name alone, which Excel marks so: MAP(A1, _xleta.WEBSERVICE).
                case '.' when formula.AsSpan(0, i).EndsWith("_xleta", StringComparison.OrdinalIgnoreCase):
                    // Read past, so that a formula made of nothing else is read once.
                    while (i + 1 < formula.Length && IsNameCharacter(formula[i + 1]))
                        i++;
                    JudgeFunction(formula, i + 1);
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
    /// Functions that ask a web address, a file, a program or a library for their answer. The second line's are the older macro
    /// language's, which a name can hold; the last is LibreOffice's own for a DDE link.
    /// </summary>
    private static readonly Dictionary<string, RecordFileRefusal> Functions = new(StringComparer.OrdinalIgnoreCase)
    {
        ["WEBSERVICE"] = RecordFileRefusal.OfficeOutsideContent,
        ["IMAGE"] = RecordFileRefusal.OfficeOutsideContent,
        ["IMPORTTEXT"] = RecordFileRefusal.OfficeOutsideContent,
        ["IMPORTCSV"] = RecordFileRefusal.OfficeOutsideContent,
        ["RTD"] = RecordFileRefusal.OfficeOutsideContent,
        ["SQL.REQUEST"] = RecordFileRefusal.OfficeOutsideContent,
        ["CALL"] = RecordFileRefusal.OfficeActiveContent,
        ["REGISTER"] = RecordFileRefusal.OfficeActiveContent,
        ["REGISTER.ID"] = RecordFileRefusal.OfficeActiveContent,
        ["EXEC"] = RecordFileRefusal.OfficeActiveContent,
        ["EXECUTE"] = RecordFileRefusal.OfficeActiveContent,
        ["INITIATE"] = RecordFileRefusal.OfficeActiveContent,
        ["FILES"] = RecordFileRefusal.OfficeActiveContent,
        ["FOPEN"] = RecordFileRefusal.OfficeActiveContent,
        ["DDE"] = RecordFileRefusal.OfficeActiveContent,
    };

    /// <summary>The names of <see cref="Functions"/> are no longer than this.</summary>
    private static readonly int LongestFunction = Functions.Keys.Max(f => f.Length);

    private static readonly Dictionary<string, RecordFileRefusal>.AlternateLookup<ReadOnlySpan<char>> FunctionsByText =
        Functions.GetAlternateLookup<ReadOnlySpan<char>>();

    /// <summary>
    /// Refuses a function of <see cref="Functions"/> whose name ends at <paramref name="end"/>, with or without the prefixes programs
    /// write before the newer ones (<c>_xlfn.WEBSERVICE</c>).
    /// </summary>
    private static void JudgeFunction(string formula, int end)
    {
        for (var start = end - 1; start >= 0 && end - start <= LongestFunction && IsNameCharacter(formula[start]); start--)
        {
            var isNameStart = start == 0 || formula[start - 1] == '.' || !IsNameCharacter(formula[start - 1]);
            if (isNameStart && FunctionsByText.TryGetValue(formula.AsSpan(start, end - start), out var refusal))
                throw new OfficeRefusedException(refusal);
        }
    }

    private static bool IsNameCharacter(char c) => char.IsAsciiLetterOrDigit(c) || c is '.' or '_';
}
