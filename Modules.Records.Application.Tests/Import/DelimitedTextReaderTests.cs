using System.Security.Cryptography;
using System.Text;
using Modules.Records.Application.Import.Intake;

namespace Modules.Records.Application.Tests.Import;

/// <summary>The reader that stages legacy extracts (roadmap 3.2): it keeps what the file says and refuses what it cannot read faithfully.</summary>
public sealed class DelimitedTextReaderTests
{
    private static async Task<(IReadOnlyList<string> Header, List<DelimitedTextRow> Rows, DelimitedTextReader Reader)> ReadAsync(
        byte[] bytes, DelimitedTextFormat? format = null, DelimitedTextLimits? limits = null)
    {
        var reader = new DelimitedTextReader(new AsyncOnlyStream(bytes), format ?? new DelimitedTextFormat(), limits);
        await reader.ReadHeaderAsync();
        var rows = new List<DelimitedTextRow>();
        while (await reader.ReadRowAsync() is { } row)
            rows.Add(row);
        return (reader.Header, rows, reader);
    }

    private static Task<(IReadOnlyList<string> Header, List<DelimitedTextRow> Rows, DelimitedTextReader Reader)> ReadAsync(
        string text, DelimitedTextFormat? format = null, DelimitedTextLimits? limits = null)
        => ReadAsync(Encoding.UTF8.GetBytes(text), format, limits);

    [Fact]
    public async Task Reads_plain_rows_and_numbers_them_from_one()
    {
        var (header, rows, _) = await ReadAsync("Id,Last,First\r\n1,SMITH,JOHN\r\n2,DOE,JANE\r\n");

        Assert.Equal(["Id", "Last", "First"], header);
        Assert.Equal(2, rows.Count);
        Assert.Equal(["1", "SMITH", "JOHN"], rows[0].Values);
        Assert.Equal((1, 2), (rows[0].RowNumber, rows[0].LineNumber));
        Assert.Equal((2, 3), (rows[1].RowNumber, rows[1].LineNumber));
    }

    [Theory]
    [InlineData("\r\n")]
    [InlineData("\n")]
    [InlineData("\r")]
    public async Task Accepts_each_line_ending_and_a_missing_final_one(string newline)
    {
        var (_, rows, _) = await ReadAsync($"A,B{newline}1,2{newline}3,4");

        Assert.Equal(2, rows.Count);
        Assert.Equal(["3", "4"], rows[1].Values);
    }

    [Fact]
    public async Task Keeps_fields_as_written_without_trimming()
    {
        var (_, rows, _) = await ReadAsync("A,B\n  padded  , x \n");

        Assert.Equal(["  padded  ", " x "], rows[0].Values);
    }

    [Fact]
    public async Task Trims_header_names_only()
    {
        var (header, _, _) = await ReadAsync(" Id , Last Name \n1,X\n");

        Assert.Equal(["Id", "Last Name"], header);
    }

    [Fact]
    public async Task Quoted_fields_keep_delimiters_quotes_and_line_breaks()
    {
        var (_, rows, _) = await ReadAsync("Id,Text\r\n1,\"He said \"\"stop\"\", then ran\r\nnorth, fast\"\r\n2,after\r\n");

        Assert.Equal("He said \"stop\", then ran\r\nnorth, fast", rows[0].Values[1]);
        Assert.False(rows[0].IrregularQuoting);
        // The second row starts after the two physical lines the first one took.
        Assert.Equal(4, rows[1].LineNumber);
    }

    [Fact]
    public async Task A_quote_inside_an_unquoted_field_is_ordinary_text()
    {
        var (_, rows, _) = await ReadAsync("Id,Height\n1,5'10\"\n");

        Assert.Equal("5'10\"", rows[0].Values[1]);
        Assert.False(rows[0].IrregularQuoting);
    }

    [Fact]
    public async Task Text_after_a_closing_quote_is_kept_and_flagged()
    {
        var (_, rows, _) = await ReadAsync("Id,Text\n1,\"abc\"def\n");

        Assert.Equal("abcdef", rows[0].Values[1]);
        Assert.True(rows[0].IrregularQuoting);
    }

