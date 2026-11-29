using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Outbox;

namespace Infrastructure.IntegrationTests.Outbox;

/// <summary>
/// Every domain event goes into the outbox as JSON and comes back from it for the processor's later delivery. A property
/// the serializer writes but cannot set again (a non-public setter without <c>[JsonInclude]</c>, a constructor parameter
/// named differently from its property) comes back empty, and a handler that reads it works on the immediate dispatch
/// and silently does less on the redelivery. So each event type, with a value in every property, is put through an
/// <see cref="OutboxMessage"/> and read back as the processor reads it, and every public property must come back as it
/// went in.
/// </summary>
public sealed class DomainEventRoundTripTests
{
    private static readonly DomainEventTypeRegistry Registry = new(typeof(IDomainEvent).Assembly);

    public static TheoryData<string> EventTypes()
    {
        var data = new TheoryData<string>();
        foreach (var type in ConcreteEventTypes())
            data.Add(type.AssemblyQualifiedName!);
        return data;
    }

    [Theory]
    [MemberData(nameof(EventTypes))]
    public void Every_property_of_a_domain_event_survives_the_outbox(string typeName)
    {
        var type = Type.GetType(typeName, throwOnError: true)!;
        // A flag has only two values, so the event goes through once per bit of a flag's position: every flag is true
        // in some pass, and no two flags of an event agree in all of them.
        for (var pass = 0; pass < Samples.FlagPasses; pass++)
        {
            var samples = new Samples(pass);
            var sent = (IDomainEvent)samples.Of(type, depth: 0)!;
            Assert.True(samples.Flags < 1 << Samples.FlagPasses,
                $"{type.Name} has more flags than {Samples.FlagPasses} passes tell apart: raise {nameof(Samples.FlagPasses)}");

            var message = new OutboxMessage(sent, Guid.NewGuid());
            // As OutboxProcessor reads it back.
            Assert.True(Registry.TryGet(message.Type, out var stored), $"the registry resolves {type.Name}");
            var received = JsonSerializer.Deserialize(message.Content, stored!)!;

            var lost = type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(p => p.GetIndexParameters().Length == 0 && p.Name != "EqualityContract")
                .Where(p => JsonSerializer.Serialize(p.GetValue(sent), p.PropertyType)
                            != JsonSerializer.Serialize(p.GetValue(received), p.PropertyType))
                .Select(p => p.Name)
                .ToList();
            Assert.True(lost.Count == 0, $"{type.Name} loses {string.Join(", ", lost)} through the outbox");
        }
    }

    [Fact]
    public void The_round_trip_covers_every_domain_event_type()
    {
        // A guard on the test itself: it finds the event types, and closes every generic one over a record type.
        Assert.True(ConcreteEventTypes().Count() > 100);
        Assert.Empty(EventDefinitions().Where(t => t.IsGenericTypeDefinition && Close(t) is null).Select(t => t.Name));
    }

    private static IEnumerable<Type> EventDefinitions() => typeof(IDomainEvent).Assembly.GetTypes()
        .Where(t => typeof(IDomainEvent).IsAssignableFrom(t) && t is { IsAbstract: false, IsClass: true });

    private static IEnumerable<Type> ConcreteEventTypes() => EventDefinitions()
        .Select(t => t.IsGenericTypeDefinition ? Close(t) : t)
        .Where(t => t is not null)
        .Select(t => t!)
        .OrderBy(t => t.FullName, StringComparer.Ordinal);

    /// <summary>A generic event closed over a record type its constraints accept, as the aggregates raise it.</summary>
    private static Type? Close(Type definition)
    {
        foreach (var candidate in new[] { typeof(Incident), typeof(Name), typeof(Arrest), typeof(Citation) })
        {
            try
            {
                return definition.MakeGenericType(Enumerable.Repeat(candidate, definition.GetGenericArguments().Length).ToArray());
            }
            catch (ArgumentException)
            {
                // A constraint this record type does not meet: try the next.
            }
        }
        return null;
    }

