using System.Buffers.Binary;
using System.IO.Compression;

namespace Modules.Records.Application.Attachments;

/// <summary>
/// The entries of a ZIP file, read strictly for the office document check (roadmap 1.8, D9): a ZIP can be read by its
/// directory at the end (as Word and Excel do) or by the header in front of each entry (as recovery and streaming tools
/// do), and a file made so the two disagree shows one thing to a check and another to a reader. So only a file with one
/// reading is taken: the directory ends the file, without a comment; the entries fill it from its first byte to the
/// directory with nothing between them; and each entry's own header says what the directory says. Anything a small office
/// document has no use for is refused too: encryption, ZIP64, more than one volume, any compression but Deflate, names
/// that are not plain ASCII part names, and two names that differ only in case.
/// </summary>
/// <remarks>
/// Nothing is written to disk and no more than the directory (<see cref="MaxDirectoryBytes"/>) is held in memory. The sizes
/// the directory declares are added up before anything is inflated, and <see cref="Open"/> gives exactly the declared bytes
/// of an entry or fails, so what the whole file may inflate to is settled by <see cref="Read"/>.
/// </remarks>
internal sealed class ZipPackage
{
    /// <summary>More entries than an office document holds (D9).</summary>
    internal const int MaxEntries = 10_000;

    /// <summary>The most a file's entries may inflate to together, or <see cref="MaxRatio"/> times the file, if less (D9).</summary>
    internal const long MaxInflatedTotal = 500L * 1024 * 1024;

    internal const int MaxRatio = 100;

    private const int MaxDirectoryBytes = 4 * 1024 * 1024;
    private const int MaxNameBytes = 512;

    private const uint LocalHeaderSignature = 0x04034B50;
    private const uint DirectoryHeaderSignature = 0x02014B50;
    private const uint DirectoryEndSignature = 0x06054B50;
    private const uint DataDescriptorSignature = 0x08074B50;
    private const int LocalHeaderBytes = 30;
    private const int DirectoryHeaderBytes = 46;
    private const int DirectoryEndBytes = 22;

    /// <summary>The flags an entry may have: the two that name Deflate's effort, sizes after the data, and UTF-8 names.</summary>
    private const int AllowedFlags = 0x0002 | 0x0004 | SizesFollowFlag | 0x0800;

    private const int SizesFollowFlag = 0x0008;

    /// <summary>Info-ZIP's extra field giving the entry a second name, which some tools prefer to the first.</summary>
    private const int UnicodePathExtra = 0x7075;

    private readonly Stream _content;

    private ZipPackage(Stream content, IReadOnlyList<Entry> entries, int listed)
    {
        _content = content;
        Entries = entries;
        ListedCount = listed;
    }

    /// <summary>The files in the package, in the order they are stored; folders are left out.</summary>
    public IReadOnlyList<Entry> Entries { get; }

    /// <summary>How many entries the directory lists, folders among them: what reading it took.</summary>
    public int ListedCount { get; }

    /// <summary>
    /// One file in the package.
    /// </summary>
    /// <param name="Name">Its part name without a leading slash ("word/document.xml"), printable ASCII.</param>
    /// <param name="DataStart">Where its data starts in the file.</param>
    /// <param name="StoredSize">How many bytes its data takes in the file.</param>
    /// <param name="Size">How many bytes it holds.</param>
    /// <param name="Deflated">Whether its data is compressed (Deflate) or stored as it is.</param>
    internal sealed record Entry(string Name, long DataStart, long StoredSize, long Size, bool Deflated);

