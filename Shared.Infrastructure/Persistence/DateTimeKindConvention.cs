using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Shared.Infrastructure.Persistence;

/// <summary>
/// Gives every <see cref="DateTime"/> property in a model a kind, decided by the property's name
/// (roadmap 1.6D, decision 5 in <c>Documents/specs/1.6D-postgresql.md</c>).
/// </summary>
/// <remarks>
/// <para>
/// PostgreSQL refuses a <see cref="DateTime"/> whose kind does not match its column:
/// <c>timestamp with time zone</c> takes only <see cref="DateTimeKind.Utc"/>, and
/// <c>timestamp without time zone</c> refuses it. SQLite and SQL Server store any kind and read every
/// value back as <see cref="DateTimeKind.Unspecified"/>, so nothing in the code had to say which a
/// property is. This does, once, for every provider, so the in-memory SQLite tests see the same kinds
/// production will.
/// </para>
/// <list type="bullet">
///   <item>An <b>instant</b> is written as UTC and read back as <see cref="DateTimeKind.Utc"/>. A value of
///   kind Unspecified is taken to be UTC already, which is what the code has always meant by it
///   (<c>AgencyLocalTime.FromStored</c>, <c>AgencyClock</c>); a Local one is converted.</item>
///   <item>A <b>local</b> value, an agency wall-clock time or a calendar date, is written and read back as
///   <see cref="DateTimeKind.Unspecified"/>, with its digits unchanged.</item>
/// </list>
/// <para>
/// A property that is in neither group stops the model from building, with a message that says what to
/// do. So whoever adds a timestamp decides which it is. So does a property that already has a value
/// converter: the convention would replace it, and that should be a decision, not an accident.
/// </para>
/// <para>
/// Both contexts call it. Properties of complex types are included.
/// </para>
/// </remarks>
public static class DateTimeKindConvention
{
    /// <summary>Instants whose names do not end in "Utc".</summary>
    public static readonly IReadOnlySet<string> InstantNames = new HashSet<string>(StringComparer.Ordinal)
    {
        "CreatedAt",
        "ModifiedAt",
        // Incident.OccurredOn has always been UTC (Documents/time-handling-decision.md), and the case read
        // model's copy of it follows.
        "OccurredOn",
        "IncidentOccurredOn",
    };

    /// <summary>Agency wall-clock times and calendar dates held in a <see cref="DateTime"/>.</summary>
    public static readonly IReadOnlySet<string> LocalNames = new HashSet<string>(StringComparer.Ordinal)
    {
        // Wall-clock times (Documents/time-handling-decision.md). The first two are the old columns that
        // #134 step 5 drops; the court appearance is a future appointment, kept as wall-clock by decision.
        "ArrestedAt",
        "IssueDate",
        "CourtAppearanceDateTime",

        // Calendar dates. No time of day, no zone.
        "DateOfBirth",
        "DeceasedDate",
        "AffidavitSignedDate",
        "FromDate",          // NameAddress, NameEmployer: lived or worked there from
        "ToDate",
        "EffectiveDate",     // DatedHistoryEntry: "Stored as a date; any time part is dropped"
        "InvolvedOn",        // InvolvementLink: the date a person's age is worked out on
    };

    private const string InstantSuffix = "Utc";

    private static readonly ValueConverter<DateTime, DateTime> InstantConverter = new(
        value => ToUtc(value),
        value => DateTime.SpecifyKind(value, DateTimeKind.Utc));

    private static readonly ValueConverter<DateTime, DateTime> LocalConverter = new(
        value => DateTime.SpecifyKind(value, DateTimeKind.Unspecified),
        value => DateTime.SpecifyKind(value, DateTimeKind.Unspecified));

    /// <summary>
    /// True for an instant, false for a local value, null when the name is in neither group.
    /// </summary>
    public static bool? IsInstant(string propertyName)
    {
        if (propertyName.EndsWith(InstantSuffix, StringComparison.Ordinal) || InstantNames.Contains(propertyName))
            return true;

        return LocalNames.Contains(propertyName) ? false : null;
    }

