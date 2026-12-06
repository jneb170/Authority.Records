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
    public void An_export_that_finds_nothing_throws_rather_than_answering_null(Type request)
    {
        var problem = NullableExportProblem(request);
        Assert.True(problem is null, problem);
    }

    [Fact]
    public void The_export_rule_refuses_an_export_that_may_answer_null()
    {
        Assert.NotNull(NullableExportProblem(typeof(SampleNullableExportQuery)));
        Assert.NotNull(NullableExportProblem(typeof(SampleNullableValueExportQuery)));
        Assert.Null(NullableExportProblem(typeof(SampleExportQuery)));
        Assert.NotNull(NullableExportProblem(typeof(SampleUnhandledExportQuery)));
    }

    /// <summary>
    /// The pipeline records an export that answered as Succeeded, naming what its response names, so an export that answers
    /// null for a record it did not find would be a successful export of nothing (#500, and 1.21's issued file). It throws
    /// not found instead ("Copy record not found."), so its row says NotFound and names the record asked for. Read from the
    /// handler's declared answer: a handler that hides a null behind <c>!</c> is not caught.
    /// </summary>
    private static string? NullableExportProblem(Type request)
    {
        var audited = request.GetCustomAttribute<AuditedAttribute>(inherit: false);
        if (audited?.Kind != AuditKind.Export || ResponseType(request) is not { } response)
            return null;

        // A reference type's nullability is not on IRequest<T>'s argument at run time, but it is on the handler's answer.
        var handlerInterface = typeof(IRequestHandler<,>).MakeGenericType(request, response);
        var handle = request.Assembly.GetTypes()
            .Where(t => t is { IsClass: true, IsAbstract: false } && handlerInterface.IsAssignableFrom(t))
            // Through the interface map, so a handler that implements Handle explicitly is read too.
            .Select(t => t.GetInterfaceMap(handlerInterface).TargetMethods.Single())
            .SingleOrDefault();
        if (Nullable.GetUnderlyingType(response) is null && handle is null)
            return $"{request.Name} is an Export with no handler beside it, so whether it may answer null cannot be checked.";
        var mayBeNull = Nullable.GetUnderlyingType(response) is not null
            || (new NullabilityInfoContext().Create(handle!.ReturnParameter).GenericTypeArguments is [var answer]
                && answer.ReadState == NullabilityState.Nullable);
        return mayBeNull
            ? $"{request.Name} is an Export that may answer null, which the audit trail records as a successful export of " +
              "nothing. Throw not found instead (\"... not found.\", RequestExceptionClassifier), and name the record asked for " +
              "with Subject and SubjectKey, as GetReleaseCopyFileQuery does."
            : null;
    }

    [Theory]
    [MemberData(nameof(Requests))]
    public void Reports_say_what_they_ran_and_name_no_record(Type request)
    {
        // 1.21, D30: a report's row keeps its parameters and its response's summary of the run, and names no record.
        var problem = ReportProblem(request);
        Assert.True(problem is null, problem);
    }

    [Fact]
    public void The_report_rule_refuses_a_report_that_cannot_say_what_it_ran_or_that_names_records()
    {
        Assert.Null(ReportProblem(typeof(SampleReportQuery)));
        Assert.Null(ReportProblem(typeof(SamplePrepareReportCommand)));
        Assert.Contains("IAuditReportSummary", ReportProblem(typeof(SampleReportWithoutSummaryQuery)));
        Assert.Contains("names no record", ReportProblem(typeof(SampleReportNamingARecordQuery)));
        Assert.Contains("names no record", ReportProblem(typeof(SampleReportNamingRecordsQuery)));
        Assert.Contains("names no record", ReportProblem(typeof(SampleReportListingRecordsQuery)));
        Assert.Contains("reads or writes", ReportProblem(typeof(SampleReportWithoutDirection)));
    }

    /// <summary>Why a <see cref="AuditKind.Report"/> request breaks D30, or null when it does not (or is another kind).</summary>
    internal static string? ReportProblem(Type request)
    {
        var audited = request.GetCustomAttribute<AuditedAttribute>(inherit: false);
        if (audited?.Kind is not AuditKind.Report)
            return null;

        if (audited.Subject is not null || audited.SubjectKey is not null || typeof(IAuditSubjectSource).IsAssignableFrom(request))
            return $"{request.Name} is a Report, which names no record (D30): drop Subject, SubjectKey and IAuditSubjectSource. " +
                   "A request that shows records is a List.";

        // A run is a read, refused when its row cannot be written; a command audited as a Report has saved its change by
        // then. Which one it is comes from its namespace or name, as for Admin.
        if (!AuditRequestRule.HasDirection(request))
            return $"{request.Name} is a Report, but neither its namespace (exactly one of Queries and Commands) nor, outside " +
                   "both, its name (ending in Query or Command) says whether it reads or writes.";

        var response = ResponseType(request);
        var t = response is null ? null : Nullable.GetUnderlyingType(response) ?? response;
        if (t is null || !typeof(IAuditReportSummary).IsAssignableFrom(t))
            return $"{request.Name} is a Report, but its response {response?.Name} does not implement IAuditReportSummary, so its " +
                   "row cannot say what ran, as of when, or how many records it counted.";

        if (YieldsSubjects(t))
            return $"{request.Name} is a Report whose response {t.Name} lists records, but a Report names no record (D30): " +
                   "a request that shows records is a List.";

        return null;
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
        if (audited?.Kind is not (AuditKind.Search or AuditKind.List or AuditKind.Report))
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
        // text property of a Search, List or Report request (a report's parameters are kept too, 1.21 D30), at any
        // depth, says how it is written.
        var audited = request.GetCustomAttribute<AuditedAttribute>(inherit: false);
        if (audited?.Kind is not (AuditKind.Search or AuditKind.List or AuditKind.Report))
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

        // With no key ("provided"), and with tokens as the host writes them (1.4 PR 5b).
        foreach (IAuditIdentifierTokenizer tokenizer in new IAuditIdentifierTokenizer[] { new NoAuditIdentifierTokenizer(), new ShapedTokenizer() })
        {
            var json = AuditCriteria.SerializeFull(instance, tokenizer);

            var leaked = markers.Forbidden.Where(m => json.Contains(m.Value, StringComparison.Ordinal)).Select(m => m.Path).ToList();
            Assert.True(leaked.Count == 0, $"{request.Name}'s criteria wrote {string.Join(", ", leaked)} as given: {json}");
        }
    }

    [Theory]
    [MemberData(nameof(Requests))]
    public void Tokens_never_push_criteria_past_the_rows_bound(Type request)
    {
        // A token (1.4 PR 5b) is longer than "provided": criteria the row kept whole before must still be kept whole, or
        // the row would say only how long they were.
        var instance = new CriteriaMarkers().Build(request);
        if (instance is null)
            return;

        var withoutKey = AuditCriteria.Serialize(instance, new NoAuditIdentifierTokenizer());
        var withTokens = AuditCriteria.Serialize(instance, new ShapedTokenizer());
        Assert.False(withTokens.Contains("\"Truncated\":true", StringComparison.Ordinal) && !withoutKey.Contains("\"Truncated\":true", StringComparison.Ordinal),
            $"{request.Name}'s criteria fit the row with no key but not with tokens: {AuditCriteria.SerializeFull(instance, new ShapedTokenizer()).Length} characters.");
    }

    /// <summary>A tokenizer that writes tokens of the host's shape and length, with no key: what the row holds in production.</summary>
    private sealed class ShapedTokenizer : IAuditIdentifierTokenizer
    {
        private static readonly Guid KeyId = Guid.Parse("7f3c9a10-2b4d-4e6f-8a1b-3c5d7e9f0a2b");

        public string? Tokenize(AuditIdentifier identifier, string value) => AuditIdentifierTokens.Format(KeyId,
            System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(
                AuditIdentifierTokens.Code(identifier) + ":" + AuditIdentifierTokens.Normalize(identifier, value))));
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
                // A container's properties are written as deep as it is (AuditContainerAttribute), so they are checked as deep.
                foreach (var inner in CriteriaProperties(nested, here, AuditCriteria.IsContainer(nested) ? depth : depth + 1, seen))
                    yield return inner;
            }
        }
    }

}