    /// <summary>
    /// Reads the directory and every entry's own header. Throws <see cref="InvalidDataException"/> for a file with more than
    /// one reading, past a limit, or with something an office document has no use for.
    /// </summary>
    public static ZipPackage Read(Stream content, CancellationToken cancellationToken)
    {
        var length = content.Length;
        Require(length >= DirectoryEndBytes, "no directory");
        Span<byte> end = stackalloc byte[DirectoryEndBytes];
        ReadAt(content, length - DirectoryEndBytes, end);
        // The last bytes of the file, so there is no comment to hide a second directory in.
        Require(U32(end) == DirectoryEndSignature && U16(end[20..]) == 0, "the directory does not end the file");
        var count = U16(end[10..]);
        long directorySize = U32(end[12..]);
        long directoryStart = U32(end[16..]);
        Require(U16(end[4..]) == 0 && U16(end[6..]) == 0 && U16(end[8..]) == count, "more than one volume");
        Require(count is > 0 and <= MaxEntries && directorySize <= MaxDirectoryBytes, "too many entries");
        // A ZIP64 directory puts records of its own between the directory and its end, so it fails here too.
        Require(directoryStart + directorySize == length - DirectoryEndBytes, "the directory is not where it says");

        var directory = new byte[directorySize];
        ReadAt(content, directoryStart, directory);

        var stored = ReadDirectory(directory, count);
        var maxInflated = Math.Min(MaxInflatedTotal, length * MaxRatio);
        long inflated = 0;
        foreach (var entry in stored)
        {
            inflated += entry.Size;
            Require(inflated <= maxInflated, "inflates to too much");
        }

        // In the order they lie in the file, each must start where the one before it ended, and the last before the directory.
        stored.Sort((a, b) => a.HeaderStart.CompareTo(b.HeaderStart));
        Require(stored[^1].HeaderStart < directoryStart, "an entry is not where the directory says");
        var entries = new List<Entry>(stored.Count);
        long next = 0;
        for (var i = 0; i < stored.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var entry = stored[i];
            Require(entry.HeaderStart == next, "something lies between the entries");
            var following = i + 1 < stored.Count ? stored[i + 1].HeaderStart : directoryStart;
            var dataStart = CheckLocalHeader(content, entry, following);
            next = following;
            if (!entry.IsFolder)
                entries.Add(new Entry(entry.Name, dataStart, entry.StoredSize, entry.Size, entry.Deflated));
        }

        return new ZipPackage(content, entries, stored.Count);
    }

    /// <summary>
    /// The entry's bytes, inflated: a forward-only stream that ends after exactly <see cref="Entry.Size"/> bytes, or throws
    /// <see cref="InvalidDataException"/> when the data is more, less, not Deflate, or followed by bytes that are not its own.
    /// Entries are read one after another: they share the file's stream.
    /// </summary>
    public Stream Open(Entry entry) => new EntryStream(_content, entry);

    /// <summary>An entry as the directory lists it.</summary>
    private sealed record Listed(
        string Name, bool IsFolder, int Flags, int Method, uint Crc, long StoredSize, long Size, long HeaderStart)
    {
        public bool Deflated => Method == 8;
        public bool SizesFollow => (Flags & SizesFollowFlag) != 0;
    }

    private static List<Listed> ReadDirectory(ReadOnlySpan<byte> directory, int count)
    {
        var listed = new List<Listed>(count);
        var names = new HashSet<string>(count, StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < count; i++)
        {
            Require(directory.Length >= DirectoryHeaderBytes && U32(directory) == DirectoryHeaderSignature, "a directory entry is cut short");
            int flags = U16(directory[8..]), method = U16(directory[10..]);
            var crc = U32(directory[16..]);
            uint storedSize = U32(directory[20..]), size = U32(directory[24..]), headerStart = U32(directory[42..]);
            int nameLength = U16(directory[28..]), extraLength = U16(directory[30..]), commentLength = U16(directory[32..]);
            Require(directory.Length >= DirectoryHeaderBytes + nameLength + extraLength + commentLength, "a directory entry is cut short");
            Require((flags & ~AllowedFlags) == 0 && method is 0 or 8 && U16(directory[34..]) == 0, "an entry is encrypted, on another volume or not Deflate");
            // ZIP64 puts the real figures elsewhere; no file of at most 100 MB needs it.
            Require(storedSize != uint.MaxValue && size != uint.MaxValue && headerStart != uint.MaxValue, "ZIP64");
            Require(method == 8 || storedSize == size, "a stored entry has two sizes");
            Require(!HasSecondName(directory.Slice(DirectoryHeaderBytes + nameLength, extraLength)), "an entry has two names");

            var name = ReadName(directory.Slice(DirectoryHeaderBytes, nameLength));
            var isFolder = name.EndsWith('/');
            Require(!isFolder || size == 0, "a folder holds data");
            Require(names.Add(name), "two entries have one name");
            listed.Add(new Listed(name, isFolder, flags, method, crc, storedSize, size, headerStart));
            directory = directory[(DirectoryHeaderBytes + nameLength + extraLength + commentLength)..];
        }

        Require(directory.IsEmpty, "the directory holds more than its entries");
        return listed;
    }

