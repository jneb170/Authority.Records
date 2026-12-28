using System.IO.Compression;
using System.Text;
using Modules.Records.Application.Interfaces.Mapping;
using Modules.Records.Application.Interfaces.Messages;
using Shared.Infrastructure.Interfaces.Mapping;

namespace Infrastructure.IntegrationTests.Interfaces;

/// <summary>
/// The file readers (roadmap 1G.0 PR 4, "Mapping and crosswalks"): CSV, JSON and XML read into items within the limits;
/// UTF-8 only; no archive; XML with a document type (DTD), an entity or an outside reference refused before anything is
/// fetched or expanded; JSON past its depth refused; and no refusal ever quoting the file.
/// </summary>
public sealed class InterfaceFileReaderTests
{
    private static readonly InterfaceFileReader Reader = new();

    /// <summary>A value no refusal may quote: it stands for a person's details in the file.</summary>
    private const string Secret = "Quillfeather";

    private static InterfaceReading Read(string text, InterfaceFileLimits? limits = null) =>
        Reader.Read(Encoding.UTF8.GetBytes(text), limits ?? InterfaceFileLimits.Default);

    private static string Refusal(InterfaceReading reading)
    {
        Assert.False(reading.Readable);
        Assert.Empty(reading.Items);
        Assert.DoesNotContain(Secret, reading.UnreadableReason!, StringComparison.OrdinalIgnoreCase);
        return reading.UnreadableReason!;
    }

    private static IReadOnlyDictionary<string, string?> Fields(InterfaceReading reading, int item = 0)
    {
        Assert.True(reading.Readable, reading.UnreadableReason);
        return reading.Items[item].Fields;
    }

    // ---- CSV ----

    [Fact]
    public void Csv_reads_a_header_and_rows_with_quotes_commas_and_line_breaks_in_values()
    {
        var reading = Read("ref,title,note\r\nA-1,\"Main, St\",\"two\nlines\"\nA-2,\"say \"\"hi\"\"\",\n");

        Assert.Equal(2, reading.Items.Count);
        Assert.Equal(new Dictionary<string, string?> { ["ref"] = "A-1", ["title"] = "Main, St", ["note"] = "two\nlines" }, Fields(reading));
        Assert.Equal(new Dictionary<string, string?> { ["ref"] = "A-2", ["title"] = "say \"hi\"", ["note"] = "" }, Fields(reading, 1));
        Assert.Equal("2 items, 3 fields read.", reading.Summary());
    }

    [Theory]
    [InlineData("ref,title\nA-1\n", "Row 2 has 1 values; the header has 2.")]
    [InlineData("ref,title\nA-1,b,c\n", "Row 2 has 3 values; the header has 2.")]
    [InlineData("ref,ref\nA,B\n", "The header row names a column twice.")]
    [InlineData("ref,\nA,B\n", "The header row has a column with no name.")]
    [InlineData("ref,title\n", "The file has a header row and no rows under it.")]
    [InlineData("ref,title\nA,\"Quillfeather\n", "Row 2 has a quote that is never closed.")]
    [InlineData("ref,title\nA,\"Quillfeather\"x\n", "Row 2 has text after a closing quote.")]
    [InlineData("ref,title\nA,Quill\"feather\n", "Row 2 has a quote inside a value that is not quoted.")]
    public void Csv_that_is_not_one_table_is_refused_without_quoting_it(string text, string reason) =>
        Assert.Equal(reason, Refusal(Read(text)));

    [Fact]
    public void Csv_past_its_limits_is_refused()
    {
        var limits = InterfaceFileLimits.Default with { MaxItems = 2, MaxValueLength = 5, MaxFieldsPerItem = 2 };

        Assert.Equal("The file has more than 2 rows.", Refusal(Read("a\n1\n2\n3\n", limits)));
        Assert.Equal("Row 2 has a value over 5 characters.", Refusal(Read("a\nQuillfeather\n", limits)));
        Assert.Equal("Row 1 has more than 2 fields.", Refusal(Read("a,b,c\n1,2,3\n", limits)));
    }

    // ---- JSON ----

    [Fact]
    public void Json_reads_an_array_of_objects_or_one_object_with_nested_names_flattened()
    {
        var reading = Read("""[{"ref":"A-1","n":42,"ok":true,"none":null,"place":{"city":"Plano","lines":["1 Main","Apt 2"]}},{"ref":"A-2"}]""");

        Assert.Equal(2, reading.Items.Count);
        Assert.Equal(new Dictionary<string, string?>
        {
            ["ref"] = "A-1", ["n"] = "42", ["ok"] = "true", ["none"] = null, ["place.city"] = "Plano", ["place.lines[0]"] = "1 Main", ["place.lines[1]"] = "Apt 2",
        }, Fields(reading));
        Assert.Single(Read("""{"ref":"A-3"}""").Items);
    }