    /// <summary>
    /// Sets the converter of every <see cref="DateTime"/> property, and on PostgreSQL the column type of
    /// the local ones. Call it after the entity configurations have been applied.
    /// </summary>
    /// <param name="modelBuilder">The model being built.</param>
    /// <param name="postgres">
    /// True on PostgreSQL, where a local value needs <c>timestamp without time zone</c>. An instant gets
    /// Npgsql's default for a <see cref="DateTime"/>, <c>timestamp with time zone</c>.
    /// </param>
    /// <exception cref="InvalidOperationException">A property is in neither group.</exception>
    public static void Apply(ModelBuilder modelBuilder, bool postgres)
    {
        var unclassified = new List<string>();
        var alreadyConverted = new List<string>();

        foreach (var property in modelBuilder.Model.GetEntityTypes().SelectMany(MutableDateTimeProperties))
        {
            var name = $"{property.DeclaringType.DisplayName()}.{property.Name}";

            if (property.GetValueConverter() is not null || property.GetProviderClrType() is not null)
            {
                alreadyConverted.Add(name);
                continue;
            }

            switch (IsInstant(property.Name))
            {
                case true:
                    property.SetValueConverter(InstantConverter);
                    break;
                case false:
                    property.SetValueConverter(LocalConverter);
                    // A column type a configuration chose on purpose (a PostgreSQL "date", say) is kept.
                    // SQL Server's datetime2 is not a choice PostgreSQL can honour.
                    if (postgres && IsUnsetOrSqlServerType(property))
                        property.SetColumnType("timestamp without time zone");
                    break;
                default:
                    unclassified.Add(name);
                    break;
            }
        }

        if (unclassified.Count > 0)
            throw new InvalidOperationException(UnclassifiedMessage(unclassified));

        if (alreadyConverted.Count > 0)
            throw new InvalidOperationException(AlreadyConvertedMessage(alreadyConverted));
    }

    /// <summary>True for a <see cref="DateTime"/> or nullable <see cref="DateTime"/> property.</summary>
    public static bool IsDateTime(IReadOnlyProperty property) =>
        (Nullable.GetUnderlyingType(property.ClrType) ?? property.ClrType) == typeof(DateTime);

    /// <summary>
    /// Every <see cref="DateTime"/> property a type declares, including those of its complex types, which
    /// are not entity types and would otherwise be missed.
    /// </summary>
    public static IEnumerable<IReadOnlyProperty> DateTimeProperties(IReadOnlyTypeBase type) =>
        type.GetDeclaredProperties().Where(IsDateTime)
            .Concat(type.GetDeclaredComplexProperties().SelectMany(c => DateTimeProperties(c.ComplexType)));

    private static IEnumerable<IMutableProperty> MutableDateTimeProperties(IMutableTypeBase type) =>
        type.GetDeclaredProperties().Where(IsDateTime)
            .Concat(type.GetDeclaredComplexProperties().SelectMany(c => MutableDateTimeProperties(c.ComplexType)));

    private static bool IsUnsetOrSqlServerType(IMutableProperty property)
    {
        var declared = (string?)property.FindAnnotation(RelationalAnnotationNames.ColumnType)?.Value;
        return declared is null || declared.StartsWith("datetime", StringComparison.OrdinalIgnoreCase);
    }

    internal static string AlreadyConvertedMessage(IEnumerable<string> properties) =>
        "These DateTime properties already have a value conversion, which DateTimeKindConvention would replace: " +
        string.Join(", ", properties) + ". " +
        "A DateTime stored as a DateTime needs no conversion of its own; one stored as something else " +
        "(a number, text) is outside the convention and needs a decision in DateTimeKindConvention. " +
        "See .claude/skills/production-operations/references/postgresql.md, \"Timestamps\".";

    internal static string UnclassifiedMessage(IEnumerable<string> properties) =>
        "These DateTime properties are neither an instant nor a local value: " +
        string.Join(", ", properties) + ". " +
        "A UTC instant should have a name ending in \"Utc\" (or be added to DateTimeKindConvention.InstantNames); " +
        "an agency wall-clock time or a calendar date goes in DateTimeKindConvention.LocalNames. " +
        "PostgreSQL stores the two in different column types and refuses the wrong kind. " +
        "See .claude/skills/production-operations/references/postgresql.md, \"Timestamps\".";

    private static DateTime ToUtc(DateTime value) => value.Kind switch
    {
        DateTimeKind.Utc => value,
        DateTimeKind.Local => value.ToUniversalTime(),
        _ => DateTime.SpecifyKind(value, DateTimeKind.Utc),
    };
}