    /// <summary>
    /// Checks that the entry's own header says what the directory says of it, and that its data, with the sizes written after
    /// it where the header leaves them out, ends exactly at <paramref name="following"/>. Answers where the data starts.
    /// </summary>
    private static long CheckLocalHeader(Stream content, Listed entry, long following)
    {
        Require(entry.HeaderStart + LocalHeaderBytes <= following, "an entry is cut short");
        Span<byte> header = stackalloc byte[LocalHeaderBytes];
        ReadAt(content, entry.HeaderStart, header);
        int nameLength = U16(header[26..]), extraLength = U16(header[28..]);
        var dataStart = entry.HeaderStart + LocalHeaderBytes + nameLength + extraLength;
        var dataEnd = dataStart + entry.StoredSize;
        Require(U32(header) == LocalHeaderSignature && U16(header[6..]) == entry.Flags && U16(header[8..]) == entry.Method
                && nameLength == entry.Name.Length && dataEnd <= following, "an entry's header differs from the directory");

        var nameAndExtra = new byte[nameLength + extraLength];
        ReadAt(content, entry.HeaderStart + LocalHeaderBytes, nameAndExtra);
        Require(ReadName(nameAndExtra.AsSpan(0, nameLength)) == entry.Name && !HasSecondName(nameAndExtra.AsSpan(nameLength)),
            "an entry's header names it differently");

        uint crc = U32(header[14..]), storedSize = U32(header[18..]), size = U32(header[22..]);
        if (!entry.SizesFollow)
        {
            Require(crc == entry.Crc && storedSize == entry.StoredSize && size == entry.Size && dataEnd == following,
                "an entry's header gives other sizes");
            return dataStart;
        }

        // Written as it was made: the header leaves the figures out (or fills some in) and they follow the data, with or
        // without a signature, in four or eight bytes each.
        Require((crc == 0 || crc == entry.Crc) && Leaves(storedSize, entry.StoredSize) && Leaves(size, entry.Size),
            "an entry's header gives other sizes");
        var descriptorLength = following - dataEnd;
        Require(descriptorLength is 12 or 16 or 20 or 24, "something lies between the entries");
        Span<byte> descriptor = stackalloc byte[24];
        descriptor = descriptor[..(int)descriptorLength];
        ReadAt(content, dataEnd, descriptor);
        if (descriptorLength is 16 or 24)
        {
            Require(U32(descriptor) == DataDescriptorSignature, "something lies between the entries");
            descriptor = descriptor[4..];
        }
        var (trailingStored, trailingSize) = descriptor.Length == 12
            ? (U32(descriptor[4..]), U32(descriptor[8..]))
            : ((long)U64(descriptor[4..]), (long)U64(descriptor[12..]));
        Require(U32(descriptor) == entry.Crc && trailingStored == entry.StoredSize && trailingSize == entry.Size,
            "an entry is followed by other sizes");
        return dataStart;

        static bool Leaves(uint inHeader, long listed) => inHeader is 0 or uint.MaxValue || inHeader == listed;
    }

    /// <summary>
    /// A part name (or a folder's, ending in a slash) as the packaging rules have it: printable ASCII, no backslash, no
    /// empty, <c>.</c> or <c>..</c> segment, no escape of a character that needs none (<c>%65</c> for <c>e</c>), which a
    /// reader may undo, and no square bracket but the content type list's, since <c>[0].piece</c> is a part in pieces.
    /// </summary>
    private static string ReadName(ReadOnlySpan<byte> bytes)
    {
        Require(bytes.Length is > 0 and <= MaxNameBytes && bytes.IndexOfAnyExceptInRange((byte)0x20, (byte)0x7E) < 0
                && !bytes.Contains((byte)'\\'), "an entry's name is not a part name");
        var name = System.Text.Encoding.ASCII.GetString(bytes);
        var path = name.EndsWith('/') ? name[..^1] : name;
        Require(path.Split('/').All(segment => segment.Length > 0 && segment.Trim('.').Length > 0), "an entry's name is not a part name");
        Require(name.Equals(OfficeDocumentCheck.ContentTypesName, StringComparison.OrdinalIgnoreCase) || name.IndexOfAny(['[', ']']) < 0,
            "an entry's name is not a part name");
        for (var i = name.IndexOf('%'); i >= 0; i = name.IndexOf('%', i + 1))
        {
            Require(i + 2 < name.Length && char.IsAsciiHexDigit(name[i + 1]) && char.IsAsciiHexDigit(name[i + 2]), "an entry's name is not a part name");
            var escaped = (char)Convert.ToByte(name.Substring(i + 1, 2), 16);
            Require(!char.IsAsciiLetterOrDigit(escaped) && escaped is not ('-' or '.' or '_' or '~' or '/' or '\\') && !char.IsControl(escaped),
                "an entry's name is not a part name");
        }

        return name;
    }

