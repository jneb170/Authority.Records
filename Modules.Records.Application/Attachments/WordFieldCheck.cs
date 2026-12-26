using System.Globalization;
using System.Text;
using System.Xml;

namespace Modules.Records.Application.Attachments;

/// <summary>
/// Reads one part of a Word document for fields that run a program or take something from outside the document (roadmap 1.8,
/// D9): <c>DDE</c> and <c>DDEAUTO</c> start a command, <c>INCLUDEPICTURE</c>, <c>INCLUDETEXT</c>, <c>LINK</c>,
/// <c>DATABASE</c> and their like fetch a file or a query's answer. A field is an instruction whose first word is its type,
/// written as a run of text between a "begin" and a "separate" or "end" mark, or as an attribute (<c>fldSimple</c>).
/// </summary>
/// <remarks>
/// The ways to write a field so that Word sees its type and a check does not are refused rather than followed:
/// <list type="bullet">
/// <item>the type split over runs is joined, as Word joins it, but it must be spelled in plain runs of one sort: a type that
/// another field computes, that has anything else in the middle, or whose end is a blank Word may drop, makes the document
/// unreadable, and so does an instruction part of which was deleted with changes tracked;</item>
/// <item>only the two namespaces of WordprocessingML hold fields, and a part keeps to one of them: elements of another are left
/// out by Word where the document says it may ignore them, and a made-up "separate" mark would hide what follows it;</item>
/// <item>an element of another namespace (a drawing, and above all the "choice" and "fallback" of
/// <c>AlternateContent</c>, of which Word reads one) must leave the fields around it as it found them, so leaving it out, as
/// Word may, changes nothing outside it.</item>
/// </list>
/// Field types are Word's English ones, as it stores them. <c>MACROBUTTON</c> is left alone: templates use it for "click here
/// and type", and a document with macros is refused before this.
/// </remarks>
internal sealed class WordFieldCheck
{
    /// <summary>How much of what follows a field's type is kept: reference programs keep pages of data there.</summary>
    private const int MaxArguments = 16 * 1024;

    /// <summary>Longer than any field type.</summary>
    private const int MaxType = 32;

    /// <summary>Fields inside fields, more than Word itself opens.</summary>
    private const int MaxFields = 100;

    /// <summary>Stands in an instruction for what is not its own text: another field, a picture, a text box.</summary>
    private const char Computed = '\uFFFC';

    /// <summary>One field: its type, the first run of letters in its instruction, and what follows it.</summary>
    private sealed class Field
    {
        private readonly StringBuilder _type = new();
        private readonly StringBuilder _arguments = new();
        private string? _writtenIn;
        private bool _dropsBlanks;
        private bool _isAtStart;

        /// <summary>Whether a blank that Word may drop follows the type's letters so far: another letter is then a doubt.</summary>
        private bool _mayHaveEnded;

        /// <summary>Between the "begin" mark and the "separate" or "end" one, where text is the instruction.</summary>
        public bool InInstruction { get; set; } = true;

        /// <summary>Whether the instruction so far holds its whole type, so that nothing after it can change it.</summary>
        public bool HasType { get; private set; }

        /// <summary>The type in capitals; empty for a formula (<c>= 2 + 2</c>) or an instruction with no letters.</summary>
        public string Type => _type.ToString();

        public string Arguments => _arguments.ToString();

        /// <summary>Whether <see cref="Arguments"/> is not all of them.</summary>
        public bool IsCut { get; private set; }

        /// <summary>Starts a text element: whether Word drops the blanks at its two ends, as it does unless told to keep them.</summary>
        public void StartText(bool dropsBlanks)
        {
            _dropsBlanks = dropsBlanks;
            _isAtStart = true;
        }

