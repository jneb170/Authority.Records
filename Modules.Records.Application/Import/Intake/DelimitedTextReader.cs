using System.Security.Cryptography;
using System.Text;

namespace Modules.Records.Application.Import.Intake;

/// <summary>How a legacy extract file is written: its delimiter, quote and declared encoding.</summary>
/// <param name="Delimiter">One of <see cref="AllowedDelimiters"/>.</param>
/// <param name="Encoding">One of <see cref="ImportEncodings.All"/>.</param>
public sealed record DelimitedTextFormat(char Delimiter = ',', string Encoding = ImportEncodings.Utf8)
{
    public const char Quote = '"';

    /// <summary>Comma, tab, pipe and semicolon: what record systems export.</summary>
    public static readonly IReadOnlyList<char> AllowedDelimiters = [',', '\t', '|', ';'];
}

/// <summary>The encodings an extract may be declared in (roadmap 3.2, "Intake and staging").</summary>
public static class ImportEncodings
{
    public const string Utf8 = "utf-8";
    public const string Windows1252 = "windows-1252";
    public const string Utf16 = "utf-16";

    public static readonly IReadOnlyList<string> All = [Utf8, Windows1252, Utf16];

    /// <summary>
    /// The decoder for <paramref name="name"/>, strict: bytes that are not valid in the encoding throw instead of
    /// becoming replacement characters, because that means the wrong encoding was declared and the text would be
    /// staged damaged.
    /// </summary>
    public static Encoding Strict(string name) => name switch
    {
        Utf8 => new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true),
        Utf16 => StrictUtf16(bigEndian: false),
        Windows1252 => CodePagesEncodingProvider.Instance.GetEncoding(
                           1252, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback)
                       ?? throw new InvalidOperationException("Windows-1252 is not available on this host."),
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, "Not an encoding an extract can be declared in.")
    };

    internal static Encoding StrictUtf16(bool bigEndian)
        => new UnicodeEncoding(bigEndian, byteOrderMark: false, throwOnInvalidBytes: true);
}

/// <summary>The limits a file is read under; over one, the file fails and names the limit.</summary>
public sealed record DelimitedTextLimits(int MaxColumns = 512, int MaxFieldLength = 1_048_576)
{
    public static readonly DelimitedTextLimits Default = new();
}

/// <summary>One row of an extract, as it was in the file.</summary>
/// <param name="RowNumber">1 for the first row after the header; blank lines are not counted.</param>
/// <param name="LineNumber">The line of the file the row starts on, 1 being the header's, so a clerk can find it.</param>
/// <param name="Values">The fields, in file order. Their count can differ from the header's (a malformed row).</param>
/// <param name="ControlCharactersRemoved">A NUL character was removed from a field: the database cannot hold one.</param>
/// <param name="IrregularQuoting">Text followed a closing quote inside a field; it was kept as written.</param>
public sealed record DelimitedTextRow(
    long RowNumber,
    long LineNumber,
    IReadOnlyList<string> Values,
    bool ControlCharactersRemoved,
    bool IrregularQuoting);

/// <summary>Why an extract file could not be read. <see cref="Code"/> is stable; the message is for the person who sent the file.</summary>
public sealed class DelimitedTextException(string code, string message) : Exception(message)
{
    public const string Encoding = "encoding";
    public const string Header = "header";
    public const string TooManyColumns = "too-many-columns";
    public const string FieldTooLong = "field-too-long";
    public const string Empty = "empty";

    public string Code { get; } = code;
}

/// <summary>
/// Reads a delimited text file (RFC 4180, with the delimiters and encodings legacy systems use) one row at a time,
/// never holding the file in memory, and hashes the bytes as they are read (roadmap 3.2). It keeps what the file says:
/// fields are not trimmed, line breaks inside quoted fields stay as they are, and a row with the wrong number of
/// fields is returned as it is for the caller to flag.
/// </summary>
/// <remarks>
/// Blank lines between rows are skipped and counted (<see cref="BlankLines"/>): exports end with one, and some write
/// one between pages. A quote inside an unquoted field (<c>5'10"</c>) is ordinary text.
/// </remarks>
public sealed class DelimitedTextReader : IDisposable
{
    private const int BufferSize = 16 * 1024;

    private readonly HashingReadStream _hashing;
    private readonly string _declaredEncoding;
    private StreamReader? _reader;
    private readonly char _delimiter;
    private readonly DelimitedTextLimits _limits;
    private readonly char[] _buffer = new char[BufferSize];
    private readonly StringBuilder _field = new();
    private int _bufferLength;
    private int _bufferPosition;
    private bool _endOfText;
    private long _line = 1;
    private long _rowNumber;
    private bool _headerRead;

    public DelimitedTextReader(Stream stream, DelimitedTextFormat format, DelimitedTextLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(format);
        if (!DelimitedTextFormat.AllowedDelimiters.Contains(format.Delimiter))
            throw new ArgumentOutOfRangeException(nameof(format), "The delimiter is a comma, tab, pipe or semicolon.");

        _delimiter = format.Delimiter;
        _limits = limits ?? DelimitedTextLimits.Default;
        _hashing = new HashingReadStream(stream);
        _declaredEncoding = format.Encoding;
        _ = ImportEncodings.Strict(format.Encoding); // refuse an unknown encoding now, not at the first read
    }

