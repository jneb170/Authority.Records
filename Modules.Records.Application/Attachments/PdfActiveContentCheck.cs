using System.Buffers;
using System.IO.Compression;

namespace Modules.Records.Application.Attachments;

/// <summary>
/// Reads a PDF for the active parts a reader runs (roadmap 1.8, D9 with amendment A8): scripts, launch actions, embedded
/// files, rich media, and encryption, which hides everything else. It is a reading of the file's syntax, not a PDF parser
/// and not malware scanning (D18 is the scanner hook); it errs towards refusing. Three readings:
/// <list type="number">
/// <item><b>Every byte, raw.</b> Each <c>/</c> starts a name, read with its <c>#xx</c> escapes undone (and, for a
/// malformed escape, both as pdf.js reads it and with the stray <c>#</c> dropped). A name of six or more characters from
/// <see cref="Names"/>'s long list, or <c>/Encrypt</c>, anywhere in the file, strings and stream data included, is found
/// here: so no disagreement between this reading of the syntax and a reader's can hide <c>/JavaScript</c>, and random
/// bytes in a scan's image data almost never spell one (about once in 2^56 positions).</item>
/// <item><b>The syntax.</b> A small lexer skips comments, strings and stream data, and checks the names it meets
/// elsewhere against the short ones too (<c>/JS</c>, <c>/XFA</c>), which random image data would spell by chance (a 25 MB
/// scan holds <c>/JS</c> about once in ten files). It notes each object stream (a stream whose dictionary names
/// <c>/ObjStm</c> or <c>/First</c>, which a reader needs to read one, whatever its <c>/Type</c>) and its filter. Wherever
/// it skips, the keyword <c>obj</c> ends the skip, because a reader finds an object by its offset and reads it there even
/// inside what looks like another's data. Inside a dictionary that would forget what the dictionary said (an object
/// stream's names among it), so there such a keyword makes the file unreadable.</item>
/// <item><b>Object streams</b>, the one place a dictionary can be compressed. Each must have the single filter
/// <c>/FlateDecode</c> with no parameters; anything else is unreadable, an uncompressed one too (producers compress them,
/// and where one ends is only its <c>/Length</c>, which a check reading for <c>endstream</c> or <c>obj</c> can be fooled
/// about by a string holding either). It is inflated from its start for as long as the compressed data runs, whatever its <c>/Length</c> says (so a <c>endstream</c> inside the data cannot cut
/// it short), up to 10 MB each and, together, 100 MB or 100 times the file; its content is checked against every name.
/// Image and page content streams are never inflated, so a large scan passes.</item>
/// </list>
/// An encrypted file is reported as such before anything else, then active content, then a file that could not be read.
/// </summary>
internal static class PdfActiveContentCheck
{
    internal enum Outcome
    {
        Clean,
        ActiveContent,
        Encrypted,
        Unreadable,
    }

    /// <summary>The most one object stream may inflate to.</summary>
    internal const long MaxInflatedPerStream = 10L * 1024 * 1024;

    /// <summary>The most all of a file's object streams may inflate to together (or 100 times the file, if less).</summary>
    internal const long MaxInflatedTotal = 100L * 1024 * 1024;

    /// <summary>More object streams than a real file holds: a file with more is unreadable.</summary>
    internal const int MaxObjectStreams = 100_000;

    private const int ReadBufferBytes = 64 * 1024;

