using System.Collections;
using System.Collections.Concurrent;
using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Modules.Records.Application.Abstractions.Audit;

namespace Modules.Records.Application.Common.Audit;

/// <summary>
/// Turns a request's own properties into the JSON criteria an audit row keeps (roadmap 1.4, D11). Only the request's
/// public properties are read, nested records included. A property marked <see cref="AuditRedactAttribute"/> is replaced
/// by a keyed token or by <c>"provided"</c>, and file content (<see cref="byte"/> arrays, streams) is never written, so
/// no identifier, secret or document reaches the audit trail (CJIS AU-3(3)).
/// </summary>
public static class AuditCriteria
{
    /// <summary>What a redacted value that was given is recorded as.</summary>
    public const string Provided = "provided";

    private const int MaxDepth = 3;
    private const int MaxItems = 50;
    private const int MaxStringLength = 200;
    private const int MaxJsonLength = 4000;

    private static readonly ConcurrentDictionary<Type, PropertyInfo[]> Properties = new();
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    /// <summary>The criteria of <paramref name="request"/> as JSON, redacted, bounded for the row (<see cref="Bound"/>).</summary>
    public static string Serialize(object request, IAuditIdentifierTokenizer tokenizer) =>
        Bound(SerializeFull(request, tokenizer));

    /// <summary>The criteria of <paramref name="request"/> as JSON, redacted, at any length.</summary>
    public static string SerializeFull(object request, IAuditIdentifierTokenizer tokenizer) =>
        JsonSerializer.Serialize(Walk(request, (redact, value) => Redact(redact, value, tokenizer), 0) ?? new Dictionary<string, object?>(), Json);

    /// <summary>
    /// The criteria at any length, each redacted value replaced by a keyed digest whose key lives only in this process,
    /// for telling two requests apart in memory (coalescing). Never written anywhere.
    /// </summary>
    public static string SerializeForComparison(object request) =>
        JsonSerializer.Serialize(Walk(request, static (_, value) => ComparisonDigest(value), 0) ?? new Dictionary<string, object?>(), Json);

    private static readonly byte[] ComparisonKey = RandomNumberGenerator.GetBytes(32);

    private static string ComparisonDigest(object value) =>
        Convert.ToHexString(HMACSHA256.HashData(ComparisonKey, Encoding.UTF8.GetBytes(
            Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty)));

    /// <summary>The criteria as the row keeps them: as they are, or a note of their length when they are too long.</summary>
    public static string Bound(string json) =>
        json.Length <= MaxJsonLength ? json : JsonSerializer.Serialize(new { Truncated = true, Length = json.Length }, Json);

    /// <summary>The public properties the criteria read for <paramref name="type"/>: what the coverage test checks.</summary>
    public static IReadOnlyList<PropertyInfo> PropertiesOf(Type type) => Properties.GetOrAdd(type, static t => t
        .GetProperties(BindingFlags.Public | BindingFlags.Instance)
        .Where(p => p.CanRead && p.GetIndexParameters().Length == 0 && p.Name != "EqualityContract")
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

    private static object? Walk(object? value, Func<AuditRedactAttribute, object, string> redactor, int depth)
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

        if (value is IEnumerable sequence)
        {
            var items = new List<object?>();
            foreach (var item in sequence)
            {
                if (items.Count == MaxItems)
                    break;
                items.Add(Walk(item, redactor, depth + 1));
            }
            return items;
        }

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

            var redact = property.GetCustomAttribute<AuditRedactAttribute>(inherit: true);
            result[property.Name] = redact is null
                ? Walk(propertyValue, redactor, depth + 1)
                : redactor(redact, propertyValue);
        }

        return result;
    }

    private static string Redact(AuditRedactAttribute redact, object value, IAuditIdentifierTokenizer tokenizer)
    {
        if (redact.Mask == AuditMask.Token && value is string text && !string.IsNullOrWhiteSpace(text))
            return tokenizer.Tokenize(redact.Identifier, text) ?? Provided;

        return Provided;
    }
}
