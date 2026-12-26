using System.Buffers.Binary;

namespace Modules.Records.Application.Attachments;

/// <summary>
/// Tells a sound recording from its bytes (roadmap 1.8, D9): WAV and MP3, and M4A, whose container also holds video, so its
/// tracks are read and all must be sound (video is never taken, D1). Nothing is decoded. What cannot be told for sure is
/// not a recording, whatever the file is called.
/// </summary>
internal static class AudioFileCheck
{
    internal const string Mp3ContentType = "audio/mpeg";
    internal const string WavContentType = "audio/wav";
    internal const string M4aContentType = "audio/mp4";

    /// <summary>
    /// The container's brands a phone or a recorder writes for sound: Apple's own (<c>M4A</c>, and <c>M4B</c> for books), and
    /// the general MP4 ones Android's recorders use. The tracks decide, not the brand.
    /// </summary>
    private static readonly HashSet<string> Mp4Brands = new(StringComparer.Ordinal) { "M4A ", "M4B ", "mp41", "mp42", "isom", "iso2" };

    /// <summary>
    /// The kinds of track a sound file may hold, by what each track's handler says it is, with the formats its content may
    /// be in: sound, and beside it chapter titles, lyrics and timed notes. Players go by the format, so a video track that calls
    /// itself text is still one.
    /// </summary>
    private static readonly Dictionary<string, string[]> TrackFormats = new(StringComparer.Ordinal)
    {
        ["soun"] = ["mp4a", "alac", "samr", "sawb", "ac-3", "ec-3", "Opus", "fLaC"],
        ["text"] = ["text", "tx3g"],
        ["sbtl"] = ["tx3g"],
        ["meta"] = ["mebx", "mett", "metx"],
    };

    /// <summary>More boxes than a recording has at any one level: a long one cut in fragments has two for each few seconds.</summary>
    private const int MaxBoxes = 50_000;

    /// <summary>How far past its tag an MP3's first frame may be: some programs leave padding the tag does not count.</summary>
    private const int Mp3SearchBytes = 64 * 1024;

    /// <summary>More ID3 tags one after another than programs leave.</summary>
    private const int MaxId3Tags = 8;

    private const int Id3HeaderBytes = 10;

    /// <summary>The recording's content type, or null when the file is not one.</summary>
    public static async Task<string?> ContentTypeAsync(Stream content, ReadOnlyMemory<byte> head, CancellationToken cancellationToken)
    {
        if (head.Length >= 12 && head.Span.StartsWith("RIFF"u8) && head.Span.Slice(8, 4).SequenceEqual("WAVE"u8))
            return WavContentType;
        if (head.Length >= 12 && head.Span.Slice(4, 4).SequenceEqual("ftyp"u8))
            return Mp4Brands.Contains(Letters(head.Span[8..])) && await HoldsOnlySoundAsync(content, cancellationToken) ? M4aContentType : null;
        return await IsMp3Async(content, head, cancellationToken) ? Mp3ContentType : null;
    }

    /// <summary>
    /// Two MP3 frames in a row, each where the one before it ends: at the start of the file, or after its ID3 tags. One frame's
    /// marker alone is eleven bits, which many files hold by chance. Between a tag and the first frame there may be zeros and nothing
    /// else: a player that skips the tag takes what follows it for what it is, which could be a video.
    /// </summary>
    private static async Task<bool> IsMp3Async(Stream content, ReadOnlyMemory<byte> head, CancellationToken cancellationToken)
    {
        long start = 0;
        var tags = 0;
        var tagStart = new byte[Id3HeaderBytes];
        // A program that does not know the tag a file has puts its own before it.
        for (var next = Id3TagLength(head.Span); next is { } tag; tags++)
        {
            start += tag;
            if (start >= content.Length || tags == MaxId3Tags)
                return false;
            content.Position = start;
            var got = await content.ReadAtLeastAsync(tagStart, tagStart.Length, throwOnEndOfStream: false, cancellationToken);
            next = Id3TagLength(tagStart.AsSpan(0, got));
        }

        if (tags == 0 && FrameLength(head.Span) is null)
            return false;
        // The first frame may start at the end of the search and is at most 1,441 bytes, with the next one's header.
        var search = tags == 0 ? 1 : Mp3SearchBytes;
        var bytes = new byte[search + 1441 + 4];
        content.Position = start;
        var read = await content.ReadAtLeastAsync(bytes, bytes.Length, throwOnEndOfStream: false, cancellationToken);
        var i = bytes.AsSpan(0, read).IndexOfAnyExcept((byte)0);
        if (i < 0 || i >= search || FrameLength(bytes.AsSpan(i, read - i)) is not { } length)
            return false;
        var second = i + length;
        // The two share a version, a layer and a sampling rate.
        return second + 4 <= read && FrameLength(bytes.AsSpan(second, read - second)) is not null
            && (bytes[second + 1] & 0xFE) == (bytes[i + 1] & 0xFE) && (bytes[second + 2] & 0x0C) == (bytes[i + 2] & 0x0C);
    }