    public static async Task<Outcome> CheckAsync(Stream content, CancellationToken cancellationToken)
    {
        var fileLength = content.Length;
        content.Position = 0;
        var lexer = new Lexer();
        var buffer = ArrayPool<byte>.Shared.Rent(ReadBufferBytes);
        try
        {
            int read;
            while ((read = await content.ReadAsync(buffer.AsMemory(0, ReadBufferBytes), cancellationToken)) > 0)
            {
                lexer.Feed(buffer.AsSpan(0, read));
                if (lexer.Found.Encrypted)
                    return Outcome.Encrypted;
            }

            lexer.Finish();
            var found = lexer.Found;
            if (found.Encrypted)
                return Outcome.Encrypted;
            if (lexer.ObjectStreams.Count > MaxObjectStreams)
                found.Unreadable = true;
            else
            {
                var limits = new InflateLimits(fileLength);
                foreach (var objectStream in lexer.ObjectStreams)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    await ReadObjectStreamAsync(content, objectStream, limits, found, buffer, cancellationToken);
                    if (found.Encrypted)
                        return Outcome.Encrypted;
                    if (limits.Exhausted)
                        break;
                }
            }

            return found.ActiveContent ? Outcome.ActiveContent
                : found.Unreadable ? Outcome.Unreadable
                : Outcome.Clean;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static async Task ReadObjectStreamAsync(
        Stream content,
        ObjectStream objectStream,
        InflateLimits limits,
        Findings found,
        byte[] buffer,
        CancellationToken cancellationToken)
    {
        if (objectStream.Filter != ObjectStreamFilter.Flate)
        {
            found.Unreadable = true;
            return;
        }

        var names = new NameScanner(NameScanner.Reading.Everything, found);
        long inflated = 0;
        try
        {
            // FlateDecode: a zlib stream (a two-byte header, then deflate). Producers always write the header, and a
            // lenient reader might decode a file without one differently from this check, so one without a valid header,
            // or with a preset dictionary, is not read.
            content.Position = objectStream.BodyStart;
            var header = new byte[2];
            var headerBytes = await content.ReadAtLeastAsync(header, 2, throwOnEndOfStream: false, cancellationToken);
            if (headerBytes < 2 || (header[0] & 0x0F) != 8 || ((header[0] << 8) | header[1]) % 31 != 0 || (header[1] & 0x20) != 0)
            {
                found.Unreadable = true;
                return;
            }

            await using var deflate = new DeflateStream(
                new LimitedReadStream(content, objectStream.BodyStart + 2, limits), CompressionMode.Decompress);
            int count;
            while ((count = await deflate.ReadAsync(buffer.AsMemory(0, ReadBufferBytes), cancellationToken)) > 0)
            {
                inflated += count;
                if (inflated > MaxInflatedPerStream || !limits.TakeOutput(count))
                {
                    found.Unreadable = true;
                    return;
                }

                names.Feed(buffer.AsSpan(0, count));
            }
        }
        catch (InvalidDataException)
        {
            found.Unreadable = true;
        }
        catch (InputBudgetExceededException)
        {
            found.Unreadable = true;
        }
        finally
        {
            names.Finish();
        }
    }

    /// <summary>What the readings found.</summary>
    private sealed class Findings
    {
        public bool ActiveContent;
        public bool Encrypted;
        public bool Unreadable;
    }

    private enum ObjectStreamFilter
    {
        Flate,
        Unreadable,
    }

    private readonly record struct ObjectStream(long BodyStart, ObjectStreamFilter Filter);

    /// <summary>
    /// The bounds on inflating a file's object streams: what they may inflate to together, and what all of them may read
    /// of the file, twice its length and a megabyte (each reads its own data and a buffer's worth more), so object streams
    /// whose data never ends cannot read the file over and over.
    /// </summary>
    private sealed class InflateLimits(long fileLength)
    {
        private readonly long _maxOutput = Math.Min(MaxInflatedTotal, Math.Max(fileLength, 1) * 100);
        private readonly long _maxInput = (fileLength * 2) + (1024 * 1024);
        private long _output;
        private long _input;

        public bool Exhausted { get; private set; }

        public bool TakeOutput(long bytes)
        {
            _output += bytes;
            if (_output <= _maxOutput)
                return true;
            Exhausted = true;
            return false;
        }

        public void TakeInput(long bytes)
        {
            _input += bytes;
            if (_input <= _maxInput)
                return;
            Exhausted = true;
            throw new InputBudgetExceededException();
        }
    }

    private sealed class InputBudgetExceededException : Exception;

    /// <summary>
    /// Reads the file from a position to its end, charging every byte to the limits. Reads start small and double, so a
    /// small object stream is charged about what it holds rather than the inflater's whole buffer, and a file with many
    /// small ones stays within the budget.
    /// </summary>
    private sealed class LimitedReadStream(Stream inner, long start, InflateLimits limits) : Stream
    {
        private const int FirstReadBytes = 512;

        private long _position = start;
        private int _nextRead = FirstReadBytes;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => _position;
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            inner.Position = _position;
            var read = inner.Read(buffer[..NextReadLength(buffer.Length)]);
            Account(read);
            return read;
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            inner.Position = _position;
            var read = await inner.ReadAsync(buffer[..NextReadLength(buffer.Length)], cancellationToken);
            Account(read);
            return read;
        }

        private int NextReadLength(int asked)
        {
            var length = Math.Min(asked, _nextRead);
            _nextRead = Math.Min(_nextRead * 2, ReadBufferBytes);
            return length;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        private void Account(int read)
        {
            _position += read;
            limits.TakeInput(read);
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    /// <summary>PDF's character classes (ISO 32000-1, 7.2.2).</summary>
    private static class Chars
    {
        private static readonly bool[] Special = BuildSpecial();

        private static bool[] BuildSpecial()
        {
            var special = new bool[256];
            foreach (var b in "\0\t\n\f\r ()<>[]{}/%"u8)
                special[b] = true;
            return special;
        }

        /// <summary>White space or a delimiter: what ends a name or a keyword.</summary>
        public static bool IsSpecial(byte b) => Special[b];

        public static bool IsWhiteSpace(byte b) => b is 0 or (byte)'\t' or (byte)'\n' or (byte)'\f' or (byte)'\r' or (byte)' ';

        public static bool IsDigit(byte b) => b is >= (byte)'0' and <= (byte)'9';

        /// <summary>A byte a number can hold: a digit, a sign or a decimal point.</summary>
        public static bool IsNumberPart(byte b) => IsDigit(b) || b is (byte)'.' or (byte)'+' or (byte)'-';

        /// <summary>
        /// Whether a keyword is <c>obj</c> as a reader takes it: alone, after a number it is joined to (<c>0obj</c>), or
        /// followed by digits (<c>obj12</c>).
        /// </summary>
        public static bool IsObjKeyword(ReadOnlySpan<byte> keyword)
        {
            var at = keyword.IndexOf("obj"u8);
            if (at < 0)
                return false;
            foreach (var b in keyword[..at])
            {
                if (!IsNumberPart(b))
                    return false;
            }

            foreach (var b in keyword[(at + 3)..])
            {
                if (!IsDigit(b))
                    return false;
            }

            return true;
        }

        public static int HexValue(byte b) => b switch
        {
            >= (byte)'0' and <= (byte)'9' => b - '0',
            >= (byte)'a' and <= (byte)'f' => b - 'a' + 10,
            >= (byte)'A' and <= (byte)'F' => b - 'A' + 10,
            _ => -1,
        };
    }

    /// <summary>The names the readings look for, and what each means.</summary>
    [Flags]
    private enum NameKind
    {
        None = 0,

        /// <summary>Six or more characters: looked for in every byte of the file.</summary>
        ActiveLong = 1 << 0,

        /// <summary>Short enough for image data to spell by chance: looked for only where the syntax reaches.</summary>
        ActiveShort = 1 << 1,

        Encrypt = 1 << 2,
        ObjectStreamKey = 1 << 3,
        FilterKey = 1 << 4,
        DecodeParmsKey = 1 << 5,
        Flate = 1 << 6,
    }

    private static class Names
    {
        private static readonly (byte[] Name, NameKind Kind)[] Known =
        [
            // D9's list: a script, a launch action, an embedded file and its name tree, a rich media annotation (the
            // Flash, video or 3D it plays).
            ("JavaScript"u8.ToArray(), NameKind.ActiveLong),
            ("JS"u8.ToArray(), NameKind.ActiveShort),
            ("Launch"u8.ToArray(), NameKind.ActiveLong),
            ("EmbeddedFile"u8.ToArray(), NameKind.ActiveLong),
            ("EmbeddedFiles"u8.ToArray(), NameKind.ActiveLong),
            ("RichMedia"u8.ToArray(), NameKind.ActiveLong),
            // An embedded file reached through a file specification's /EF, which needs no /Type /EmbeddedFile.
            ("EF"u8.ToArray(), NameKind.ActiveShort),
            // Further places a reader runs a script: a rendition action's /JS, an XFA form's scripts, a 3D annotation's.
            ("Rendition"u8.ToArray(), NameKind.ActiveLong),
            ("XFA"u8.ToArray(), NameKind.ActiveShort),
            ("OnInstantiate"u8.ToArray(), NameKind.ActiveLong),
            // Actions that reach outside the file: open another file (a network path sends the reader's credentials), go
            // into an embedded one, send a form's data to an address, or import data into it; and the old media actions.
            ("GoToR"u8.ToArray(), NameKind.ActiveShort),
            ("GoToE"u8.ToArray(), NameKind.ActiveShort),
            ("SubmitForm"u8.ToArray(), NameKind.ActiveLong),
            ("ImportData"u8.ToArray(), NameKind.ActiveLong),
            ("Movie"u8.ToArray(), NameKind.ActiveShort),
            ("Sound"u8.ToArray(), NameKind.ActiveShort),
            ("Encrypt"u8.ToArray(), NameKind.Encrypt),
            // An object stream's dictionary: /Type /ObjStm, or the /First a reader needs to read one without its /Type.
            ("ObjStm"u8.ToArray(), NameKind.ObjectStreamKey),
            ("First"u8.ToArray(), NameKind.ObjectStreamKey),
            // A stream's filter (pdf.js also takes the abbreviations /F, /DP and /Fl).
            ("Filter"u8.ToArray(), NameKind.FilterKey),
            ("F"u8.ToArray(), NameKind.FilterKey),
            ("DecodeParms"u8.ToArray(), NameKind.DecodeParmsKey),
            ("DP"u8.ToArray(), NameKind.DecodeParmsKey),
            ("FlateDecode"u8.ToArray(), NameKind.Flate),
            ("Fl"u8.ToArray(), NameKind.Flate),
        ];

        /// <summary>Longer than any name looked for.</summary>
        public const int MaxLength = 16;

        /// <summary>The known names by length, so a name is compared only with those as long as it.</summary>
        private static readonly (byte[] Name, NameKind Kind)[][] ByLength = BuildByLength();

        private static (byte[] Name, NameKind Kind)[][] BuildByLength()
        {
            var byLength = new (byte[] Name, NameKind Kind)[MaxLength + 1][];
            for (var length = 0; length <= MaxLength; length++)
                byLength[length] = Known.Where(k => k.Name.Length == length).ToArray();
            return byLength;
        }

        public static NameKind Classify(ReadOnlySpan<byte> name)
        {
            if (name.Length > MaxLength)
                return NameKind.None;
            foreach (var (known, kind) in ByLength[name.Length])
            {
                if (name.SequenceEqual(known))
                    return kind;
            }

            return NameKind.None;
        }
    }

    /// <summary>
    /// Reads one name after its <c>/</c>, undoing <c>#xx</c> escapes, in two spellings that differ only for a malformed
    /// escape: as pdf.js reads it (the <c>#</c> kept) and with the stray <c>#</c> dropped, as a laxer reader might.
    /// </summary>
    private sealed class NameReader
    {
        private enum State
        {
            Name,
            Hash,
            HashDigit,
        }

        private readonly byte[] _kept = new byte[Names.MaxLength];
        private readonly byte[] _dropped = new byte[Names.MaxLength];
        private int _keptLength;
        private int _droppedLength;
        private State _state;
        private byte _firstDigit;
        private bool _malformed;

        public void Start()
        {
            _keptLength = 0;
            _droppedLength = 0;
            _state = State.Name;
            _malformed = false;
        }

        /// <summary>Takes the next byte; answers false when the byte ends the name (the caller then reads it itself).</summary>
        public bool Take(byte b)
        {
            switch (_state)
            {
                case State.Hash:
                    if (Chars.IsSpecial(b))
                    {
                        KeepStrayHash();
                        return false;
                    }

                    if (Chars.HexValue(b) >= 0)
                    {
                        _firstDigit = b;
                        _state = State.HashDigit;
                        return true;
                    }

                    KeepStrayHash();
                    Both(b);
                    _state = State.Name;
                    return true;

                case State.HashDigit:
                    if (Chars.HexValue(b) is var low and >= 0)
                    {
                        Both((byte)((Chars.HexValue(_firstDigit) << 4) | low));
                        _state = State.Name;
                        return true;
                    }

                    KeepStrayHash();
                    Both(_firstDigit);
                    if (Chars.IsSpecial(b))
                        return false;
                    Both(b);
                    _state = State.Name;
                    return true;

                default:
                    if (Chars.IsSpecial(b))
                        return false;
                    if (b == (byte)'#')
                    {
                        _state = State.Hash;
                        return true;
                    }

                    Both(b);
                    return true;
            }
        }

        /// <summary>The name read, by both spellings.</summary>
        public NameKind Classify()
        {
            // A name cut short at the end of the input ends as it stands, as a reader's does.
            if (_state == State.Hash)
                KeepStrayHash();
            else if (_state == State.HashDigit)
            {
                KeepStrayHash();
                Both(_firstDigit);
            }

            _state = State.Name;
            var kind = _keptLength <= Names.MaxLength ? Names.Classify(_kept.AsSpan(0, _keptLength)) : NameKind.None;
            if (_malformed && _droppedLength <= Names.MaxLength)
                kind |= Names.Classify(_dropped.AsSpan(0, _droppedLength));
            return kind;
        }

        private void Both(byte b)
        {
            Keep(b);
            Drop(b);
        }

        /// <summary>A malformed escape's '#': kept in pdf.js's spelling only, so the two spellings now differ.</summary>
        private void KeepStrayHash()
        {
            _malformed = true;
            Keep((byte)'#');
        }

        private void Keep(byte b)
        {
            if (_keptLength < Names.MaxLength)
                _kept[_keptLength] = b;
            _keptLength = Math.Min(_keptLength + 1, Names.MaxLength + 1);
        }

        private void Drop(byte b)
        {
            if (_droppedLength < Names.MaxLength)
                _dropped[_droppedLength] = b;
            _droppedLength = Math.Min(_droppedLength + 1, Names.MaxLength + 1);
        }
    }

    /// <summary>
    /// Finds names in raw bytes, every <c>/</c> starting one: the first reading over the whole file
    /// (<see cref="Reading.LongNames"/>) and the reading of an object stream's content (<see cref="Reading.Everything"/>).
    /// </summary>
    private sealed class NameScanner(NameScanner.Reading reading, Findings found)
    {
        public enum Reading
        {
            LongNames,
            Everything,
        }

        private readonly NameReader _name = new();
        private bool _inName;

        public void Feed(ReadOnlySpan<byte> bytes)
        {
            foreach (var b in bytes)
                Feed(b);
        }

        public void Feed(byte b)
        {
            if (_inName)
            {
                if (_name.Take(b))
                    return;
                _inName = false;
                Note(_name.Classify());
            }

            if (b == (byte)'/')
            {
                _name.Start();
                _inName = true;
            }
        }

        public void Finish()
        {
            if (!_inName)
                return;
            _inName = false;
            Note(_name.Classify());
        }

        private void Note(NameKind kind)
        {
            if ((kind & NameKind.Encrypt) != 0)
                found.Encrypted = true;
            var active = reading == Reading.Everything ? NameKind.ActiveLong | NameKind.ActiveShort : NameKind.ActiveLong;
            if ((kind & active) != 0)
                found.ActiveContent = true;
        }
    }

    /// <summary>The last nine bytes read, to find a keyword inside data the lexer skips.</summary>
    private struct Window
    {
        private static readonly ulong Endstrea = Pack("endstrea"u8);
        private const ulong Obj = ((ulong)'o' << 16) | ((ulong)'b' << 8) | 'j';

        private ulong _last8;

        public void Push(byte b) => _last8 = (_last8 << 8) | b;

        /// <summary>Whether <paramref name="next"/> completes <c>endstream</c> (anywhere: a reader looks for it so).</summary>
        public readonly bool EndsEndstream(byte next) => next == (byte)'m' && _last8 == Endstrea;

        /// <summary>
        /// Whether <paramref name="next"/> ends the keyword <c>obj</c>: the three bytes before it spell it, the byte before
        /// them is white space, a delimiter or part of a number (pdf.js reads <c>5 0obj</c> as <c>5 0 obj</c>), and
        /// <paramref name="next"/> is white space, a delimiter or a digit (pdf.js takes <c>obj12</c> too). The file's
        /// start counts as white space.
        /// </summary>
        public readonly bool EndsObjKeyword(byte next) =>
            (Chars.IsSpecial(next) || Chars.IsDigit(next))
            && (_last8 & 0xFFFFFF) == Obj
            && (Chars.IsSpecial((byte)(_last8 >> 24)) || Chars.IsNumberPart((byte)(_last8 >> 24)));

        private static ulong Pack(ReadOnlySpan<byte> eight)
        {
            ulong packed = 0;
            foreach (var b in eight)
                packed = (packed << 8) | b;
            return packed;
        }
    }

    /// <summary>
    /// The second reading: a lexer of PDF's syntax that runs alongside the first. It reads names where the syntax has
    /// them, skips comments, strings and stream data (each skip ended early by the keyword <c>obj</c>), and notes each
    /// object stream with its filter, from the names of the object's dictionary since the object began.
    /// </summary>
    private sealed class Lexer
    {
        private enum State
        {
            Normal,
            Comment,
            LiteralString,
            HexString,
            Name,
            Keyword,
            LessThan,
            GreaterThan,
            StreamLineEnd,
            StreamLineEndAfterCr,
            StreamData,
        }

        private enum FilterValue
        {
            /// <summary>Not after a filter key.</summary>
            Idle,

            /// <summary>After a filter key, before its value.</summary>
            Expected,

            /// <summary>Inside the value's array.</summary>
            InArray,
        }

        private const int MaxKeywordLength = 16;

        private readonly NameScanner _raw;
        private readonly NameReader _name = new();
        private readonly byte[] _keyword = new byte[MaxKeywordLength];
        private int _keywordLength;
        private State _state;
        private int _stringDepth;
        private bool _stringEscape;
        private bool _afterDictionaryClose;

        // How many dictionaries are open. An object begins and ends only outside one: a reader reads a dictionary's
        // strings, comments and keywords as part of it, so none of them may end the object the lexer is noting.
        private int _depth;
        private long _position;
        private Window _window;

        // The current object's dictionary, as far as an object stream needs it.
        private bool _objectStreamKey;
        private int _filterKeys;
        private int _filterNames;
        private bool _filterAllFlate;
        private bool _filterUnreadable;
        private bool _decodeParms;
        private FilterValue _filterValue;
        private ObjectStreamFilter? _pendingObjectStream;

        public Lexer()
        {
            Found = new Findings();
            _raw = new NameScanner(NameScanner.Reading.LongNames, Found);
            NewObject();
        }

        public Findings Found { get; }

        public List<ObjectStream> ObjectStreams { get; } = [];

        public void Feed(ReadOnlySpan<byte> bytes)
        {
            foreach (var b in bytes)
            {
                _raw.Feed(b);
                Take(b);
                _window.Push(b);
                _position++;
            }
        }

        public void Finish()
        {
            _raw.Finish();
            if (_state == State.Name)
                NoteName(_name.Classify());
            else if (_state == State.Keyword)
                NoteKeyword();
        }

        private void Take(byte b)
        {
            while (true)
            {
                switch (_state)
                {
                    case State.Normal:
                        TakeNormal(b);
                        return;

                    case State.Comment:
                        if (ResumesAtObject(b))
                            continue;
                        if (b is (byte)'\r' or (byte)'\n')
                            _state = State.Normal;
                        return;

                    case State.LiteralString:
                        if (ResumesAtObject(b))
                            continue;
                        if (_stringEscape)
                            _stringEscape = false;
                        else if (b == (byte)'\\')
                            _stringEscape = true;
                        else if (b == (byte)'(')
                            _stringDepth++;
                        else if (b == (byte)')' && --_stringDepth == 0)
                            EndValue(State.Normal);
                        return;

                    case State.HexString:
                        if (ResumesAtObject(b))
                            continue;
                        if (b == (byte)'>')
                            EndValue(State.Normal);
                        return;

                    case State.Name:
                        if (_name.Take(b))
                            return;
                        _state = State.Normal;
                        NoteName(_name.Classify());
                        continue;

                    case State.Keyword:
                        if (!Chars.IsSpecial(b))
                        {
                            if (_keywordLength < MaxKeywordLength)
                                _keyword[_keywordLength] = b;
                            _keywordLength = Math.Min(_keywordLength + 1, MaxKeywordLength + 1);
                            return;
                        }

                        _state = State.Normal;
                        NoteKeyword();
                        continue;

                    case State.LessThan:
                        if (b == (byte)'<')
                        {
                            _depth++;
                            // A dictionary as a filter's value is not a filter this check reads.
                            if (_filterValue != FilterValue.Idle)
                                _filterUnreadable = true;
                            _filterValue = _filterValue == FilterValue.InArray ? FilterValue.InArray : FilterValue.Idle;
                            _afterDictionaryClose = false;
                            _state = State.Normal;
                            return;
                        }

                        _state = State.HexString;
                        continue;

                    case State.GreaterThan:
                        _state = State.Normal;
                        if (b == (byte)'>')
                        {
                            if (_depth > 0)
                                _depth--;
                            _afterDictionaryClose = true;
                            return;
                        }

                        _afterDictionaryClose = false;
                        continue;

                    case State.StreamLineEnd:
                        // The data starts after the end of the line the keyword "stream" is on, as pdf.js reads it. An
                        // object a reader finds by its offset may start on that line.
                        if (ResumesAtObject(b))
                            continue;
                        if (b == (byte)'\n')
                            StartStreamData(_position + 1);
                        else if (b == (byte)'\r')
                            _state = State.StreamLineEndAfterCr;
                        return;

                    case State.StreamLineEndAfterCr:
                        if (b == (byte)'\n')
                        {
                            StartStreamData(_position + 1);
                            return;
                        }

                        StartStreamData(_position);
                        continue;

                    case State.StreamData:
                        if (ResumesAtObject(b))
                            continue;
                        if (_window.EndsEndstream(b))
                        {
                            NewObject();
                            _afterDictionaryClose = false;
                            _state = State.Normal;
                        }

                        return;
                }
            }
        }

        private void TakeNormal(byte b)
        {
            if (Chars.IsWhiteSpace(b))
                return;
            switch (b)
            {
                case (byte)'%':
                    _state = State.Comment;
                    return;
                case (byte)'(':
                    _stringDepth = 1;
                    _stringEscape = false;
                    _state = State.LiteralString;
                    return;
                case (byte)'<':
                    _state = State.LessThan;
                    return;
                case (byte)'>':
                    _state = State.GreaterThan;
                    return;
                case (byte)'/':
                    _name.Start();
                    _state = State.Name;
                    return;
                case (byte)'[':
                    _afterDictionaryClose = false;
                    if (_filterValue == FilterValue.Expected)
                        _filterValue = FilterValue.InArray;
                    else if (_filterValue == FilterValue.InArray)
                        _filterUnreadable = true;
                    return;
                case (byte)']':
                    _afterDictionaryClose = false;
                    if (_filterValue == FilterValue.InArray)
                        _filterValue = FilterValue.Idle;
                    return;
                case (byte)')' or (byte)'{' or (byte)'}':
                    _afterDictionaryClose = false;
                    return;
                default:
                    _keywordLength = 0;
                    _state = State.Keyword;
                    Take(b);
                    return;
            }
        }

        /// <summary>
        /// Inside a comment, a string or stream data, the keyword <c>obj</c> starts the lexer again after it, as an
        /// object a reader finds by its offset begins there (the delimiter after the keyword is then read as syntax).
        /// </summary>
        private bool ResumesAtObject(byte b)
        {
            if (!_window.EndsObjKeyword(b))
                return false;
            // Inside a dictionary, or between a dictionary and its "stream", the keyword is part of what a reader is
            // reading (a string's text, a comment): starting again there would forget what the dictionary said, the
            // names of an object stream among them. On the line of "stream" it would forget that the stream's data
            // starts after that line. No real file has one in either place, so the file cannot be checked.
            if (_depth > 0 || _afterDictionaryClose || _state is State.StreamLineEnd or State.StreamLineEndAfterCr)
                Found.Unreadable = true;
            _pendingObjectStream = null;
            NewObject();
            _afterDictionaryClose = false;
            _state = State.Normal;
            return true;
        }

        /// <summary>A string ended: it is a value, so a filter key before it has a value this check cannot read.</summary>
        private void EndValue(State next)
        {
            if (_filterValue == FilterValue.Expected)
            {
                _filterUnreadable = true;
                _filterValue = FilterValue.Idle;
            }
            else if (_filterValue == FilterValue.InArray)
                _filterUnreadable = true;

            _afterDictionaryClose = false;
            _state = next;
        }

        private void NoteName(NameKind kind)
        {
            _afterDictionaryClose = false;
            if ((kind & NameKind.Encrypt) != 0)
                Found.Encrypted = true;
            if ((kind & (NameKind.ActiveLong | NameKind.ActiveShort)) != 0)
                Found.ActiveContent = true;
            if ((kind & NameKind.ObjectStreamKey) != 0)
                _objectStreamKey = true;
            if ((kind & NameKind.DecodeParmsKey) != 0)
                _decodeParms = true;

            if ((kind & NameKind.FilterKey) != 0)
            {
                _filterKeys++;
                _filterValue = FilterValue.Expected;
                return;
            }

            var flate = (kind & NameKind.Flate) != 0;
            switch (_filterValue)
            {
                case FilterValue.Expected:
                    _filterNames++;
                    _filterAllFlate &= flate;
                    _filterValue = FilterValue.Idle;
                    break;
                case FilterValue.InArray:
                    _filterNames++;
                    _filterAllFlate &= flate;
                    break;
            }
        }

        private void NoteKeyword()
        {
            var keyword = _keywordLength <= MaxKeywordLength ? _keyword.AsSpan(0, _keywordLength) : default;
            var afterDictionaryClose = _afterDictionaryClose;
            _afterDictionaryClose = false;

            // A number or a keyword as a filter's value (an indirect reference, a null) is not one this check reads.
            if (_filterValue == FilterValue.Expected)
            {
                _filterUnreadable = true;
                _filterValue = FilterValue.Idle;
            }
            else if (_filterValue == FilterValue.InArray)
                _filterUnreadable = true;

            if (Chars.IsObjKeyword(keyword) || keyword.SequenceEqual("endobj"u8)
                || keyword.SequenceEqual("endstream"u8) || keyword.SequenceEqual("trailer"u8))
            {
                // Inside a dictionary a reader takes the keyword as a value: ending the object here would forget it.
                if (_depth > 0)
                    Found.Unreadable = true;
                NewObject();
            }
            else if (keyword.SequenceEqual("stream"u8) && afterDictionaryClose)
            {
                // A stream's data follows the dictionary that begins its object, never one inside another.
                if (_depth > 0)
                    Found.Unreadable = true;
                _pendingObjectStream = _objectStreamKey ? ObjectStreamFilterOfDictionary() : null;
                _depth = 0;
                _state = State.StreamLineEnd;
            }
        }

        private ObjectStreamFilter ObjectStreamFilterOfDictionary()
        {
            // Exactly one filter, FlateDecode, with no parameters: anything else, no filter among it, is not read.
            if (_filterUnreadable || _decodeParms || _filterKeys != 1 || _filterNames != 1)
                return ObjectStreamFilter.Unreadable;
            return _filterAllFlate ? ObjectStreamFilter.Flate : ObjectStreamFilter.Unreadable;
        }

        private void StartStreamData(long bodyStart)
        {
            // One past the most is enough to call the file unreadable; the list grows no further.
            if (_pendingObjectStream is { } filter && ObjectStreams.Count <= MaxObjectStreams)
                ObjectStreams.Add(new ObjectStream(bodyStart, filter));
            _pendingObjectStream = null;
            _state = State.StreamData;
        }

        private void NewObject()
        {
            _depth = 0;
            _objectStreamKey = false;
            _filterKeys = 0;
            _filterNames = 0;
            _filterAllFlate = true;
            _filterUnreadable = false;
            _decodeParms = false;
            _filterValue = FilterValue.Idle;
        }
    }
}
