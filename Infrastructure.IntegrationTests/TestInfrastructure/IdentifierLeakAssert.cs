using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Authority.Records.Testing;

/// <summary>
/// Asserts that an identifier (an SSN, a licence, FBI or phone number), or a fragment of one,
/// appears nowhere in a result, without failing at random on the ids, timestamps and tokens around it.
/// <para>
/// <c>Assert.DoesNotContain("1234", json)</c> fails now and then on its own: a random GUID holds
/// a given run of four digits about once in 4,500, and the seven fractional digits of a timestamp
/// about once in 2,500. So the JSON is walked instead. Every string and every number is checked,
/// and so is every property name (a value keyed by the identifier). Only a string that is wholly
/// a GUID (with or without its dashes), the Base64 form of 16 random bytes (a seeded
/// <c>RowVersion</c> is <c>Guid.NewGuid().ToByteArray()</c>) or an ISO 8601 timestamp is left
/// out, because no identifier can be one. GUIDs (dashed or compact, such as the one in a mugshot
/// URL) and timestamps inside a longer string are blanked before the rest of it is checked, when
/// no letter or digit touches them; a string that holds JSON (an audit payload, an outbox message)
/// is walked in turn. A W3C trace id (<c>00-</c>, 32 hex digits, 16 more, a two-digit flag: the <c>traceId</c> of a
/// problem-details answer) is left out and blanked the same way, since its span id is random hex of no other shape here.
/// </para>
/// <para>
/// A string that is wholly an audit identifier token (roadmap 1.4 PR 5b: <c>idt-</c>, eight letters naming its key, a
/// dash and twenty-four letters, all from sixteen consonants, <c>AuditIdentifierTokens</c>) is left out too, by its shape
/// as a whole value and never by the field it is in: a token is an HMAC, so it holds nothing of the identifier. It holds no
/// digit either, so a token inside scrubbed text (<c>[SSN:idt-…]</c>) is checked as the text around it is and can never
/// match a number's fragment; a string that is a token with anything added is checked in full.
/// </para>
/// <para>
/// Nothing is left out by field name, so a field added later is checked as soon as it exists. A
/// fixed value that happens to contain a fragment (a count of 3212 against area number 212) fails
/// on every run, not at random, and the message names its path: choose another test number then.
/// A number whose value is random (elapsed milliseconds, ticks) would fail at random again, as a
/// random string other than those shapes would: keep such values out of what is checked, or
/// teach this class their shape. Numbers are matched as written, so a fragment spelt as
/// <c>1.234e3</c> is not caught.
/// </para>
/// <para>
/// So is an HMAC-SHA256 as 64 lower-case hex digits (roadmap 1.11, D21: the keyed digest a custody event's change row carries),
/// whole or inside a longer string when no letter or digit touches it: it holds nothing of what it was made from, and a random
/// run of hex holds a given run of four digits as often as a GUID does.
/// </para>
/// <para>Also compiled into Modules.Records.Domain.Tests and Modules.Records.UI.Tests (a linked file in each).</para>
/// </summary>
public static class IdentifierLeakAssert
{
    // Dashed, or compact as Guid.ToString("N") writes it (mugshot URLs and storage paths).
    private const string GuidPattern = "[0-9A-Fa-f]{8}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{12}|[0-9A-Fa-f]{32}";
    private const string TimestampPattern = @"\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(?:\.\d{1,7})?(?:Z|[+-]\d{2}:\d{2})?";

    // An HMAC-SHA256 as lower-case hex (a custody digest). Before the GUID pattern: none of its 32-digit runs is a compact GUID.
    private const string MacPattern = "[0-9a-f]{64}";

    // Activity.Id in the W3C format, which ApiProblems writes as a problem's traceId. Before the GUID pattern in the
    // alternation below, so the whole of it is blanked and not only its 32-digit trace id.
    private const string TraceIdPattern = "00-[0-9a-f]{32}-[0-9a-f]{16}-[0-9a-f]{2}";

    private static readonly Regex WholeTimestamp = new($"^{TimestampPattern}$", RegexOptions.CultureInvariant);
    private static readonly Regex WholeTraceId = new($@"^{TraceIdPattern}\z", RegexOptions.CultureInvariant);

    // Kept here rather than read from AuditIdentifierTokens: this file is linked into a test project that does not
    // reference the Application layer. AuditIdentifierTokenTests checks the two agree.
    private static readonly Regex WholeIdentifierToken = new(
        @"^idt-[bcdfghjklmnpqrst]{8}-[bcdfghjklmnpqrst]{24}\z", RegexOptions.CultureInvariant);
    private static readonly Regex WholeMac = new($"^{MacPattern}\\z", RegexOptions.CultureInvariant);
    private static readonly Regex EmbeddedIdOrTimestamp = new(
        $@"(?<![0-9A-Za-z])(?:{TraceIdPattern}|{MacPattern}|{GuidPattern}|{TimestampPattern})(?![0-9A-Za-z])", RegexOptions.CultureInvariant);

