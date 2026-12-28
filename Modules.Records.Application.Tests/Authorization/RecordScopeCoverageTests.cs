using System.Reflection;
using System.Runtime.CompilerServices;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Tests.Authorization;

/// <summary>
/// Architecture guard for roadmap 1.3, PR 5, third part: a permission a role may hold at a scope narrower than agency is
/// enforced on every request that needs it. Each such request names the records it acts on (<see cref="ITargetsRecords"/>,
/// checked by <c>RecordScopeBehavior</c>), makes a new one (<see cref="CreatesRecordAttribute"/>), or says how its handler
/// applies the scope (<see cref="ScopeCheckedInHandlerAttribute"/>). The reads of incidents, arrests, citations and cases,
/// and the restricted-access permissions, reach through the visibility rule instead (first and second parts).
/// </summary>
public sealed class RecordScopeCoverageTests
{
    public static TheoryData<Type> ScopedRequests()
    {
        var data = new TheoryData<Type>();
        foreach (var type in Scoped())
            data.Add(type);
        return data;
    }

    [Fact]
    public void Scoped_requests_are_discovered()
    {
        // Guards the discovery below against silently matching nothing after a refactor.
        Assert.True(Scoped().Count() > 150);
    }

    [Theory]
    [MemberData(nameof(ScopedRequests))]
    public void Every_request_whose_permission_takes_a_narrower_scope_enforces_it(Type request)
    {
        var targets = typeof(ITargetsRecords).IsAssignableFrom(request);
        var creates = request.GetCustomAttribute<CreatesRecordAttribute>() is not null;
        var inHandler = request.GetCustomAttribute<ScopeCheckedInHandlerAttribute>();

        Assert.True(targets || creates || inHandler is not null,
            $"{request.FullName} needs {CommandAuthorizationCoverageTests.PermissionOf(request)}, which a role may hold at a narrower " +
            "scope than agency, but names no record it acts on. Implement ITargetsRecords, or mark it [CreatesRecord] or " +
            "[ScopeCheckedInHandler(\"why\")].");
        if (inHandler is not null)
        {
            Assert.False(string.IsNullOrWhiteSpace(inHandler.Why), $"{request.FullName}: say how the handler applies the scope.");
            Assert.False(targets, $"{request.FullName} names its records and says its handler checks them: one is enough.");
        }
    }

    [Theory]
    [MemberData(nameof(ScopedRequests))]
    public void A_request_that_names_its_records_names_at_least_one(Type request)
    {
        // A new record linked to existing ones names those it links, which may be none.
        if (!typeof(ITargetsRecords).IsAssignableFrom(request) || request.GetCustomAttribute<CreatesRecordAttribute>() is not null)
            return;

        // Built with every member empty, as a request no caller filled: the list itself must be there, and name something.
        var instance = (ITargetsRecords)RuntimeHelpers.GetUninitializedObject(request);
        var targets = instance.Targets.ToList();

        Assert.NotEmpty(targets);
        Assert.All(targets, t => Assert.True(Enum.IsDefined(t.Kind)));
    }

    /// <summary>The id properties that name a record or a part of one a request acts on.</summary>
    private static readonly HashSet<string> RecordIdNames = new(StringComparer.Ordinal)
    {
        "IncidentId", "ArrestId", "CitationId", "FieldContactId", "CaseId", "NarrativeId", "InvolvementId", "TaskId", "FilingId", "ActivityId",
        "OwnerId", "RecordId", "SourceId", "UnitId", "PrimaryIncidentId", "AttachmentId",
    };

    /// <summary>The kinds of target an id property may be named as.</summary>
    private static RecordTargetKind[] KindsFor(string property) => property switch
    {
        "IncidentId" or "PrimaryIncidentId" => [RecordTargetKind.Incident],
        "ArrestId" => [RecordTargetKind.Arrest],
        "CitationId" => [RecordTargetKind.Citation],
        "FieldContactId" => [RecordTargetKind.FieldContact],
        "CaseId" => [RecordTargetKind.Case],
        "NarrativeId" => [RecordTargetKind.Narrative],
        "InvolvementId" => [RecordTargetKind.Involvement],
        "TaskId" => [RecordTargetKind.CaseTask],
        "FilingId" => [RecordTargetKind.CaseFiling],
        "ActivityId" => [RecordTargetKind.CaseActivity],
        "UnitId" => [RecordTargetKind.Unit],
        "AttachmentId" => [RecordTargetKind.Attachment],
        "OwnerId" or "RecordId" => [RecordTargetKind.Owner],
        "SourceId" => [RecordTargetKind.Incident, RecordTargetKind.Arrest, RecordTargetKind.Citation],
        _ => [],
    };

