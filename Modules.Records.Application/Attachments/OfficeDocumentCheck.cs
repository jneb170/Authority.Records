using System.Xml;

namespace Modules.Records.Application.Attachments;

/// <summary>
/// Reads a Word document (DOCX) or an Excel workbook (XLSX) for what it would run, carry or fetch when it is opened (roadmap
/// 1.8, D9): macros, ActiveX controls and add-ins; embedded files of any kind; and anything it takes from outside itself,
/// which can run a command (a DDE link), load a macro (a template on a server) or send the reader's Windows credentials to
/// whoever made the file (a picture on a network share). It is a reading of the package, not malware scanning (D18 is the
/// scanner hook), and it errs towards refusing. Four readings:
/// <list type="number">
/// <item><b>The ZIP</b> (<see cref="ZipPackage"/>), taken only when it can be read one way, within D9's limits.</item>
/// <item><b>The content types.</b> Every part must have one. A part is either XML, which is read in full, or data of a kind
/// a document holds: a picture, a font, a printer's settings, a signature. Any other data is an embedded file, and data that is
/// XML or another file under that name is refused, since not every program goes by the type.</item>
/// <item><b>The relationships</b>, which are how an office program finds a part and learns what it is for, whatever it is
/// called. Each is refused by its type, and each that leads outside the file is refused but two: a link a person clicks that
/// goes to a web page, an e-mail address or a phone number (as a PDF's links are allowed), and the name of the template the
/// document was made from when it is on the computer's own drive, which Word writes into every document made from one.</item>
/// <item><b>The parts' XML</b>, for what needs no relationship: Word's fields (<see cref="WordFieldCheck"/>) and Excel's
/// formulas (<see cref="FormulaCheck"/>), in every part and not only the main one, since a header or a sheet holds them too; an
/// add-in named in the document's properties; another document held as text.</item>
/// </list>
/// The first thing found is the answer.
/// </summary>
internal static class OfficeDocumentCheck
{
    internal const string ContentTypesName = "[Content_Types].xml";
    internal const string WordContentType = "application/vnd.openxmlformats-officedocument.wordprocessingml.document";
    internal const string ExcelContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

    /// <summary>The most a content type list or a relationships part may hold (D9).</summary>
    private const long MaxListBytes = 10L * 1024 * 1024;

    /// <summary>The longest a content type may be (RFC 6838 gives each of its two halves 127 characters).</summary>
    private const int MaxContentType = 255;

    private const string PackageRelationshipsName = "_rels/.rels";
    private const string ContentTypesNamespace = "http://schemas.openxmlformats.org/package/2006/content-types";
    private const string RelationshipsNamespace = "http://schemas.openxmlformats.org/package/2006/relationships";
    private const string AttachedTemplate = "attachedTemplate";

    /// <summary>The attributes that name a relationship are in one of these two, or are <c>relid</c> in Office's older one.</summary>
    private static readonly string[] RelationshipAttributeNamespaces =
        ["http://schemas.openxmlformats.org/officeDocument/2006/relationships", "http://purl.oclc.org/ooxml/officeDocument/relationships"];

    /// <summary>The elements that are links: a run of text, a cell, and a drawing's when it is clicked or pointed at.</summary>
    private static readonly HashSet<string> LinkElements = new(StringComparer.Ordinal) { "hyperlink", "hlinkClick", "hlinkHover", "hlinkMouseOver" };

    private const string OfficeNamespace = "urn:schemas-microsoft-com:office:office";
    private const string VmlNamespace = "urn:schemas-microsoft-com:vml";
    private const string SchemaLibraryNamespace = "http://schemas.openxmlformats.org/schemaLibrary/2006/main";
    private const string SvgNamespace = "http://www.w3.org/2000/svg";
    private const string XlinkNamespace = "http://www.w3.org/1999/xlink";
    private const string ActiveXNamespace = "http://schemas.microsoft.com/office/2006/activeX";

