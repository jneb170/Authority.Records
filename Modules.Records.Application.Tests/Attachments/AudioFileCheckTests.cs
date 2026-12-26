using System.Buffers.Binary;
using System.Text;
using Modules.Records.Application.Attachments;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Tests.Attachments;

/// <summary>
/// What a sound recording is (roadmap 1.8, D9 and D1, PR 2b): WAV, MP3 with or without a tag, and an MP4 container whose
/// tracks are all sound. Video is never taken, whatever brand or name its file has.
/// </summary>
public sealed class AudioFileCheckTests
{
    [Fact]
    public async Task A_wav_is_taken() => await TakenAsync("audio/wav", "wav", Wav());

    [Theory]
    // MPEG 1 at 128 kbit/s and 44.1 kHz (417 bytes a frame), MPEG 2 at 24 kbit/s and 16 kHz, MPEG 2.5 at 16 kbit/s and 8 kHz.
    [InlineData(0xFFFB9064, 417)]
    [InlineData(0xFFF338C4, 108)]
    [InlineData(0xFFE328C4, 144)]
    public async Task An_mp3_is_taken_with_and_without_a_tag(uint header, int frameLength)
    {
        var sound = Mp3(header, frameLength);

        await TakenAsync("audio/mpeg", "mp3", sound);
        await TakenAsync("audio/mpeg", "mp3", [.. Id3(300), .. sound]);
        // Padding the tag does not count, and a tag past the first kilobyte (a cover picture).
        await TakenAsync("audio/mpeg", "mp3", [.. Id3(300), .. new byte[2_000], .. sound]);
        await TakenAsync("audio/mpeg", "mp3", [.. Id3(150_000), .. sound]);
        // A second tag, which a program put before the first.
        await TakenAsync("audio/mpeg", "mp3", [.. Id3(0), .. Id3(150_000), .. new byte[10], .. sound]);
        await TakenAsync("audio/mpeg", "mp3", [.. Id3(300), .. new byte[2_000], .. Id3(300), .. new byte[2_000], .. sound]);
        await TakenAsync("audio/mpeg", "mp3", [.. Enumerable.Repeat(Id3(0), 8).SelectMany(t => t), .. sound]);
    }

    [Fact]
    public async Task What_only_starts_like_an_mp3_is_not_one()
    {
        // One frame's marker is eleven bits; a tag says nothing of what follows it.
        await RefusedAsync([0xFF, 0xFB, 0x90, 0x64, .. new byte[4_096]]);
        await RefusedAsync(Mp3(0xFFFB9064, 417)[..417]);
        await RefusedAsync([.. Id3(300), .. new byte[4_096]]);
        await RefusedAsync(Id3(300));
        await RefusedAsync([.. Id3(300), .. new byte[100_000], .. Mp3(0xFFFB9064, 417)]);
        // Something else after the tag, with frames somewhere in it: a player skips the tag and plays the video.
        await RefusedAsync([.. Id3(0), .. FileType("isom"), .. Box("free", Mp3()), .. Box("moov", Track("vide"))]);
        await RefusedAsync([.. Id3(0), .. new byte[8], .. "RIFF"u8, .. Mp3()]);
        await RefusedAsync([.. Id3(0), .. "RIFF"u8, .. Id3(0), .. Mp3()]);
        await RefusedAsync([.. Id3(0), .. new byte[100_000], .. Id3(0), .. Mp3()]);
        await RefusedAsync([.. Enumerable.Repeat(Id3(0), 9).SelectMany(t => t), .. Mp3()]);
        // Layers I and II (an MP2), and the AAC stream whose marker is nearly the same.
        await RefusedAsync(Mp3(0xFFFD9064, 417));
        await RefusedAsync(Mp3(0xFFF15080, 417));
    }

    [Theory]
    [InlineData("M4A ")]
    [InlineData("M4B ")]
    // What Android's recorders write.
    [InlineData("mp42")]
    [InlineData("isom")]
    public async Task An_mp4_container_with_sound_alone_is_taken(string brand)
    {
        await TakenAsync("audio/mp4", "m4a", Mp4(brand, "soun"));
        await TakenAsync("audio/mp4", "m4a", Mp4(brand, "soun", "text"));
    }