    /// <summary>Id properties a request carries but does not name as a target, each with why that is safe.</summary>
    private static readonly Dictionary<(string Request, string Property), string> NotTargets = new()
    {
        [("ApproveSupplementCommand", "NarrativeId")] = "a supplement is found through the incident it is on (SupplementReviewSupport.LoadAsync)",
        [("ReturnSupplementCommand", "NarrativeId")] = "a supplement is found through the incident it is on",
        [("CompleteCaseTaskCommand", "NarrativeId")] = "the narrative must be on the case's incident (EnsureNarrativeOnIncidentAsync)",
        [("LogCaseActivityCommand", "NarrativeId")] = "the narrative must be on the case's incident (EnsureNarrativeOnIncidentAsync)",
        [("StartCaseFilingCommand", "ArrestId")] = "a filing's arrest must be linked to the case's incident; the filing changes the case, not the arrest",
        [("UpdateCaseFilingCommand", "ArrestId")] = "as for starting a filing",
        [("LinkStopContactCommand", "RecordId")] = "the citation or arrest the stop is tied to is only read: the handler finds one the user can see (StopSource.FindAsync), as for any link of a contact",
        [("SaveArrestPageCommand", "PrimaryIncidentId")] = "sent on every save; the handler reads one chosen in that save, which suffices for a linked incident",
        [("LinkFieldContactCommand", "RecordId")] = "an incident, arrest or citation by its RecordType; reading it suffices, which the handler checks (WhereVisibleTo), and only the contact changes",
        [("UnlinkFieldContactCommand", "RecordId")] = "as for linking one",
    };

    [Theory]
    [MemberData(nameof(ScopedRequests))]
    public void A_request_names_every_record_its_ids_point_at(Type request)
    {
        if (!typeof(ITargetsRecords).IsAssignableFrom(request))
            return;

        // Each id property set to its own value: the targets must carry it, unless it is listed with its reason.
        var instance = RuntimeHelpers.GetUninitializedObject(request);
        var ids = new Dictionary<string, Guid>();
        foreach (var property in request.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                     .Where(p => p.CanWrite && RecordIdNames.Contains(p.Name) && (p.PropertyType == typeof(Guid) || p.PropertyType == typeof(Guid?))))
        {
            var value = Guid.NewGuid();
            property.SetValue(instance, value);
            ids[property.Name] = value;
        }
        var named = ((ITargetsRecords)instance).Targets.ToList();

        foreach (var (property, value) in ids)
        {
            if (NotTargets.ContainsKey((request.Name, property)))
                continue;
            var target = named.Where(t => t.Id == value).Select(t => (RecordTarget?)t).FirstOrDefault();
            Assert.True(target is not null, $"{request.FullName}.{property} is not among its Targets. Name it, or list it in NotTargets with why.");
            // And as the kind of record the property names.
            Assert.Contains(target!.Value.Kind, KindsFor(property));
        }
    }

    [Fact]
    public void Every_listed_exception_is_still_a_property_of_its_request()
    {
        var requests = Scoped().ToDictionary(t => t.Name);
        foreach (var (request, property) in NotTargets.Keys)
            Assert.True(requests.TryGetValue(request, out var type) && type.GetProperty(property) is not null, $"{request}.{property} is listed but gone.");
    }

