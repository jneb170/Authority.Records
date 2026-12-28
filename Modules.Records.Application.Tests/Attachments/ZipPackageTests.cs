using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using Modules.Records.Application.Attachments;

namespace Modules.Records.Application.Tests.Attachments;

/// <summary>
/// The ZIP an office document is (roadmap 1.8, D9, PR 2b): taken only when its directory and its entries say one thing, and
/// within the limits on how many entries it has and how much they inflate to, whatever sizes it declares.
/// </summary>
public sealed class ZipPackageTests
{
    private static readonly byte[] Text = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("The caller met us at the door. ", 40)));

    [Fact]
    public void An_ordinary_archive_is_read_as_dotnet_reads_it()
    {
        var bytes = new ZipSamples().Entry(Part("a.xml")).Entry(Part("word/b.xml") with { Method = 0 }).Entry(Part("c.xml") with { Flags = 0x0008 }).Build();

        using var other = new ZipArchive(new MemoryStream(bytes));
        var content = new MemoryStream(bytes);
        var package = ZipPackage.Read(content, CancellationToken.None);

        Assert.Equal(["a.xml", "word/b.xml", "c.xml"], package.Entries.Select(e => e.Name));
        Assert.Equal(other.Entries.Select(e => e.FullName), package.Entries.Select(e => e.Name));
        Assert.All(package.Entries, e => Assert.Equal(Text, ReadAll(package, e)));
    }

    [Fact]
    public void An_archive_dotnet_writes_is_read()
    {
        using var written = new MemoryStream();
        using (var archive = new ZipArchive(written, ZipArchiveMode.Create, leaveOpen: true))
        {
            archive.CreateEntry("folder/");
            using var entry = archive.CreateEntry("folder/a.xml").Open();
            entry.Write(Text);
        }

        var package = ZipPackage.Read(written, CancellationToken.None);

        var only = Assert.Single(package.Entries);
        Assert.Equal("folder/a.xml", only.Name);
        Assert.Equal(Text, ReadAll(package, only));
    }

    [Theory]
    [InlineData("word\\document.xml")]
    [InlineData("/word/document.xml")]
    [InlineData("word//document.xml")]
    [InlineData("word/../document.xml")]
    [InlineData("word/./document.xml")]
    [InlineData("word/.../document.xml")]
    [InlineData("word/docum%65nt.xml")]
    [InlineData("word%2Fdocument.xml")]
    [InlineData("word/document%.xml")]
    [InlineData("word/document%00.xml")]
    [InlineData("word/document.xml/[0].piece")]
    [InlineData("word/d\u00F6cument.xml")]
    [InlineData("word/document.xml\n")]
    [InlineData("word/document.xml\0.png")]
    public void A_name_that_is_not_a_plain_part_name_is_refused(string name) => Refused(new ZipSamples().Entry(Part(name)));

    [Fact]
    public void Two_entries_whose_names_differ_only_in_case_are_refused() =>
        Refused(new ZipSamples().Entry(Part("word/document.xml")).Entry(Part("word/Document.xml")));

    [Fact]
    public void An_entry_with_a_second_name_is_refused()
    {
        // Info-ZIP's Unicode path field: its version, a checksum, and the other name.
        byte[] second = [0x75, 0x70, 10, 0, 1, 0, 0, 0, 0, .. "b.xml"u8];
        // What ordinary programs put there (a time) is taken.
        byte[] time = [0x55, 0x54, 5, 0, 1, 0, 0, 0, 0];

        Refused(new ZipSamples().Entry(Part("a.xml") with { Extra = second }));
        Refused(new ZipSamples().Entry(Part("a.xml") with { Extra = [.. time, .. second] }));
        Assert.Single(ZipPackage.Read(new MemoryStream(new ZipSamples().Entry(Part("a.xml") with { Extra = time }).Build()), CancellationToken.None).Entries);
    }

    [Fact]
    public void An_entry_whose_own_header_differs_from_the_directory_is_refused()
    {
        Refused(new ZipSamples().Entry(Part("a.xml") with { OwnName = "b.xml" }));
        Refused(new ZipSamples().Entry(Part("a.xml") with { OwnName = "vbaProject.bin" }));
        Refused(new ZipSamples().Entry(Part("a.xml") with { OwnSize = 5 }));
        Refused(new ZipSamples().Entry(Part("a.xml") with { OwnFlags = 0x0800 }));
        Refused(new ZipSamples().Entry(Part("a.xml") with { Flags = 0x0008, OwnSize = 5 }));
        Refused(new ZipSamples().Entry(Part("a.xml") with { Flags = 0x0008, DescriptorSize = 5 }));
    }

    [Fact]
    public void Bytes_that_belong_to_no_entry_are_refused()
    {
        byte[] hidden = new ZipSamples().Entry(Part("vbaProject.bin")).Build();

        Refused(new ZipSamples().Entry(Part("a.xml") with { Before = [1] }));
        Refused(new ZipSamples().Entry(Part("a.xml")).Entry(Part("b.xml") with { Before = hidden }));
        Refused(new ZipSamples { BeforeDirectory = hidden }.Entry(Part("a.xml")));
        Refused(new ZipSamples { Comment = hidden }.Entry(Part("a.xml")));
        Refused(new ZipSamples { Comment = "Signed"u8.ToArray() }.Entry(Part("a.xml")));
        Refused([.. new ZipSamples().Entry(Part("a.xml")).Build(), 0]);
        // Two whole archives, one after the other: a reader that starts at the end sees the second alone.
        Refused([.. hidden, .. new ZipSamples().Entry(Part("a.xml")).Build()]);
    }

    [Fact]
    public void A_directory_that_does_not_add_up_is_refused()
    {
        Refused(new ZipSamples { End = e => e with { Count = 1 } }.Entry(Part("a.xml")).Entry(Part("b.xml")));
        Refused(new ZipSamples { End = e => e with { Count = 3 } }.Entry(Part("a.xml")).Entry(Part("b.xml")));
        Refused(new ZipSamples { End = e => e with { Start = e.Start + 1 } }.Entry(Part("a.xml")));
        Refused(new ZipSamples { End = e => e with { Size = e.Size - 1, Start = e.Start + 1 } }.Entry(Part("a.xml")));
        // What a ZIP64 file says there.
        Refused(new ZipSamples { End = _ => (0xFFFF, uint.MaxValue, uint.MaxValue) }.Entry(Part("a.xml")));
        Refused(new ZipSamples());
    }

    [Theory]
    [InlineData(0x0001)] // encrypted
    [InlineData(0x0040)] // strongly encrypted
    [InlineData(0x0020)] // patched data
    [InlineData(0x2000)] // names hidden in the header
    public void An_encrypted_or_unusual_entry_is_refused(int flags) => Refused(new ZipSamples().Entry(Part("a.xml") with { Flags = flags }));

    [Theory]
    [InlineData(9)] // Deflate64
    [InlineData(12)] // BZip2
    [InlineData(14)] // LZMA
    [InlineData(99)] // AES
    public void An_entry_compressed_another_way_is_refused(int method) =>
        Refused(new ZipSamples().Entry(Part("a.xml") with { Method = method, Stored = PdfSamples.Deflate(Text) }));

    [Fact]
    public void An_entry_that_holds_more_or_less_than_it_says_fails_when_it_is_read()
    {
        foreach (var size in new[] { (uint)Text.Length - 1, (uint)Text.Length + 1 })
            FailsWhenRead(Part("a.xml") with { Size = size });
    }

    [Fact]
    public void Data_after_the_end_of_an_entrys_compressed_data_fails_when_it_is_read()
    {
        // A reader that does not trust the directory's figure would stop there and take what follows for the next entry.
        FailsWhenRead(Part("a.xml") with { Stored = [.. PdfSamples.Deflate(Text), 0] });
        FailsWhenRead(Part("a.xml") with { Stored = [.. PdfSamples.Deflate(Text), .. new byte[4_096]] });
        FailsWhenRead(Part("a.xml") with { Stored = "this is not deflate data"u8.ToArray() });
        FailsWhenRead(Part("a.xml") with { Stored = PdfSamples.Deflate(Text)[..^3] });
    }

    [Fact]
    public void A_bomb_is_inflated_no_further_than_the_size_it_declares()
    {
        // 40 MB of zeros in about 40 KB that says it holds 1,000 bytes.
        var bomb = PdfSamples.Deflate(new byte[40 * 1024 * 1024]);
        var package = ZipPackage.Read(new MemoryStream(
            new ZipSamples().Entry(new ZipSampleEntry("a.xml", new byte[1_000]) { Stored = bomb }).Build()), CancellationToken.None);
        using var stream = package.Open(package.Entries[0]);
        var buffer = new byte[64 * 1024];

        // Asked for 64 KB, it takes one byte past the 1,000 to learn that there are more.
        Assert.Throws<InvalidDataException>(() => stream.Read(buffer));
        Assert.All(buffer.AsSpan(1_001).ToArray(), b => Assert.Equal(0, b));
    }

    [Fact]
    public void More_than_a_hundred_times_the_file_is_refused_before_anything_is_inflated()
    {
        // Nothing is inflated: the data is not Deflate at all.
        var lying = new ZipSamples().Entry(new ZipSampleEntry("a.xml", Text) { Stored = [1, 2, 3], Size = 100_000 });
        var zeros = new ZipSamples().Entry(new ZipSampleEntry("a.xml", new byte[4 * 1024 * 1024]));

        Refused(lying);
        Refused(zeros);
    }

    [Fact]
    public void The_entries_of_a_large_file_together_inflate_to_at_most_500_megabytes()
    {
        // 6 MB of data that does not compress lets the file inflate a hundredfold; the figure for all entries is met first.
        var filler = new ZipSampleEntry("a.png", new byte[6 * 1024 * 1024]) { Method = 0 };
        static ZipSampleEntry Declares(string name, uint megabytes) => new(name, [1]) { Stored = [1, 2, 3], Size = megabytes * 1024 * 1024 };

        Refused(new ZipSamples().Entry(filler).Entry(Declares("b.xml", 250)).Entry(Declares("c.xml", 250)));
        Assert.Equal(3, ZipPackage.Read(new MemoryStream(
            new ZipSamples().Entry(filler).Entry(Declares("b.xml", 250)).Entry(Declares("c.xml", 240)).Build()), CancellationToken.None).Entries.Count);
    }

    [Fact]
    public void Ten_thousand_entries_are_the_most()
    {
        static ZipSamples Of(int count)
        {
            var zip = new ZipSamples();
            for (var i = 0; i < count; i++)
                zip.Entry(new ZipSampleEntry($"a{i}.xml", [1]) { Method = 0 });
            return zip;
        }

        Assert.Equal(ZipPackage.MaxEntries, ZipPackage.Read(new MemoryStream(Of(ZipPackage.MaxEntries).Build()), CancellationToken.None).Entries.Count);
        Refused(Of(ZipPackage.MaxEntries + 1));
    }

    [Theory]
    [InlineData(0x0010_0000)]
    // Further than a file in memory, as a drawing's package is, can be asked for.
    [InlineData(0xFFFF_FF00)]
    public void An_entry_the_directory_puts_past_the_end_is_refused(uint start)
    {
        var zip = new ZipSamples().Entry(Part("a.xml")).Entry(Part("b.xml")).Entry(Part("c.xml")).Build();
        // The first entry's own header claims a long extra field, and the directory's last two records (each ends with its start and
        // its name) put their entries far away, so there seems to be room for it.
        zip[28] = zip[29] = 0xFF;
        const int directoryEnd = 22, record = 46 + 5, startAndName = 4 + 5;
        BinaryPrimitives.WriteUInt32LittleEndian(zip.AsSpan(zip.Length - directoryEnd - startAndName), start + 100);
        BinaryPrimitives.WriteUInt32LittleEndian(zip.AsSpan(zip.Length - directoryEnd - record - startAndName), start);

        Refused(zip);
    }

    private static ZipSampleEntry Part(string name) => new(name, Text);

    private static void Refused(ZipSamples zip) => Refused(zip.Build());

    private static void Refused(byte[] zip) =>
        Assert.Throws<InvalidDataException>(() => ZipPackage.Read(new MemoryStream(zip), CancellationToken.None));

    /// <summary>The archive's directory is in order, so what is wrong shows only once the entry's data is read.</summary>
    private static void FailsWhenRead(ZipSampleEntry entry)
    {
        var package = ZipPackage.Read(new MemoryStream(new ZipSamples().Entry(entry).Build()), CancellationToken.None);

        Assert.Throws<InvalidDataException>(() => ReadAll(package, package.Entries[0]));
    }

    private static byte[] ReadAll(ZipPackage package, ZipPackage.Entry entry)
    {
        using var stream = package.Open(entry);
        using var all = new MemoryStream();
        stream.CopyTo(all);
        return all.ToArray();
    }
}
