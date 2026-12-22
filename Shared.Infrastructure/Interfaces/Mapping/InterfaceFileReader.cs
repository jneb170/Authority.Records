using System.Text;
using System.Text.Json;
using System.Xml;
using Modules.Records.Application.Interfaces.Mapping;
using Modules.Records.Application.Interfaces.Messages;

namespace Shared.Infrastructure.Interfaces.Mapping;

/// <summary>
/// The CSV, JSON and XML readers behind <see cref="IInterfaceFileReader"/> (roadmap 1G.0 PR 4, "Inbound, step by step",
/// step 1). Each check comes before anything is parsed, and each refusal names the rule broken and, at most, a row or item
/// number: never a value, a field's name or a line of the file. Nothing is run, resolved or fetched.
/// </summary>
/// <remarks>
/// XML: <see cref="DtdProcessing.Prohibit"/>, so a document type declaration (and with it every entity, inside or outside)
/// stops the read and no entity can be declared (only the five predefined ones and character references are read); no
/// <see cref="XmlResolver"/>, so no outside reference is ever opened; the document's characters are capped. JSON: <see cref="JsonDocumentOptions.MaxDepth"/>, no comments, no trailing commas, and a
/// name repeated in one object refused. CSV: RFC 4180 quoting; the row count, field count and value length capped while it is
/// read, so a file is never split into more than the limits allow.
/// </remarks>
public sealed class InterfaceFileReader : IInterfaceFileReader
{
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>The first bytes of the archive and compressed formats refused (ZIP and its empty and spanned forms, gzip, 7-Zip, RAR, bzip2, xz, zstd).</summary>
    private static readonly byte[][] ArchiveSignatures =
    [
        [0x50, 0x4B, 0x03, 0x04], [0x50, 0x4B, 0x05, 0x06], [0x50, 0x4B, 0x07, 0x08],
        [0x1F, 0x8B],
        [0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C],
        [0x52, 0x61, 0x72, 0x21, 0x1A, 0x07],
        [0xFD, 0x37, 0x7A, 0x58, 0x5A, 0x00],
        [0x28, 0xB5, 0x2F, 0xFD],
    ];

    public InterfaceReading Read(ReadOnlyMemory<byte> content, InterfaceFileLimits limits, InterfaceFileFormat format = InterfaceFileFormat.Unspecified)
    {
        ArgumentNullException.ThrowIfNull(limits);
        if (content.Length == 0)
            return InterfaceReading.Unreadable("The file is empty.");
        if (content.Length > limits.MaxBytes)
            return InterfaceReading.Unreadable($"The file is larger than {limits.MaxBytes / 1024} KB.");

        var bytes = content.Span;
        if (IsArchive(bytes))
            return InterfaceReading.Unreadable("The file is an archive or compressed. Send the file itself, as text.");
        if (bytes.Length >= 2 && ((bytes[0] == 0xFF && bytes[1] == 0xFE) || (bytes[0] == 0xFE && bytes[1] == 0xFF)))
            return InterfaceReading.Unreadable("The file is in UTF-16 or UTF-32. Send it in UTF-8.");
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            bytes = bytes[3..];
        if (bytes.Contains((byte)0))
            return InterfaceReading.Unreadable("The file holds a NUL byte, so it is not text.");

        string text;
        try
        {
            text = StrictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return InterfaceReading.Unreadable("The file is not UTF-8 text.");
        }

        var chosen = format == InterfaceFileFormat.Unspecified ? Detect(text) : format;
        return chosen switch
        {
            InterfaceFileFormat.Csv => Csv.Read(text, limits),
            InterfaceFileFormat.Json => Json.Read(bytes.ToArray(), limits),
            InterfaceFileFormat.Xml => Xml.Read(text, limits),
            _ => InterfaceReading.Unreadable("The file is not in a format this server reads."),
        };
    }