    [Theory]
    [InlineData("""[{"ref":"Quillfeather",}]""")] // trailing comma
    [InlineData("""[{"ref":"a" /* Quillfeather */}]""")] // comment
    [InlineData("""[{"ref":"a","ref":"Quillfeather"}]""")] // a name twice
    [InlineData("[{\"ref\":\"Quillfeather\"")] // cut off
    public void Json_that_is_not_plain_and_well_formed_is_refused_without_quoting_it(string text) =>
        Assert.StartsWith("The file is not JSON this server reads", Refusal(Read(text)));

    [Fact]
    public void Json_deeper_than_its_limit_is_refused()
    {
        var limits = InterfaceFileLimits.Default with { MaxDepth = 4 };
        Assert.True(Read("""[{"a":{"b":"ok"}}]""", limits).Readable);
        Assert.StartsWith("The file is not JSON this server reads (well formed, at most 4 deep",
            Refusal(Read("""[{"a":{"b":{"c":{"d":"Quillfeather"}}}}]""", limits)));

        // Far past the default limit: refused, not a stack overflow.
        var deep = string.Concat(Enumerable.Repeat("{\"a\":", 10_000)) + "1" + new string('}', 10_000);
        Assert.StartsWith("The file is not JSON this server reads", Refusal(Read(deep)));
    }

    [Theory]
    [InlineData("""[]""", "The file holds no item: an array of objects, or one object.")]
    [InlineData("""["Quillfeather"]""", "Item 1 is not an object.")]
    public void Json_that_holds_no_object_is_refused(string text, string reason) => Assert.Equal(reason, Refusal(Read(text)));

    [Theory]
    [InlineData("""[{"ref":"\ud800"}]""")] // half a surrogate pair, escaped, as a value
    [InlineData("""[{"ref":"Quill\udc00feather"}]""")]
    [InlineData("""[{"ref":"A-1"},{"ref":"\ud800"}]""", 2)]
    public void Json_escaping_half_a_character_is_refused_without_quoting_it(string text, int item = 1)
    {
        Assert.Equal($"Item {item} holds an escape that is not a whole character.", Refusal(Read(text)));
        // As a name, it fails while names are compared for a repeat, before any item is read.
        Assert.Equal("The file holds an escape that is not a whole character.", Refusal(Read("""[{"\ud800":"Quillfeather"}]""")));
    }

    [Fact]
    public void A_field_name_is_judged_by_its_whole_path_before_it_is_built()
    {
        string Name(int length) => new('a', length);
        Assert.True(Read($$"""{"{{Name(200)}}":"x"}""").Readable);
        Assert.True(Read($$$"""{"{{{Name(100)}}}":{"{{{Name(99)}}}":"x"}}""").Readable); // 100 + "." + 99 = 200
        Assert.Equal("Item 1 has a field whose name is empty or over 200 characters.",
            Refusal(Read($$$"""{"{{{Name(100)}}}":{"{{{Name(100)}}}":"x"}}""")));
        Assert.Equal("Item 1 has a field whose name is empty or over 200 characters.",
            Refusal(Read($$"""{"{{Name(198)}}":["x","y"]}"""))); // 198 + "[0]"

        // A long name over many children is refused at the first child, not built once per child.
        var many = $$"""{"{{Name(5_000)}}":[{{string.Join(",", Enumerable.Repeat("1", 300_000))}}]}""";
        Assert.Equal("Item 1 has a field whose name is empty or over 200 characters.", Refusal(Read(many)));
        var manyXml = $"<r><i><{Name(5_000)}>{string.Concat(Enumerable.Repeat("<v>1</v>", 100_000))}</{Name(5_000)}></i></r>";
        Assert.Equal("Item 1 has a field whose name is empty or over 200 characters.", Refusal(Read(manyXml)));
        Assert.Equal("Item 1 has a field whose name is empty or over 200 characters.",
            Refusal(Read($"<r><i {Name(200)}=\"x\"><ref>A</ref></i></r>"))); // "@" + 200
        Assert.Equal("Item 1 has a field whose name is empty or over 200 characters.",
            Refusal(Read($"<r><i><p {Name(198)}=\"x\">A</p></i></r>"))); // "p.@" + 198
        Assert.True(Read($"<r><i><p {Name(197)}=\"x\">A</p></i></r>").Readable); // "p.@" + 197 = 200
    }

    [Fact]
    public void Json_that_is_one_value_is_refused_when_read_as_json() =>
        Assert.Equal("The file holds no item: an array of objects, or one object.",
            Refusal(Reader.Read("42"u8.ToArray(), InterfaceFileLimits.Default, InterfaceFileFormat.Json)));

    // ---- XML ----

