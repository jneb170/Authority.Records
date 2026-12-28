using System.IO.Compression;
using System.Text;

namespace Modules.Records.Application.Tests.Attachments;

/// <summary>
/// Writes ZIP files byte by byte (roadmap 1.8, D9), so that a test can have an entry's own header, the directory at the end
/// and the data disagree, which <see cref="ZipArchive"/> never writes.
/// </summary>
internal sealed class ZipSamples
{
    private readonly List<ZipSampleEntry> _entries = [];

    /// <summary>What the end of the directory says, for a test to change: the entries, the directory's size and its start.</summary>
    public Func<(int Count, uint Size, uint Start), (int Count, uint Size, uint Start)> End { get; init; } = end => end;

    /// <summary>The file's comment, which stands after everything else.</summary>
    public byte[] Comment { get; init; } = [];

    /// <summary>Bytes between the last entry and the directory.</summary>
    public byte[] BeforeDirectory { get; init; } = [];

    public ZipSamples Entry(ZipSampleEntry entry)
    {
        _entries.Add(entry);
        return this;
    }

    public ZipSamples Entry(string name, string text) => Entry(new ZipSampleEntry(name, Encoding.UTF8.GetBytes(text)));

    public byte[] Build()
    {
        using var bytes = new MemoryStream();
        using var writer = new BinaryWriter(bytes);
        using var directory = new MemoryStream();
        using var listing = new BinaryWriter(directory);
        foreach (var entry in _entries)
        {
            var data = entry.Stored ?? (entry.Method == 8 ? PdfSamples.Deflate(entry.Data) : entry.Data);
            var size = entry.Size ?? (uint)entry.Data.Length;
            var crc = Crc(entry.Data);
            var follows = (entry.Flags & 0x0008) != 0;
            writer.Write(entry.Before);
            var start = (uint)bytes.Position;

            var ownName = Encoding.UTF8.GetBytes(entry.OwnName ?? entry.Name);
            writer.Write(0x04034B50u);
            writer.Write((ushort)20);
            writer.Write((ushort)(entry.OwnFlags ?? entry.Flags));
            writer.Write((ushort)entry.Method);
            writer.Write(0u); // time and date
            writer.Write(follows ? 0 : crc);
            writer.Write(follows ? 0 : (uint)data.Length);
            writer.Write(entry.OwnSize ?? (follows ? 0 : size));
            writer.Write((ushort)ownName.Length);
            writer.Write((ushort)entry.Extra.Length);
            writer.Write(ownName);
            writer.Write(entry.Extra);
            writer.Write(data);
            if (follows)
            {
                if (entry.HasDescriptorSignature)
                    writer.Write(0x08074B50u);
                writer.Write(crc);
                if (entry.HasLongDescriptor)
                {
                    writer.Write((ulong)data.Length);
                    writer.Write((ulong)(entry.DescriptorSize ?? size));
                }
                else
                {
                    writer.Write((uint)data.Length);
                    writer.Write(entry.DescriptorSize ?? size);
                }
            }

            var name = Encoding.UTF8.GetBytes(entry.Name);
            listing.Write(0x02014B50u);
            listing.Write((ushort)20);
            listing.Write((ushort)20);
            listing.Write((ushort)entry.Flags);
            listing.Write((ushort)entry.Method);
            listing.Write(0u);
            listing.Write(crc);
            listing.Write((uint)data.Length);
            listing.Write(size);
            listing.Write((ushort)name.Length);
            listing.Write((ushort)entry.Extra.Length);
            listing.Write((ushort)0); // comment
            listing.Write((ushort)0); // volume
            listing.Write((ushort)0);
            listing.Write(0u);
            listing.Write(start);
            listing.Write(name);
            listing.Write(entry.Extra);
        }

        writer.Write(BeforeDirectory);
        var end = End((_entries.Count, (uint)directory.Length, (uint)bytes.Position));
        writer.Write(directory.ToArray());
        writer.Write(0x06054B50u);
        writer.Write(0u); // volumes
        writer.Write((ushort)end.Count);
        writer.Write((ushort)end.Count);
        writer.Write(end.Size);
        writer.Write(end.Start);
        writer.Write((ushort)Comment.Length);
        writer.Write(Comment);
        return bytes.ToArray();
    }

    private static uint Crc(byte[] data)
    {
        var crc = uint.MaxValue;
        foreach (var b in data)
        {
            crc ^= b;
            for (var bit = 0; bit < 8; bit++)
                crc = (crc >> 1) ^ (0xEDB88320u & (0u - (crc & 1)));
        }

        return ~crc;
    }
}

/// <summary>One entry of a <see cref="ZipSamples"/> file: ordinary, but for what a test sets.</summary>
internal sealed record ZipSampleEntry(string Name, byte[] Data)
{
    /// <summary>8 is Deflate, 0 stored as it is.</summary>
    public int Method { get; init; } = 8;

    /// <summary>Bit 3 (0x0008): the sizes follow the data.</summary>
    public int Flags { get; init; }

    /// <summary>The compressed bytes, where they are not <see cref="Data"/>'s.</summary>
    public byte[]? Stored { get; init; }

    /// <summary>The size the directory (and the entry's own header) gives, where it is not true.</summary>
    public uint? Size { get; init; }

    public byte[] Extra { get; init; } = [];

    /// <summary>Bytes in front of the entry that belong to none.</summary>
    public byte[] Before { get; init; } = [];

    /// <summary>What the entry's own header says, where it differs from the directory.</summary>
    public string? OwnName { get; init; }

    public int? OwnFlags { get; init; }

    public uint? OwnSize { get; init; }

    public bool HasDescriptorSignature { get; init; } = true;

    public bool HasLongDescriptor { get; init; }

    public uint? DescriptorSize { get; init; }
}