    /// <summary>The format told from the first character that is not white space: <c>&lt;</c> XML, <c>{</c> or <c>[</c> JSON, else CSV.</summary>
    public static InterfaceFileFormat Detect(string text)
    {
        foreach (var c in text)
        {
            if (char.IsWhiteSpace(c))
                continue;
            return c switch
            {
                '<' => InterfaceFileFormat.Xml,
                '{' or '[' => InterfaceFileFormat.Json,
                _ => InterfaceFileFormat.Csv,
            };
        }
        return InterfaceFileFormat.Csv;
    }

    private static bool IsArchive(ReadOnlySpan<byte> bytes)
    {
        foreach (var signature in ArchiveSignatures)
            if (bytes.StartsWith(signature))
                return true;
        // bzip2: "BZh", the block size 1 to 9 and the first block's magic, so a CSV whose header starts "BZh" is still read.
        if (bytes.Length >= 10 && bytes.StartsWith("BZh"u8) && bytes[3] is >= (byte)'1' and <= (byte)'9' && bytes.Slice(4, 6).SequenceEqual("1AY&SY"u8))
            return true;
        // tar: "ustar" at offset 257.
        return bytes.Length > 262 && bytes.Slice(257, 5).SequenceEqual("ustar"u8);
    }

    /// <summary>Collects one item's fields within the limits; the first rule broken is the refusal.</summary>
    private sealed class ItemBuilder(InterfaceFileLimits limits, string where)
    {
        private readonly Dictionary<string, string?> _fields = new(StringComparer.Ordinal);

        private const int NameMax = Modules.Records.Domain.Entities.Interfaces.InterfaceMappingChange.FieldNameMaxLength;

        public string? Problem { get; private set; }

        /// <summary>
        /// The field path <paramref name="prefix"/>, <paramref name="separator"/>, <paramref name="part"/>; null once the item is
        /// refused, or (refusing it) when the path would pass the name limit. The length is checked before the text is joined,
        /// so a long name over many children costs one check each, not a long string each.
        /// </summary>
        public string? Path(string? prefix, string separator, string part)
        {
            if (Problem is not null)
                return null;
            var length = prefix is null ? part.Length : prefix.Length + separator.Length + part.Length;
            if (length > NameMax)
            {
                Problem = NameProblem;
                return null;
            }
            return prefix is null ? part : string.Concat(prefix, separator, part);
        }

        private string NameProblem => $"{where} has a field whose name is empty or over {NameMax} characters.";

        public void Add(string name, string? value)
        {
            if (Problem is not null)
                return;
            if (name.Length == 0 || name.Length > NameMax)
                Problem = NameProblem;
            else if (_fields.ContainsKey(name))
                Problem = $"{where} names a field twice.";
            else if (_fields.Count >= limits.MaxFieldsPerItem)
                Problem = $"{where} has more than {limits.MaxFieldsPerItem} fields.";
            else if (value is { Length: var length } && length > limits.MaxValueLength)
                Problem = $"{where} has a value over {limits.MaxValueLength} characters.";
            else
                _fields[name] = value;
        }

        public InterfaceReadItem Build() => new(_fields);
    }