    /// <summary>The length of the ID3v2 tag that starts here, header and footer included, or null without a well-formed one.</summary>
    private static long? Id3TagLength(ReadOnlySpan<byte> head)
    {
        if (head.Length < Id3HeaderBytes || !head.StartsWith("ID3"u8) || head[3] is < 2 or > 4 || head[4] == 0xFF
            || ((head[6] | head[7] | head[8] | head[9]) & 0x80) != 0)
            return null;
        var size = (head[6] << 21) | (head[7] << 14) | (head[8] << 7) | head[9];
        var hasFooter = head[3] == 4 && (head[5] & 0x10) != 0;
        return size + (hasFooter ? 20 : 10);
    }

    private static readonly int[] KilobitsVersion1 = [0, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320];
    private static readonly int[] KilobitsVersion2 = [0, 8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 144, 160];
    private static readonly int[] SamplingRates = [44_100, 48_000, 32_000];

    /// <summary>The length of the MP3 frame whose four-byte header this is, or null when it is not one (or has no fixed length).</summary>
    private static int? FrameLength(ReadOnlySpan<byte> header)
    {
        if (header.Length < 4 || header[0] != 0xFF || (header[1] & 0xE0) != 0xE0)
            return null;
        // Version 2.5, (none), 2, 1; the layer bits 01 are Layer III, the third of MP3's name.
        int version = (header[1] >> 3) & 3, layer = (header[1] >> 1) & 3, bitrate = header[2] >> 4, rate = (header[2] >> 2) & 3;
        if (version == 1 || layer != 1 || bitrate is 0 or 15 || rate == 3)
            return null;
        var padding = (header[2] >> 1) & 1;
        var isVersion1 = version == 3;
        var sampling = SamplingRates[rate] >> (version switch { 3 => 0, 2 => 1, _ => 2 });
        var kilobits = (isVersion1 ? KilobitsVersion1 : KilobitsVersion2)[bitrate];
        return ((isVersion1 ? 144_000 : 72_000) * kilobits / sampling) + padding;
    }

    /// <summary>
    /// Whether the container's tracks are all sound, with at least one: the kind each track's handler names. Every box must
    /// fit the one it is in, and a track or a movie in the places players also look for one is refused: beside the movie, inside
    /// another box, at the start of space marked free, compressed, or in another file the movie refers to.
    /// </summary>
    private static async Task<bool> HoldsOnlySoundAsync(Stream content, CancellationToken cancellationToken)
    {
        if (await BoxesAsync(content, new Box(string.Empty, 0, 0, content.Length), null, cancellationToken) is not { } boxes
            || boxes.FindAll(b => MovieBoxes.Contains(b.Type)) is not [{ Type: "moov" } movie]
            || await BoxesAsync(content, movie, null, cancellationToken) is not { } parts
            || parts.Exists(b => b.Type != "trak" && MovieBoxes.Contains(b.Type)))
            return false;

        var hasSound = false;
        var known = new HashSet<long>();
        var start = new byte[12];
        foreach (var track in parts.Where(b => b.Type == "trak"))
        {
            if (await OnlyBoxAsync(content, track, "mdia", cancellationToken) is not { } media
                || await OnlyBoxAsync(content, media, "hdlr", cancellationToken) is not { } handler || handler.End - handler.Start < 12
                || await OnlyBoxAsync(content, media, "minf", cancellationToken) is not { } information
                || await OnlyBoxAsync(content, information, "stbl", cancellationToken) is not { } table
                || await OnlyBoxAsync(content, table, "stsd", cancellationToken) is not { } descriptions || descriptions.End - descriptions.Start < 8)
                return false;
            // Its version and flags, four bytes of the older format's, then the kind.
            content.Position = handler.Start;
            await content.ReadExactlyAsync(start, cancellationToken);
            var kind = Letters(start.AsSpan(8));
            // A version, a count, then a box for each format, called by its name.
            if (!TrackFormats.TryGetValue(kind, out var formats)
                || await BoxesAsync(content, descriptions with { Start = descriptions.Start + 8 }, null, cancellationToken) is not { Count: > 0 } used
                || used.Exists(f => !formats.Contains(f.Type)))
                return false;
            hasSound |= kind == "soun";
            known.Add(descriptions.TypeAt);
        }

        if (!hasSound)
            return false;
        var buffer = new byte[64 * 1024];
        foreach (var box in boxes.Where(b => b != movie).Concat(parts))
        {
            var hidesMovie = box.Type switch
            {
                // The sound itself, where no player looks for a movie.
                "mdat" => false,
                // What a program that edits the file leaves behind may be an old movie's tracks, which no player reads: only a whole movie counts.
                "free" or "skip" or "wide" => await StartsWithMovieAsync(content, box, cancellationToken),
                _ => await HoldsMovieAsync(content, box, known, buffer, cancellationToken),
            };
            if (hidesMovie)
                return false;
        }

        return true;
    }

    /// <summary>A movie and its tracks, and the boxes that lead to one: a compressed movie, one moved, or one in another file.</summary>
    private static readonly string[] MovieBoxes = ["moov", "trak", "cmov", "hoov", "rmra", "rmda"];