    [Theory]
    [InlineData("M4A ", "soun", "vide")]
    [InlineData("M4A ", "vide")]
    [InlineData("M4A ", "vide", "soun")]
    [InlineData("mp42", "soun", "hint")]
    [InlineData("isom", "text")]
    [InlineData("M4A ")]
    // Another brand: QuickTime, a phone's video, an AVIF picture.
    [InlineData("qt  ", "soun")]
    [InlineData("M4V ", "soun")]
    [InlineData("3gp4", "soun")]
    [InlineData("avif", "soun")]
    public async Task An_mp4_container_with_anything_else_is_not(string brand, params string[] tracks) => await RefusedAsync(Mp4(brand, tracks));

    [Fact]
    public async Task A_video_track_that_calls_itself_something_else_is_known_by_its_format()
    {
        static byte[] Of(params byte[][] tracks) => [.. FileType("M4A "), .. Box("moov", [.. tracks.SelectMany(t => t)])];

        await TakenAsync("audio/mp4", "m4a", Of(Track("soun", "alac"), Track("text", "text")));
        foreach (var kind in new[] { "text", "meta", "sbtl", "soun" })
            await RefusedAsync(Of(Track("soun"), Track(kind, "avc1")));
        await RefusedAsync(Of(Track("soun", "mp4a", "hvc1")));
        await RefusedAsync(Of(Track("soun", [])));
    }

    [Fact]
    public async Task An_mp4_container_whose_boxes_can_be_read_two_ways_is_not_taken()
    {
        var good = Mp4("M4A ", "soun");
        // Two movies, of which a player takes one; one after an unused box is ordinary.
        await RefusedAsync([.. good, .. Box("moov", Track("vide"))]);
        await RefusedAsync([.. good, .. Box("moov", Track("soun"))]);
        await TakenAsync("audio/mp4", "m4a", [.. good, .. Box("free", new byte[100])]);
        // Bytes that no box holds, a box longer than the file, one shorter than its own header, and a track without its kind.
        await RefusedAsync([.. good, 0, 0, 0]);
        await RefusedAsync([.. good, 0, 0, 1, 0, .. "free"u8]);
        await RefusedAsync([.. good, 0, 0, 0, 4, .. "free"u8]);
        await RefusedAsync([.. FileType("M4A "), .. Box("moov", Box("trak", Box("mdia", [])))]);
        await RefusedAsync([.. FileType("M4A "), .. Box("moov", [.. Track("soun"), .. Box("trak", [])])]);
        // The last box may leave its length out, and a length may be written long.
        await TakenAsync("audio/mp4", "m4a", [.. good, 0, 0, 0, 0, .. "mdat"u8, .. new byte[50]]);
        await TakenAsync("audio/mp4", "m4a", [.. good, 0, 0, 0, 1, .. "mdat"u8, 0, 0, 0, 0, 0, 0, 0, 20, 1, 2, 3, 4]);
        await RefusedAsync([.. good, 0, 0, 0, 1, .. "mdat"u8, 0x80, 0, 0, 0, 0, 0, 0, 20, 1, 2, 3, 4]);
    }

    [Fact]
    public async Task A_track_or_a_movie_anywhere_a_player_looks_is_found()
    {
        var sound = Track("soun");
        var file = FileType("M4A ");
        await TakenAsync("audio/mp4", "m4a", [.. file, .. Box("free", new byte[32]), .. Box("free", []), .. Box("moov", sound)]);

        await RefusedAsync([.. file, .. Box("moov", sound), .. Track("vide")]);
        await RefusedAsync([.. file, .. Box("free", Box("moov", Track("vide"))), .. Box("moov", sound)]);
        foreach (var other in new[] { "cmov", "rmra", "rmda" })
            await RefusedAsync([.. file, .. Box("moov", [.. sound, .. Box(other, new byte[16])])]);
        await RefusedAsync([.. file, .. Box("hoov", Track("vide")), .. Box("moov", sound)]);
    }

    [Fact]
    public async Task A_movie_inside_another_box_is_found_at_any_depth()
    {
        var sound = Track("soun");
        var file = FileType("M4A ");
        var movie = Box("moov", Track("vide"));

        await RefusedAsync([.. file, .. Box("udta", movie), .. Box("moov", sound)]);
        await RefusedAsync([.. file, .. Box("moov", [.. Box("udta", movie), .. sound])]);
        await RefusedAsync([.. file, .. Box("moov", [.. sound, .. Box("udta", Box("meta", movie))])]);
        await RefusedAsync([.. file, .. Box("moov", [.. sound, .. Box("mvex", Track("vide"))])]);
        // Wherever the pieces the file is read in are cut.
        var formats = movie.AsSpan().IndexOf("stsd"u8);
        for (var before = 64 * 1024 - 8; before <= 64 * 1024 + 8; before++)
            await RefusedAsync([.. file, .. Box("moov", sound), .. Box("udta", [.. new byte[before - formats], .. movie])]);
    }

