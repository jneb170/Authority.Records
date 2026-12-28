using System.Buffers;
using System.Text;

namespace Modules.Records.Application.Attachments;

/// <summary>
/// Reads a file that has no other signature as plain text (roadmap 1.8, D9): UTF-8 from start to end, holding nothing but
/// characters a person reads or a line, tab or page break, and not opening as markup, a script, RTF, PostScript or a web archive, which
/// another program would take for its own. It is stored and downloaded as text, never shown by the browser (D17).
/// </summary>
internal static class TextFileCheck
{
    internal enum Outcome
    {
        Text,

        /// <summary>Text by the look of it, in another encoding: UTF-16, or one of the older single-byte ones.</summary>
        OtherEncoding,

        NotText,
    }

    private const int ReadBufferBytes = 64 * 1024;

    /// <summary>How the files that are text to look at but another kind to a program begin, after any white space.</summary>
    private static readonly string[] OtherOpenings = ["<", "#!", "{\\rt", "%!", "MIME-Version:"];

    private static readonly int LongestOpening = OtherOpenings.Max(o => o.Length);

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public static async Task<Outcome> CheckAsync(Stream content, CancellationToken cancellationToken)
    {
        content.Position = 0;
        var bytes = ArrayPool<byte>.Shared.Rent(ReadBufferBytes);
        var characters = ArrayPool<char>.Shared.Rent(StrictUtf8.GetMaxCharCount(ReadBufferBytes));
        try
        {
            var decoder = StrictUtf8.GetDecoder();
            var opening = new StringBuilder();
            var isUtf8 = true;
            var isStart = true;
            int read;
            while ((read = await content.ReadAtLeastAsync(bytes.AsMemory(0, ReadBufferBytes), ReadBufferBytes, throwOnEndOfStream: false, cancellationToken)) > 0)
            {
                var piece = bytes.AsMemory(0, read);
                if (isStart && (piece.Span.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE]) || piece.Span.StartsWith((ReadOnlySpan<byte>)[0xFE, 0xFF])))
                    return Outcome.OtherEncoding;
                isStart = false;
                // No text encoding built on ASCII uses these bytes for anything else, so this holds whatever the encoding.
                if (HoldsControlByte(piece.Span))
                    return Outcome.NotText;
                if (!isUtf8)
                    continue;
                try
                {
                    var count = decoder.GetChars(piece.Span, characters, flush: false);
                    if (OpensAsAnotherKind(characters.AsSpan(0, count), opening))
                        return Outcome.NotText;
                }
                catch (DecoderFallbackException)
                {
                    isUtf8 = false;
                }
            }

            // A character cut short by the end of the file.
            if (isUtf8)
                decoder.GetChars([], characters, flush: true);
            return isUtf8 ? Outcome.Text : Outcome.OtherEncoding;
        }
        catch (DecoderFallbackException)
        {
            return Outcome.OtherEncoding;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(bytes);
            ArrayPool<char>.Shared.Return(characters);
        }
    }

    /// <summary>A control character other than a tab, a line feed, a carriage return or a form feed: NUL above all.</summary>
    private static bool HoldsControlByte(ReadOnlySpan<byte> bytes) => bytes.IndexOfAny(ControlBytes) >= 0;

    private static readonly SearchValues<byte> ControlBytes =
        SearchValues.Create([.. Enumerable.Range(0, 32).Except([9, 10, 12, 13]).Append(127).Select(b => (byte)b)]);

    /// <summary>
    /// Whether the text, past its byte-order mark and any white space or invisible mark, opens as one of
    /// <see cref="OtherOpenings"/>. <paramref name="opening"/> keeps the first characters found, across pieces.
    /// </summary>
    private static bool OpensAsAnotherKind(ReadOnlySpan<char> text, StringBuilder opening)
    {
        for (var i = 0; i < text.Length && opening.Length < LongestOpening; i++)
        {
            if (opening.Length > 0 || !IsBlank(text[i]))
                opening.Append(text[i]);
        }

        var start = opening.ToString();
        return Array.Exists(OtherOpenings, o => start.StartsWith(o, StringComparison.OrdinalIgnoreCase));

        static bool IsBlank(char c) =>
            char.IsWhiteSpace(c) || char.GetUnicodeCategory(c) is System.Globalization.UnicodeCategory.Format or System.Globalization.UnicodeCategory.Control;
    }
}
