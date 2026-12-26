using System.Text;
using System.Xml;

namespace Modules.Records.Application.Attachments;

/// <summary>
/// Reads one XML part of an office document in a small, fixed amount of memory, whatever the part holds (roadmap 1.8, D9).
/// <see cref="XmlReader"/> streams, but it keeps a whole tag, every open element and every distinct name, so a file of a
/// few megabytes that inflates to one huge attribute, a million nested elements or ten million different names would take
/// gigabytes. This bounds the three, and takes only what office programs write: well-formed XML in UTF-8, with no document
/// type (so no entities and nothing read from elsewhere).
/// </summary>
/// <remarks>
/// Anything else throws one of the exceptions <see cref="IsUnreadable"/> knows. UTF-16, which the packaging rules also
/// allow, is not taken: no office program is known to write it, and one encoding leaves no doubt about what was read.
/// </remarks>
internal sealed class BoundedXmlReader : IDisposable
{
    /// <summary>The longest tag (or run of comments) read at once, in characters: VML keeps a drawing's data in one attribute.</summary>
    internal const int MaxTagCharacters = 2 * 1024 * 1024;

    internal const int MaxDepth = 1_000;

    /// <summary>The most characters all the distinct names in one part may hold together: a real part has a few hundred names.</summary>
    internal const int MaxNameCharacters = 1024 * 1024;

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: true, throwOnInvalidBytes: true);

    private readonly MeteredReader _source;
    private readonly TextSeen? _seen;
    private readonly char[] _text = new char[4096];
    private bool _isAscii;

    /// <summary>Is given each piece of the part's text, in order.</summary>
    internal delegate void TextSeen(ReadOnlySpan<char> piece);

    /// <param name="part">The part, which is closed with the reader.</param>
    /// <param name="seen">Is given all the text there is, whoever reads it or skips it.</param>
    public BoundedXmlReader(Stream part, TextSeen? seen = null)
    {
        _seen = seen;
        _source = new MeteredReader(new StreamReader(part, StrictUtf8, detectEncodingFromByteOrderMarks: false));
        Xml = XmlReader.Create(_source, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            IgnoreComments = true,
            IgnoreProcessingInstructions = true,
            NameTable = new BoundedNameTable(),
            CloseInput = true,
        });
    }

    /// <summary>The reader itself, for what it stands on. Move it with <see cref="Read"/> and <see cref="ReadText"/> only.</summary>
    public XmlReader Xml { get; }

    /// <summary>Moves to the next node; false at the end of the part.</summary>
    public bool Read()
    {
        // What is left of a long text is skipped a piece at a time, so only a tag counts against the limit.
        while (Xml.CanReadValueChunk && Xml.NodeType is XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.Whitespace or XmlNodeType.SignificantWhitespace)
        {
            if (ReadText().IsEmpty)
                break;
        }

        _source.Allow(MaxTagCharacters);
        var isNode = Xml.Read();
        // Some libraries say US-ASCII, which UTF-8 reads the same as long as nothing else is in the part, from its first character on.
        if (_isAscii && _source.IsMoreThanAscii)
            throw new InvalidDataException("The XML is not in the encoding it says.");
        if (!isNode)
            return false;
        if (Xml.Depth > MaxDepth)
            throw new InvalidDataException("The XML is nested too deeply.");
        // The part was decoded as UTF-8; one that says it is anything else would be read differently by an office program.
        if (Xml.NodeType == XmlNodeType.XmlDeclaration && Xml.GetAttribute("encoding") is { } encoding)
        {
            _isAscii = encoding.Equals("us-ascii", StringComparison.OrdinalIgnoreCase);
            if (!_isAscii && !encoding.Equals("utf-8", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The XML is not in UTF-8.");
        }

        return true;
    }

    /// <summary>The next piece of the text the reader stands on, valid until the next call; empty at its end.</summary>
    public ReadOnlySpan<char> ReadText()
    {
        _source.Allow(MaxTagCharacters);
        ReadOnlySpan<char> piece = _text.AsSpan(0, Xml.ReadValueChunk(_text, 0, _text.Length));
        if (!piece.IsEmpty)
            _seen?.Invoke(piece);
        return piece;
    }

    /// <summary>Whether the exception says that the bytes are not what this check reads, rather than that reading them failed.</summary>
    public static bool IsUnreadable(Exception exception) =>
        exception is XmlException or InvalidDataException or DecoderFallbackException;

    public void Dispose() => Xml.Dispose();

    /// <summary>Counts the characters the XML reader takes, so one step of it can't take more than it is allowed.</summary>
    private sealed class MeteredReader(StreamReader inner) : TextReader
    {
        // Making the XML reader reads the start of the part.
        private int _allowed = MaxTagCharacters;

        /// <summary>Whether a character that US-ASCII does not have was read.</summary>
        public bool IsMoreThanAscii { get; private set; }

        public void Allow(int characters) => _allowed = characters;

        public override int Read(char[] buffer, int index, int count)
        {
            // As much as is asked for, not only what has been decoded: at each read, the XML reader starts a long closing tag again
            // from its beginning. One character over what is allowed is enough to refuse.
            var read = inner.ReadBlock(buffer, index, Math.Min(count, _allowed + 1));
            _allowed -= read;
            IsMoreThanAscii = IsMoreThanAscii || !Ascii.IsValid(buffer.AsSpan(index, read));
            if (_allowed < 0)
                throw new InvalidDataException("The XML holds a tag that is too long.");
            return read;
        }

        public override int Read() => throw new NotSupportedException();
        public override int Peek() => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                inner.Dispose();
            base.Dispose(disposing);
        }
    }

    /// <summary>A name table that refuses to grow without end.</summary>
    private sealed class BoundedNameTable : XmlNameTable
    {
        private readonly NameTable _names = new();
        private int _characters;

        public override string Add(char[] array, int offset, int length) =>
            _names.Get(array, offset, length) ?? Count(_names.Add(array, offset, length));

        public override string Add(string array) => _names.Get(array) ?? Count(_names.Add(array));
        public override string? Get(char[] array, int offset, int length) => _names.Get(array, offset, length);
        public override string? Get(string array) => _names.Get(array);

        private string Count(string added)
        {
            // Each costs a string and an entry, however short it is.
            _characters += added.Length + 32;
            return _characters <= MaxNameCharacters ? added : throw new InvalidDataException("The XML holds too many different names.");
        }
    }
}