    [Fact]
    public async Task A_short_or_long_row_is_returned_as_it_is()
    {
        var (header, rows, _) = await ReadAsync("A,B,C\n1,2\n1,2,3,4\n");

        Assert.Equal(3, header.Count);
        Assert.Equal(2, rows[0].Values.Count);
        Assert.Equal(4, rows[1].Values.Count);
    }

    [Fact]
    public async Task A_trailing_delimiter_is_an_empty_last_field()
    {
        var (_, rows, _) = await ReadAsync("A,B\n1,\n2,");

        Assert.Equal(["1", ""], rows[0].Values);
        Assert.Equal(["2", ""], rows[1].Values);
    }

    [Fact]
    public async Task Blank_lines_are_skipped_and_counted_but_an_empty_quoted_row_is_a_row()
    {
        var (_, rows, reader) = await ReadAsync("A\n1\n\n\"\"\n\n2\n\n");

        Assert.Equal(["1", "", "2"], rows.Select(r => r.Values.Single()));
        Assert.Equal(3, reader.BlankLines);
        // Row numbers skip nothing; line numbers say where each row is in the file.
        Assert.Equal([1L, 2L, 3L], rows.Select(r => r.RowNumber));
        Assert.Equal([2L, 4L, 6L], rows.Select(r => r.LineNumber));
    }

    [Fact]
    public async Task A_nul_character_is_removed_and_the_row_flagged()
    {
        var (_, rows, _) = await ReadAsync("A,B\nab\0c,\"x\0y\"\nplain,row\n");

        Assert.Equal(["abc", "xy"], rows[0].Values);
        Assert.True(rows[0].ControlCharactersRemoved);
        Assert.False(rows[1].ControlCharactersRemoved);
    }

    [Theory]
    [InlineData('\t')]
    [InlineData('|')]
    [InlineData(';')]
    public async Task Reads_the_other_delimiters(char delimiter)
    {
        var (header, rows, _) = await ReadAsync($"A{delimiter}B\n1,5{delimiter}2\n", new DelimitedTextFormat(delimiter));

        Assert.Equal(["A", "B"], header);
        Assert.Equal(["1,5", "2"], rows[0].Values);
    }

    [Fact]
    public void Refuses_a_delimiter_outside_the_list()
        => Assert.Throws<ArgumentOutOfRangeException>(
            () => new DelimitedTextReader(new MemoryStream(), new DelimitedTextFormat('x')));

    [Fact]
    public async Task Reads_utf8_with_and_without_a_byte_order_mark()
    {
        const string text = "Name\nNUÑEZ\n";
        var plain = await ReadAsync(Encoding.UTF8.GetBytes(text));
        var marked = await ReadAsync([0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes(text)]);

        Assert.Equal("NUÑEZ", plain.Rows[0].Values[0]);
        Assert.Equal("NUÑEZ", marked.Rows[0].Values[0]);
        Assert.Equal("Name", marked.Header[0]);
        Assert.Equal("utf-8", marked.Reader.EncodingRead);
    }

    [Fact]
    public async Task Reads_windows_1252_when_declared()
    {
        // 0xD1 is Ñ in Windows-1252 and an invalid lead byte in UTF-8.
        byte[] bytes = [.. "Name\nNU"u8, 0xD1, .. "EZ\n"u8];

        var (_, rows, reader) = await ReadAsync(bytes, new DelimitedTextFormat(Encoding: ImportEncodings.Windows1252));

        Assert.Equal("NUÑEZ", rows[0].Values[0]);
        Assert.Equal("windows-1252", reader.EncodingRead);
    }

    [Fact]
    public async Task Refuses_bytes_that_are_not_valid_in_the_declared_encoding()
    {
        byte[] bytes = [.. "Name\nNU"u8, 0xD1, .. "EZ\n"u8];

        var error = await Assert.ThrowsAsync<DelimitedTextException>(() => ReadAsync(bytes));

        Assert.Equal(DelimitedTextException.Encoding, error.Code);
        // Nothing of the file's content is in the message.
        Assert.DoesNotContain("NU", error.Message);
    }

    [Fact]
    public async Task A_byte_order_mark_wins_over_the_declared_encoding_and_decoding_stays_strict()
    {
        var utf16 = Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes("Name\nNUÑEZ\n")).ToArray();
        var asUtf16 = await ReadAsync(utf16, new DelimitedTextFormat(Encoding: ImportEncodings.Windows1252));
        Assert.Equal("NUÑEZ", asUtf16.Rows[0].Values[0]);
        Assert.Equal("utf-16", asUtf16.Reader.EncodingRead);

