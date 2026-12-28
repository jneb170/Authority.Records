using System.IO.Compression;
using System.Text;

namespace Modules.Records.Application.Tests.Attachments;

/// <summary>
/// Builds the small PDFs the file checks are tested with (roadmap 1.8, D9 with A8). Each is written the way PDF writers
/// write them; the cross-reference table's offsets are not real, since the check never reads them.
/// </summary>
internal sealed class PdfSamples
{
    private readonly MemoryStream _bytes = new();

    public PdfSamples(string version = "1.7")
    {
        Text($"%PDF-{version}\n");
        // The binary comment writers put on the second line.
        Bytes([(byte)'%', 0xE2, 0xE3, 0xCF, 0xD3, (byte)'\n']);
    }

    public PdfSamples Text(string text) => Bytes(Encoding.Latin1.GetBytes(text));

    public PdfSamples Bytes(ReadOnlySpan<byte> bytes)
    {
        _bytes.Write(bytes);
        return this;
    }

    public PdfSamples Object(int number, string body) => Text($"{number} 0 obj\n{body}\nendobj\n");

    /// <summary>A stream object: <paramref name="dictionary"/>'s entries, its /Length, and the data.</summary>
    public PdfSamples Stream(int number, string dictionary, ReadOnlySpan<byte> data)
    {
        Text($"{number} 0 obj\n<< {dictionary} /Length {data.Length} >>\nstream\r\n");
        Bytes(data);
        return Text("\r\nendstream\nendobj\n");
    }

    public PdfSamples Stream(int number, string dictionary, string data) => Stream(number, dictionary, Encoding.Latin1.GetBytes(data));

    /// <summary>
    /// An object stream holding <paramref name="objects"/> (numbered from <paramref name="firstObject"/>), compressed with
    /// FlateDecode unless <paramref name="filter"/> says otherwise (null: no filter).
    /// </summary>
    public PdfSamples ObjectStream(
        int number,
        IReadOnlyList<string> objects,
        string type = "/Type /ObjStm",
        string? filter = "/Filter /FlateDecode",
        int firstObject = 20,
        bool compress = true)
    {
        var (content, first) = ObjectStreamContent(objects, firstObject);
        var data = compress && filter is not null ? Zlib(content) : Encoding.Latin1.GetBytes(content);
        return Stream(number, $"{type} /N {objects.Count} /First {first} {filter}".TrimEnd(), data);
    }

    public static (string Content, int First) ObjectStreamContent(IReadOnlyList<string> objects, int firstObject = 20)
    {
        var header = new StringBuilder();
        var body = new StringBuilder();
        for (var i = 0; i < objects.Count; i++)
        {
            header.Append($"{firstObject + i} {body.Length} ");
            body.Append(objects[i]).Append('\n');
        }

        return (header + body.ToString(), header.Length);
    }

    /// <summary>The cross-reference table, the trailer and the end of file.</summary>
    public byte[] Build(string trailer = "<< /Size 30 /Root 1 0 R >>")
    {
        Text($"xref\n0 1\n0000000000 65535 f \ntrailer\n{trailer}\nstartxref\n116\n%%EOF\n");
        return _bytes.ToArray();
    }

    /// <summary>Ends a file whose cross-reference is a stream (PDF 1.5 and later), so it has no trailer keyword.</summary>
    public byte[] BuildWithoutTrailer()
    {
        Text("startxref\n116\n%%EOF\n");
        return _bytes.ToArray();
    }

    public static byte[] Zlib(string text) => Zlib(Encoding.Latin1.GetBytes(text));