    /// <summary>
    /// The requests that name an incident for reading only (<see cref="RecordTarget.ReadSuffices"/>): an arrest's or a citation's
    /// links to incidents, made, changed or reported on (the owner's decision of 8 December 2026). Any other request that does
    /// so escapes its permission's scope for that record, so adding one here is a decision, not a fix for a failing test.
    /// </summary>
    private static readonly HashSet<string> NameIncidentsForReading = new(StringComparer.Ordinal)
    {
        "CreateArrestCommand", "SaveArrestPageCommand", "LinkArrestToIncidentCommand", "UnlinkArrestFromIncidentCommand",
        "SetArrestLinkReportingCommand",
        "CreateCitationCommand", "SaveCitationPageCommand", "LinkCitationToIncidentCommand", "UnlinkCitationFromIncidentCommand",
        "SetCitationLinkReportingCommand",
    };

    [Fact]
    public void Only_an_arrests_or_citations_links_name_an_incident_for_reading_only()
    {
        var found = new HashSet<string>(StringComparer.Ordinal);
        foreach (var request in Scoped().Where(t => typeof(ITargetsRecords).IsAssignableFrom(t)))
        {
            // Every id, list of ids and list of numbers filled, so every target the request can name is named.
            var instance = RuntimeHelpers.GetUninitializedObject(request);
            foreach (var property in request.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.CanWrite))
            {
                if (property.PropertyType == typeof(Guid) || property.PropertyType == typeof(Guid?))
                    property.SetValue(instance, Guid.NewGuid());
                else if (property.PropertyType != typeof(object) && property.PropertyType.IsAssignableFrom(typeof(Guid[])))
                    property.SetValue(instance, new[] { Guid.NewGuid() });
                else if (property.PropertyType != typeof(object) && property.PropertyType.IsAssignableFrom(typeof(long[])))
                    property.SetValue(instance, new[] { 1L });
            }
            var readOnly = ((ITargetsRecords)instance).Targets.Where(t => t.ReadSuffices).ToList();
            if (readOnly.Count == 0)
                continue;
            found.Add(request.Name);
            Assert.Contains(CommandAuthorizationCoverageTests.PermissionOf(request), new[] { Permissions.ArrestWrite, Permissions.CitationWrite });
            Assert.All(readOnly, t => Assert.True(
                t.Kind == RecordTargetKind.Incident || (t.Kind == RecordTargetKind.RecordNumber && t.Type == InvolvementOwnerTypes.Incident),
                $"{request.FullName} names a {t.Kind} for reading only; only an incident may be."));
            // The arrest or citation itself is named in full, for its permission's scope, except on a create, which makes it.
            if (request.GetCustomAttribute<CreatesRecordAttribute>() is null)
                Assert.Contains(((ITargetsRecords)instance).Targets,
                    t => !t.ReadSuffices && t.Kind is RecordTargetKind.Arrest or RecordTargetKind.Citation);
        }
        Assert.Equal(NameIncidentsForReading.Order(StringComparer.Ordinal), found.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Every_scopable_permission_takes_a_narrower_scope_or_says_why_it_is_held_agency_wide()
    {
        foreach (var permission in Permissions.All.Where(PermissionScopes.IsScopable))
        {
            var narrower = PermissionScopes.TakesNarrowerScope(permission);
            var wholeOnly = PermissionScopes.AgencyWideOnly.ContainsKey(permission);
            Assert.True(narrower != wholeOnly, $"{permission}: either a narrower scope or a reason it is held agency-wide only.");
        }
        Assert.All(PermissionScopes.AgencyWideOnly.Keys, p => Assert.True(PermissionScopes.IsScopable(p)));
    }

    [Fact]
    public void Nothing_outside_the_agencys_own_records_takes_a_narrower_scope()
    {
        foreach (var permission in Permissions.All.Where(p => !PermissionScopes.IsScopable(p)))
            Assert.Equal([PermissionScope.Agency], PermissionScopes.AllowedFor(permission));
    }

    /// <summary>Every request whose permission a role may hold narrower than agency, other than those the visibility rule applies.</summary>
    private static IEnumerable<Type> Scoped() =>
        CommandAuthorizationCoverageTests.RequestTypes()
            .Where(t => CommandAuthorizationCoverageTests.PermissionOf(t) is { } permission
                        && PermissionScopes.TakesNarrowerScope(permission)
                        && !PermissionScopes.AppliedByVisibility.Contains(permission));
}
