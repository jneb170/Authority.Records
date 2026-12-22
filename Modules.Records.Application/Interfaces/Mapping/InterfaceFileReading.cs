using Modules.Records.Application.Interfaces.Messages;

namespace Modules.Records.Application.Interfaces.Mapping;

/// <summary>The formats a file of items is read in (roadmap 1G.0 PR 4, "Inbound, step by step", step 1).</summary>
public enum InterfaceFileFormat
{
    /// <summary>Told from the file: <c>&lt;</c> first is XML, <c>{</c> or <c>[</c> JSON, anything else CSV.</summary>
    Unspecified = 0,
    Csv,
    Json,
    Xml,
}

/// <summary>
/// What a file reader accepts (PR 4, step 1): the file's size, the items and fields it may hold, a value's length and, for
/// JSON and XML, how deep it may nest. Fixed by the caller, never by the file.
/// </summary>
public sealed record InterfaceFileLimits(int MaxBytes, int MaxItems, int MaxFieldsPerItem, int MaxValueLength, int MaxDepth)
{
    /// <summary>A day's export (a file import, PR 5a): 4 MiB, 5,000 items, 200 fields an item, 10,000 characters a value, 16 deep.</summary>
    public static readonly InterfaceFileLimits Default = new(4 * 1024 * 1024, 5_000, 200, 10_000, 16);

    /// <summary>A mapping's sample (D32): 1 MiB and 1,000 items; a few items are enough to map.</summary>
    public static readonly InterfaceFileLimits Sample = Default with { MaxBytes = 1024 * 1024, MaxItems = 1_000 };
}

/// <summary>
/// Reads a file of items in CSV, JSON or XML into items of named fields (PR 4, step 1), for a connector that reads files and
/// for a mapping's sample. Its checks, before anything is read: within the size limit, not an archive (ZIP, gzip, 7-Zip, RAR,
/// bzip2, xz, tar), UTF-8 text with no byte that is not (a UTF-8 byte order mark is allowed; UTF-16 and UTF-32 are not), and
/// no NUL. XML is read with document types (DTDs) prohibited and no outside reference ever resolved; JSON to a fixed depth,
/// with no comments and no repeated name. Nothing in a file is run: a value starting with <c>=</c> is text.
/// </summary>
/// <remarks>
/// <para>
/// Shapes. CSV: a header row of field names, then one item a row, quoted per RFC 4180. JSON: an array of objects (one item
/// each), or one object (one item); a nested object's fields are named by their path (<c>caller.phone</c>) and an array's
/// by position (<c>units[0]</c>). XML: each child element of the root is an item, unless every child of the root is a plain
/// value, when the root is one item; an item's fields are named by their path below it, attributes as <c>@name</c>, and a
/// name repeated among siblings by position (<c>unit[1]</c>).
/// </para>
/// <para>
/// A file it cannot read comes back <see cref="InterfaceReading.Unreadable"/> with the reason in plain words, quoting
/// nothing of the file but a row or item number. It never throws for what a file holds, and logs nothing.
/// </para>
/// </remarks>
public interface IInterfaceFileReader
{
    /// <summary>Reads <paramref name="content"/> within <paramref name="limits"/>, in <paramref name="format"/> or the one told from it.</summary>
    InterfaceReading Read(ReadOnlyMemory<byte> content, InterfaceFileLimits limits, InterfaceFileFormat format = InterfaceFileFormat.Unspecified);
}
