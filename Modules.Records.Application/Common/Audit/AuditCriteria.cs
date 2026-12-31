using System.Collections;
using System.Collections.Concurrent;
using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;

namespace Modules.Records.Application.Common.Audit;

/// <summary>
/// Turns a request's own properties into the JSON criteria an audit row keeps (roadmap 1.4, D11). Only the request's
/// public properties are read, nested records included. A property marked <see cref="AuditRedactAttribute"/> is replaced
/// by a keyed token or by <c>"provided"</c>, and file content (<see cref="byte"/> arrays, streams) is never written, so
/// no identifier, secret or document reaches the audit trail (CJIS AU-3(3)).
/// </summary>
/// <remarks>
/// Safe by construction, so a property nobody marked still cannot leak:
/// <list type="bullet">
/// <item>a nested value whose type is defined outside this assembly (a Domain record such as <c>PropertyItemDetails</c>)
/// is written as <see cref="NotRecorded"/>, never walked, because it cannot carry <see cref="AuditRedactAttribute"/>;</item>
/// <item>a value whose property name looks like an identifier (<see cref="AuditIdentifierNames"/>) is written as
/// <c>"provided"</c> even without the attribute. The coverage test still requires the attribute, so that whether it
/// is tokenized is chosen on purpose.</item>
/// </list>
/// </remarks>
public static partial class AuditCriteria
{
    /// <summary>What a redacted value that was given is recorded as.</summary>
    public const string Provided = "provided";

    /// <summary>What a value of a type the criteria cannot redact (one defined outside this assembly) is recorded as.</summary>
    public const string NotRecorded = "not recorded";

    /// <summary>The mask for an identifier-named property that carries no attribute: only that it was given.</summary>
    private static readonly AuditRedactAttribute UnmarkedIdentifier = new(AuditMask.Omit);

    /// <summary>
    /// The mask for a text property without <see cref="AuditRedactAttribute"/>, kept or not: scrubbed as typed text, so
    /// the criteria fail closed. <see cref="AuditKeepAttribute"/> says the value is a code or a sort key, but the caller
    /// sets it (over <c>/api/v1</c> too), and criteria are kept before validation runs, so it is scrubbed all the same.
    /// A real code never holds a nine- or ten-digit run, so nothing legitimate changes.
    /// </summary>
    private static readonly AuditRedactAttribute UnmarkedText = new(AuditMask.FreeText);

    private static readonly Assembly Own = typeof(AuditCriteria).Assembly;

    private const int MaxDepth = 3;
    private const int MaxItems = 50;
    private const int MaxStringLength = 200;
    private const int MaxJsonLength = 4000;

    private static readonly ConcurrentDictionary<Type, PropertyInfo[]> Properties = new();
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    /// <summary>
    /// The mask of a typed text property on a row whose typed text is withheld (<see cref="AuditScope.TypedCriteriaWithheld"/>,
    /// roadmap 1.14, D16): the whole text as its keyed token.
    /// </summary>
    private static readonly AuditRedactAttribute WithheldText = new(AuditMask.Token, AuditIdentifier.SearchTerm);

    /// <summary>The criteria of <paramref name="request"/> as JSON, redacted, bounded for the row (<see cref="Bound"/>).</summary>
    /// <param name="withholdTypedText">
    /// The request showed a victim's true name behind a pseudonym (<see cref="AuditScope.TypedCriteriaWithheld"/>): each
    /// property of typed text (<see cref="AuditMask.FreeText"/>, or text marked neither way) is written as its keyed token
    /// (<see cref="AuditIdentifier.SearchTerm"/>) instead of readable. A code (<see cref="AuditKeepAttribute"/>) stays as it is.
    /// </param>
    public static string Serialize(object request, IAuditIdentifierTokenizer tokenizer, bool withholdTypedText = false) =>
        Bound(SerializeFull(request, tokenizer, withholdTypedText));

