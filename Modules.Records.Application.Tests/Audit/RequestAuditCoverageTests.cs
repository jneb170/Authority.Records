using System.Collections;
using System.Reflection;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Application.Common.Behaviors;
using Modules.Records.Application.Tests.Authorization;

namespace Modules.Records.Application.Tests.Audit;

/// <summary>
/// Architecture guard for roadmap 1.4: every MediatR request is audited by the pipeline, and says how
/// (<see cref="AuditedAttribute"/>), as <see cref="CommandAuthorizationCoverageTests"/> makes every request name its
/// permission. A new request without the attribute, a view with no record, a search that cannot say what it returned,
/// or an identifier that would reach the audit trail in the clear fails here.
/// </summary>
public sealed partial class RequestAuditCoverageTests
{
    public static TheoryData<Type> Requests()
    {
        var data = new TheoryData<Type>();
        foreach (var type in CommandAuthorizationCoverageTests.RequestTypes())
            data.Add(type);
        return data;
    }

    [Fact]
    public void Requests_are_discovered()
    {
        // Guards the discovery against silently matching nothing after a refactor (248 requests when this was written).
        Assert.True(CommandAuthorizationCoverageTests.RequestTypes().Count() > 200);
    }

    [Theory]
    [MemberData(nameof(Requests))]
    public void Every_request_declares_how_it_is_audited(Type request)
    {
        var attributes = request.GetCustomAttributes<AuditedAttribute>(inherit: false).ToList();

        Assert.True(attributes.Count == 1,
            $"{request.FullName} has no [Audited]. Add one (see AuditKind, Documents/specs/1.4-complete-audit.md).");
    }

    [Theory]
    [MemberData(nameof(Requests))]
    public void A_declared_subject_names_a_known_type_and_an_id_or_number_property(Type request)
    {
        var audited = request.GetCustomAttribute<AuditedAttribute>(inherit: false);
        if (audited is null || (audited.Subject is null && audited.SubjectKey is null))
            return;

        Assert.True(audited.Subject is not null && audited.SubjectKey is not null,
            $"{request.Name} names only one of Subject and SubjectKey.");
        Assert.Contains(audited.Subject, AuditSubjects.All);

        var key = request.GetProperty(audited.SubjectKey!, BindingFlags.Public | BindingFlags.Instance);
        Assert.True(key is not null, $"{request.Name}.{audited.SubjectKey} does not exist.");
        var keyType = Nullable.GetUnderlyingType(key!.PropertyType) ?? key.PropertyType;
        Assert.True(keyType == typeof(Guid) || keyType == typeof(long) || keyType == typeof(int),
            $"{request.Name}.{audited.SubjectKey} is a {key.PropertyType.Name}, not an id or a record number.");
    }

    [Theory]
    [MemberData(nameof(Requests))]
    public void Views_and_prints_name_their_record(Type request)
    {
        var audited = request.GetCustomAttribute<AuditedAttribute>(inherit: false);
        if (audited?.Kind is not (AuditKind.View or AuditKind.Print))
            return;

        Assert.True(audited.SubjectKey is not null || typeof(IAuditSubjectSource).IsAssignableFrom(request),
            $"{request.Name} is a {audited.Kind} with no record: give it Subject and SubjectKey, or implement IAuditSubjectSource.");
    }

    [Theory]
    [MemberData(nameof(Requests))]
    public void Lists_say_which_records_they_showed(Type request)
    {
        // D12: a list names the records of the page it showed, so "who saw this record in a list" can be answered.
        var audited = request.GetCustomAttribute<AuditedAttribute>(inherit: false);
        if (audited?.Kind is not AuditKind.List)
            return;

        var response = ResponseType(request);
        Assert.True(response is not null && YieldsSubjects(response),
            $"{request.Name} is a List whose response names no records: its items implement IAuditSubject, or the " +
            "response implements IAuditSubjects.");
    }

    [Theory]
    [MemberData(nameof(Requests))]
    public void Searches_and_exports_say_which_records_they_returned(Type request)
    {
        var audited = request.GetCustomAttribute<AuditedAttribute>(inherit: false);
        if (audited?.Kind is not (AuditKind.Search or AuditKind.Export))
            return;

        var response = ResponseType(request);
        Assert.True(response is not null && YieldsSubjects(response),
            $"{request.Name} is a {audited.Kind}, but its response {response?.Name} names no records. Implement IAuditSubjects " +
            "on it, or IAuditSubject on the items it returns, so the audit trail can say who searched for or exported a record.");
    }