    /// <summary>
    /// What no movie plays without, wherever it is: the formats of a track's content, the data of a compressed movie, the address of one in
    /// another file.
    /// </summary>
    private static readonly byte[][] MovieContents = ["stsd"u8.ToArray(), "cmvd"u8.ToArray(), "rdrf"u8.ToArray()];

    /// <summary>Whether the first box inside this one is one of <see cref="MovieBoxes"/>, whatever length it says it has.</summary>
    private static async Task<bool> StartsWithMovieAsync(Stream content, Box box, CancellationToken cancellationToken)
    {
        if (box.End - box.Start < 8)
            return false;
        var type = new byte[4];
        content.Position = box.Start + 4;
        await content.ReadExactlyAsync(type, cancellationToken);
        return MovieBoxes.Contains(Letters(type));
    }

    /// <summary>
    /// Whether anything inside the box, at any depth, is called by one of the names in <see cref="MovieContents"/>, but the formats of the tracks
    /// that are known, or is a handler (<c>hdlr</c>) that calls its track video: some players go by the last one a track has, not by the one
    /// in its place. Players differ in which boxes they look into, and read on where a box says it is longer than the one it is in: so
    /// every byte is looked at, and no length. These names are looked for and not the movie's or the track's own, since a title may
    /// hold one of those ("Hoover", "soundtrak") and none of these.
    /// </summary>
    private static async Task<bool> HoldsMovieAsync(Stream content, Box box, HashSet<long> known, byte[] buffer, CancellationToken cancellationToken)
    {
        // A handler's name, its version and flags, four bytes of the older format's and the kind, less one byte: what the next piece needs of this one.
        const int kindAt = 12;
        const int overlap = kindAt + 4 - 1;
        var kept = 0;
        for (var position = box.Start; position < box.End;)
        {
            var count = (int)Math.Min(buffer.Length - kept, box.End - position);
            content.Position = position;
            await content.ReadExactlyAsync(buffer.AsMemory(kept, count), cancellationToken);
            position += count;
            var length = kept + count;
            if (HoldsOne(buffer.AsSpan(0, length), position - length))
                return true;
            kept = Math.Min(overlap, length);
            buffer.AsSpan(length - kept, kept).CopyTo(buffer);
        }

        return false;

        bool HoldsOne(ReadOnlySpan<byte> piece, long pieceStart)
        {
            foreach (var name in MovieContents)
            {
                for (var from = 0; piece[from..].IndexOf(name) is >= 0 and var next; from += next + 1)
                {
                    if (!known.Contains(pieceStart + from + next))
                        return true;
                }
            }

            for (var from = 0; piece[from..].IndexOf("hdlr"u8) is >= 0 and var next; from += next + 1)
            {
                if (piece[(from + next)..] is { Length: >= kindAt + 4 } handler && handler[kindAt..].StartsWith("vide"u8))
                    return true;
            }

            return false;
        }
    }

    /// <summary>A box: its type, where that is written, and where its inside starts and ends.</summary>
    private readonly record struct Box(string Type, long TypeAt, long Start, long End);

    /// <summary>The one box of a type inside another, or null where there is none, or more than one of which a player takes either.</summary>
    private static async Task<Box?> OnlyBoxAsync(Stream content, Box inside, string type, CancellationToken cancellationToken) =>
        await BoxesAsync(content, inside, type, cancellationToken) is [var only] ? only : null;

    /// <summary>
    /// The boxes of one type (or of any) inside another, which boxes must fill exactly; null when they do not.
    /// </summary>
    private static async Task<List<Box>?> BoxesAsync(Stream content, Box inside, string? type, CancellationToken cancellationToken)
    {
        var (_, _, start, end) = inside;
        var found = new List<Box>();
        var header = new byte[16];
        for (var boxes = 0; start < end; boxes++)
        {
            if (boxes == MaxBoxes || end - start < 8)
                return null;
            content.Position = start;
            var read = await content.ReadAtLeastAsync(header.AsMemory(0, (int)Math.Min(16, end - start)), 8, throwOnEndOfStream: false, cancellationToken);
            if (read < 8)
                return null;
            long size = BinaryPrimitives.ReadUInt32BigEndian(header);
            var headerBytes = 8;
            if (size == 1)
            {
                if (end - start < 16)
                    return null;
                await content.ReadExactlyAsync(header.AsMemory(read, 16 - read), cancellationToken);
                size = BinaryPrimitives.ReadInt64BigEndian(header.AsSpan(8));
                headerBytes = 16;
            }
            else if (size == 0 && end == content.Length)
            {
                // To the end of the file: allowed for the last box only.
                size = end - start;
            }

            if (size < headerBytes || size > end - start)
                return null;
            var name = Letters(header.AsSpan(4));
            if (type is null || name == type)
                found.Add(new Box(name, start + 4, start + headerBytes, start + size));
            start += size;
        }

        return found;
    }

    private static string Letters(ReadOnlySpan<byte> bytes) => System.Text.Encoding.Latin1.GetString(bytes[..4]);
}