    private static class Csv
    {
        public static InterfaceReading Read(string text, InterfaceFileLimits limits)
        {
            var rows = new List<List<string>>();
            var row = new List<string>();
            var field = new StringBuilder();
            var quoted = false;
            var fieldStarted = false;
            var i = 0;

            string? EndField()
            {
                if (field.Length > limits.MaxValueLength)
                    return $"Row {rows.Count + 1} has a value over {limits.MaxValueLength} characters.";
                if (row.Count >= limits.MaxFieldsPerItem)
                    return $"Row {rows.Count + 1} has more than {limits.MaxFieldsPerItem} fields.";
                row.Add(field.ToString());
                field.Clear();
                fieldStarted = false;
                return null;
            }

            string? EndRow()
            {
                if (EndField() is { } problem)
                    return problem;
                if (!(row.Count == 1 && row[0].Length == 0))
                {
                    if (rows.Count > limits.MaxItems)
                        return $"The file has more than {limits.MaxItems} rows.";
                    rows.Add(row);
                }
                row = [];
                return null;
            }

            while (i < text.Length)
            {
                var c = text[i];
                if (quoted)
                {
                    if (c == '"')
                    {
                        if (i + 1 < text.Length && text[i + 1] == '"')
                        {
                            field.Append('"');
                            i += 2;
                            continue;
                        }
                        quoted = false;
                        i++;
                        if (i < text.Length && text[i] is not (',' or '\r' or '\n'))
                            return InterfaceReading.Unreadable($"Row {rows.Count + 1} has text after a closing quote.");
                        continue;
                    }
                    field.Append(c);
                    if (field.Length > limits.MaxValueLength)
                        return InterfaceReading.Unreadable($"Row {rows.Count + 1} has a value over {limits.MaxValueLength} characters.");
                    i++;
                    continue;
                }

                switch (c)
                {
                    case '"' when !fieldStarted:
                        quoted = true;
                        fieldStarted = true;
                        i++;
                        break;
                    case '"':
                        return InterfaceReading.Unreadable($"Row {rows.Count + 1} has a quote inside a value that is not quoted.");
                    case ',':
                        if (EndField() is { } fieldProblem)
                            return InterfaceReading.Unreadable(fieldProblem);
                        i++;
                        break;
                    case '\r' or '\n':
                        if (EndRow() is { } rowProblem)
                            return InterfaceReading.Unreadable(rowProblem);
                        i += c == '\r' && i + 1 < text.Length && text[i + 1] == '\n' ? 2 : 1;
                        break;
                    default:
                        field.Append(c);
                        fieldStarted = true;
                        if (field.Length > limits.MaxValueLength)
                            return InterfaceReading.Unreadable($"Row {rows.Count + 1} has a value over {limits.MaxValueLength} characters.");
                        i++;
                        break;
                }
            }
            if (quoted)
                return InterfaceReading.Unreadable($"Row {rows.Count + 1} has a quote that is never closed.");
            if ((field.Length > 0 || row.Count > 0) && EndRow() is { } lastProblem)
                return InterfaceReading.Unreadable(lastProblem);

            if (rows.Count == 0)
                return InterfaceReading.Unreadable("The file has no header row.");
            var header = rows[0].Select(h => h.Trim()).ToList();
            if (header.Any(h => h.Length == 0))
                return InterfaceReading.Unreadable("The header row has a column with no name.");
            if (header.Distinct(StringComparer.Ordinal).Count() != header.Count)
                return InterfaceReading.Unreadable("The header row names a column twice.");
            if (rows.Count - 1 > limits.MaxItems)
                return InterfaceReading.Unreadable($"The file has more than {limits.MaxItems} rows.");

            var items = new List<InterfaceReadItem>(rows.Count - 1);
            for (var r = 1; r < rows.Count; r++)
            {
                if (rows[r].Count != header.Count)
                    return InterfaceReading.Unreadable($"Row {r + 1} has {rows[r].Count} values; the header has {header.Count}.");
                var item = new ItemBuilder(limits, $"Row {r + 1}");
                for (var f = 0; f < header.Count; f++)
                    item.Add(header[f], rows[r][f]);
                if (item.Problem is { } problem)
                    return InterfaceReading.Unreadable(problem);
                items.Add(item.Build());
            }
            return items.Count == 0 ? InterfaceReading.Unreadable("The file has a header row and no rows under it.") : InterfaceReading.Read(items);
        }
    }