    [Fact]
    public async Task A_track_that_calls_itself_video_a_second_time_is_not_sound()
    {
        static byte[] Handler(string kind) => Box("hdlr", [.. new byte[8], .. Encoding.Latin1.GetBytes(kind), .. new byte[13]]);
        static byte[] Sound(byte[] inInformation, byte[] inFormat) => Box("trak", Box("mdia",
        [
            .. Handler("soun"),
            .. Box("minf", [.. inInformation, .. Box("stbl", Box("stsd", [0, 0, 0, 0, 0, 0, 0, 1, .. Box("mp4a", [.. new byte[28], .. inFormat])]))]),
        ]));

        var file = FileType("M4A ");
        await RefusedAsync([.. file, .. Box("moov", Sound(Handler("vide"), []))]);
        await RefusedAsync([.. file, .. Box("moov", Sound([], Handler("vide")))]);
        await RefusedAsync([.. file, .. Box("moov", [.. Track("soun"), .. Box("udta", Handler("vide"))])]);
        // Where the file is cut in pieces as it is read.
        for (var before = 64 * 1024 - 40; before <= 64 * 1024; before++)
            await RefusedAsync([.. file, .. Box("moov", Track("soun")), .. Box("udta", [.. new byte[before], .. Handler("vide")])]);
        // The ones that are there in ordinary files: where the sound's data is, and what the tags are.
        await TakenAsync("audio/mp4", "m4a", [.. file, .. Box("moov", [.. Sound(Handler("alis"), []), .. Box("udta", Handler("mdir"))])]);
    }

    [Theory]
    [InlineData(0xFFFFFFFF)]
    [InlineData(0x00FFFFFF)]
    [InlineData(0x20202020)]
    [InlineData(8)]
    [InlineData(0)]
    public async Task A_hidden_movie_is_found_whatever_length_it_says_it_has(uint length)
    {
        // Players read a box that says it is longer than the one it is in as far as that one goes.
        byte[] Lying(string type, byte[] content)
        {
            var box = Box(type, content);
            BinaryPrimitives.WriteUInt32BigEndian(box, length);
            return box;
        }

        var sound = Track("soun");
        var file = FileType("M4A ");
        var movie = Lying("moov", [.. Box("mvhd", new byte[100]), .. Lying("trak", Track("vide")[8..])]);

        await RefusedAsync([.. file, .. Box("moov", [.. sound, .. Box("udta", movie)])]);
        await RefusedAsync([.. file, .. Box("moov", sound), .. Box("udta", movie)]);
        await RefusedAsync([.. file, .. Box("moov", Box("trak", [.. sound[8..], .. Box("udta", movie)]))]);
        await RefusedAsync([.. file, .. Box("free", movie), .. Box("moov", sound)]);
        await RefusedAsync([.. file, .. Box("moov", [.. sound, .. Box("free", movie)])]);
        // A second list of formats for the track itself, a compressed movie, and one in another file.
        await RefusedAsync([.. file, .. Box("moov", Box("trak", [.. Box("udta", Lying("stsd", new byte[44])), .. sound[8..]]))]);
        await RefusedAsync([.. file, .. Box("moov", [.. sound, .. Box("udta", Lying("cmov", [.. Box("dcom", "zlib"u8.ToArray()), .. Lying("cmvd", new byte[40])]))])]);
        await RefusedAsync([.. file, .. Box("moov", [.. sound, .. Box("udta", Lying("rmra", Lying("rmda", Lying("rdrf", new byte[20]))))])]);
    }

    [Fact]
    public async Task A_name_like_a_movies_that_starts_none_is_no_movie()
    {
        var file = FileType("M4A ");
        // A title, the sound itself, and what an editor left of an old movie in space it marked free.
        foreach (var title in new[] { "DJ Smoove, soundtrak 1", "hoover statement", "trak 01", "moov" })
        {
            // As a recorder writes one: its kind, and four bytes of zeros for the language, just before the text.
            var tags = Box("meta", [0, 0, 0, 0, .. Box("ilst", Box("\u00A9nam", Box("data", [0, 0, 0, 1, 0, 0, 0, 0, .. Encoding.ASCII.GetBytes(title)])))]);
            await TakenAsync("audio/mp4", "m4a", [.. file, .. Box("moov", [.. Track("soun"), .. Box("udta", tags)])]);
        }

        await TakenAsync("audio/mp4", "m4a", [.. file, .. Box("mdat", Box("moov", Track("vide"))), .. Box("moov", Track("soun"))]);
        await TakenAsync("audio/mp4", "m4a", [.. file, .. Box("free", [.. Box("mvhd", new byte[100]), .. Track("soun")]), .. Box("moov", Track("soun"))]);
        // A track taken out by calling its box free.
        await TakenAsync("audio/mp4", "m4a", [.. file, .. Box("moov", [.. Track("soun"), .. Box("free", Track("vide")[8..])])]);
    }