        /// <param name="text">The next piece of the instruction.</param>
        /// <param name="writtenIn">The element it is in, or empty for a character that no text element holds. Word joins an
        /// <c>instrText</c> with a <c>t</c> or a tracked deletion, or does not, so an instruction made of two sorts is not read.</param>
        public void Add(ReadOnlySpan<char> text, string writtenIn)
        {
            if (writtenIn.Length > 0 && _writtenIn is { } sort && sort != writtenIn)
            {
                if (!text.IsWhiteSpace())
                    throw Unreadable("a field that is written two ways");
                _mayHaveEnded |= _type.Length > 0;
                return;
            }

            if (_writtenIn is null && writtenIn.Length > 0 && !text.IsWhiteSpace())
                _writtenIn = writtenIn;
            var i = 0;
            for (; i < text.Length && !HasType; i++)
            {
                var c = text[i];
                if (char.IsLetter(c))
                {
                    if (_mayHaveEnded)
                        throw Unreadable("a field whose type may end in two places");
                    if (_type.Length < MaxType)
                        _type.Append(char.ToUpperInvariant(c));
                }
                else if (_type.Length > 0 && char.GetUnicodeCategory(c) is UnicodeCategory.Format or UnicodeCategory.NonSpacingMark)
                {
                    // A mark no one sees, which may or may not end the type.
                    throw Unreadable("a field whose type is not plain text");
                }
                else if (_type.Length > 0 && _dropsBlanks && c is ' ' or '\t' or '\r' or '\n')
                {
                    // Between two letters of one text it ends the type. At either end of the text, it may be dropped.
                    if (_mayHaveEnded)
                        continue;
                    if (!_isAtStart && text[i..].TrimStart(" \t\r\n") is [var next, ..] && char.IsLetter(next))
                    {
                        HasType = true;
                        break;
                    }

                    _mayHaveEnded = true;
                    continue;
                }
                else if (_type.Length > 0 || c == '=')
                {
                    HasType = true;
                    break;
                }
                // Anything else before the first letter could not be a type's, so the letters after it are read as one.
                _isAtStart = false;
            }

            text = text[i..];
            var kept = Math.Min(text.Length, MaxArguments - _arguments.Length);
            _arguments.Append(text[..kept]);
            IsCut |= kept < text.Length;
        }

        /// <summary>Adds what no text element holds: a paragraph's end, a tab, another field.</summary>
        public void Add(char c)
        {
            StartText(dropsBlanks: true);
            Add([c], string.Empty);
        }
    }

    /// <summary>An element of another namespace that is open, with the field and its state when it opened.</summary>
    private readonly record struct Foreign(int Depth, Field? Field, bool InInstruction);

    private readonly Stack<Field> _fields = new();
    private readonly Stack<Foreign> _foreign = new();

    /// <summary>The depth of the formatting element being skipped, or -1.</summary>
    private int _skipping = -1;

    /// <summary>The element whose text is an instruction where a field is open: <c>instrText</c>, <c>t</c> and their deleted forms.</summary>
    private string? _text;

    /// <summary>Whether Word drops the blanks at the two ends of that text.</summary>
    private bool _dropsBlanks;

    /// <summary>The one of WordprocessingML's two namespaces this part is written in.</summary>
    private string? _wordNamespace;

    private Field? Current => _fields.TryPeek(out var innermost) ? innermost : null;

    /// <summary>Takes the node the reader stands on, which may be read (a text's characters) but not moved past.</summary>
    public void Take(BoundedXmlReader reader)
    {
        var xml = reader.Xml;
        switch (xml.NodeType)
        {
            case XmlNodeType.Element:
                TakeElement(xml);
                if (xml.IsEmptyElement)
                    TakeEnd(xml);
                break;
            case XmlNodeType.EndElement:
                TakeEnd(xml);
                break;
            case XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.Whitespace or XmlNodeType.SignificantWhitespace when _text is not null:
                TakeText(reader);
                break;
        }
    }

    /// <summary>The end of the part: a field left open is read as far as it goes.</summary>
    public void Finish()
    {
        while (_fields.TryPop(out var field))
            if (field.InInstruction)
                Judge(field);
    }

    /// <summary>
    /// The WordprocessingML namespaces, of the two editions of the standard. Compared whole, so that a file which declares a
    /// namespace of a million characters and uses it on every element costs nothing, and a made-up one is not taken for Word's.
    /// </summary>
    internal static bool IsWord(string elementNamespace) => elementNamespace is TransitionalNamespace or StrictNamespace;

    private const string TransitionalNamespace = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private const string StrictNamespace = "http://purl.oclc.org/ooxml/wordprocessingml/main";