    /// <summary>
    /// Opens the text. A byte-order mark wins over the declared encoding, because it is the file saying what it is;
    /// either way the decoder is strict. The mark is looked for here, not left to <see cref="StreamReader"/>, which
    /// would swap in a lenient decoder when it finds one.
    /// </summary>
    private async ValueTask<StreamReader> OpenAsync(CancellationToken cancellationToken)
    {
        var probe = new byte[3];
        var read = await _hashing.ReadAtLeastAsync(probe, probe.Length, throwOnEndOfStream: false, cancellationToken);

        Encoding encoding;
        var skip = 0;
        if (read >= 3 && probe[0] == 0xEF && probe[1] == 0xBB && probe[2] == 0xBF)
        {
            encoding = ImportEncodings.Strict(ImportEncodings.Utf8);
            skip = 3;
        }
        else if (read >= 2 && probe[0] == 0xFF && probe[1] == 0xFE)
        {
            encoding = ImportEncodings.StrictUtf16(bigEndian: false);
            skip = 2;
        }
        else if (read >= 2 && probe[0] == 0xFE && probe[1] == 0xFF)
        {
            encoding = ImportEncodings.StrictUtf16(bigEndian: true);
            skip = 2;
        }
        else
        {
            encoding = ImportEncodings.Strict(_declaredEncoding);
        }

        _hashing.Unread(probe.AsSpan(skip, read - skip));
        EncodingRead = encoding.WebName;
        return new StreamReader(_hashing, encoding, detectEncodingFromByteOrderMarks: false, BufferSize, leaveOpen: true);
    }

    /// <summary>The header names, trimmed, once <see cref="ReadHeaderAsync"/> has run.</summary>
    public IReadOnlyList<string> Header { get; private set; } = [];

    /// <summary>Blank lines skipped so far.</summary>
    public long BlankLines { get; private set; }

    /// <summary>Bytes read from the file so far.</summary>
    public long BytesRead => _hashing.BytesRead;

    /// <summary>The encoding the text was read in: the declared one, or the one a byte-order mark named.</summary>
    public string EncodingRead { get; private set; } = string.Empty;

    /// <summary>
    /// Reads the header row. Refuses a file with no header, an empty or repeated column name, or more columns than
    /// the limit, naming the column.
    /// </summary>
    public async ValueTask ReadHeaderAsync(CancellationToken cancellationToken = default)
    {
        if (_headerRead)
            throw new InvalidOperationException("The header was already read.");
        _headerRead = true;

        var row = await ReadRawRowAsync(cancellationToken)
                  ?? throw new DelimitedTextException(DelimitedTextException.Empty, "The file is empty: it has no header row.");

        var names = row.Values.Select(v => v.Trim()).ToList();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < names.Count; i++)
        {
            if (names[i].Length == 0)
                throw new DelimitedTextException(DelimitedTextException.Header,
                    $"Column {i + 1} of the header row has no name. Every column needs one.");
            if (!seen.Add(names[i]))
                throw new DelimitedTextException(DelimitedTextException.Header,
                    $"The header row names the column \"{names[i]}\" more than once (column {i + 1}). Column names must differ.");
        }