    private static class Json
    {
        public static InterfaceReading Read(byte[] utf8, InterfaceFileLimits limits)
        {
            JsonDocument document;
            try
            {
                document = JsonDocument.Parse(utf8, new JsonDocumentOptions
                {
                    MaxDepth = limits.MaxDepth,
                    CommentHandling = JsonCommentHandling.Disallow,
                    AllowTrailingCommas = false,
                    AllowDuplicateProperties = false,
                });
            }
            catch (JsonException)
            {
                // The exception's message can quote the file: only the rule is said.
                return InterfaceReading.Unreadable($"The file is not JSON this server reads (well formed, at most {limits.MaxDepth} deep, no comments, no name repeated in one object).");
            }
            catch (InvalidOperationException)
            {
                // Comparing names for a repeat unescapes them: a name escaping half a surrogate pair (\ud800 alone) fails there.
                return InterfaceReading.Unreadable("The file holds an escape that is not a whole character.");
            }

            using (document)
            {
                var root = document.RootElement;
                IReadOnlyList<JsonElement> elements = root.ValueKind switch
                {
                    JsonValueKind.Array => root.EnumerateArray().ToList(),
                    JsonValueKind.Object => [root],
                    _ => [],
                };
                if (elements.Count == 0)
                    return InterfaceReading.Unreadable("The file holds no item: an array of objects, or one object.");
                if (elements.Count > limits.MaxItems)
                    return InterfaceReading.Unreadable($"The file has more than {limits.MaxItems} items.");

                var items = new List<InterfaceReadItem>(elements.Count);
                for (var n = 0; n < elements.Count; n++)
                {
                    if (elements[n].ValueKind != JsonValueKind.Object)
                        return InterfaceReading.Unreadable($"Item {n + 1} is not an object.");
                    var item = new ItemBuilder(limits, $"Item {n + 1}");
                    try
                    {
                        Flatten(elements[n], prefix: null, item);
                    }
                    catch (InvalidOperationException)
                    {
                        // A name or value escaping half of a surrogate pair (\ud800 alone) parses but has no UTF-16 text.
                        return InterfaceReading.Unreadable($"Item {n + 1} holds an escape that is not a whole character.");
                    }
                    if (item.Problem is { } problem)
                        return InterfaceReading.Unreadable(problem);
                    items.Add(item.Build());
                }
                return InterfaceReading.Read(items);
            }
        }

        private static void Flatten(JsonElement element, string? prefix, ItemBuilder item)
        {
            if (item.Problem is not null)
                return;
            switch (element.ValueKind)
            {
                case JsonValueKind.Object:
                    foreach (var property in element.EnumerateObject())
                    {
                        if (item.Path(prefix, ".", property.Name) is not { } name)
                            return;
                        Flatten(property.Value, name, item);
                    }
                    break;
                case JsonValueKind.Array:
                    var index = 0;
                    foreach (var value in element.EnumerateArray())
                    {
                        if (item.Path(prefix, string.Empty, $"[{index++}]") is not { } name)
                            return;
                        Flatten(value, name, item);
                    }
                    break;
                case JsonValueKind.String:
                    item.Add(prefix ?? string.Empty, element.GetString());
                    break;
                case JsonValueKind.Number:
                    item.Add(prefix ?? string.Empty, element.GetRawText());
                    break;
                case JsonValueKind.True or JsonValueKind.False:
                    item.Add(prefix ?? string.Empty, element.ValueKind == JsonValueKind.True ? "true" : "false");
                    break;
                default:
                    item.Add(prefix ?? string.Empty, null);
                    break;
            }
        }
    }

    private static class Xml
    {
        public static InterfaceReading Read(string text, InterfaceFileLimits limits)
        {
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = text.Length,
                IgnoreComments = true,
                IgnoreProcessingInstructions = true,
                IgnoreWhitespace = true,
                CloseInput = true,
            };