    private void TakeElement(XmlReader xml)
    {
        var isWord = IsWord(xml.NamespaceURI);
        var name = xml.LocalName;
        // A document may say that Word can ignore the other edition's elements, which other programs read all the same.
        if (isWord && (_wordNamespace ??= xml.NamespaceURI) != xml.NamespaceURI)
            throw Unreadable("elements of both editions of Word's format");
        if (_text is not null && (Current is { InInstruction: true } || _text is "instrText" or "delInstrText"))
            throw Unreadable("a field whose text holds something else");
        if (_skipping >= 0)
        {
            if (isWord && name is "fldChar" or "fldSimple" or "instrText" or "delInstrText")
                throw Unreadable("a field inside formatting");
            return;
        }

        var current = Current;
        var typeIsOpen = current is { InInstruction: true, HasType: false };
        if (!isWord)
        {
            if (typeIsOpen)
                throw Unreadable("a field whose type is not plain text");
            _foreign.Push(new Foreign(xml.Depth, current, current?.InInstruction ?? false));
            return;
        }

        switch (name)
        {
            case "fldChar":
                TakeMark(xml);
                // Its own content is a form field's settings or a reference program's data.
                _skipping = xml.Depth;
                break;
            case "fldSimple":
                if (typeIsOpen)
                    throw Unreadable("a field whose type another field gives");
                AddTo(current, Computed);
                JudgeAlone(OwnAttribute(xml, "instr"));
                break;
            case "instrText" or "delInstrText" or "t" or "delText":
                _text = name;
                _dropsBlanks = xml.GetAttribute("xml:space") != "preserve";
                break;
            case "rPr" or "pPr" or "sdtPr" or "sdtEndPr" or "smartTagPr":
                _skipping = xml.Depth;
                break;
            case "p" or "tab" or "br" or "cr" or "ptab":
                AddTo(current, ' ');
                break;
            case "connectString" or "query" or "dataSource" or "headerSource" or "odso" or "udl" when !typeIsOpen:
                // A mail merge's letters come from a database or a file, which Word opens with the letter.
                throw new OfficeRefusedException(RecordFileRefusal.OfficeOutsideContent);
            case "r" or "ins" or "moveTo" or "smartTag" or "sdt" or "sdtContent" or "hyperlink"
                or "bookmarkStart" or "bookmarkEnd" or "commentRangeStart" or "commentRangeEnd" or "proofErr" or "lastRenderedPageBreak":
                break;
            default:
                if (typeIsOpen)
                    throw Unreadable("a field whose type is not plain text");
                break;
        }
    }

    private void TakeEnd(XmlReader xml)
    {
        if (_skipping >= 0)
        {
            if (xml.Depth == _skipping)
                _skipping = -1;
            return;
        }

        _text = null;
        if (_foreign.TryPeek(out var foreign) && foreign.Depth == xml.Depth && !IsWord(xml.NamespaceURI))
        {
            _foreign.Pop();
            var current = Current;
            if (!ReferenceEquals(current, foreign.Field) || (current?.InInstruction ?? false) != foreign.InInstruction)
                throw Unreadable("a field that starts or ends inside a drawing or an alternative");
        }
    }

    private void TakeMark(XmlReader xml)
    {
        var current = Current;
        switch (OwnAttribute(xml, "fldCharType"))
        {
            case "begin":
                if (current is { InInstruction: true })
                {
                    if (!current.HasType)
                        throw Unreadable("a field whose type another field gives");
                    AddTo(current, Computed);
                }
                if (_fields.Count == MaxFields)
                    throw Unreadable("too many fields inside fields");
                _fields.Push(new Field());
                break;
            case "separate":
                if (current is { InInstruction: true })
                {
                    Judge(current);
                    current.InInstruction = false;
                }
                break;
            case "end":
                if (_fields.TryPop(out var ended) && ended.InInstruction)
                    Judge(ended);
                break;
            default:
                throw Unreadable("a field mark of no known kind");
        }
    }