    /// <summary>
    /// Values that are not their type's default, so a property that comes back empty shows, and each different from
    /// the last, so a constructor that puts one parameter into another property of the same type shows too. A flag
    /// gets both over the passes.
    /// </summary>
    private sealed class Samples(int pass)
    {
        /// <summary>How many times an event is sent, which tells apart up to 2^passes - 1 flags of one event.</summary>
        public const int FlagPasses = 3;

        private int _next;

        /// <summary>How many flags were given a value.</summary>
        public int Flags { get; private set; }

        public object? Of(Type type, int depth)
        {
            if (Nullable.GetUnderlyingType(type) is { } underlying)
                return Of(underlying, depth);
            if (type == typeof(string)) return $"sample-{++_next}";
            if (type == typeof(Guid)) return new Guid(++_next, 0x4b5a, 0x4968, 0x87, 0x76, 0x65, 0x54, 0x43, 0x32, 0x21, 0x10);
            // The bit for this pass of the flag's position (from 1), so the passes together give each flag its own
            // pattern, never all false.
            if (type == typeof(bool)) return ((++Flags >> pass) & 1) == 1;
            if (type == typeof(DateTime)) return new DateTime(2026, 11, 27, 5, 30, 15, DateTimeKind.Utc).AddMinutes(++_next);
            if (type == typeof(DateTimeOffset)) return new DateTimeOffset(2026, 11, 27, 5, 30, 15, TimeSpan.FromHours(-6)).AddMinutes(++_next);
            if (type == typeof(DateOnly)) return new DateOnly(2026, 11, 27).AddDays(++_next);
            if (type == typeof(TimeOnly)) return new TimeOnly(5, 30, 15).Add(TimeSpan.FromSeconds(++_next));
            if (type == typeof(TimeSpan)) return TimeSpan.FromMinutes(++_next);
            if (type.IsEnum)
            {
                var values = Enum.GetValues(type).Cast<object>().Where(v => Convert.ToInt64(v) != 0).ToList();
                return values.Count > 0 ? values[++_next % values.Count] : Activator.CreateInstance(type);
            }
            if (type.IsPrimitive || type == typeof(decimal))
                return Convert.ChangeType(++_next % 100 + 1, type);
            if (type.IsArray)
            {
                var array = Array.CreateInstance(type.GetElementType()!, 1);
                array.SetValue(Of(type.GetElementType()!, depth + 1), 0);
                return array;
            }
            if (type.IsGenericType && typeof(IEnumerable).IsAssignableFrom(type))
            {
                var arguments = type.GetGenericArguments();
                if (arguments.Length == 2)
                {
                    var dictionary = (IDictionary)Activator.CreateInstance(typeof(Dictionary<,>).MakeGenericType(arguments))!;
                    dictionary.Add(Of(arguments[0], depth + 1)!, Of(arguments[1], depth + 1));
                    return dictionary;
                }
                var list = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(arguments[0]))!;
                list.Add(Of(arguments[0], depth + 1));
                return list;
            }
            if (depth > 3)
                return null;

            // A record or class: every property it has, set past its constructor (positional parameters, init-only and
            // non-public setters, or the compiler's backing field of a get-only one).
            var instance = RuntimeHelpers.GetUninitializedObject(type);
            foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (property.GetIndexParameters().Length > 0 || property.Name == "EqualityContract")
                    continue;
                var value = Of(property.PropertyType, depth + 1);
                if (property.GetSetMethod(nonPublic: true) is { } setter)
                    setter.Invoke(instance, [value]);
                else if (BackingField(type, property.Name) is { } field)
                    field.SetValue(instance, value);
            }
            return instance;
        }
    }

    private static FieldInfo? BackingField(Type type, string propertyName)
    {
        for (var t = type; t is not null; t = t.BaseType)
        {
            if (t.GetField($"<{propertyName}>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic) is { } field)
                return field;
        }
        return null;
    }
}