    [Theory]
    [MemberData(nameof(Requests))]
    public void Administration_is_a_query_or_a_command(Type request)
    {
        // How an Admin read (always recorded, refused when the row cannot be written) is told from an Admin write.
        var audited = request.GetCustomAttribute<AuditedAttribute>(inherit: false);
        if (audited?.Kind != AuditKind.Admin)
            return;

        Assert.True(AuditRequestRule.HasDirection(request),
            $"{request.Name} is Admin, but neither its namespace (exactly one of Queries and Commands) nor, outside both, " +
            "its name (ending in Query or Command) says whether it reads or writes.");
    }

    [Theory]
    [MemberData(nameof(Requests))]
    public void Identifiers_and_secrets_never_reach_the_audit_trail(Type request)
    {
        // CJIS AU-3(3): the criteria keep the minimum PII. Any property, at any depth the criteria read, whose name says
        // it holds an identifier or a secret must be redacted; file content is never written.
        var unredacted = CriteriaProperties(request, $"{request.Name}", depth: 0, seen: [])
            .Where(p => AuditCriteria.MaskedByName(p.Property))
            .Where(p => p.Property.GetCustomAttribute<AuditRedactAttribute>(inherit: true) is null)
            .Select(p => p.Path)
            .ToList();

        Assert.True(unredacted.Count == 0,
            $"These look like identifiers or secrets: {string.Join(", ", unredacted)}. Mark each " +
            "[property: AuditRedact(AuditMask.Token, AuditIdentifier...)] or [property: AuditRedact(AuditMask.Omit)].");
    }

    [Fact]
    public void The_audit_behavior_runs_first()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddApplication();

        var behaviors = services
            .Where(d => d.ServiceType == typeof(IPipelineBehavior<,>))
            .Select(d => d.ImplementationType)
            .ToList();

