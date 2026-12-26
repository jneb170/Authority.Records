using System.Text;

namespace Modules.Records.Application.Tests.Attachments;

/// <summary>
/// Builds the small Word documents and Excel workbooks the file checks are tested with (roadmap 1.8, D9): the parts, content
/// types and relationships Word and Excel need, and whatever a test adds.
/// </summary>
internal sealed class OfficeSamples
{
    public const string WordType = "application/vnd.openxmlformats-officedocument.wordprocessingml.document";
    public const string ExcelType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
    public const string WordNamespace = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    public const string ExcelNamespace = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";

    private const string WordMain = "word/document.xml";
    private const string ExcelMain = "xl/workbook.xml";
    private const string OfficeRelationships = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/";

    private readonly string _main;
    private readonly List<ZipSampleEntry> _parts = [];
    private readonly SortedDictionary<string, string> _defaults = new(StringComparer.Ordinal)
    {
        ["rels"] = "application/vnd.openxmlformats-package.relationships+xml",
        ["xml"] = "application/xml",
    };
    private readonly SortedDictionary<string, string> _overrides = new(StringComparer.Ordinal);
    private readonly SortedDictionary<string, List<string>> _relationships = new(StringComparer.Ordinal);

    private OfficeSamples(string main, string mainType)
    {
        _main = main;
        _overrides["/" + main] = mainType;
        Relationship("officeDocument", main, from: "");
    }

    /// <summary>A Word document whose body holds <paramref name="body"/>; its main part's type is a DOCX's unless given.</summary>
    public static OfficeSamples Word(string body = "<w:p><w:r><w:t>The caller met us at the door.</w:t></w:r></w:p>", string mainType = WordType + ".main+xml") =>
        new OfficeSamples(WordMain, mainType).Part(WordMain, $"<w:document {WordNamespaces}><w:body>{body}</w:body></w:document>");

    /// <summary>An Excel workbook with one sheet, whose rows hold <paramref name="rows"/>.</summary>
    public static OfficeSamples Excel(string rows = "<row r=\"1\"><c r=\"A1\"><f>SUM(B1:C1)</f><v>3</v></c></row>", string workbook = "",
        string mainType = ExcelType + ".main+xml") =>
        new OfficeSamples(ExcelMain, mainType)
            .Part(ExcelMain, $"<workbook xmlns=\"{ExcelNamespace}\"><sheets><sheet name=\"Property\" sheetId=\"1\"/></sheets>{workbook}</workbook>")
            .Part("xl/worksheets/sheet1.xml", $"<worksheet xmlns=\"{ExcelNamespace}\"><sheetData>{rows}</sheetData></worksheet>",
                "application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml")
            .Relationship("worksheet", "worksheets/sheet1.xml");

    /// <summary>The namespaces a Word part declares.</summary>
    public const string WordNamespaces =
        $"xmlns:w=\"{WordNamespace}\" xmlns:v=\"urn:schemas-microsoft-com:vml\" xmlns:mc=\"http://schemas.openxmlformats.org/markup-compatibility/2006\""
        + " xmlns:wps=\"http://schemas.microsoft.com/office/word/2010/wordprocessingShape\"";

    /// <summary>An XML part, with the declaration Word writes in front of it unless it has one of its own.</summary>
    public OfficeSamples Part(string name, string xml, string? contentType = null) =>
        Data(name, Encoding.UTF8.GetBytes(xml.StartsWith("<?xml", StringComparison.Ordinal)
            ? xml
            : "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\r\n" + xml), contentType);

    public OfficeSamples Data(string name, byte[] data, string? contentType = null)
    {
        _parts.Add(new ZipSampleEntry(name, data));
        if (contentType is not null)
            _overrides["/" + name] = contentType;
        return this;
    }

    /// <summary>A content type for every part with an extension.</summary>
    public OfficeSamples Default(string extension, string contentType)
    {
        _defaults[extension] = contentType;
        return this;
    }

    /// <summary>
    /// A relationship of the main part, or of the part named, or of the package itself ("").
    /// </summary>
    /// <param name="type">The last step of its type, or the whole address.</param>
    /// <param name="target">What it leads to.</param>
    /// <param name="isExternal">Whether that is outside the file.</param>
    /// <param name="from">The part it is of.</param>
    /// <param name="identifier">What the part calls it by, for a test that uses it.</param>
    public OfficeSamples Relationship(string type, string target, bool isExternal = false, string? from = null, string? identifier = null)
    {
        from ??= _main;
        var slash = from.LastIndexOf('/') + 1;
        var list = $"{from[..slash]}_rels/{from[slash..]}.rels";
        if (!_relationships.TryGetValue(list, out var relationships))
            _relationships[list] = relationships = [];
        var address = type.Contains(':') ? type : OfficeRelationships + type;
        relationships.Add($"<Relationship Id=\"{identifier ?? $"rId{relationships.Count + 1}"}\" Type=\"{Xml(address)}\" Target=\"{Xml(target)}\"{(isExternal ? " TargetMode=\"External\"" : "")}/>");
        return this;
    }

    public byte[] Build() => Package().Build();

    /// <summary>The package's parts as they are written, for a test that changes how.</summary>
    public ZipSamples Package(Func<ZipSampleEntry, ZipSampleEntry>? change = null, ZipSamples? into = null)
    {
        var zip = into ?? new ZipSamples();
        foreach (var part in Parts())
            zip.Entry(change is null ? part : change(part));
        return zip;
    }

    private IEnumerable<ZipSampleEntry> Parts()
    {
        yield return Text("[Content_Types].xml",
            "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">"
            + string.Concat(_defaults.Select(d => $"<Default Extension=\"{d.Key}\" ContentType=\"{d.Value}\"/>"))
            + string.Concat(_overrides.Select(o => $"<Override PartName=\"{o.Key}\" ContentType=\"{o.Value}\"/>"))
            + "</Types>");
        foreach (var (list, relationships) in _relationships)
            yield return Text(list,
                $"<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">{string.Concat(relationships)}</Relationships>");
        foreach (var part in _parts)
            yield return part;

        static ZipSampleEntry Text(string name, string xml) =>
            new(name, Encoding.UTF8.GetBytes("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\r\n" + xml));
    }

    /// <summary>A Word field written the way Word writes one: a mark, the instruction, a mark, the result, a mark.</summary>
    public static string Field(string instruction, string result = "result") =>
        "<w:p><w:r><w:fldChar w:fldCharType=\"begin\"/></w:r>"
        + $"<w:r><w:instrText xml:space=\"preserve\">{Xml(instruction)}</w:instrText></w:r>"
        + "<w:r><w:fldChar w:fldCharType=\"separate\"/></w:r>"
        + $"<w:r><w:t>{result}</w:t></w:r><w:r><w:fldChar w:fldCharType=\"end\"/></w:r></w:p>";

    public static string Xml(string text) => System.Security.SecurityElement.Escape(text)!;
}
