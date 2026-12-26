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
/// formulas (<see cref="FormulaCheck"/>), in every part and not only the main one, since a header or a sheet holds them too.</item>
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

    private const string PackageRelationshipsName = "_rels/.rels";
    private const string ContentTypesNamespace = "http://schemas.openxmlformats.org/package/2006/content-types";
    private const string RelationshipsNamespace = "http://schemas.openxmlformats.org/package/2006/relationships";
    private const string VmlNamespace = "urn:schemas-microsoft-com:vml";
    private const string SvgNamespace = "http://www.w3.org/2000/svg";
    private const string XlinkNamespace = "http://www.w3.org/1999/xlink";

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
        var list = package.Entries.FirstOrDefault(e => e.Name.Equals(ContentTypesName, StringComparison.OrdinalIgnoreCase));
        var relationships = package.Entries.FirstOrDefault(e => e.Name.Equals(PackageRelationshipsName, StringComparison.OrdinalIgnoreCase));
        if (list is null || relationships is null)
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
                CheckXml(package, entry, isWord, cancellationToken);
            else if (type.StartsWith("image/", StringComparison.Ordinal) || DataContentTypes.Contains(type))
                CheckData(package, entry, cancellationToken);
            else
                throw new OfficeRefusedException(RecordFileRefusal.OfficeActiveContent);
        }

        return isWord ? WordContentType : ExcelContentType;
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
            // Two types for one part, or an element the list does not have: a reader could take either.
            if (!added || types.ByName.Count > ZipPackage.MaxEntries || types.ByExtension.Count > ZipPackage.MaxEntries)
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

    private static void CheckRelationships(ZipPackage package, ZipPackage.Entry part, CancellationToken cancellationToken) =>
        ReadList(package, part, RelationshipsNamespace, "Relationships", cancellationToken, xml =>
        {
            var type = TypeName(xml);
            if (ActiveRelationships.Contains(type))
                throw new OfficeRefusedException(RecordFileRefusal.OfficeActiveContent);
            var target = Attribute(xml, "Target");
            var isInside = xml.GetAttribute("TargetMode") is null or "Internal";
            var isAllowed = isInside
                // A part's name, or a place in the file. A server's or a program's address here is one whatever the mode says.
                ? target.StartsWith('#') || !(target.Contains(':') || target.StartsWith("//", StringComparison.Ordinal) || target.Contains('\\'))
                : type.ToLowerInvariant() switch
                {
                    "hyperlink" => IsClickedLink(target),
                    "attachedtemplate" => IsOnOwnDrive(target),
                    _ => false,
                };
            if (!isAllowed || OutsideRelationships.Contains(type))
                throw new OfficeRefusedException(RecordFileRefusal.OfficeOutsideContent);
        });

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

    private static void CheckXml(ZipPackage package, ZipPackage.Entry part, bool isWord, CancellationToken cancellationToken)
    {
        using var reader = new BoundedXmlReader(package.Open(part));
        var xml = reader.Xml;
        var fields = isWord ? new WordFieldCheck() : null;
        var formulas = isWord ? null : new FormulaCheck();
        for (var nodes = 1; reader.Read(); nodes++)
        {
            if ((nodes & 0xFFF) == 0)
                cancellationToken.ThrowIfCancellationRequested();
            if (xml.NodeType == XmlNodeType.Element)
                CheckElement(xml);
            fields?.Take(reader);
            formulas?.Take(reader);
        }

        fields?.Finish();
    }

    /// <summary>What an element can bring in by itself, in Word and Excel alike.</summary>
    private static void CheckElement(XmlReader xml)
    {
        switch (xml.LocalName)
        {
            // An online video's player: a web page inside the document, which runs when the picture is clicked.
            case "webVideoPr":
            // What an embedded file or a control is drawn with. Its relationship is refused by its type; this is for a file that
            // gives the relationship another type, since some programs follow its number alone.
            case "altChunk" or "control" or "oleObject" or "OLEObject" when IsOffice(xml.NamespaceURI):
                throw new OfficeRefusedException(RecordFileRefusal.OfficeActiveContent);
        }

        // Older drawings (VML) may name a picture by its address rather than by a relationship, and so may an SVG picture.
        var isOutside = xml.NamespaceURI switch
        {
            VmlNamespace => !string.IsNullOrWhiteSpace(xml.GetAttribute("src")) || !IsClickedLink(xml.GetAttribute("href") ?? string.Empty),
            SvgNamespace => IsOutsideReference(xml, xml.GetAttribute("href")) || IsOutsideReference(xml, xml.GetAttribute("href", XlinkNamespace)),
            _ => false,
        };
        if (isOutside)
            throw new OfficeRefusedException(RecordFileRefusal.OfficeOutsideContent);

        static bool IsOffice(string elementNamespace) =>
            elementNamespace.Contains("wordprocessingml", StringComparison.Ordinal) || elementNamespace.Contains("spreadsheetml", StringComparison.Ordinal)
            || elementNamespace == "urn:schemas-microsoft-com:office:office";

        // A link in an SVG picture is clicked; any other reference is drawn, from the picture itself or from outside it.
        static bool IsOutsideReference(XmlReader element, string? address) =>
            address is not null && !(element.LocalName == "a" ? IsClickedLink(address)
                : address.TrimStart() is var target && (target.Length == 0 || target[0] == '#' || target.StartsWith("data:", StringComparison.OrdinalIgnoreCase)));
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