        Assert.Equal(typeof(AuditBehavior<,>), behaviors.First());
    }

    [Theory]
    [InlineData("SocialSecurityNumber")]
    [InlineData("Ssn")]
    [InlineData("DriversLicenseNumber")]
    [InlineData("OperatorLicenseNumber")]
    [InlineData("Oln")]
    [InlineData("FbiNumber")]
    [InlineData("StateIdNumber")]
    [InlineData("MiscellaneousNumber")]
    [InlineData("PlateNumber")]
    [InlineData("Plate")]
    [InlineData("TagNumber")]
    [InlineData("Vin")]
    [InlineData("SerialNumber")]
    [InlineData("SerialNumberAsMarked")]
    [InlineData("OwnerAppliedNumber")]
    [InlineData("Phone")]
    [InlineData("HomePhone")]
    [InlineData("PhoneNumber")]
    [InlineData("Email")]
    [InlineData("EmailAddress")]
    [InlineData("Address")]
    [InlineData("StreetAddress")]
    [InlineData("Street")]
    [InlineData("AddressLine1")]
    [InlineData("DateOfBirth")]
    [InlineData("DateOfBirthFrom")]
    [InlineData("DateOfBirthTo")]
    [InlineData("Dob")]
    [InlineData("DOB")]
    [InlineData("SSN")]
    [InlineData("VIN")]
    [InlineData("Vins")]
    [InlineData("Plates")]
    [InlineData("Telephone")]
    [InlineData("MobileNumber")]
    [InlineData("Street1")]
    [InlineData("Password")]
    [InlineData("ApiKey")]
    [InlineData("RecoveryCode")]
    [InlineData("RawBarcode")]
    public void An_identifier_name_is_caught(string name) => Assert.True(AuditIdentifierNames.LooksLikeIdentifier(name), name);

    [Theory]
    [InlineData("ChargeCode")]
    [InlineData("OffenseCode")]
    [InlineData("DriversLicenseStateId")]
    [InlineData("RecordNumber")]
    [InlineData("SerialNumberState")]
    [InlineData("AddressId")]
    [InlineData("PhoneTypeId")]
    [InlineData("ClientAddress")]
    [InlineData("AddressContains")]
    [InlineData("LastName")]
    [InlineData("LastOrBusinessName")]
    public void An_ordinary_name_is_not(string name) => Assert.False(AuditIdentifierNames.LooksLikeIdentifier(name), name);

    [Theory]
    [MemberData(nameof(Requests))]
    public void Typed_search_text_is_masked_as_free_text(Type request)
    {
        // A user can type an SSN or a phone number into any search box. The criteria keep the text, with those runs
        // replaced by tokens, only where the property says it is free text.
        var audited = request.GetCustomAttribute<AuditedAttribute>(inherit: false);
        if (audited?.Kind is not (AuditKind.Search or AuditKind.List))
            return;

        var unmarked = CriteriaProperties(request, request.Name, depth: 0, seen: [])
            .Where(p => p.Property.PropertyType == typeof(string) && AuditIdentifierNames.LooksLikeFreeText(p.Property.Name))
            .Where(p => p.Property.GetCustomAttribute<AuditRedactAttribute>(inherit: true) is null)
            .Select(p => p.Path)
            .ToList();

        Assert.True(unmarked.Count == 0,
            $"These hold typed search text: {string.Join(", ", unmarked)}. Mark each [property: AuditRedact(AuditMask.FreeText)].");
    }

    [Theory]
    [MemberData(nameof(Requests))]
    public void Every_text_of_a_search_is_masked_or_kept_on_purpose(Type request)
    {
        // The free-text rule fails closed: a filter's name cannot be trusted to say whether a user typed into it. Every
        // text property of a Search or List request, at any depth, says how it is written.
        var audited = request.GetCustomAttribute<AuditedAttribute>(inherit: false);
        if (audited?.Kind is not (AuditKind.Search or AuditKind.List))
            return;

        var unmarked = CriteriaProperties(request, request.Name, depth: 0, seen: [])
            .Where(p => AuditCriteria.HoldsText(p.Property.PropertyType))
            .Where(p => p.Property.GetCustomAttribute<AuditRedactAttribute>(inherit: true) is null
                && p.Property.GetCustomAttribute<AuditKeepAttribute>(inherit: true) is null)
            .Select(p => p.Path)
            .ToList();

        Assert.True(unmarked.Count == 0,
            $"Say how each is written: {string.Join(", ", unmarked)}. Typed text is [property: AuditRedact(AuditMask.FreeText)]; " +
            "a code, a sort field or a choice from a fixed list is [property: AuditKeep].");
    }

    [Theory]
    [MemberData(nameof(Requests))]
    public void No_identifier_reaches_the_criteria_at_any_depth_in_any_assembly(Type request)
    {
        // Every string and date the request can hold, set to a value of its own (CriteriaMarkers). Whatever the
        // attributes say, none set under an identifier-named property, or inside a type of another assembly, may come out.
        var markers = new CriteriaMarkers();
        var instance = markers.Build(request);
        if (instance is null)
            return;

        var json = AuditCriteria.SerializeFull(instance, new NoAuditIdentifierTokenizer());

        var leaked = markers.Forbidden.Where(m => json.Contains(m.Value, StringComparison.Ordinal)).Select(m => m.Path).ToList();
        Assert.True(leaked.Count == 0, $"{request.Name}'s criteria wrote {string.Join(", ", leaked)} as given: {json}");
    }

    private static Type? ResponseType(Type request) =>
        request.GetInterfaces()
            .FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IRequest<>))
            ?.GetGenericArguments()[0];

    private static bool YieldsSubjects(Type response)
    {
        var t = Nullable.GetUnderlyingType(response) ?? response;
        if (typeof(IAuditSubjects).IsAssignableFrom(t))
            return true;

        if (ItemType(t) is { } item && typeof(IAuditSubject).IsAssignableFrom(item))
            return true;

        var items = t.GetProperty("Items", BindingFlags.Public | BindingFlags.Instance);
        return items is not null && ItemType(items.PropertyType) is { } itemType && typeof(IAuditSubject).IsAssignableFrom(itemType);
    }

    private static Type? ItemType(Type sequence)
    {
        if (sequence == typeof(string) || !typeof(IEnumerable).IsAssignableFrom(sequence))
            return null;

        return sequence.IsArray
            ? sequence.GetElementType()
            : sequence.GetInterfaces().Append(sequence)
                .FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>))
                ?.GetGenericArguments()[0];
    }

    /// <summary>The properties <see cref="AuditCriteria"/> would read, at every depth it walks.</summary>
    private static IEnumerable<(string Path, PropertyInfo Property)> CriteriaProperties(Type type, string path, int depth, HashSet<Type> seen)
    {
        if (depth > 3 || !seen.Add(type))
            yield break;

        foreach (var property in AuditCriteria.PropertiesOf(type))
        {
            if (AuditCriteria.IsContent(property.PropertyType))
                continue;

            var here = $"{path}.{property.Name}";
            yield return (here, property);

            if (property.GetCustomAttribute<AuditRedactAttribute>(inherit: true) is not null)
                continue;

            var nested = ItemType(property.PropertyType) ?? property.PropertyType;
            if (!AuditCriteria.IsScalar(nested) && nested.Assembly == typeof(DependencyInjection).Assembly)
            {
                foreach (var inner in CriteriaProperties(nested, here, depth + 1, seen))
                    yield return inner;
            }
        }
    }

}