    /// <summary>The criteria of <paramref name="request"/> as JSON, redacted, at any length.</summary>
    /// <param name="withholdTypedText">As <see cref="Serialize"/>.</param>
    public static string SerializeFull(object request, IAuditIdentifierTokenizer tokenizer, bool withholdTypedText = false) =>
        JsonSerializer.Serialize(Walk(request, (redact, value) => value is not string && value is IEnumerable<string?> texts
                ? RedactEach(redact, texts, tokenizer)
                : Redact(redact, value, tokenizer), 0, static _ => NotRecorded, withholdTypedText)
            ?? new Dictionary<string, object?>(), Json);

    /// <summary>
    /// The criteria at any length, each redacted value replaced by a keyed digest whose key lives only in this process,
    /// for telling two requests apart in memory (coalescing). Never written anywhere.
    /// </summary>
    public static string SerializeForComparison(object request) =>
        // A value the row cannot show still tells two requests apart, by its digest.
        JsonSerializer.Serialize(Walk(request, static (_, value) => ComparisonDigest(value), 0,
                static value => ForeignDigest(value))
            ?? new Dictionary<string, object?>(), Json);

    /// <summary>The mask for an argument named like an e-mail address: its keyed token, as a request's would be.</summary>
    private static readonly AuditRedactAttribute EmailToken = new(AuditMask.Token, AuditIdentifier.Email);

    /// <summary>The mask for an argument named like a phone number (an account's): its keyed token (1.4 PR 5b).</summary>
    private static readonly AuditRedactAttribute PhoneToken = new(AuditMask.Token, AuditIdentifier.Phone);

    /// <summary>
    /// The arguments of a call made outside MediatR (an administration service, D15) as criteria, by name, under the
    /// same rules as a request's properties. An argument named like an identifier or a secret (a password, an e-mail
    /// address) is masked: an e-mail address or a phone number as its token, anything else as "provided". Text is scrubbed as typed text, since an argument carries no attribute to say otherwise. A
    /// value of any type but text, a number, an id, a date, a flag, or a list of those is "not recorded".
    /// </summary>
    public static string SerializeArguments(IEnumerable<(string Name, object? Value)> arguments, IAuditIdentifierTokenizer tokenizer)
    {
        var result = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (name, value) in arguments)
        {
            if (string.IsNullOrEmpty(name) || value is null || value is string { Length: 0 } || IsContent(value.GetType()))
                continue;

            var key = char.ToUpperInvariant(name[0]) + name[1..];
            if (AuditIdentifierNames.LooksLikeIdentifier(key))
            {
                var mask = key.Contains("Email", StringComparison.OrdinalIgnoreCase) ? EmailToken
                    : key.Contains("Phone", StringComparison.OrdinalIgnoreCase) ? PhoneToken
                    : UnmarkedIdentifier;
                result[key] = value is not string && value is IEnumerable<string?> many
                    ? RedactEach(mask, many, tokenizer)
                    : Redact(mask, value, tokenizer);
                continue;
            }

            result[key] = value switch
            {
                string text => ScrubAndCut(text, tokenizer),
                IEnumerable<string?> texts => RedactEach(UnmarkedText, texts, tokenizer),
                Enum choice => choice.ToString(),
                _ when IsScalar(value.GetType()) => value,
                IEnumerable sequence => sequence.Cast<object?>().Take(MaxItems)
                    .Select(item => item is null ? null
                        : item is Enum e ? e.ToString()
                        : IsScalar(item.GetType()) ? item
                        : NotRecorded)
                    .ToList(),
                _ => NotRecorded,
            };
        }