    [Fact]
    public void Xml_reads_the_roots_children_as_items_with_attributes_and_repeated_names()
    {
        var reading = Read("""
            <?xml version="1.0" encoding="utf-8"?>
            <items>
              <!-- a comment -->
              <item id="7"><ref>A-1</ref><place><city>Plano</city></place><line>1 Main</line><line>Apt 2</line><empty/></item>
              <item id="8"><ref>A-2</ref></item>
            </items>
            """);

        Assert.Equal(2, reading.Items.Count);
        Assert.Equal(new Dictionary<string, string?>
        {
            ["@id"] = "7", ["ref"] = "A-1", ["place.city"] = "Plano", ["line[0]"] = "1 Main", ["line[1]"] = "Apt 2", ["empty"] = null,
        }, Fields(reading));
    }

    [Fact]
    public void Xml_whose_root_holds_plain_fields_is_one_item()
    {
        var reading = Read("<item><ref>A-1</ref><title>Lost dog</title></item>");
        Assert.Equal(new Dictionary<string, string?> { ["ref"] = "A-1", ["title"] = "Lost dog" }, Fields(reading));
    }

    [Fact]
    public void Xml_keeps_every_value_whether_the_roots_children_are_records_or_parts_of_one()
    {
        // Records of one kind with no children: each one's text is a field under its own name.
        var codes = Read("""<codes><code id="1">routine</code><code id="2">urgent</code></codes>""");
        Assert.Equal(2, codes.Items.Count);
        Assert.Equal(new Dictionary<string, string?> { ["@id"] = "2", ["code"] = "urgent" }, Fields(codes, 1));

        // A header beside the records: not records of one kind, so the root is one item and nothing is dropped.
        var headed = Read("<export><generated>2026-12-21</generated><item><ref>A-1</ref></item><item><ref>A-2</ref></item></export>");
        Assert.Equal(new Dictionary<string, string?> { ["generated"] = "2026-12-21", ["item[0].ref"] = "A-1", ["item[1].ref"] = "A-2" },
            Fields(headed));
        Assert.Single(headed.Items);

        // One record with a nested part, and one with a repeated plain field.
        Assert.Equal(new Dictionary<string, string?> { ["ref"] = "1", ["caller.name"] = "Pat" },
            Fields(Read("<call><ref>1</ref><caller><name>Pat</name></caller></call>")));
        Assert.Equal(new Dictionary<string, string?> { ["line[0]"] = "a", ["line[1]"] = "b" },
            Fields(Read("<item><line>a</line><line>b</line></item>")));
        Assert.Equal(new Dictionary<string, string?> { ["ref"] = "A-1" }, Fields(Read("<ref>A-1</ref>")));
    }

    [Fact]
    public void Xml_reads_the_predefined_entities_and_character_references_with_no_document_type()
    {
        var reading = Read("<item><title>Smith &amp; Sons &lt;&#65;&#x42;&gt; &quot;&apos;</title></item>");
        Assert.Equal("Smith & Sons <AB> \"'", Fields(reading)["title"]);
    }

    [Theory]
    // An outside reference (XXE): never fetched.
    [InlineData("""<?xml version="1.0"?><!DOCTYPE r [<!ENTITY x SYSTEM "file:///etc/passwd">]><r><ref>&x;</ref></r>""")]
    [InlineData("""<?xml version="1.0"?><!DOCTYPE r [<!ENTITY x SYSTEM "http://127.0.0.1:1/Quillfeather">]><r><ref>&x;</ref></r>""")]
    // An outside DTD.
    [InlineData("""<?xml version="1.0"?><!DOCTYPE r SYSTEM "http://127.0.0.1:1/r.dtd"><r><ref>A</ref></r>""")]
    // Entities that expand (a billion laughs): never expanded.
    [InlineData("""<?xml version="1.0"?><!DOCTYPE r [<!ENTITY a "Quillfeather"><!ENTITY b "&a;&a;&a;&a;&a;&a;&a;&a;&a;&a;"><!ENTITY c "&b;&b;&b;&b;&b;&b;&b;&b;&b;&b;">]><r><ref>&c;</ref></r>""")]
    // A document type that declares nothing.
    [InlineData("""<!DOCTYPE r><r><ref>A</ref></r>""")]
    public void Xml_that_declares_a_document_type_is_refused_before_anything_is_fetched_or_expanded(string text) =>
        Assert.Equal("The file declares a document type (DTD), which this server never reads.", Refusal(Read(text)));

    [Theory]
    [InlineData("<r><ref>&x;</ref></r>")] // an entity never declared
    [InlineData("<r><ref>Quillfeather</r>")]
    [InlineData("<r/><r/>")]
    [InlineData("<DTD></x>")] // an element named DTD is not a document type
    public void Xml_that_is_not_well_formed_is_refused_without_quoting_it(string text) =>
        Assert.Equal("The file is not well-formed XML.", Refusal(Read(text)));