public sealed record SampleReportResult(int Counted) : IAuditReportSummary
{
    public AuditReportSummary GetAuditReportSummary() => new("sample", null, 1, ReportAudience.Internal, null, null, DateTime.UtcNow, Counted, 1, 0);
}

public sealed record SampleCountedRecord(Guid Id) : IAuditSubject
{
    public AuditSubject GetAuditSubject() => AuditSubject.ById(AuditSubjects.Incident, Id);
}

public sealed record SampleReportRows(IReadOnlyList<SampleCountedRecord> Items) : IAuditReportSummary
{
    public AuditReportSummary GetAuditReportSummary() => new("sample", null, 1, ReportAudience.Internal, null, null, DateTime.UtcNow, Items.Count, 1, 0);
}

[Audited(AuditKind.Report)]
public sealed record SampleReportQuery([property: AuditKeep] string Key) : IRequest<SampleReportResult>;

[Audited(AuditKind.Report)]
public sealed record SamplePrepareReportCommand([property: AuditKeep] string Key) : IRequest<SampleReportResult>;

[Audited(AuditKind.Report)]
public sealed record SampleReportWithoutDirection([property: AuditKeep] string Key) : IRequest<SampleReportResult>;

[Audited(AuditKind.Report)]
public sealed record SampleReportWithoutSummaryQuery([property: AuditKeep] string Key) : IRequest<int>;