    private static bool HasSecondName(ReadOnlySpan<byte> extra)
    {
        while (extra.Length >= 4)
        {
            if (U16(extra) == UnicodePathExtra)
                return true;
            extra = extra[Math.Min(extra.Length, 4 + U16(extra[2..]))..];
        }

        return false;
    }

    private static void ReadAt(Stream content, long position, Span<byte> into)
    {
        content.Position = position;
        content.ReadExactly(into);
    }

    private static int U16(ReadOnlySpan<byte> bytes) => BinaryPrimitives.ReadUInt16LittleEndian(bytes);
    private static uint U32(ReadOnlySpan<byte> bytes) => BinaryPrimitives.ReadUInt32LittleEndian(bytes);
    private static ulong U64(ReadOnlySpan<byte> bytes) => BinaryPrimitives.ReadUInt64LittleEndian(bytes);

    private static void Require(bool holds, string otherwise)
    {
        if (!holds)
            throw new InvalidDataException($"The ZIP file can't be read one way only: {otherwise}.");
    }

    /// <summary>An entry's bytes: see <see cref="Open"/>.</summary>
    private sealed class EntryStream : ReadOnlyForwardStream
    {
        private readonly Entry _entry;
        private readonly StoredData _stored;
        private readonly Stream _bytes;
        private long _read;

        public EntryStream(Stream content, Entry entry)
        {
            _entry = entry;
            _stored = new StoredData(content, entry.DataStart, entry.StoredSize);
            _bytes = entry.Deflated ? new DeflateStream(_stored, CompressionMode.Decompress) : _stored;
        }

        public override int Read(Span<byte> buffer)
        {
            if (buffer.IsEmpty)
                return 0;
            // Never asks for more than one byte past the declared size, so a bomb is inflated no further than that.
            var read = _bytes.Read(buffer[..(int)Math.Min(buffer.Length, _entry.Size - _read + 1)]);
            _read += read;
            Require(_read <= _entry.Size, "an entry holds more than it says");
            if (read == 0)
                Require(_read == _entry.Size && _stored.IsAtEnd, "an entry holds less than it says, or is followed by other data");
            return read;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                _bytes.Dispose();
            base.Dispose(disposing);
        }
    }

    /// <summary>
    /// The bytes an entry takes in the file. The last few are handed out one at a time: Deflate marks its own end, and a
    /// decompressor reads ahead of it, so this is how data after that end, which the directory counts as the entry's, is told
    /// from data the decompressor needed.
    /// </summary>
    private sealed class StoredData(Stream content, long start, long length) : ReadOnlyForwardStream
    {
        private const int OneByOne = 32;

        private long _position;

        public bool IsAtEnd => _position == length;

        public override int Read(Span<byte> buffer)
        {
            var left = length - _position;
            if (left == 0 || buffer.IsEmpty)
                return 0;
            var want = left > OneByOne ? Math.Min(buffer.Length, left - OneByOne) : 1;
            content.Position = start + _position;
            var read = content.Read(buffer[..(int)want]);
            if (read == 0)
                throw new EndOfStreamException("The file ended inside an entry.");
            _position += read;
            return read;
        }
    }

    /// <summary>What the two streams above have in common: they are read once, from start to end.</summary>
    private abstract class ReadOnlyForwardStream : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public abstract override int Read(Span<byte> buffer);

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