        return Bound(JsonSerializer.Serialize(result, Json));
    }

    /// <summary>
    /// The arguments of a call made outside MediatR, each as a keyed digest whose key lives only in this process, for
    /// telling two calls apart in memory (coalescing an administration service's reads, D18). Never written anywhere.
    /// </summary>
    public static string SerializeArgumentsForComparison(IEnumerable<(string Name, object? Value)> arguments)
    {
        var result = new SortedDictionary<string, string?>(StringComparer.Ordinal);
        foreach (var (name, value) in arguments)
            // A scalar by its value; anything else (a list, an object) by its JSON, never by its type's name alone,
            // which would make two different values one.
            result[name ?? string.Empty] = value is null ? null : IsScalar(value.GetType()) ? ComparisonDigest(value) : ForeignDigest(value);
        return JsonSerializer.Serialize(result, Json);
    }

    private static readonly byte[] ComparisonKey = RandomNumberGenerator.GetBytes(32);

    private static string ForeignDigest(object value)
    {
        try
        {
            return ComparisonDigest(JsonSerializer.Serialize(value, value.GetType(), Json));
        }
        catch (Exception exception) when (exception is NotSupportedException or JsonException or InvalidOperationException)
        {
            return ComparisonDigest(value.GetType().FullName ?? NotRecorded);
        }
    }

    // A list is digested by its items: by its type name alone, two lists that differ would read as one.
    private static string ComparisonDigest(object value) =>
        Convert.ToHexString(HMACSHA256.HashData(ComparisonKey, Encoding.UTF8.GetBytes(
            value is IEnumerable and not string
                ? JsonSerializer.Serialize(value, value.GetType(), Json)
                : Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty)));

    /// <summary>The criteria as the row keeps them: as they are, or a note of their length when they are too long.</summary>
    public static string Bound(string json) =>
        json.Length <= MaxJsonLength ? json : JsonSerializer.Serialize(new { Truncated = true, Length = json.Length }, Json);

    /// <summary>
    /// The public properties the criteria read for <paramref name="type"/>: what the coverage test checks. Not a request's
    /// <see cref="ITargetsRecords.Targets"/> (roadmap 1.3, PR 5), which repeats the ids its own properties carry for the
    /// scope check and is not something the user asked for.
    /// </summary>
    public static IReadOnlyList<PropertyInfo> PropertiesOf(Type type) => Properties.GetOrAdd(type, static t => t
        .GetProperties(BindingFlags.Public | BindingFlags.Instance)
        .Where(p => p.CanRead && p.GetIndexParameters().Length == 0 && p.Name != "EqualityContract")
        .Where(p => !(p.Name == nameof(ITargetsRecords.Targets) && typeof(ITargetsRecords).IsAssignableFrom(t)))
        .ToArray());

    /// <summary>True for a type the criteria never write: file content.</summary>
    public static bool IsContent(Type type) =>
        type == typeof(byte[]) || typeof(Stream).IsAssignableFrom(type) || type == typeof(ReadOnlyMemory<byte>) || type == typeof(Memory<byte>);

    /// <summary>True for a value written as it is, not walked into.</summary>
    public static bool IsScalar(Type type)
    {
        var t = Nullable.GetUnderlyingType(type) ?? type;
        return t.IsPrimitive || t.IsEnum || t == typeof(string) || t == typeof(decimal) || t == typeof(Guid)
            || t == typeof(DateTime) || t == typeof(DateTimeOffset) || t == typeof(DateOnly) || t == typeof(TimeOnly)
            || t == typeof(TimeSpan);
    }

    private static object? Walk(
        object? value, Func<AuditRedactAttribute, object, object> redactor, int depth, Func<object, string> foreign, bool withholdTypedText = false)
    {
        if (value is null)
            return null;

        var type = value.GetType();
        if (IsContent(type))
            return null;

        if (IsScalar(type))
            return value is string s && s.Length > MaxStringLength ? s[..MaxStringLength] + "…" : value is Enum e ? e.ToString() : value;

        if (depth >= MaxDepth)
            return null;

        // Below the request itself (whose properties the coverage test checks), only this assembly's types are walked.
        if (depth > 0 && value is not IEnumerable && type.Assembly != Own)
            return foreign(value);

        if (value is IEnumerable sequence)
        {
            var items = new List<object?>();
            foreach (var item in sequence)
            {
                if (items.Count == MaxItems)
                    break;
                items.Add(Walk(item, redactor, depth + 1, foreign, withholdTypedText));
            }
            return items;
        }

        // A container's properties are written as deep as the container itself (AuditContainerAttribute).
        var next = IsContainer(type) ? depth : depth + 1;
        var result = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var property in PropertiesOf(type))
        {
            if (IsContent(property.PropertyType))
                continue;

            object? propertyValue;
            try
            {
                propertyValue = property.GetValue(value);
            }
            catch (TargetInvocationException)
            {
                continue;
            }

            if (propertyValue is null || propertyValue is string { Length: 0 })
                continue;

            // A kind a sibling's identifier is tokenized under (KindFrom): written as the kind it names, never as sent, so an
            // identifier sent in its place (a licence or plate number, an e-mail address) never reaches the row in clear.
            if (KindSourcesOf(type).Contains(property.Name))
            {
                result[property.Name] = KindName(propertyValue);
                continue;
            }

            var redact = property.GetCustomAttribute<AuditRedactAttribute>(inherit: true)
                ?? (MaskedByName(property) ? UnmarkedIdentifier : null)
                ?? (HoldsText(property.PropertyType) ? UnmarkedText : null);
            if (redact is { KindFrom: { } kindFrom })
                redact = ChosenKind(value, type, redact, kindFrom);
            // Typed text on a row that showed a protected true name (D16): its token only. Text marked neither way fails
            // closed with it; a code the request keeps (AuditKeep) stays as it is.
            if (withholdTypedText && redact is { Mask: AuditMask.FreeText }
                && (!ReferenceEquals(redact, UnmarkedText) || !property.IsDefined(typeof(AuditKeepAttribute), inherit: true)))
                redact = WithheldText;
            result[property.Name] = redact is null
                ? Walk(propertyValue, redactor, next, foreign, withholdTypedText)
                : redactor(redact, propertyValue);
        }

        return result;
    }

    private static readonly ConcurrentDictionary<AuditIdentifier, AuditRedactAttribute> ChosenTokens = new();

    private static readonly ConcurrentDictionary<Type, HashSet<string>> KindSources = new();

    /// <summary>The properties of <paramref name="type"/> that another names as its kind (<see cref="AuditRedactAttribute.KindFrom"/>).</summary>
    private static HashSet<string> KindSourcesOf(Type type) => KindSources.GetOrAdd(type, static t => PropertiesOf(t)
        .Select(p => p.GetCustomAttribute<AuditRedactAttribute>(inherit: true)?.KindFrom)
        .OfType<string>()
        .ToHashSet(StringComparer.Ordinal));

    /// <summary>
    /// A chosen kind as the enumeration names it (<c>SocialSecurityNumber</c>, whatever its letter case as sent), or
    /// "provided" when it names no kind: a number or anything else sent there is not kept.
    /// </summary>
    private static string KindName(object value) => value switch
    {
        AuditIdentifier identifier when Enum.IsDefined(identifier) => identifier.ToString(),
        string name when Enum.GetNames<AuditIdentifier>()
            .FirstOrDefault(n => string.Equals(n, name.Trim(), StringComparison.OrdinalIgnoreCase)) is { } named => named,
        _ => Provided,
    };

    /// <summary>
    /// The mask of a value whose kind the caller chose (<see cref="AuditRedactAttribute.KindFrom"/>, roadmap 1.4 PR 6b2): a
    /// token under that kind when it is one the identifier lookup takes, "provided" otherwise. Read from the request as sent,
    /// before validation, so a kind the validator will refuse never makes a token.
    /// </summary>
    private static AuditRedactAttribute ChosenKind(object owner, Type type, AuditRedactAttribute redact, string kindFrom)
    {
        if (redact.Mask != AuditMask.Token)
            return redact;

        object? chosen;
        try
        {
            chosen = type.GetProperty(kindFrom, BindingFlags.Public | BindingFlags.Instance)?.GetValue(owner);
        }
        catch (TargetInvocationException)
        {
            chosen = null;
        }

        AuditIdentifier? kind = chosen switch
        {
            AuditIdentifier identifier when AuditIdentifierLookups.Kinds.Contains(identifier) => identifier,
            string name when AuditIdentifierLookups.TryParseKind(name, out var named) => named,
            _ => null,
        };
        return kind is { } k ? ChosenTokens.GetOrAdd(k, static k => new AuditRedactAttribute(AuditMask.Token, k)) : UnmarkedIdentifier;
    }

    /// <summary>
    /// True for a type of this assembly marked <see cref="AuditContainerAttribute"/>: its properties cost no level of the
    /// criteria's depth.
    /// </summary>
    public static bool IsContainer(Type type) => type.Assembly == Own && type.IsDefined(typeof(AuditContainerAttribute), inherit: false);

    /// <summary>True for text, or a list of text: what a user could have typed into.</summary>
    public static bool HoldsText(Type type)
    {
        var t = Nullable.GetUnderlyingType(type) ?? type;
        if (t == typeof(string))
            return true;
        return typeof(IEnumerable<string>).IsAssignableFrom(t);
    }

    /// <summary>
    /// True for a property masked by its name alone: one named like an identifier, holding text, a date, a number or a
    /// list of them. A flag, an id or a code (<c>EmailConfirmed</c> is a flag) says nothing about a person.
    /// </summary>
    public static bool MaskedByName(PropertyInfo property)
    {
        if (!AuditIdentifierNames.LooksLikeIdentifier(property.Name))
            return false;

        var type = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
        if (type != typeof(string) && typeof(IEnumerable).IsAssignableFrom(type))
            type = (type.IsArray ? type.GetElementType() : type.GetGenericArguments().FirstOrDefault()) ?? typeof(object);
        type = Nullable.GetUnderlyingType(type) ?? type;
        return type != typeof(bool) && type != typeof(Guid) && !type.IsEnum;
    }

    /// <summary>
    /// An identifier of a domain event as its change row keeps it, by the rule a request's is masked by: its token under
    /// <paramref name="kind"/>, or "provided" when it has no kind (<see cref="AuditIdentifierNames.KindOf"/>).
    /// </summary>
    public static string MaskIdentifier(AuditIdentifier kind, object value, IAuditIdentifierTokenizer tokenizer) =>
        Redact(kind == AuditIdentifier.None ? UnmarkedIdentifier : ChosenTokens.GetOrAdd(kind, static k => new AuditRedactAttribute(AuditMask.Token, k)),
            value, tokenizer);

    private static string Redact(AuditRedactAttribute redact, object value, IAuditIdentifierTokenizer tokenizer)
    {
        var text = value switch
        {
            string s => s,
            DateOnly date => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            DateTime date => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            DateTimeOffset date => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            _ => null,
        };
        if (redact.Mask == AuditMask.Token && !string.IsNullOrWhiteSpace(text))
            return tokenizer.Tokenize(redact.Identifier, text) ?? Provided;
        if (redact.Mask == AuditMask.FreeText && value is string typed)
            return ScrubAndCut(typed, tokenizer);

        return Provided;
    }

    /// <summary>A redacted list of text keeps its shape: each item masked on its own, as many as the criteria keep.</summary>
    private static object RedactEach(AuditRedactAttribute redact, IEnumerable<string?> values, IAuditIdentifierTokenizer tokenizer) =>
        values.Take(MaxItems).Select(v => string.IsNullOrEmpty(v) ? (object?)v : Redact(redact, v, tokenizer)).ToList();

    private static string ScrubAndCut(string typed, IAuditIdentifierTokenizer tokenizer)
    {
        // An id written as text (a user id, as Guid.ToString writes it) is kept: its last group can hold a ten-digit run
        // that is not a phone number. Only that hyphenated form: 32 bare hex characters are scrubbed like any text. Kept too is a report's choice
        // of an agency's layer, whose id says which it was (roadmap 1.12): the whole text must be one.
        if (Guid.TryParseExact(typed, "D", out _) || Reports.Standard.ReportAreaLayer.IdOf(typed) is not null)
            return typed;

        // Scrubbed whole, then cut: a cut first could leave most of a run that crossed it.
        var kept = ScrubFreeText(typed, tokenizer);
        return kept.Length > MaxStringLength ? CutBeforeToken(kept, MaxStringLength) + "…" : kept;
    }

    /// <summary>
    /// The first <paramref name="length"/> characters of scrubbed text, or fewer: a cut that would fall inside a run's
    /// replacement (<c>[SSN:idt-…]</c>, <c>[PHONE]</c>) falls before it instead, so no token is ever kept in part, where no
    /// search could match it (1.4 PR 5b).
    /// </summary>
    internal static string CutBeforeToken(string scrubbed, int length)
    {
        if (scrubbed.Length <= length)
            return scrubbed;

        var open = scrubbed.LastIndexOf('[', length - 1);
        if (open >= 0 && scrubbed.IndexOf(']', open) is var close && close >= length
            && ReplacedRun().IsMatch(scrubbed.AsSpan(open, close - open + 1)))
            return scrubbed[..open];
        return scrubbed[..length];
    }

    /// <summary>What <see cref="ScrubFreeText"/> puts in place of a run: its label, and its token when there is a key.</summary>
    [GeneratedRegex(@"^\[(?:SSN|PHONE)(?::idt-[bcdfghjklmnpqrst]{8}-[bcdfghjklmnpqrst]{24})?\]$", RegexOptions.CultureInvariant)]
    private static partial Regex ReplacedRun();

    /// <summary>
    /// Typed search text with every SSN-shaped and phone-shaped run replaced by its token (<see cref="AuditMask.FreeText"/>).
    /// SSN shapes go first, so a bare nine-digit run is an SSN even where it might be a record number.
    /// </summary>
    public static string ScrubFreeText(string text, IAuditIdentifierTokenizer tokenizer) =>
        // One pass, so a token put in for one run is never read as another.
        IdentifierShape().Replace(text, m =>
        {
            // Any decimal digit (full-width, Arabic-Indic) counts, as the pattern's \d does, so the token is the number's.
            var digits = string.Concat(m.Value.Where(char.IsDigit).Select(c => (char)('0' + CharUnicodeInfo.GetDecimalDigitValue(c))));
            var (kind, label) = m.Groups["ssn"].Success
                ? (AuditIdentifier.SocialSecurityNumber, "SSN")
                : (AuditIdentifier.Phone, "PHONE");
            if (kind == AuditIdentifier.Phone && digits.Length == 11)
                digits = digits[1..];
            return tokenizer.Tokenize(kind, digits) is { } token ? $"[{label}:{token}]" : $"[{label}]";
        });

    // An SSN (3-2-4 with a separator between each group, or nine bare digits) is tried before a phone number at each
    // place. A separator is any dash (en dash, non-breaking hyphen), any space (no-break space), a dot or a slash: what
    // a number copied from a PDF or an e-mail signature carries.
    [GeneratedRegex(
        @"(?<!\d)(?:(?<ssn>\d{3}[\p{Pd}\p{Zs}./]\d{2}[\p{Pd}\p{Zs}./]\d{4}|\d{9})|(?<phone>(?:\+?1[\p{Pd}\p{Zs}./]?)?(?:\(\d{3}\)|\d{3})[\p{Pd}\p{Zs}./]?\d{3}[\p{Pd}\p{Zs}./]?\d{4}))(?!\d)",
        RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture)]
    private static partial Regex IdentifierShape();
}