[Audited(AuditKind.Report, Subject = AuditSubjects.Incident, SubjectKey = nameof(RecordNumber))]
public sealed record SampleReportNamingARecordQuery(long RecordNumber) : IRequest<SampleReportResult>;

[Audited(AuditKind.Report)]
public sealed record SampleReportNamingRecordsQuery(Guid Id) : IRequest<SampleReportResult>, IAuditSubjectSource
{
    public IEnumerable<AuditSubject> GetAuditSubjects() => [AuditSubject.ById(AuditSubjects.Incident, Id)];
}

[Audited(AuditKind.Report)]
public sealed record SampleReportListingRecordsQuery([property: AuditKeep] string Key) : IRequest<SampleReportRows>;

public sealed record SampleExportFile(Guid Id) : IAuditSubjects
{
    public IEnumerable<AuditSubject> GetAuditSubjects() => [AuditSubject.ById(AuditSubjects.Incident, Id)];
}

[Audited(AuditKind.Export, Subject = AuditSubjects.Incident, SubjectKey = nameof(Id))]
public sealed record SampleExportQuery(Guid Id) : IRequest<SampleExportFile>;

public sealed class SampleExportHandler : IRequestHandler<SampleExportQuery, SampleExportFile>
{
    public Task<SampleExportFile> Handle(SampleExportQuery request, CancellationToken cancellationToken) =>
        Task.FromResult(new SampleExportFile(request.Id));
}

[Audited(AuditKind.Export, Subject = AuditSubjects.Incident, SubjectKey = nameof(Id))]
public sealed record SampleNullableExportQuery(Guid Id) : IRequest<SampleExportFile?>;

public sealed class SampleNullableExportHandler : IRequestHandler<SampleNullableExportQuery, SampleExportFile?>
{
    public Task<SampleExportFile?> Handle(SampleNullableExportQuery request, CancellationToken cancellationToken) =>
        Task.FromResult<SampleExportFile?>(null);
}

[Audited(AuditKind.Export)]
public sealed record SampleNullableValueExportQuery : IRequest<int?>;

[Audited(AuditKind.Export, Subject = AuditSubjects.Incident, SubjectKey = nameof(Id))]
public sealed record SampleUnhandledExportQuery(Guid Id) : IRequest<SampleExportFile>;