    /// <summary>A second of silence at 8 kHz.</summary>
    internal static byte[] Wav()
    {
        var bytes = new byte[44 + 8_000];
        "RIFF"u8.CopyTo(bytes);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4), bytes.Length - 8);
        "WAVEfmt "u8.CopyTo(bytes.AsSpan(8));
        byte[] format = [16, 0, 0, 0, 1, 0, 1, 0, 0x40, 0x1F, 0, 0, 0x40, 0x1F, 0, 0, 1, 0, 8, 0];
        format.CopyTo(bytes, 16);
        "data"u8.CopyTo(bytes.AsSpan(36));
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(40), 8_000);
        bytes.AsSpan(44).Fill(0x80);
        return bytes;
    }

    /// <summary>Four frames with this header, each of the length it gives.</summary>
    internal static byte[] Mp3(uint header = 0xFFFB9064, int frameLength = 417)
    {
        var bytes = new byte[frameLength * 4];
        for (var i = 0; i < 4; i++)
            BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(i * frameLength), header);
        return bytes;
    }

    /// <summary>An ID3 tag of this many bytes after its ten-byte header, whose length is written seven bits to a byte.</summary>
    private static byte[] Id3(int length) =>
        [.. "ID3"u8, 3, 0, 0, (byte)((length >> 21) & 0x7F), (byte)((length >> 14) & 0x7F), (byte)((length >> 7) & 0x7F), (byte)(length & 0x7F), .. new byte[length]];

    /// <summary>An MP4 container with a track of each kind: "soun" is sound, "vide" video.</summary>
    internal static byte[] Mp4(string brand, params string[] tracks) =>
        [.. FileType(brand), .. Box("mdat", new byte[64]), .. Box("moov", [.. Box("mvhd", new byte[100]), .. tracks.SelectMany(Track)])];

    private static byte[] FileType(string brand) => Box("ftyp", [.. Encoding.Latin1.GetBytes(brand), 0, 0, 0, 0]);

    /// <summary>A track that says it is of a kind, whose content is in the format such a track has unless given.</summary>
    private static byte[] Track(string kind) => Track(kind, kind switch { "soun" => "mp4a", "vide" => "avc1", "text" => "tx3g", _ => "mebx" });

    private static byte[] Track(string kind, params string[] formats) =>
        Box("trak",
        [
            .. Box("tkhd", new byte[84]),
            .. Box("mdia",
            [
                .. Box("hdlr", [.. new byte[8], .. Encoding.Latin1.GetBytes(kind), .. new byte[13]]),
                .. Box("minf", Box("stbl", Box("stsd", [0, 0, 0, 0, 0, 0, 0, (byte)formats.Length, .. formats.SelectMany(f => Box(f, new byte[28]))]))),
            ]),
        ]);

    private static byte[] Box(string type, byte[] content)
    {
        var box = new byte[8 + content.Length];
        BinaryPrimitives.WriteInt32BigEndian(box, box.Length);
        Encoding.Latin1.GetBytes(type).CopyTo(box, 4);
        content.CopyTo(box, 8);
        return box;
    }

    private static async Task TakenAsync(string contentType, string extension, byte[] content)
    {
        var check = await CheckAsync(content);

        Assert.True(check.IsAccepted, check.Refusal.ToString());
        Assert.Equal((RecordFileKinds.Audio, contentType), (check.Kind, check.ContentType));
        Assert.Equal(extension, RecordFileKinds.DownloadExtension(contentType));
    }

    private static async Task RefusedAsync(byte[] content) =>
        Assert.Equal((RecordFileRefusal.NotARecordFile, (string?)null), await AnswerAsync(content));

    private static async Task<(RecordFileRefusal, string?)> AnswerAsync(byte[] content)
    {
        var check = await CheckAsync(content);
        return (check.Refusal, check.Kind);
    }

    private static Task<RecordFileCheck> CheckAsync(byte[] content) =>
        RecordFileTypes.CheckAsync(new MemoryStream(content, writable: false), RecordFileKinds.All, CancellationToken.None);
}