            System.Xml.Linq.XElement root;
            var reachedRoot = false;
            try
            {
                // First the reader alone, which knows each node's depth as it passes: a file nested past the limit is refused
                // before any tree is built, because building one costs more the deeper it goes. Then the tree, from the start.
                using (var reader = XmlReader.Create(new StringReader(text), settings))
                {
                    while (reader.Read())
                    {
                        if (reader.NodeType != XmlNodeType.Element)
                            continue;
                        reachedRoot = true;
                        if (reader.Depth >= limits.MaxDepth) // The root is at depth 0.
                            return InterfaceReading.Unreadable($"The file nests deeper than {limits.MaxDepth}.");
                    }
                }
                using var again = XmlReader.Create(new StringReader(text), settings);
                root = System.Xml.Linq.XElement.Load(again, System.Xml.Linq.LoadOptions.None);
            }
            catch (XmlException) when (!reachedRoot && text.Contains("<!DOCTYPE", StringComparison.Ordinal))
            {
                // A document type comes before the root, and the prohibited setting refuses it as it is met. Judged by the
                // file's own words, not the exception's message (which can be translated, and can quote the file).
                return InterfaceReading.Unreadable("The file declares a document type (DTD), which this server never reads.");
            }
            catch (XmlException)
            {
                return InterfaceReading.Unreadable("The file is not well-formed XML.");
            }

            // The root's children are the items when they are records of one kind: every child has the same name and at least
            // one has fields of its own (children or attributes). Otherwise the root is the one item and its children are
            // fields by path, so a header beside the records, or a nested part of one record, keeps its values.
            var children = root.Elements().ToList();
            IReadOnlyList<System.Xml.Linq.XElement> elements =
                children.Count > 0 && children.All(c => c.Name == children[0].Name) && children.Any(c => c.HasElements || c.HasAttributes)
                    ? children
                    : [root];
            if (elements.Count > limits.MaxItems)
                return InterfaceReading.Unreadable($"The file has more than {limits.MaxItems} items.");

            var items = new List<InterfaceReadItem>(elements.Count);
            for (var n = 0; n < elements.Count; n++)
            {
                var item = new ItemBuilder(limits, $"Item {n + 1}");
                foreach (var attribute in elements[n].Attributes().Where(a => !a.IsNamespaceDeclaration))
                {
                    if (item.Path("@", string.Empty, attribute.Name.LocalName) is not { } name)
                        break;
                    item.Add(name, attribute.Value);
                }
                // An item with no children of its own (<code id="1">routine</code>): its text is a field under its own name.
                if (!elements[n].HasElements && !elements[n].IsEmpty && item.Path(null, string.Empty, elements[n].Name.LocalName) is { } own)
                    item.Add(own, elements[n].Value);
                Flatten(elements[n], prefix: null, item);
                if (item.Problem is { } problem)
                    return InterfaceReading.Unreadable(problem);
                items.Add(item.Build());
            }
            return InterfaceReading.Read(items);
        }

        /// <summary>The children of <paramref name="parent"/> as fields named by their path; a name repeated among siblings by position.</summary>
        private static void Flatten(System.Xml.Linq.XElement parent, string? prefix, ItemBuilder item)
        {
            foreach (var group in parent.Elements().GroupBy(e => e.Name.LocalName, StringComparer.Ordinal))
            {
                if (item.Path(prefix, ".", group.Key) is not { } groupName)
                    return;
                var list = group.ToList();
                for (var n = 0; n < list.Count; n++)
                {
                    var element = list[n];
                    if ((list.Count > 1 ? item.Path(groupName, string.Empty, $"[{n}]") : groupName) is not { } name)
                        return;
                    foreach (var attribute in element.Attributes().Where(a => !a.IsNamespaceDeclaration))
                    {
                        if (item.Path(name, ".@", attribute.Name.LocalName) is not { } attributeName)
                            return;
                        item.Add(attributeName, attribute.Value);
                    }
                    if (element.HasElements)
                        Flatten(element, name, item);
                    else
                        item.Add(name, element.IsEmpty ? null : element.Value);
                    if (item.Problem is not null)
                        return;
                }
            }
        }
    }
}