    public static byte[] Zlib(byte[] data)
    {
        using var output = new MemoryStream();
        using (var zlib = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true))
            zlib.Write(data);
        return output.ToArray();
    }

    /// <summary>Bare deflate (no zlib header or checksum) of the text.</summary>
    public static byte[] Deflate(string text) => Deflate(Encoding.Latin1.GetBytes(text));

    public static byte[] Deflate(byte[] data)
    {
        using var output = new MemoryStream();
        using (var deflate = new DeflateStream(output, CompressionLevel.Optimal, leaveOpen: true))
            deflate.Write(data);
        return output.ToArray();
    }

    /// <summary>A deflate block that stores <paramref name="data"/> as it is and is not the last block.</summary>
    public static byte[] StoredBlock(ReadOnlySpan<byte> data)
    {
        var block = new byte[5 + data.Length];
        block[0] = 0x00; // BFINAL 0, BTYPE 00 (stored), then padding to the byte.
        block[1] = (byte)data.Length;
        block[2] = (byte)(data.Length >> 8);
        block[3] = (byte)~data.Length;
        block[4] = (byte)(~data.Length >> 8);
        data.CopyTo(block.AsSpan(5));
        return block;
    }

    /// <summary>
    /// Bytes like compressed image data, from a fixed seed, with the keyword "obj" never between delimiters (a reader
    /// could be pointed at it, so the check reads on from there).
    /// </summary>
    public static byte[] ImageData(int length)
    {
        var data = new byte[length];
        new Random(1817).NextBytes(data);
        for (var i = 0; i + 2 < data.Length; i++)
        {
            if (data[i] == (byte)'o' && data[i + 1] == (byte)'b' && data[i + 2] == (byte)'j')
                data[i] = (byte)'O';
        }

        return data;
    }

    /// <summary>A plain one-page PDF 1.4, as an older scanner or printer driver writes one.</summary>
    public static byte[] PlainPdf14() =>
        new PdfSamples("1.4")
            .Object(1, "<< /Type /Catalog /Pages 2 0 R >>")
            .Object(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Object(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> >> >>")
            .Stream(4, "", "BT /F1 24 Tf 72 700 Td (Consent to search) Tj ET")
            .Object(5, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>")
            .Object(6, "<< /Producer (Scanner) /Title (Consent to search, page 1) /CreationDate (D:20261201120000-06'00') >>")
            .Build("<< /Size 7 /Root 1 0 R /Info 6 0 R >>");

    /// <summary>
    /// A PDF 1.7 written as current software writes one: the catalog, pages and outline in a compressed object stream
    /// (with an /OpenAction that only sets the view), a compressed page content stream, a scanned page image whose data
    /// is not zlib at all and spells /JS and /XFA by chance, and a cross-reference stream with a predictor.
    /// </summary>
    public static byte[] OrdinaryPdf17(int imageBytes = 4096)
    {
        var image = ImageData(imageBytes);
        // Image data spells short names by chance; the check must not read them as names.
        Encoding.Latin1.GetBytes(" /JS (").CopyTo(image, 100);
        Encoding.Latin1.GetBytes("[/XFA ").CopyTo(image, 200);
        return new PdfSamples("1.7")
            .ObjectStream(9,
            [
                "<< /Type /Catalog /Pages 21 0 R /Outlines 23 0 R /OpenAction [22 0 R /Fit] /PageMode /UseOutlines >>",
                "<< /Type /Pages /Kids [22 0 R] /Count 1 >>",
                "<< /Type /Page /Parent 21 0 R /MediaBox [0 0 612 792] /Contents 10 0 R /Resources << /XObject << /Im1 11 0 R >> >> >>",
                "<< /Type /Outlines /First 24 0 R /Last 24 0 R /Count 1 >>",
                "<< /Title (Page 1) /Parent 23 0 R /Dest [22 0 R /Fit] >>",
            ])
            .Stream(10, "/Filter /FlateDecode", Zlib("q 612 0 0 792 0 0 cm /Im1 Do Q"))
            // DCT data is never inflated; a FlateDecode filter on image data that is not zlib proves it is not read.
            .Stream(11, "/Type /XObject /Subtype /Image /Width 64 /Height 64 /ColorSpace /DeviceGray /BitsPerComponent 8 /Filter /FlateDecode", image)
            .Stream(12, "/Type /XRef /Size 30 /W [1 4 2] /Root 20 0 R /Info 13 0 R /ID [<0011> <0011>] /Filter /FlateDecode /DecodeParms << /Columns 7 /Predictor 12 >>",
                Zlib(new byte[70]))
            .Object(13, "<< /Producer (Office scanner 4.2) /CreationDate (D:20261201120000-06'00') >>")
            .BuildWithoutTrailer();
    }
}