    /// <summary>Data parts a document may hold, by content type; every image type is one too.</summary>
    private static readonly HashSet<string> DataContentTypes = new(StringComparer.Ordinal)
    {
        "application/vnd.openxmlformats-officedocument.obfuscatedfont",
        "application/x-fontdata",
        "application/x-font-ttf",
        "application/vnd.openxmlformats-officedocument.wordprocessingml.printersettings",
        "application/vnd.openxmlformats-officedocument.spreadsheetml.printersettings",
        "application/vnd.openxmlformats-package.digital-signature-origin",
        "application/vnd.openxmlformats-package.digital-signature-certificate",
    };

    /// <summary>Words in a content type that make its part active, whatever leads to it.</summary>
    private static readonly string[] ActiveContentTypeWords =
        ["macroenabled", "macrosheet", "dialogsheet", "vba", "activex", "oleobject", "webextension"];

    private static readonly string[] OutsideContentTypeWords = ["externallink", "connections+xml", "querytable", "volatiledependencies"];

    /// <summary>File and folder names Office gives active parts and embedded files, whatever their declared type (D9).</summary>
    private static readonly HashSet<string> ActiveNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "vbaProject.bin", "vbaData.xml", "embeddings", "activeX", "macrosheets", "dialogsheets",
    };

    /// <summary>
    /// The last step of a relationship type (its address differs between the two editions of the standard) that makes what it
    /// leads to active: macros and their keys, bars and menus; controls and add-ins; embedded objects, packages and "alternative
    /// format" files (<c>aFChunk</c>: an HTML, RTF or Word file Word opens as part of the document).
    /// </summary>
    private static readonly HashSet<string> ActiveRelationships = new(StringComparer.OrdinalIgnoreCase)
    {
        "vbaProject", "wordVbaData", "vbaProjectSignature", "vbaProjectSignatureAgile", "vbaProjectSignatureV3",
        "xlMacrosheet", "xlIntlMacrosheet", "dialogsheet", "keyMapCustomizations", "attachedToolbars", "extensibility", "userCustomization",
        "control", "activeXControlBinary", "webextension", "webextensiontaskpanes",
        "oleObject", "package", "aFChunk",
    };

    /// <summary>
    /// The same for what a document takes from outside: links to other workbooks and DDE servers, data connections and the
    /// tables they fill, live data, a data model, and pictures from the web in cells.
    /// </summary>
    private static readonly HashSet<string> OutsideRelationships = new(StringComparer.OrdinalIgnoreCase)
    {
        "externalLink", "externalLinkPath", "connections", "queryTable", "volatileDependencies", "powerPivotData",
        "rdRichValueWebImage", "subDocument", "frame", "mailMergeSource", "mailMergeHeaderSource",
    };

    internal readonly record struct Outcome(RecordFileRefusal Refusal, string? ContentType)
    {
        /// <summary>A ZIP that is no Word document or Excel workbook: an archive, a presentation, a template, an app.</summary>
        public bool IsNotOffice => Refusal == RecordFileRefusal.NotARecordFile;
    }

    /// <summary>
    /// Reads the whole file (from wherever the stream is) and answers its content type, or why it is refused. Reads on the
    /// caller's thread: the time goes on inflating and reading XML, not on waiting for the disk.
    /// </summary>
    public static Outcome Check(Stream content, CancellationToken cancellationToken)
    {
        try
        {
            var package = ZipPackage.Read(content, cancellationToken);
            return new Outcome(RecordFileRefusal.None, CheckPackage(package, cancellationToken));
        }
        catch (OfficeRefusedException refused)
        {
            return new Outcome(refused.Refusal, null);
        }
        catch (Exception exception) when (BoundedXmlReader.IsUnreadable(exception))
        {
            return new Outcome(RecordFileRefusal.OfficeUnreadable, null);
        }
    }

    private static string CheckPackage(ZipPackage package, CancellationToken cancellationToken)
    {
        var byName = package.Entries.ToDictionary(e => e.Name, StringComparer.OrdinalIgnoreCase);
        if (!byName.TryGetValue(ContentTypesName, out var list) || !byName.TryGetValue(PackageRelationshipsName, out var relationships))
            throw new OfficeRefusedException(RecordFileRefusal.NotARecordFile);
        var types = ReadContentTypes(package, list, cancellationToken);
        var isWord = MainPart(package, relationships, types, cancellationToken);

        foreach (var entry in package.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (entry == list)
                continue;
            if (entry.Name.Split('/').Any(ActiveNames.Contains))
                throw new OfficeRefusedException(RecordFileRefusal.OfficeActiveContent);

            // By its name, as an office program finds it, whatever type the list gives it.
            if (entry.Name.EndsWith(".rels", StringComparison.OrdinalIgnoreCase))
            {
                CheckRelationships(package, entry, cancellationToken);
                continue;
            }

            var type = types.Of(entry.Name) ?? throw new InvalidDataException("A part has no content type.");
            if (ActiveContentTypeWords.Any(type.Contains))
                throw new OfficeRefusedException(RecordFileRefusal.OfficeActiveContent);
            if (OutsideContentTypeWords.Any(type.Contains))
                throw new OfficeRefusedException(RecordFileRefusal.OfficeOutsideContent);
            // An SVG picture is XML too: read, not only looked at, since it can name a picture on a server.
            if (type.EndsWith("+xml", StringComparison.Ordinal)
                || type is "application/xml" or "text/xml" or "application/vnd.openxmlformats-officedocument.vmldrawing")
            {
                var links = byName.TryGetValue(RelationshipsOf(entry.Name), out var own) ? CheckRelationships(package, own, cancellationToken) : new Links();
                CheckXml(package, entry, isWord, links, cancellationToken);
            }
            else if (type.StartsWith("image/", StringComparison.Ordinal) || DataContentTypes.Contains(type))
                CheckData(package, entry, cancellationToken);
            else
                throw new OfficeRefusedException(RecordFileRefusal.OfficeActiveContent);
        }

        return isWord ? WordContentType : ExcelContentType;
    }

    /// <summary>Where a part's relationships are kept: <c>word/_rels/document.xml.rels</c> for <c>word/document.xml</c>.</summary>
    private static string RelationshipsOf(string part)
    {
        var file = part.LastIndexOf('/') + 1;
        return $"{part[..file]}_rels/{part[file..]}.rels";
    }

    /// <summary>Content types as the list gives them, lower-cased and without parameters.</summary>
    private sealed class ContentTypes
    {
        public Dictionary<string, string> ByExtension { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, string> ByName { get; } = new(StringComparer.OrdinalIgnoreCase);

        public string? Of(string name)
        {
            if (ByName.TryGetValue(name, out var type))
                return type;
            var file = name[(name.LastIndexOf('/') + 1)..];
            var dot = file.LastIndexOf('.');
            return dot >= 0 && ByExtension.TryGetValue(file[(dot + 1)..], out type) ? type : null;
        }
    }

    private static ContentTypes ReadContentTypes(ZipPackage package, ZipPackage.Entry list, CancellationToken cancellationToken)
    {
        var types = new ContentTypes();
        ReadList(package, list, ContentTypesNamespace, "Types", cancellationToken, xml =>
        {
            var type = Attribute(xml, "ContentType").Split(';')[0].Trim().ToLowerInvariant();
            var added = xml.LocalName switch
            {
                "Default" => types.ByExtension.TryAdd(Attribute(xml, "Extension"), type),
                "Override" => types.ByName.TryAdd(Attribute(xml, "PartName").TrimStart('/'), type),
                _ => false,
            };
            // Two types for one part, or an element the list does not have: a reader could take either. A type longer than any there
            // is would be searched again for every part that has it.
            if (!added || type.Length > MaxContentType || types.ByName.Count > ZipPackage.MaxEntries || types.ByExtension.Count > ZipPackage.MaxEntries)
                throw new InvalidDataException("The content type list can be read more than one way.");
        });
        return types;
    }

    /// <summary>
    /// Whether the package's main part, the one its relationships name, is a Word document's (true) or an Excel workbook's.
    /// </summary>
    private static bool MainPart(
        ZipPackage package, ZipPackage.Entry relationships, ContentTypes types, CancellationToken cancellationToken)
    {
        string? main = null;
        ReadList(package, relationships, RelationshipsNamespace, "Relationships", cancellationToken, xml =>
        {
            if (!TypeName(xml).Equals("officeDocument", StringComparison.OrdinalIgnoreCase))
                return;
            if (main is not null)
                throw new InvalidDataException("The package has two main parts.");
            main = Attribute(xml, "Target").TrimStart('/');
        });
        if (main is null)
            throw new OfficeRefusedException(RecordFileRefusal.NotARecordFile);
        if (!package.Entries.Any(e => e.Name.Equals(main, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("The main part is missing.");
        return types.Of(main) switch
        {
            WordContentType + ".main+xml" => true,
            ExcelContentType + ".main+xml" => false,
            { } type when type.Contains("macroenabled", StringComparison.Ordinal)
                          && (type.Contains("ms-word", StringComparison.Ordinal) || type.Contains("ms-excel", StringComparison.Ordinal)) =>
                throw new OfficeRefusedException(RecordFileRefusal.OfficeActiveContent),
            _ => throw new OfficeRefusedException(RecordFileRefusal.NotARecordFile),
        };
    }

    /// <summary>What a part's own XML is held to, by the identifiers of its relationships.</summary>
    private sealed class Links
    {
        /// <summary>Those that lead outside the file, each with whether it is a link a person clicks (or else the template the document was made from).</summary>
        public Dictionary<string, bool> Outside { get; } = new(StringComparer.Ordinal);

        /// <summary>Those that lead to a form control's settings: a worksheet's check box, button or list, which is no ActiveX control.</summary>
        public HashSet<string> FormControls { get; } = new(StringComparer.Ordinal);
    }

    /// <summary>Judges each relationship in the list, and answers what the part whose list it is may use them for.</summary>
    private static Links CheckRelationships(ZipPackage package, ZipPackage.Entry part, CancellationToken cancellationToken)
    {
        var links = new Links();
        var identifiers = new HashSet<string>(StringComparer.Ordinal);
        ReadList(package, part, RelationshipsNamespace, "Relationships", cancellationToken, xml =>
        {
            var type = TypeName(xml);
            if (ActiveRelationships.Contains(type))
                throw new OfficeRefusedException(RecordFileRefusal.OfficeActiveContent);
            var target = Attribute(xml, "Target");
            var isInside = xml.GetAttribute("TargetMode") is null or "Internal";
            var isLink = type.Equals("hyperlink", StringComparison.OrdinalIgnoreCase);
            var isAllowed = isInside
                // A part's name, or a place in the file. A server's or a program's address here is one whatever the mode says.
                ? target.StartsWith('#') || !(target.Contains(':') || target.StartsWith("//", StringComparison.Ordinal) || target.Contains('\\'))
                : isLink ? IsClickedLink(target)
                : type.Equals(AttachedTemplate, StringComparison.OrdinalIgnoreCase) && IsOnOwnDrive(target);
            if (!isAllowed || OutsideRelationships.Contains(type))
                throw new OfficeRefusedException(RecordFileRefusal.OfficeOutsideContent);
            var identifier = Attribute(xml, "Id");
            if (!identifiers.Add(identifier))
                throw new InvalidDataException("Two relationships have one identifier.");
            if (!isInside)
                links.Outside.Add(identifier, isLink);
            else if (type.Equals("ctrlProp", StringComparison.OrdinalIgnoreCase))
                links.FormControls.Add(identifier);
        });
        return links;
    }

    /// <summary>
    /// A link a person clicks that opens a browser, a mail program or a phone, or goes to a place in the file. A link to a file
    /// is not one: on a server it would send the reader's credentials there, and elsewhere it leads nowhere for the next reader.
    /// </summary>
    internal static bool IsClickedLink(string address)
    {
        address = address.Trim();
        return address.Length == 0 || address[0] == '#'
               || new[] { "http://", "https://", "mailto:", "tel:" }.Any(s => address.StartsWith(s, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// A path on a lettered drive (<c>file:///C:\Users\jdoe\Templates\Report.dotx</c>): the reader's own computer, so opening
    /// the document asks nothing of anyone else's.
    /// </summary>
    private static bool IsOnOwnDrive(string address)
    {
        const string scheme = "file:///";
        var path = (address.StartsWith(scheme, StringComparison.OrdinalIgnoreCase) ? address[scheme.Length..] : address).Replace('/', '\\');
        return path.Length > 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] == '\\' && path[3] != '\\';
    }

    /// <summary>A picture, a font, a printer's settings: anything but a file of a kind that was hidden under that name.</summary>
    private static void CheckData(ZipPackage package, ZipPackage.Entry part, CancellationToken cancellationToken)
    {
        using var data = package.Open(part);
        var buffer = new byte[16 * 1024];
        var start = buffer.AsSpan(0, data.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false));
        if (IsFileOfAnotherKind(start))
            throw new OfficeRefusedException(RecordFileRefusal.OfficeActiveContent);
        if (LooksLikeXml(start))
            throw new InvalidDataException("A part that says it is a picture or a font holds XML.");
        // To its end, so that its size is the one counted.
        while (data.Read(buffer) > 0)
            cancellationToken.ThrowIfCancellationRequested();
    }

    /// <summary>An older Office file or an embedded object (OLE), a ZIP or a newer Office file, a PDF or RTF.</summary>
    private static bool IsFileOfAnotherKind(ReadOnlySpan<byte> start) =>
        start.StartsWith(RecordFileTypes.OleSignature) || start.StartsWith(RecordFileTypes.ZipSignature)
        || start.StartsWith("%PDF-"u8) || start.StartsWith("{\\rt"u8);

    /// <summary>
    /// Whether the data is XML by its first bytes, whatever its content type says. Some programs find a header or a sheet by its
    /// relationship alone and would read it, with the fields this check did not. In UTF-16 too, which they also read. A font's
    /// first bytes are scrambled and may be any, so one "&lt;" says nothing: no control character, which XML never holds, may follow.
    /// </summary>
    private static bool LooksLikeXml(ReadOnlySpan<byte> start)
    {
        if (start.IsEmpty)
            return false;
        if (start.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]))
            start = start[3..];
        if (start.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE]) || start.StartsWith((ReadOnlySpan<byte>)[0xFE, 0xFF])
            || start.StartsWith("<\0"u8) || start.StartsWith("\0<"u8))
            return true;
        start = start.TrimStart(" \t\r\n"u8);
        // Nothing but blanks is no picture; XML may start with any number of them.
        if (start.IsEmpty)
            return true;
        if (start[0] != (byte)'<')
            return false;
        foreach (var b in start[..Math.Min(start.Length, 64)])
            if (b < 0x20 && b is not ((byte)'\t' or (byte)'\r' or (byte)'\n'))
                return false;
        return true;
    }

    /// <param name="links">What the part's relationships are, as <see cref="CheckRelationships"/> answers them.</param>
    private static void CheckXml(
        ZipPackage package, ZipPackage.Entry part, bool isWord, Links links, CancellationToken cancellationToken)
    {
        // The hidden document's check is given every text, and not what the other two leave: a field's or a formula's may be one.
        var hidden = new HiddenDocumentCheck();
        using var reader = new BoundedXmlReader(package.Open(part), hidden.TakeText);
        var xml = reader.Xml;
        var fields = isWord ? new WordFieldCheck() : null;
        var formulas = isWord ? null : new FormulaCheck();
        for (var nodes = 1; reader.Read(); nodes++)
        {
            if ((nodes & 0xFFF) == 0)
                cancellationToken.ThrowIfCancellationRequested();
            hidden.TakeNode(xml);
            if (xml.NodeType == XmlNodeType.Element)
            {
                CheckElement(xml, links.FormControls);
                if (links.Outside.Count > 0)
                    CheckLinkUse(xml, links.Outside);
            }

            fields?.Take(reader);
            formulas?.Take(reader);
        }

        fields?.Finish();
    }

    /// <summary>What an element can bring in by itself, in Word and Excel alike.</summary>
    /// <param name="xml">The element.</param>
    /// <param name="formControls">The part's <see cref="Links.FormControls"/>.</param>
    private static void CheckElement(XmlReader xml, HashSet<string> formControls)
    {
        // An ActiveX control's settings, wherever they are: it needs no data part when they are written out.
        if (xml.NamespaceURI == ActiveXNamespace)
            throw new OfficeRefusedException(RecordFileRefusal.OfficeActiveContent);
        switch (xml.LocalName)
        {
            // An online video's player: a web page inside the document, which runs when the picture is clicked.
            case "webVideoPr":
            // What an embedded file or a control is drawn with. Its relationship is refused by its type; this is for a file that
            // gives the relationship another type, since some programs follow its number alone.
            case "altChunk" or "oleObject" or "OLEObject" when IsOffice(xml.NamespaceURI):
            case "control" when IsOffice(xml.NamespaceURI) && !(IsExcel(xml.NamespaceURI) && IsFormControl(xml, formControls)):
            // The document properties _AssemblyName and _AssemblyLocation: an add-in to load with the document, from a web address.
            case "property" when xml.GetAttribute("name")?.TrimStart().StartsWith("_Assembly", StringComparison.OrdinalIgnoreCase) == true:
                throw new OfficeRefusedException(RecordFileRefusal.OfficeActiveContent);
        }

        // Older drawings (VML) may name a picture by its address rather than by a relationship, and so may an SVG picture.
        var isOutside = xml.NamespaceURI switch
        {
            VmlNamespace => !string.IsNullOrWhiteSpace(xml.GetAttribute("src")) || !IsClickedLink(xml.GetAttribute("href") ?? string.Empty),
            // The schemas and "expansion packs" an older Word loads with a document made from one.
            SchemaLibraryNamespace => !string.IsNullOrWhiteSpace(xml.GetAttribute("manifestLocation", SchemaLibraryNamespace))
                                      || !string.IsNullOrWhiteSpace(xml.GetAttribute("schemaLocation", SchemaLibraryNamespace)),
            SvgNamespace => IsOutsideReference(xml, xml.GetAttribute("href")) || IsOutsideReference(xml, xml.GetAttribute("href", XlinkNamespace)),
            _ => false,
        };
        if (isOutside)
            throw new OfficeRefusedException(RecordFileRefusal.OfficeOutsideContent);

        // Compared whole: a file may declare a namespace of a million characters once and use it on every element.
        static bool IsOffice(string elementNamespace) =>
            WordFieldCheck.IsWord(elementNamespace) || elementNamespace is OfficeNamespace || IsExcel(elementNamespace);

        static bool IsExcel(string elementNamespace) =>
            elementNamespace is "http://schemas.openxmlformats.org/spreadsheetml/2006/main" or "http://purl.oclc.org/ooxml/spreadsheetml/main";

        // A sheet lists its form controls and its ActiveX controls the same way; only the relationship tells them apart.
        static bool IsFormControl(XmlReader control, HashSet<string> formControls)
        {
            var identifiers = RelationshipAttributeNamespaces.Select(n => control.GetAttribute("id", n)).OfType<string>().ToList();
            return identifiers.Count > 0 && identifiers.TrueForAll(formControls.Contains);
        }

        // A link in an SVG picture is clicked; any other reference is drawn, from the picture itself or from outside it.
        static bool IsOutsideReference(XmlReader element, string? address) =>
            address is not null && !(element.LocalName == "a" ? IsClickedLink(address)
                : address.TrimStart() is var target && (target.Length == 0 || target[0] == '#' || target.StartsWith("data:", StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>
    /// A relationship that leads outside the file is allowed for what it says it is, so nothing else may use it: a picture whose
    /// relationship is called a hyperlink is fetched when the document opens.
    /// </summary>
    private static void CheckLinkUse(XmlReader xml, Dictionary<string, bool> links)
    {
        var element = xml.LocalName;
        while (xml.MoveToNextAttribute())
        {
            var namesOne = Array.IndexOf(RelationshipAttributeNamespaces, xml.NamespaceURI) >= 0
                           || xml.LocalName == "relid" && xml.NamespaceURI == OfficeNamespace;
            if (namesOne && links.TryGetValue(xml.Value, out var isLink) && !(isLink ? LinkElements.Contains(element) : element == AttachedTemplate))
                throw new OfficeRefusedException(RecordFileRefusal.OfficeOutsideContent);
        }

        xml.MoveToElement();
    }

    /// <summary>
    /// Reads every text and attribute for two things a part of any kind may bring in as text: a whole Word document in one piece
    /// (<c>pkg:package</c>, escaped), which Word shows in a content control bound to the element or the attribute that holds it,
    /// fields and all; and the address of an InfoPath form older editions open beside the document.
    /// </summary>
    private sealed class HiddenDocumentCheck
    {
        // The elements that hold a part of such a document. Their names cannot be escaped, whatever is done to the rest.
        private static readonly string[] PartElements = [":xmlData", "<xmlData", ":binaryData", "<binaryData"];
        private const int Longest = 11;

        private readonly char[] _joined = new char[8 * 1024];
        private int _kept;
        private bool _isFormAddress;

        /// <summary>Takes the node the reader stands on, before anything reads its text.</summary>
        public void TakeNode(XmlReader xml)
        {
            if (xml.NodeType is not (XmlNodeType.Element or XmlNodeType.EndElement))
                return;
            _isFormAddress = xml.NodeType == XmlNodeType.Element && xml.LocalName == "xsnLocation";
            _kept = 0;
            if (xml.NodeType != XmlNodeType.Element || !xml.HasAttributes)
                return;
            while (xml.MoveToNextAttribute())
                CheckNames(xml.Value);
            xml.MoveToElement();
        }

        /// <summary>Takes the next piece of text. The end of the one before is kept in front of it, so a name split between them (or by a comment) is found.</summary>
        public void TakeText(ReadOnlySpan<char> piece)
        {
            if (_isFormAddress && !piece.IsWhiteSpace())
                throw new OfficeRefusedException(RecordFileRefusal.OfficeOutsideContent);
            piece.CopyTo(_joined.AsSpan(_kept));
            ReadOnlySpan<char> joined = _joined.AsSpan(0, _kept + piece.Length);
            CheckNames(joined);
            _kept = Math.Min(Longest, joined.Length);
            joined[^_kept..].CopyTo(_joined);
        }

        private static void CheckNames(ReadOnlySpan<char> text)
        {
            foreach (var element in PartElements)
                if (text.Contains(element, StringComparison.Ordinal))
                    throw new InvalidDataException("The document holds another document as text.");
        }
    }

    /// <summary>
    /// Reads one of the package's own lists: a root element and, directly in it, empty elements of the same namespace. Anything
    /// else in one means it could be read another way.
    /// </summary>
    private static void ReadList(
        ZipPackage package, ZipPackage.Entry part, string expectedNamespace, string root, CancellationToken cancellationToken, Action<XmlReader> read)
    {
        if (part.Size > MaxListBytes)
            throw new InvalidDataException("A list in the package is too long.");
        using var reader = new BoundedXmlReader(package.Open(part));
        var xml = reader.Xml;
        while (reader.Read())
        {
            if (xml.NodeType != XmlNodeType.Element)
            {
                if (xml.NodeType is XmlNodeType.Text or XmlNodeType.CDATA)
                    throw new InvalidDataException("A list in the package holds text.");
                continue;
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (xml.NamespaceURI != expectedNamespace || xml.Depth > 1 || (xml.Depth == 0) != (xml.LocalName == root))
                throw new InvalidDataException("A list in the package holds something else.");
            if (xml.Depth == 1)
                read(xml);
        }
    }

    /// <summary>The last step of a relationship's type: "hyperlink" of <c>http://…/relationships/hyperlink</c>.</summary>
    private static string TypeName(XmlReader relationship)
    {
        if (relationship.LocalName != "Relationship")
            throw new InvalidDataException("A list in the package holds something else.");
        var type = Attribute(relationship, "Type").Trim().TrimEnd('/');
        return type[(type.LastIndexOf('/') + 1)..];
    }

    private static string Attribute(XmlReader xml, string name) =>
        xml.GetAttribute(name) ?? throw new InvalidDataException($"A list in the package lacks {name}.");
}

/// <summary>Ends the reading of an office document with the reason it is refused.</summary>
internal sealed class OfficeRefusedException(RecordFileRefusal refusal) : Exception
{
    public RecordFileRefusal Refusal { get; } = refusal;
}