        var bigEndian = Encoding.BigEndianUnicode.GetPreamble().Concat(Encoding.BigEndianUnicode.GetBytes("Name\nNUÑEZ\n")).ToArray();
        Assert.Equal("NUÑEZ", (await ReadAsync(bigEndian)).Rows[0].Values[0]);

        // A UTF-8 mark on a file that is not UTF-8 after all: still refused, never read with replacement characters.
        byte[] lying = [0xEF, 0xBB, 0xBF, .. "Name\nNU"u8, 0xD1, .. "EZ\n"u8];
        var error = await Assert.ThrowsAsync<DelimitedTextException>(
            () => ReadAsync(lying, new DelimitedTextFormat(Encoding: ImportEncodings.Windows1252)));
        Assert.Equal(DelimitedTextException.Encoding, error.Code);
    }

    [Theory]
    [InlineData("", DelimitedTextException.Empty)]
    [InlineData("\n\n", DelimitedTextException.Empty)]
    [InlineData("A,,C\n1,2,3\n", DelimitedTextException.Header)]
    [InlineData("A,B,a\n1,2,3\n", DelimitedTextException.Header)]
    public async Task Refuses_a_file_with_no_usable_header(string text, string code)
    {
        var error = await Assert.ThrowsAsync<DelimitedTextException>(() => ReadAsync(text));

        Assert.Equal(code, error.Code);
    }

    [Fact]
    public async Task Refuses_a_row_with_more_fields_than_the_limit()
    {
        var error = await Assert.ThrowsAsync<DelimitedTextException>(
            () => ReadAsync("A,B\n1,2,3,4\n", limits: new DelimitedTextLimits(MaxColumns: 3)));

        Assert.Equal(DelimitedTextException.TooManyColumns, error.Code);
    }

    [Fact]
    public async Task Refuses_a_field_over_the_limit_and_an_unclosed_quote()
    {
        var tooLong = await Assert.ThrowsAsync<DelimitedTextException>(
            () => ReadAsync("A\n" + new string('x', 11) + "\n", limits: new DelimitedTextLimits(MaxFieldLength: 10)));
        Assert.Equal(DelimitedTextException.FieldTooLong, tooLong.Code);

        var unclosed = await Assert.ThrowsAsync<DelimitedTextException>(() => ReadAsync("A,B\n1,\"never closed\n2,x\n"));
        Assert.Equal(DelimitedTextException.FieldTooLong, unclosed.Code);
        Assert.Contains("line 2", unclosed.Message);
    }

    [Fact]
    public async Task Hashes_the_bytes_as_received_including_the_byte_order_mark()
    {
        byte[] bytes = [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes("A,B\r\n1,2\r\n")];

        var (_, _, reader) = await ReadAsync(bytes);

        Assert.Equal(Convert.ToHexString(SHA256.HashData(bytes)), await reader.CompleteHashAsync());
        Assert.Equal(bytes.Length, reader.BytesRead);
    }

    [Fact]
    public async Task Reads_a_file_larger_than_its_buffers_without_losing_a_row()
    {
        var text = new StringBuilder("Id,Text\r\n");
        for (var i = 1; i <= 20_000; i++)
            text.Append(i).Append(",\"row ").Append(i).Append(", with a \"\"quote\"\"\"\r\n");
        var bytes = Encoding.UTF8.GetBytes(text.ToString());

        var (_, rows, reader) = await ReadAsync(bytes);

        Assert.Equal(20_000, rows.Count);
        Assert.Equal("row 20000, with a \"quote\"", rows[^1].Values[1]);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(bytes)), await reader.CompleteHashAsync());
    }

    /// <summary>A stream that, like a request body, refuses synchronous reads and hands out a few bytes at a time.</summary>
    private sealed class AsyncOnlyStream(byte[] content) : Stream
    {
        private int _position;

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            // Uneven, small reads: multi-byte characters and CRLF pairs get split across reads.
            var count = Math.Min(Math.Min(buffer.Length, content.Length - _position), 1 + (_position % 7));
            content.AsSpan(_position, count).CopyTo(buffer.Span);
            _position += count;
            return ValueTask.FromResult(count);
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException("Synchronous reads are not allowed.");
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