        Header = names;
    }

    /// <summary>The next row, or null at the end of the file.</summary>
    public async ValueTask<DelimitedTextRow?> ReadRowAsync(CancellationToken cancellationToken = default)
    {
        if (!_headerRead)
            throw new InvalidOperationException("Read the header first.");

        var row = await ReadRawRowAsync(cancellationToken);
        if (row is null)
            return null;

        _rowNumber++;
        return row with { RowNumber = _rowNumber };
    }

    /// <summary>The SHA-256 of the whole file, hex. Reads whatever is left of the stream first.</summary>
    public async ValueTask<string> CompleteHashAsync(CancellationToken cancellationToken = default)
    {
        await _hashing.DrainAsync(cancellationToken);
        return _hashing.HashHex();
    }

    private async ValueTask<DelimitedTextRow?> ReadRawRowAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            var values = new List<string>();
            var startLine = _line;
            var controlRemoved = false;
            var irregular = false;
            var anyContent = false;
            var rowEnded = false;

            while (!rowEnded)
            {
                // One field.
                _field.Clear();
                var quoted = false;
                var fieldEnded = false;

                var first = await PeekAsync(cancellationToken);
                if (first < 0)
                {
                    if (values.Count == 0 && !anyContent)
                        return null; // end of file, nothing pending
                    values.Add(string.Empty);
                    rowEnded = true;
                    break;
                }

                if (first == DelimitedTextFormat.Quote)
                {
                    quoted = true;
                    anyContent = true;
                    Advance();
                    // Inside quotes: everything is text until a lone quote.
                    while (true)
                    {
                        var c = await PeekAsync(cancellationToken);
                        if (c < 0)
                            throw new DelimitedTextException(DelimitedTextException.FieldTooLong,
                                $"A quoted field that starts on line {startLine} is never closed.");
                        Advance();
                        if (c == DelimitedTextFormat.Quote)
                        {
                            if (await PeekAsync(cancellationToken) == DelimitedTextFormat.Quote)
                            {
                                Advance();
                                Append('"', startLine);
                                continue;
                            }
                            break; // closing quote
                        }

                        if (c == '\n' || (c == '\r' && await PeekAsync(cancellationToken) != '\n'))
                            _line++;
                        if (c == '\0')
                        {
                            controlRemoved = true;
                            continue;
                        }
                        Append((char)c, startLine);
                    }
                }

                // Unquoted text, or whatever follows a closing quote, up to the delimiter or the end of the row.
                while (!fieldEnded)
                {
                    var c = await PeekAsync(cancellationToken);
                    if (c < 0)
                    {
                        fieldEnded = true;
                        rowEnded = true;
                    }
                    else if (c == _delimiter)
                    {
                        Advance();
                        anyContent = true;
                        fieldEnded = true;
                    }
                    else if (c == '\r' || c == '\n')
                    {
                        Advance();
                        if (c == '\r' && await PeekAsync(cancellationToken) == '\n')
                            Advance();
                        _line++;
                        fieldEnded = true;
                        rowEnded = true;
                    }
                    else
                    {
                        Advance();
                        anyContent = true;
                        if (quoted)
                            irregular = true;
                        if (c == '\0')
                        {
                            controlRemoved = true;
                            continue;
                        }
                        Append((char)c, startLine);
                    }
                }

                values.Add(_field.ToString());
                if (values.Count > _limits.MaxColumns)
                    throw new DelimitedTextException(DelimitedTextException.TooManyColumns,
                        $"The row that starts on line {startLine} has more than {_limits.MaxColumns} fields. " +
                        "Check the delimiter chosen for this file.");
            }

            if (!anyContent && values.Count == 1 && values[0].Length == 0)
            {
                BlankLines++;
                if (_endOfText && _bufferPosition >= _bufferLength)
                    return null;
                continue; // a blank line: skip it
            }

            return new DelimitedTextRow(0, startLine, values, controlRemoved, irregular);
        }
    }

    private void Append(char c, long startLine)
    {
        if (_field.Length >= _limits.MaxFieldLength)
            throw new DelimitedTextException(DelimitedTextException.FieldTooLong,
                $"A field in the row that starts on line {startLine} is longer than {_limits.MaxFieldLength:N0} characters. " +
                "An unclosed quote reads the rest of the file as one field.");
        _field.Append(c);
    }

    private async ValueTask<int> PeekAsync(CancellationToken cancellationToken)
    {
        if (_bufferPosition < _bufferLength)
            return _buffer[_bufferPosition];
        if (_endOfText)
            return -1;

        try
        {
            _reader ??= await OpenAsync(cancellationToken);
            _bufferLength = await _reader.ReadAsync(_buffer.AsMemory(), cancellationToken);
        }
        catch (DecoderFallbackException)
        {
            throw new DelimitedTextException(DelimitedTextException.Encoding,
                $"The file is not valid {EncodingRead} text near byte {BytesRead:N0} (around line {_line}). " +
                "It was probably saved in another encoding: choose that encoding and send the file again.");
        }

        _bufferPosition = 0;
        if (_bufferLength == 0)
        {
            _endOfText = true;
            return -1;
        }
        return _buffer[0];
    }

    private void Advance() => _bufferPosition++;

    public void Dispose()
    {
        _reader?.Dispose();
        _hashing.Dispose();
    }

    /// <summary>Passes reads through to the file and hashes every byte on the way.</summary>
    private sealed class HashingReadStream(Stream inner) : Stream
    {
        private readonly IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        private byte[]? _final;
        private byte[] _unread = [];

        public long BytesRead { get; private set; }

        /// <summary>Gives back bytes already read (and hashed), to be read again first.</summary>
        public void Unread(ReadOnlySpan<byte> bytes) => _unread = bytes.ToArray();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_unread.Length > 0 && buffer.Length > 0)
            {
                var given = Math.Min(_unread.Length, buffer.Length);
                _unread.AsSpan(0, given).CopyTo(buffer.Span);
                _unread = _unread[given..];
                return given;
            }

            var read = await inner.ReadAsync(buffer, cancellationToken);
            Count(buffer.Span[..read]);
            return read;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        // Request bodies refuse synchronous reads, and nothing here needs one.
        public override int Read(byte[] buffer, int offset, int count)
            => throw new NotSupportedException("Read this stream asynchronously.");

        private void Count(ReadOnlySpan<byte> bytes)
        {
            if (bytes.Length == 0)
                return;
            _hash.AppendData(bytes);
            BytesRead += bytes.Length;
        }

        public async ValueTask DrainAsync(CancellationToken cancellationToken)
        {
            var buffer = new byte[BufferSize];
            while (await ReadAsync(buffer.AsMemory(), cancellationToken) > 0)
            {
            }
        }

        public string HashHex() => Convert.ToHexString(_final ??= _hash.GetHashAndReset());

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                _hash.Dispose();
            base.Dispose(disposing);
        }
    }
}