    [Fact]
    public void Xml_deeper_than_its_limit_is_refused()
    {
        var limits = InterfaceFileLimits.Default with { MaxDepth = 3 };
        Assert.True(Read("<r><i><ref>A</ref></i></r>", limits).Readable);
        Assert.Equal("The file nests deeper than 3.", Refusal(Read("<r><i><a><b>Quillfeather</b></a></i></r>", limits)));

        var deep = string.Concat(Enumerable.Repeat("<a>", 20_000)) + string.Concat(Enumerable.Repeat("</a>", 20_000));
        Assert.Equal("The file nests deeper than 16.", Refusal(Read(deep)));

        // Refused as the reader streams, before a tree is built: building one this deep would take minutes.
        var neverClosed = string.Concat(Enumerable.Repeat("<a>", 250_000));
        Assert.Equal("The file nests deeper than 16.", Refusal(Read(neverClosed)));
    }

    // ---- bytes: size, encoding, archives ----

    [Fact]
    public void A_file_past_its_size_or_empty_is_refused()
    {
        var limits = InterfaceFileLimits.Default with { MaxBytes = 2048 };
        Assert.Equal("The file is larger than 2 KB.", Refusal(Reader.Read(Encoding.UTF8.GetBytes("a\n" + new string('x', 2048)), limits)));
        Assert.Equal("The file is empty.", Refusal(Reader.Read(Array.Empty<byte>(), limits)));
    }

    [Fact]
    public void Only_utf8_text_is_read_and_its_byte_order_mark_is_passed_over()
    {
        Assert.Equal("A-1", Fields(Reader.Read((byte[])[0xEF, 0xBB, 0xBF, .. "ref\nA-1\n"u8.ToArray()], InterfaceFileLimits.Default))["ref"]);

        Assert.Equal("The file is in UTF-16 or UTF-32. Send it in UTF-8.",
            Refusal(Reader.Read(Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes("ref\nA\n")).ToArray(), InterfaceFileLimits.Default)));
        Assert.Equal("The file is in UTF-16 or UTF-32. Send it in UTF-8.",
            Refusal(Reader.Read(Encoding.BigEndianUnicode.GetPreamble().Concat(Encoding.BigEndianUnicode.GetBytes("ref\nA\n")).ToArray(), InterfaceFileLimits.Default)));
        Assert.Equal("The file holds a NUL byte, so it is not text.",
            Refusal(Reader.Read(Encoding.Unicode.GetBytes("ref\nA\n"), InterfaceFileLimits.Default))); // UTF-16 with no mark
        Assert.Equal("The file is not UTF-8 text.",
            Refusal(Reader.Read(Encoding.Latin1.GetBytes("ref\nQuillfeather caf\u00e9\n"), InterfaceFileLimits.Default)));
    }

    [Fact]
    public void An_archive_or_compressed_file_is_refused_unopened()
    {
        using var zip = new MemoryStream();
        using (var archive = new ZipArchive(zip, ZipArchiveMode.Create, leaveOpen: true))
        using (var entry = new StreamWriter(archive.CreateEntry("items.csv").Open()))
            entry.Write("ref\nQuillfeather\n");
        using var gzip = new MemoryStream();
        using (var stream = new GZipStream(gzip, CompressionLevel.Fastest, leaveOpen: true))
            stream.Write("ref\nQuillfeather\n"u8);
        var tar = new byte[1024];
        "ref.csv"u8.CopyTo(tar);
        "ustar"u8.CopyTo(tar.AsSpan(257));

        foreach (var bytes in new byte[][] { zip.ToArray(), gzip.ToArray(), tar, [0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C, 0x00], "BZh91AY&SY\u0001"u8.ToArray() })
            Assert.Equal("The file is an archive or compressed. Send the file itself, as text.", Refusal(Reader.Read(bytes, InterfaceFileLimits.Default)));
    }

    [Fact]
    public void The_format_is_told_from_the_first_character_or_given()
    {
        Assert.Equal(InterfaceFileFormat.Xml, InterfaceFileReader.Detect("  \n<r/>"));
        Assert.Equal(InterfaceFileFormat.Json, InterfaceFileReader.Detect("\t[{}]"));
        Assert.Equal(InterfaceFileFormat.Json, InterfaceFileReader.Detect("{}"));
        Assert.Equal(InterfaceFileFormat.Csv, InterfaceFileReader.Detect("ref,title"));

        // A CSV whose header starts like a compressed file's mark is still read.
        Assert.Equal("1", Fields(Read("BZh_count\n1\n"))["BZh_count"]);

        // A CSV given as such is read as CSV whatever it starts with.
        Assert.Equal("{x}", Fields(Reader.Read("a\n{x}\n"u8.ToArray(), InterfaceFileLimits.Default, InterfaceFileFormat.Csv))["a"]);
    }
}