    /// <summary>
    /// The forms a Social Security number can leak in: as written, its nine digits, its last four
    /// digits and its area number (the first three). Its group number (the middle two) is too short
    /// to look for without failing on unrelated digits, so a fragment that holds neither end, such
    /// as a masked <c>***-55-****</c> or the run <c>2551</c>, is not caught.
    /// </summary>
    public static string[] SsnFragments(string ssn)
    {
        var digits = new string(ssn.Where(char.IsAsciiDigit).ToArray());
        if (digits.Length != 9)
            throw new ArgumentException("A Social Security number has nine digits.", nameof(ssn));

        return new[] { ssn, digits, digits[^4..], digits[..3] }.Distinct().ToArray();
    }

    /// <summary>Fails if any fragment is in any value or property name of <paramref name="json"/>, as described on the class.</summary>
    public static void NotInJson(string json, params string[] fragments)
    {
        var found = new List<string>();
        using (var document = Parse(json))
            Walk(document.RootElement, "$", fragments, found);
        Fail(found);
    }

    /// <summary>
    /// Fails if any fragment is in <paramref name="text"/> once its GUIDs and ISO 8601 timestamps
    /// are blanked. For text that is not JSON, such as <c>ToString()</c> or an exception message.
    /// </summary>
    public static void NotInText(string text, params string[] fragments)
    {
        var found = new List<string>();
        Check(text, "text", fragments, found);
        Fail(found);
    }

    private static JsonDocument Parse(string json)
    {
        try
        {
            return JsonDocument.Parse(json);
        }
        catch (JsonException ex)
        {
            throw new ArgumentException("Not JSON; use NotInText for plain text.", nameof(json), ex);
        }
    }

    private static void Walk(JsonElement element, string path, string[] fragments, List<string> found)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    var propertyPath = $"{path}.{property.Name}";
                    CheckString(property.Name, $"{propertyPath} (the property name)", fragments, found);
                    Walk(property.Value, propertyPath, fragments, found);
                }
                break;

            case JsonValueKind.Array:
                var index = 0;
                foreach (var item in element.EnumerateArray())
                    Walk(item, $"{path}[{index++}]", fragments, found);
                break;

            case JsonValueKind.String:
                CheckString(element.GetString()!, path, fragments, found);
                break;

            case JsonValueKind.Number:
                // Checked as written, like any other text: a count or record number that holds a
                // fragment fails every run, which is deterministic and names the path.
                Check(element.GetRawText(), path, fragments, found);
                break;
        }
    }

    private static void CheckString(string value, string path, string[] fragments, List<string> found)
    {
        if (IsWholeGuidOrTimestamp(value))
            return;

        var trimmed = value.TrimStart();
        if (trimmed.StartsWith('{') || trimmed.StartsWith('['))
        {
            try
            {
                using var inner = JsonDocument.Parse(value);
                Walk(inner.RootElement, $"{path} (as JSON)", fragments, found);
                return;
            }
            catch (JsonException)
            {
                // Not JSON after all: checked as text below.
            }
        }

        Check(value, path, fragments, found);
    }

    private static bool IsWholeGuidOrTimestamp(string value) =>
        WholeIdentifierToken.IsMatch(value) ||
        WholeTraceId.IsMatch(value) ||
        WholeMac.IsMatch(value) ||
        Guid.TryParseExact(value, "D", out _) ||
        Guid.TryParseExact(value, "N", out _) ||
        IsBase64OfSixteenBytes(value) ||
        (WholeTimestamp.IsMatch(value) &&
         DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out _));

    private static bool IsBase64OfSixteenBytes(string value) =>
        value.Length == 24 && value.EndsWith("==", StringComparison.Ordinal) &&
        Convert.TryFromBase64String(value, new byte[16], out var written) && written == 16;

    private static void Check(string text, string path, string[] fragments, List<string> found)
    {
        var blanked = EmbeddedIdOrTimestamp.Replace(text, "<id-or-timestamp>");
        foreach (var fragment in fragments)
        {
            var at = blanked.IndexOf(fragment, StringComparison.OrdinalIgnoreCase);
            if (at < 0)
                continue;

            var start = Math.Max(0, at - 40);
            var length = Math.Min(blanked.Length - start, fragment.Length + 80);
            found.Add($"\"{fragment}\" at {path}: \"{blanked.Substring(start, length)}\"");
        }
    }

    private static void Fail(List<string> found)
    {
        if (found.Count > 0)
            Assert.Fail("An identifier or a fragment of one is in the result:\n" + string.Join("\n", found));
    }
}
