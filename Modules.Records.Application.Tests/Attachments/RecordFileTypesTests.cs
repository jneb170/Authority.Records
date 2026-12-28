using System.Diagnostics;
using System.Text;
using Modules.Records.Application.Attachments;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Tests.Attachments;

/// <summary>
/// What a file a record may hold is, read from its bytes (roadmap 1.8, D9 with A1 and A8): the image signatures, and a
/// PDF read for scripts, launch actions, embedded files, rich media and encryption, through escapes and object streams.
/// Office documents, text and recordings have tests of their own (<see cref="OfficeDocumentCheckTests"/>,
/// <see cref="ZipPackageTests"/>, <see cref="TextFileCheckTests"/>, <see cref="AudioFileCheckTests"/>).
/// </summary>
public sealed class RecordFileTypesTests
{
    [Theory]
    [InlineData(new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0, 0x10, (byte)'J', (byte)'F', (byte)'I', (byte)'F' }, "image/jpeg")]
    [InlineData(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 0x0D }, "image/png")]
    [InlineData(new byte[] { (byte)'R', (byte)'I', (byte)'F', (byte)'F', 0x24, 0, 0, 0, (byte)'W', (byte)'E', (byte)'B', (byte)'P', (byte)'V', (byte)'P', (byte)'8', (byte)' ' }, "image/webp")]
    [InlineData(new byte[] { (byte)'G', (byte)'I', (byte)'F', (byte)'8', (byte)'7', (byte)'a', 1, 0, 1, 0 }, "image/gif")]
    [InlineData(new byte[] { (byte)'G', (byte)'I', (byte)'F', (byte)'8', (byte)'9', (byte)'a', 1, 0, 1, 0 }, "image/gif")]
    [InlineData(new byte[] { (byte)'I', (byte)'I', 0x2A, 0, 8, 0, 0, 0 }, "image/tiff")]
    [InlineData(new byte[] { (byte)'M', (byte)'M', 0, 0x2A, 0, 0, 0, 8 }, "image/tiff")]
    [InlineData(new byte[] { 0, 0, 0, 0x18, (byte)'f', (byte)'t', (byte)'y', (byte)'p', (byte)'h', (byte)'e', (byte)'i', (byte)'c', 0, 0, 0, 0 }, "image/heic")]
    [InlineData(new byte[] { 0, 0, 0, 0x18, (byte)'f', (byte)'t', (byte)'y', (byte)'p', (byte)'h', (byte)'e', (byte)'i', (byte)'x', 0, 0, 0, 0 }, "image/heic")]
    [InlineData(new byte[] { 0, 0, 0, 0x18, (byte)'f', (byte)'t', (byte)'y', (byte)'p', (byte)'m', (byte)'i', (byte)'f', (byte)'1', 0, 0, 0, 0 }, "image/heif")]
    public async Task AnImage_IsKnownByItsSignature(byte[] head, string contentType)
    {
        var check = await CheckAsync([.. head, .. new byte[64]]);

        Assert.True(check.IsAccepted);
        Assert.Equal(RecordFileKinds.Image, check.Kind);
        Assert.Equal(contentType, check.ContentType);
        Assert.Equal(RecordFileKinds.Image, RecordFileKinds.KindOf(contentType));
        Assert.NotNull(RecordFileKinds.DownloadExtension(contentType));
    }

    [Theory]
    // A PDF reader opens a file as a PDF when "%PDF-" is anywhere in its first 1,024 bytes: an image holding it there is a
    // PDF the PDF check never read (security review of PR 2).
    [InlineData(5)]
    [InlineData(500)]
    [InlineData(1019)]
    public async Task AnImageHoldingAPdfHeader_InItsFirstKilobyte_IsRefused(int offset)
    {
        byte[] jpeg = [0xFF, 0xD8, 0xFF, 0xE0, .. new byte[offset - 4], .. "%PDF-1.7\n"u8, .. new byte[2048]];

        var check = await CheckAsync(jpeg);

        Assert.Equal(RecordFileRefusal.NotARecordFile, check.Refusal);
        Assert.Null(check.Kind);
    }

    [Fact]
    public async Task AnImageHoldingAPdfHeader_PastItsFirstKilobyte_IsAnImage()
    {
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, .. new byte[1016], .. "%PDF-1.7\n"u8];

        var check = await CheckAsync(png);

        Assert.True(check.IsAccepted);
        Assert.Equal("image/png", check.ContentType);
    }

    [Fact]
    public async Task AGifThatIsAlsoJavaScript_IsOnlyAnImage()
    {
        // A GIF/JavaScript polyglot: accepted as image/gif and nothing else (D17 serves it with nosniff and a sandbox).
        var check = await CheckAsync(Encoding.Latin1.GetBytes("GIF89a/*\x01\x00\x01\x00\x00\x00\x00*/=alert(document.domain)//;"));

        Assert.True(check.IsAccepted);
        Assert.Equal("image/gif", check.ContentType);
    }

    [Theory]
    [InlineData("<svg xmlns=\"http://www.w3.org/2000/svg\"><script>alert(1)</script></svg>")]
    [InlineData("<?xml version=\"1.0\"?><svg xmlns=\"http://www.w3.org/2000/svg\"/>")]
    [InlineData("<!DOCTYPE html><html><body><script>alert(1)</script></body></html>")]
    [InlineData("<html><body>Statement</body></html>")]
    [InlineData("#!/bin/sh\nrm -rf /\n")]
    [InlineData("{\\rtf1\\ansi Statement}")]
    [InlineData("%!PS-Adobe-3.0\n")]
    [InlineData("MZ\x90\x00\x03\x00\x00\x00")]
    [InlineData("\x7F" + "ELF\x02\x01\x01")]
    [InlineData("PK\x03\x04\x14\x00\x00\x00")]
    [InlineData("OggS\x00\x02\x00\x00")]
    [InlineData("fLaC\x00\x00\x00\x22")]
    [InlineData("\x00\x00\x00\x1C" + "ftypavif\x00\x00\x00\x00")]
    [InlineData("\x00\x00\x00\x18" + "ftypmp42\x00\x00\x00\x00")]
    [InlineData("BM\x36\x00\x0C\x00\x00\x00")]
    [InlineData(" %PDF-1.7\n")]
    [InlineData("II+\x00")]
    public async Task AnythingElse_IsRefused_WhateverItIsCalled(string content)
    {
        var check = await CheckAsync(Encoding.Latin1.GetBytes(content));

        Assert.False(check.IsAccepted);
        Assert.Equal(RecordFileRefusal.NotARecordFile, check.Refusal);
        Assert.Null(check.Kind);
        Assert.Null(check.ContentType);
    }

    [Fact]
    public async Task AnEmptyFile_IsRefused()
    {
        var check = await CheckAsync([]);

        Assert.Equal(RecordFileRefusal.Empty, check.Refusal);
    }

    [Fact]
    public async Task APlainPdf14_IsAccepted()
    {
        var check = await CheckAsync(PdfSamples.PlainPdf14());

        Assert.True(check.IsAccepted, check.Refusal.ToString());
        Assert.Equal(RecordFileKinds.Pdf, check.Kind);
        Assert.Equal("application/pdf", check.ContentType);
        Assert.Equal("pdf", RecordFileKinds.DownloadExtension(check.ContentType));
    }

    [Fact]
    public async Task AnOrdinaryPdf17_WithObjectStreamsAnOutlineAndAViewAction_IsAccepted()
    {
        var check = await CheckAsync(PdfSamples.OrdinaryPdf17());

        Assert.True(check.IsAccepted, check.Refusal.ToString());
        Assert.Equal(RecordFileKinds.Pdf, check.Kind);
    }

    [Fact]
    public async Task ALargeScan_IsAccepted_WithoutItsImageInflated()
    {
        // 12 MB of image data under a FlateDecode filter that is not zlib at all: reading it would fail the file.
        var stopwatch = Stopwatch.StartNew();
        var check = await CheckAsync(PdfSamples.OrdinaryPdf17(imageBytes: 12 * 1024 * 1024));

        Assert.True(check.IsAccepted, check.Refusal.ToString());
        Assert.True(stopwatch.Elapsed < TimeSpan.FromMinutes(1), $"Took {stopwatch.Elapsed}.");
    }

    [Theory]
    [InlineData("<< /S /JavaScript /JS (app.alert\\(1\\)) >>")]
    [InlineData("<< /Type /Action /S /Launch /F (cmd.exe) >>")]
    [InlineData("<< /Type /EmbeddedFile /Length 0 >>")]
    [InlineData("<< /Names << /EmbeddedFiles 9 0 R >> >>")]
    [InlineData("<< /Type /Annot /Subtype /RichMedia >>")]
    [InlineData("<< /S /Rendition /JS (app.alert\\(1\\)) >>")]
    [InlineData("<< /JS (app.alert\\(1\\)) >>")]
    [InlineData("<< /AcroForm << /XFA 9 0 R >> >>")]
    [InlineData("<< /3DD << /OnInstantiate 9 0 R >> >>")]
    [InlineData("<< /Type /Annot /Subtype /FileAttachment /FS << /Type /Filespec /F (a.exe) /EF << /F 6 0 R >> >> >>")]
    [InlineData("<< /S /GoToR /F (\\\\server\\share\\a.pdf) /D [0 /Fit] >>")]
    [InlineData("<< /S /GoToE /T << /R /C /N (a) >> >>")]
    [InlineData("<< /S /SubmitForm /F (https://example.invalid/) >>")]
    [InlineData("<< /S /ImportData /F (a.fdf) >>")]
    [InlineData("<< /S /Movie /T (a) >>")]
    [InlineData("<< /S /Sound /Sound 9 0 R >>")]
    // Names with their characters escaped are the same names (ISO 32000-1, 7.3.5).
    [InlineData("<< /S /J#61vaScript /JS (x) >>")]
    [InlineData("<< /S /#4A#61#76#61#53#63#72#69#70#74 >>")]
    [InlineData("<< /S /L#61unch >>")]
    [InlineData("<< /#4AS (x) >>")]
    [InlineData("<< /X#46A 9 0 R >>")]
    // A malformed escape: a lax reader drops the stray '#'.
    [InlineData("<< /S /Java#Script >>")]
    [InlineData("<</S/JavaScript/JS(x)>>")]
    public async Task APdfNamingActiveContent_IsRefused(string dictionary)
    {
        var pdf = new PdfSamples()
            .Object(1, "<< /Type /Catalog /Pages 2 0 R /OpenAction 7 0 R >>")
            .Object(2, "<< /Type /Pages /Kids [] /Count 0 >>")
            .Object(7, dictionary)
            .Build();

        var check = await CheckAsync(pdf);

        Assert.Equal(RecordFileRefusal.PdfActiveContent, check.Refusal);
        Assert.Equal(RecordFileKinds.Pdf, check.Kind);
        Assert.Null(check.ContentType);
    }

    [Theory]
    [InlineData("(Notes: /JavaScript was off)")]
    [InlineData("BT (/Launch) Tj ET")]
    public async Task ALongActiveName_IsFoundAnywhere_InAStringOrStreamDataToo(string streamData)
    {
        var pdf = new PdfSamples().Object(1, "<< /Type /Catalog >>").Stream(4, "", streamData).Build();

        Assert.Equal(RecordFileRefusal.PdfActiveContent, (await CheckAsync(pdf)).Refusal);
    }

    [Theory]
    [InlineData("BT (/JS) Tj ET")]
    [InlineData("q /XFA gs Q /JS 1 Tf")]
    public async Task AShortName_InStreamData_IsNotRead(string streamData)
    {
        // Image data spells /JS by chance: only the syntax's names are read for the short ones.
        var pdf = new PdfSamples().Object(1, "<< /Type /Catalog >>").Stream(4, "", streamData).Build();

        Assert.True((await CheckAsync(pdf)).IsAccepted);
    }

    [Fact]
    public async Task AnObjectHiddenInsideStreamData_IsRead()
    {
        // A reader goes to an object by its offset, even inside what looks like another stream's data.
        var hidden = new PdfSamples().Object(1, "<< /Type /Catalog /AcroForm 9 0 R >>")
            .Stream(4, "", "BT (Form) Tj ET\n9 0 obj\n<< /XFA 10 0 R >>\nendobj\n")
            .Build();
        var notAnObject = new PdfSamples().Object(1, "<< /Type /Catalog >>")
            .Stream(4, "", "BT (Form) Tj ET\n<< /XFA 10 0 R >>\n")
            .Build();

        Assert.Equal(RecordFileRefusal.PdfActiveContent, (await CheckAsync(hidden)).Refusal);
        Assert.True((await CheckAsync(notAnObject)).IsAccepted);
    }

    [Theory]
    [InlineData("6 0 obj\n(an unclosed string \n")]
    [InlineData("6 0 obj\n<00AA \n")]
    [InlineData("% a comment that runs on ")]
    public async Task AnObjectHiddenInsideAStringOrAComment_IsRead(string opening)
    {
        var pdf = new PdfSamples().Object(1, "<< /Type /Catalog >>")
            .Text(opening)
            .Text("9 0 obj << /XFA 10 0 R >> endobj\n")
            .Build();

        Assert.Equal(RecordFileRefusal.PdfActiveContent, (await CheckAsync(pdf)).Refusal);
    }

    [Fact]
    public async Task AnObjectStreamHiddenInsideAString_IsInflated()
    {
        var (content, first) = PdfSamples.ObjectStreamContent(["<< /JS (app.alert\\(1\\)) >>"]);
        var data = PdfSamples.Zlib(content);
        var pdf = new PdfSamples().Object(1, "<< /Type /Catalog >>")
            .Text("6 0 obj\n(unclosed ")
            .Stream(9, $"/Type /ObjStm /N 1 /First {first} /Filter /FlateDecode", data)
            .Build();

        Assert.Equal(RecordFileRefusal.PdfActiveContent, (await CheckAsync(pdf)).Refusal);
    }

    [Fact]
    public async Task AnOpenActionScript_InACompressedObjectStream_IsRefused()
    {
        var pdf = new PdfSamples()
            .ObjectStream(9,
            [
                "<< /Type /Catalog /Pages 21 0 R /OpenAction 22 0 R >>",
                "<< /Type /Pages /Kids [] /Count 0 >>",
                "<< /S /JavaScript /JS (app.alert\\(1\\)) >>",
            ])
            .BuildWithoutTrailer();

        Assert.Equal(RecordFileRefusal.PdfActiveContent, (await CheckAsync(pdf)).Refusal);
    }

    [Theory]
    // A reader needs /First (and /N) to read an object stream, whatever its /Type says.
    [InlineData("")]
    [InlineData("/Type /Obj#53tm")]
    [InlineData("/Type /XObject")]
    public async Task AnObjectStream_IsKnownByItsDictionary_NotOnlyItsType(string type)
    {
        var pdf = new PdfSamples().ObjectStream(9, ["<< /JS (x) >>"], type: type).BuildWithoutTrailer();

        Assert.Equal(RecordFileRefusal.PdfActiveContent, (await CheckAsync(pdf)).Refusal);
    }

    [Theory]
    [InlineData("/Filter [/FlateDecode]")]
    [InlineData("/Filter /Fl")]
    [InlineData("/Filter /Fl#61teDecode")]
    [InlineData("/F /FlateDecode")]
    public async Task AnObjectStream_UnderEachSpellingOfFlate_IsInflated(string filter)
    {
        var refused = new PdfSamples().ObjectStream(9, ["<< /XFA 10 0 R >>"], filter: filter).BuildWithoutTrailer();
        var accepted = new PdfSamples().ObjectStream(9, ["<< /Type /Pages /Kids [] /Count 0 >>"], filter: filter).BuildWithoutTrailer();

        Assert.Equal(RecordFileRefusal.PdfActiveContent, (await CheckAsync(refused)).Refusal);
        Assert.True((await CheckAsync(accepted)).IsAccepted);
    }

    [Theory]
    // Where an uncompressed one ends is only its /Length: a string holding "endstream" or "obj" could hide what follows
    // from a check that reads for either (security review of PR 2), so none is read.
    [InlineData("<< /Type /Pages /Kids [] /Count 0 >>")]
    [InlineData("<< /Type /Foo /Pad (endstream%) /XFA 7 0 R >>")]
    [InlineData("<< /Type /Foo /Pad ( obj %) /XFA 7 0 R >>")]
    public async Task AnUncompressedObjectStream_IsUnreadable(string content)
    {
        var pdf = new PdfSamples().ObjectStream(9, [content], filter: null).BuildWithoutTrailer();

        Assert.Equal(RecordFileRefusal.PdfUnreadable, (await CheckAsync(pdf)).Refusal);
    }

    [Theory]
    // A reader reads a dictionary's strings, comments and keywords as part of it. Were the lexer to start a new object
    // at an "obj" there, it would forget that the dictionary named an object stream, which would go unread (security
    // review of PR 2): so the file cannot be checked.
    [InlineData("/Pad ( obj )")]
    [InlineData("/Pad (3 0 obj)")]
    [InlineData("/Pad < obj >")]
    [InlineData("% 3 0 obj\n")]
    [InlineData("/Pad endobj")]
    [InlineData("/Pad obj")]
    [InlineData("/Pad endstream")]
    [InlineData("/Pad << /Inner (x obj) >>")]
    public async Task AnObjectKeyword_InsideAnObjectStreamsDictionary_IsUnreadable(string pad)
    {
        var (content, first) = PdfSamples.ObjectStreamContent(["<< /S /JavaScript /JS (app.alert\\(1\\)) >>"]);
        var pdf = new PdfSamples()
            .Stream(9, $"/Type /ObjStm /N 1 /First {first} {pad} /Filter /FlateDecode", PdfSamples.Zlib(content))
            .BuildWithoutTrailer();

        var check = await CheckAsync(pdf);

        Assert.False(check.IsAccepted);
        Assert.Equal(RecordFileRefusal.PdfUnreadable, check.Refusal);
    }

    [Theory]
    // A reader goes to object 5 by its offset, in the middle of another stream's "stream" line, and reads an object
    // stream whose data starts after that line (review round 1).
    [InlineData("5 0 obj")]
    [InlineData("5 0obj")]
    [InlineData("5 0.obj")]
    public async Task AnObjectStream_StartingOnAnotherStreamsLine_IsRead(string objectStart)
    {
        var (content, first) = PdfSamples.ObjectStreamContent(["<< /S /JavaScript /JS (app.alert\\(1\\)) >>"], firstObject: 9);
        var data = PdfSamples.Zlib(content);
        var pdf = new PdfSamples()
            .Text("3 0 obj\n<< /Length 0 >>\n")
            .Text($"stream {objectStart} << /Type /ObjStm /N 1 /First {first} /Filter /FlateDecode /Length {data.Length} >> stream\n")
            .Bytes(data)
            .Text("\nendstream\nendobj\n")
            .BuildWithoutTrailer();

        Assert.Equal(RecordFileRefusal.PdfActiveContent, (await CheckAsync(pdf)).Refusal);
    }

    [Theory]
    // pdf.js reads "5 0obj" as "5 0 obj", and takes "obj12" as an object's keyword too.
    [InlineData("BT (Form) Tj ET\n9 0obj\n<< /XFA 10 0 R >>\nendobj\n")]
    [InlineData("BT (Form) Tj ET\n9 0.obj << /XFA 10 0 R >>\nendobj\n")]
    [InlineData("BT (Form) Tj ET\n9 0 obj7 << /XFA 10 0 R >>\nendobj\n")]
    public async Task AnObjectHiddenInsideStreamData_IsRead_InEachSpellingOfObj(string streamData)
    {
        var pdf = new PdfSamples().Object(1, "<< /Type /Catalog /AcroForm 9 0 R >>").Stream(4, "", streamData).Build();

        Assert.Equal(RecordFileRefusal.PdfActiveContent, (await CheckAsync(pdf)).Refusal);
    }

    [Fact]
    public async Task ManySmallObjectStreams_AreRead_WithinTheBudget()
    {
        // An incrementally saved file can hold hundreds of small object streams (review round 1).
        var pdf = new PdfSamples();
        for (var i = 0; i < 1000; i++)
            pdf.ObjectStream(100 + i, ["<< /Type /Pages /Kids [] /Count 0 >>", $"<< /Title ({i}) >>"], firstObject: 2000 + (i * 2));

        Assert.True((await CheckAsync(pdf.BuildWithoutTrailer())).IsAccepted);
    }

    [Fact]
    public async Task AnObjectStream_WithoutAZlibHeader_IsUnreadable()
    {
        // Bare deflate: a lenient reader might decode it differently from this check (review round 1).
        var (content, first) = PdfSamples.ObjectStreamContent(["<< /Type /Pages /Kids [] /Count 0 >>"]);
        var pdf = new PdfSamples()
            .Stream(9, $"/Type /ObjStm /N 1 /First {first} /Filter /FlateDecode", PdfSamples.Deflate(content))
            .BuildWithoutTrailer();

        Assert.Equal(RecordFileRefusal.PdfUnreadable, (await CheckAsync(pdf)).Refusal);
    }

    [Fact]
    public async Task AnObjectKeyword_BetweenAnObjectStreamsDictionaryAndItsData_IsUnreadable()
    {
        var (content, first) = PdfSamples.ObjectStreamContent(["<< /XFA 10 0 R >>"]);
        byte[] data = PdfSamples.Zlib(content);
        var pdf = new PdfSamples()
            .Text($"9 0 obj\n<< /Type /ObjStm /N 1 /First {first} /Filter /FlateDecode /Length {data.Length} >> % 3 0 obj\nstream\n")
            .Bytes(data)
            .Text("\nendstream\nendobj\n")
            .BuildWithoutTrailer();

        Assert.Equal(RecordFileRefusal.PdfUnreadable, (await CheckAsync(pdf)).Refusal);
    }

    [Theory]
    // "obj" inside a word, or in a string outside any dictionary, ends nothing a dictionary said.
    [InlineData("<< /Type /Catalog /Pages 2 0 R >>", "<< /Title (Objects and objections) /Author (Robj) >>")]
    [InlineData("<< /Type /Catalog >>", "[(a list obj) 3]")]
    public async Task ObjInAWord_OrOutsideADictionary_IsAccepted(string catalog, string info)
    {
        var pdf = new PdfSamples().Object(1, catalog).Object(2, info).Build();

        Assert.True((await CheckAsync(pdf)).IsAccepted);
    }

    [Theory]
    [InlineData("/Filter /ASCIIHexDecode")]
    [InlineData("/Filter /LZWDecode")]
    [InlineData("/Filter [/ASCII85Decode /FlateDecode]")]
    [InlineData("/Filter [/FlateDecode /FlateDecode]")]
    [InlineData("/Filter /FlateDecode /DecodeParms << /Predictor 12 /Columns 5 >>")]
    [InlineData("/Filter /FlateDecode /DP << /Predictor 12 /Columns 5 >>")]
    [InlineData("/Filter 30 0 R")]
    [InlineData("/Filter /FlateDecode /Filter /LZWDecode")]
    public async Task AnObjectStream_WithAFilterThisCheckCannotRead_IsUnreadable(string filter)
    {
        // The content is harmless: the refusal is for not being able to read it.
        var pdf = new PdfSamples().ObjectStream(9, ["<< /Type /Pages /Kids [] /Count 0 >>"], filter: filter).BuildWithoutTrailer();

        var check = await CheckAsync(pdf);

        Assert.Equal(RecordFileRefusal.PdfUnreadable, check.Refusal);
        Assert.Equal(RecordFileKinds.Pdf, check.Kind);
    }

    [Fact]
    public async Task AnObjectStream_ThatIsNotDeflate_IsUnreadable()
    {
        var pdf = new PdfSamples()
            .Stream(9, "/Type /ObjStm /N 1 /First 5 /Filter /FlateDecode", Encoding.Latin1.GetBytes("this is not deflate data at all"))
            .BuildWithoutTrailer();

        Assert.Equal(RecordFileRefusal.PdfUnreadable, (await CheckAsync(pdf)).Refusal);
    }

    [Fact]
    public async Task AnEndstreamInsideCompressedData_DoesNotCutTheObjectStreamShort()
    {
        // A stored deflate block holding "endstream", then the script compressed: a reader whose /Length covers it all
        // inflates the script; the check reads on for as long as the compressed data runs.
        var (content, first) = PdfSamples.ObjectStreamContent(["<< /S /JavaScript /JS (app.alert\\(1\\)) >>"]);
        byte[] data =
        [
            0x78, 0x01,
            .. PdfSamples.StoredBlock(Encoding.Latin1.GetBytes("\r\nendstream\nendobj\n")),
            .. PdfSamples.Deflate(content),
        ];
        var pdf = new PdfSamples()
            .Text($"9 0 obj\n<< /Type /ObjStm /N 1 /First {first} /Filter /FlateDecode /Length 30 0 R >>\nstream\r\n")
            .Bytes(data)
            .Text("\r\nendstream\nendobj\n")
            .BuildWithoutTrailer();

        Assert.Equal(RecordFileRefusal.PdfActiveContent, (await CheckAsync(pdf)).Refusal);
    }

    [Fact]
    public async Task AnObjectStream_InflatingPast10Megabytes_IsUnreadable()
    {
        // A file large enough that 100 times it is past 10 MB, so the limit met is the one on each stream.
        var pdf = new PdfSamples()
            .ObjectStream(9, ["<< /Type /Pages /Kids [] /Count 0 >>" + new string(' ', 11 * 1024 * 1024)])
            .Stream(11, "/Type /XObject /Subtype /Image /Width 512 /Height 400 /BitsPerComponent 8 /ColorSpace /DeviceGray /Filter /DCTDecode",
                PdfSamples.ImageData(200 * 1024))
            .BuildWithoutTrailer();

        Assert.True(pdf.Length * 100L > 10 * 1024 * 1024);

        Assert.Equal(RecordFileRefusal.PdfUnreadable, (await CheckAsync(pdf)).Refusal);
    }

    [Fact]
    public async Task ObjectStreams_InflatingPast100TimesTheFile_AreUnreadable()
    {
        // 2 MB of spaces compress to a few kilobytes: far more than 100 times the file.
        var pdf = new PdfSamples()
            .ObjectStream(9, ["<< /Type /Pages /Kids [] /Count 0 >>" + new string(' ', 2 * 1024 * 1024)])
            .BuildWithoutTrailer();

        Assert.True(pdf.Length * 100L < 2 * 1024 * 1024);
        Assert.Equal(RecordFileRefusal.PdfUnreadable, (await CheckAsync(pdf)).Refusal);
    }

    [Fact]
    public async Task ObjectStreams_WhoseDataNeverEnds_AreUnreadable_NotReadOverAndOver()
    {
        // Each object stream's data is a stored deflate block holding the next object stream, and none is ever the last
        // block: inflated from its start, each would read the rest of the file.
        static string Dictionary(int number) =>
            $"\n{number} 0 obj\n<< /Type /ObjStm /N 1 /First 4 /Filter /FlateDecode >>\nstream\n";
        const int count = 400;
        var pdf = new PdfSamples().Text(Dictionary(100));
        for (var i = 0; i < count; i++)
            pdf.Bytes(PdfSamples.StoredBlock(i + 1 < count ? Encoding.Latin1.GetBytes(Dictionary(101 + i)) : new byte[16]));

        var stopwatch = Stopwatch.StartNew();
        var check = await CheckAsync(pdf.BuildWithoutTrailer());

        Assert.Equal(RecordFileRefusal.PdfUnreadable, check.Refusal);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(30), $"Took {stopwatch.Elapsed}.");
    }

    [Fact]
    public async Task AnEncryptedPdf_IsRefused_AsEncrypted()
    {
        var pdf = new PdfSamples("1.6")
            .Object(1, "<< /Type /Catalog /Pages 2 0 R >>")
            .Object(2, "<< /Type /Pages /Kids [] /Count 0 >>")
            .Object(4, "<< /Filter /Standard /V 2 /R 3 /Length 128 /P -1044 /O <0011223344> /U <5566778899> >>")
            .Build("<< /Size 5 /Root 1 0 R /Encrypt 4 0 R /ID [<00aa> <00aa>] >>");

        var check = await CheckAsync(pdf);

        Assert.Equal(RecordFileRefusal.PdfEncrypted, check.Refusal);
        Assert.Equal(
            "This PDF is password-protected or encrypted, so it can't be checked. Remove the protection and upload it again.",
            RecordFileTypes.RefusalMessage(check.Refusal, RecordFileKinds.All));
    }

    [Theory]
    [InlineData("/Encrypt 4 0 R")]
    [InlineData("/Encr#79pt 4 0 R")]
    public async Task AnEncryptedPdf_WhoseTrailerIsACrossReferenceStream_IsRefused(string encrypt)
    {
        var pdf = new PdfSamples("1.7")
            .Object(4, "<< /Filter /Standard /V 4 /R 4 /Length 128 /P -1044 >>")
            .Stream(12, $"/Type /XRef /Size 13 /W [1 4 2] /Root 1 0 R {encrypt} /Filter /FlateDecode", PdfSamples.Zlib(new byte[21]))
            .BuildWithoutTrailer();

        Assert.Equal(RecordFileRefusal.PdfEncrypted, (await CheckAsync(pdf)).Refusal);
    }

    [Fact]
    public async Task AnEncryptedPdf_WithActiveContent_IsRefusedAsEncrypted()
    {
        // Encryption is said first: it is the one a person can remove.
        var pdf = new PdfSamples()
            .Object(7, "<< /S /JavaScript /JS (x) >>")
            .Object(4, "<< /Filter /Standard /V 2 /R 3 >>")
            .Build("<< /Size 8 /Root 1 0 R /Encrypt 4 0 R >>");

        Assert.Equal(RecordFileRefusal.PdfEncrypted, (await CheckAsync(pdf)).Refusal);
    }

    [Fact]
    public void EveryRefusal_HasAMessage()
    {
        foreach (var refusal in Enum.GetValues<RecordFileRefusal>().Where(r => r != RecordFileRefusal.None))
            Assert.False(string.IsNullOrWhiteSpace(RecordFileTypes.RefusalMessage(refusal, RecordFileKinds.All)));
    }

    [Theory]
    [InlineData("Image,Pdf", "photos (JPEG, PNG, WebP, GIF, TIFF or HEIC) and PDFs")]
    [InlineData("Audio", "sound recordings (MP3, WAV or M4A)")]
    // Said in the catalog's order, whatever order they are given in.
    [InlineData("Text,OfficeDocument,Pdf", "PDFs, Word and Excel documents (.docx or .xlsx) and plain text files")]
    public void AFileOfNoKind_IsToldTheKindsTheAgencyTakes(string kinds, string expected) =>
        Assert.Equal($"This kind of file can't be attached. This agency takes {expected}.",
            RecordFileTypes.RefusalMessage(RecordFileRefusal.NotARecordFile, kinds.Split(',')));

    [Fact]
    public async Task AFileOfAKindTheAgencyDoesNotTake_IsNamed_AndNotReadInFull()
    {
        // Each would be refused for what it holds, were it read: that it is not is how the test sees it was not.
        var script = new PdfSamples().Object(1, "<< /S /JavaScript /JS (x) >>").Build();
        var macro = OfficeSamples.Word().Data("word/vbaProject.bin", [1, 2, 3], "application/vnd.ms-office.vbaProject").Build();

        Assert.Equal((RecordFileRefusal.KindNotTaken, RecordFileKinds.Pdf), Answer(await CheckAsync(script, RecordFileKinds.Image)));
        Assert.Equal((RecordFileRefusal.KindNotTaken, RecordFileKinds.OfficeDocument),
            Answer(await CheckAsync(macro, RecordFileKinds.Image, RecordFileKinds.Pdf)));
        Assert.Equal((RecordFileRefusal.KindNotTaken, RecordFileKinds.Image),
            Answer(await CheckAsync([0xFF, 0xD8, 0xFF, 0xE0, .. new byte[64]], RecordFileKinds.Pdf)));
        Assert.Equal((RecordFileRefusal.KindNotTaken, RecordFileKinds.Text),
            Answer(await CheckAsync("A statement."u8.ToArray(), RecordFileKinds.Image, RecordFileKinds.Audio)));
        Assert.Equal((RecordFileRefusal.KindNotTaken, RecordFileKinds.Audio),
            Answer(await CheckAsync(AudioFileCheckTests.Wav(), RecordFileKinds.Image, RecordFileKinds.Text)));

        static (RecordFileRefusal, string?) Answer(RecordFileCheck check) => (check.Refusal, check.Kind);
    }

    [Fact]
    public async Task APdfHeaderInAnotherKind_IsRefused_BeforeItIsSaidThatTheAgencyDoesNotTakeTheKind()
    {
        // A sound file and a text file that a PDF reader would open as a PDF.
        var text = await CheckAsync("Statement of the witness.\n%PDF-1.7\n"u8.ToArray());
        var recording = AudioFileCheckTests.Mp3();
        "%PDF-1.7\n"u8.CopyTo(recording.AsSpan(100));
        var sound = await CheckAsync(recording);

        Assert.Equal(RecordFileRefusal.NotARecordFile, text.Refusal);
        Assert.Equal(RecordFileRefusal.NotARecordFile, sound.Refusal);
    }

    [Fact]
    public async Task TheCheck_ReadsFromTheStart_WhereverTheStreamIs()
    {
        using var stream = new MemoryStream(PdfSamples.PlainPdf14());
        stream.Position = stream.Length;

        Assert.True((await RecordFileTypes.CheckAsync(stream, RecordFileKinds.All, CancellationToken.None)).IsAccepted);
    }

    [Fact]
    public async Task AStreamThatCannotSeek_IsNotTaken()
    {
        await Assert.ThrowsAsync<ArgumentException>(() =>
            RecordFileTypes.CheckAsync(new ForwardOnlyStream(PdfSamples.PlainPdf14()), RecordFileKinds.All, CancellationToken.None));
    }

    [Fact]
    public void EveryContentType_BelongsToAKindWithADownloadExtension()
    {
        foreach (var contentType in RecordFileKinds.ContentTypes)
        {
            Assert.Contains(RecordFileKinds.KindOf(contentType), RecordFileKinds.All);
            Assert.Matches("^[a-z0-9]{3,4}$", RecordFileKinds.DownloadExtension(contentType)!);
        }

        Assert.Null(RecordFileKinds.KindOf("image/svg+xml"));
        Assert.Null(RecordFileKinds.DownloadExtension("text/html"));
        Assert.All(RecordFileKinds.All, k => Assert.True(RecordFileKinds.IsSupported(k)));
        Assert.False(RecordFileKinds.IsSupported("Video"));
    }

    private static Task<RecordFileCheck> CheckAsync(byte[] content) => CheckAsync(content, [.. RecordFileKinds.All]);

    private static Task<RecordFileCheck> CheckAsync(byte[] content, params string[] kinds) =>
        RecordFileTypes.CheckAsync(new MemoryStream(content, writable: false), kinds, CancellationToken.None);

    private sealed class ForwardOnlyStream(byte[] content) : MemoryStream(content)
    {
        public override bool CanSeek => false;
    }
}
