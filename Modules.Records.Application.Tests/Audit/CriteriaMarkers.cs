using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Audit;

namespace Modules.Records.Application.Tests.Audit;

/// <summary>
/// Builds an instance of a request type with every string and date it can hold, at any depth and in any assembly, set to
/// a value of its own, and remembers which of those values must never reach the audit criteria as they are: those under
/// an identifier-named or <see cref="AuditRedactAttribute"/>-marked property, and those inside a type defined outside the
/// Application assembly (which the criteria cannot redact, so never walk).
/// </summary>
internal sealed class CriteriaMarkers
{
    private const int MaxDepth = 5;
    private static readonly Assembly Application = typeof(AuditCriteria).Assembly;
    private static readonly DateTime FirstDay = new(1900, 1, 1, 0, 0, 0, DateTimeKind.Unspecified);

    private int _next;

    /// <summary>Each value that must not appear, with the path of the property that held it.</summary>
    public List<(string Path, string Value)> Forbidden { get; } = [];

    /// <summary>What a free-text property holds besides its marker: an SSN and a phone number, typed as people type them.</summary>
    public const string TypedIdentifiers = " 212-55-1234 and (512) 555-0147";

    public object? Build(Type request) => Build(request, request.Name, depth: 0, forbidden: false);

    private object? Build(Type type, string path, int depth, bool forbidden, bool freeText = false)
    {
        var t = Nullable.GetUnderlyingType(type) ?? type;

        if (t == typeof(string))
        {
            // Fixed width and a terminator, so no marker is part of another.
            var marker = $"mk{++_next:D5}zq";
            if (forbidden)
                Forbidden.Add((path, marker));
            if (!freeText)
                return marker;

            // The text itself may be kept; the identifiers typed into it may not.
            Forbidden.Add((path, "212-55-1234"));
            Forbidden.Add((path, "555-0147"));
            return marker + TypedIdentifiers;
        }

        if (t == typeof(DateOnly) || t == typeof(DateTime) || t == typeof(DateTimeOffset))
        {
            var day = FirstDay.AddDays(++_next);
            if (forbidden)
                Forbidden.Add((path, day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));
            return t == typeof(DateOnly) ? DateOnly.FromDateTime(day)
                : t == typeof(DateTimeOffset) ? new DateTimeOffset(day, TimeSpan.Zero)
                : day;
        }

        if (t.IsEnum)
            return Enum.GetValues(t) is { Length: > 0 } values ? values.GetValue(0) : Activator.CreateInstance(t);
        if (t == typeof(Guid))
            return Guid.NewGuid();
        if (t == typeof(bool))
            return true;
        if (t.IsPrimitive || t == typeof(decimal) || t == typeof(TimeSpan) || t == typeof(TimeOnly))
            return Activator.CreateInstance(t);
        if (AuditCriteria.IsContent(t) || depth > MaxDepth)
            return null;

        if (typeof(IEnumerable).IsAssignableFrom(t))
            return Sequence(t, path, depth, forbidden);

        if (t.IsInterface || t.IsAbstract || t.IsPointer || t.ContainsGenericParameters)
            return null;

        object instance;
        try
        {
            instance = RuntimeHelpers.GetUninitializedObject(t);
        }
        catch (Exception)
        {
            return null;
        }

        // A type of another assembly, below the request, is never walked: nothing in it may come out.
        var foreign = depth > 0 && t.Assembly != Application;
        foreach (var property in t.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (!property.CanWrite || property.GetIndexParameters().Length > 0)
                continue;

            var redact = property.GetCustomAttribute<AuditRedactAttribute>(inherit: true);
            var masked = forbidden || foreign
                || (redact is not null && redact.Mask != AuditMask.FreeText)
                || AuditIdentifierNames.LooksLikeIdentifier(property.Name);
            var value = Build(property.PropertyType, $"{path}.{property.Name}", depth + 1, masked,
                freeText: redact?.Mask == AuditMask.FreeText);
            try
            {
                property.SetValue(instance, value);
            }
            catch (Exception)
            {
                // A setter with rules of its own; the property keeps its default.
            }
        }

        return instance;
    }

    private object? Sequence(Type t, string path, int depth, bool forbidden)
    {
        var element = t.IsArray
            ? t.GetElementType()
            : t.GetInterfaces().Append(t)
                .FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>))
                ?.GetGenericArguments()[0];
        if (element is null || (element.IsGenericType && element.GetGenericTypeDefinition() == typeof(KeyValuePair<,>)))
            return null;

        var item = Build(element, $"{path}[0]", depth + 1, forbidden);
        if (t.IsArray)
        {
            var array = Array.CreateInstance(element, 1);
            array.SetValue(item, 0);
            return array;
        }

        var listType = typeof(List<>).MakeGenericType(element);
        if (!t.IsAssignableFrom(listType))
            return null;
        var list = (IList)Activator.CreateInstance(listType)!;
        list.Add(item);
        return list;
    }
}