    private void TakeText(BoundedXmlReader reader)
    {
        var writtenIn = _text!;
        var field = Current;
        var isAlone = field is not { InInstruction: true };
        if (isAlone)
        {
            // An instruction with no field around it is only words to Word. Read as one all the same: it costs nothing.
            if (writtenIn is not ("instrText" or "delInstrText"))
                return;
            field = new Field();
        }
        else if (_foreign.TryPeek(out var foreign) && ReferenceEquals(foreign.Field, field))
        {
            // Text in a text box or an alternative is in the instruction's place without being part of it.
            AddTo(field, Computed);
            return;
        }

        field!.StartText(_dropsBlanks);
        for (var piece = reader.ReadText(); !piece.IsEmpty; piece = reader.ReadText())
            field.Add(piece, writtenIn);
        if (isAlone)
            Judge(field);
    }

    /// <summary>Adds a character that no text element holds, once the field has its type or before the type's first letter.</summary>
    private static void AddTo(Field? field, char c)
    {
        if (field is { InInstruction: true })
            field.Add(c);
    }

    private static void JudgeAlone(string instruction)
    {
        var field = new Field();
        field.Add(instruction, "fldSimple");
        Judge(field);
    }

    private static void Judge(Field field)
    {
        switch (field.Type)
        {
            case "DDE" or "DDEAUTO" or "EMBED" or "CONTROL" or "HTMLCONTROL" or "PRINT":
                throw new OfficeRefusedException(RecordFileRefusal.OfficeActiveContent);
            case "LINK" or "INCLUDE" or "INCLUDETEXT" or "INCLUDEPICTURE" or "IMPORT" or "RD" or "DATABASE":
                throw new OfficeRefusedException(RecordFileRefusal.OfficeOutsideContent);
            case "HYPERLINK":
                if (field.IsCut)
                    throw Unreadable("a link too long to read");
                if (LinkAddress(field.Arguments) is { } address
                    && !OfficeDocumentCheck.IsClickedLink(address))
                    throw new OfficeRefusedException(RecordFileRefusal.OfficeOutsideContent);
                break;
        }
    }

    /// <summary>
    /// The address in what follows <c>HYPERLINK</c>: the first argument that is not a switch or a switch's value, or null when
    /// it has none (a link to a place in the document). <c>\l</c>, <c>\o</c> and <c>\t</c> take a value.
    /// </summary>
    private static string? LinkAddress(string arguments)
    {
        var i = 0;
        var isValue = false;
        while (true)
        {
            while (i < arguments.Length && char.IsWhiteSpace(arguments[i]))
                i++;
            if (i == arguments.Length)
                return null;
            var start = i;
            if (arguments[i] == '\\' && i + 1 < arguments.Length && char.IsAsciiLetter(arguments[i + 1]))
            {
                isValue = arguments[i + 1] is 'l' or 'L' or 'o' or 'O' or 't' or 'T';
                i += 2;
                continue;
            }

            // Word turns straight quotes into curly ones as they are typed, and takes both.
            var isQuoted = arguments[i] is '"' or '\u201C' or '\u201D';
            if (isQuoted)
            {
                start = ++i;
                while (i < arguments.Length && arguments[i] is not ('"' or '\u201C' or '\u201D'))
                    i += arguments[i] == '\\' ? 2 : 1;
            }
            else
            {
                while (i < arguments.Length && !char.IsWhiteSpace(arguments[i]))
                    i++;
            }

            var argument = arguments[start..Math.Min(i, arguments.Length)];
            i = Math.Min(arguments.Length, isQuoted ? i + 1 : i);
            if (!isValue)
                return argument;
            isValue = false;
        }
    }

    /// <summary>
    /// The attribute of a field's element, which must have one of that name and in its own namespace: without one, or with
    /// another beside it, programs differ on what the field is.
    /// </summary>
    private static string OwnAttribute(XmlReader xml, string name)
    {
        var elementNamespace = xml.NamespaceURI;
        string? value = null;
        var count = 0;
        while (xml.MoveToNextAttribute())
        {
            if (xml.LocalName != name)
                continue;
            count++;
            if (xml.NamespaceURI == elementNamespace)
                value = xml.Value;
        }

        xml.MoveToElement();
        return count == 1 && value is not null ? value : throw Unreadable("a field without its kind or instruction");
    }

    private static InvalidDataException Unreadable(string what) => new($"The document holds {what}.");
}
