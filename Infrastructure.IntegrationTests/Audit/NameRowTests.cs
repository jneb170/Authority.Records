using System.Reflection;
using System.Runtime.CompilerServices;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Admin.Queries.GetAuditLogs;
using Modules.Records.Application.FieldContacts.Queries;
using Modules.Records.Application.Locations.Commands.CreateLocation;
using Modules.Records.Application.Locations.Commands.SaveLocation;
using Modules.Records.Application.Locations.Queries.GetLocationReviewQueue;
using Modules.Records.Application.Locations.Queries.GetLocationsByJurisdiction;
using Modules.Records.Application.Locations.Queries.GetLocationsPage;
using Modules.Records.Application.Names.Organizations.People;
using Modules.Records.Application.Names.Queries.GetNamesPage;
using Modules.Records.Application.Names.Queries.SearchNames;
using Modules.Records.Application.PropertyItems.Queries.GetPropertyItemsPage;
using Modules.Records.Application.ProtectionOrders.Queries;
using Modules.Records.Application.ReadModels;
using Modules.Records.Application.Vehicles.Queries;
using Modules.Records.Application.Warrants.Queries;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.DomainEvents;
using Shared.Infrastructure.Audit;

namespace Infrastructure.IntegrationTests.Audit;

/// <summary>
/// Which change rows are a name record's, whose text the audit log withholds from a reader who may not see every protected
/// victim's name (<see cref="AuditLogNameRows"/>; roadmap 1.27, the owner's ruling of 22 December 2026): every one that names a
/// name, but for a row of another record, whose own screens show the person by their true name. A new event that carries a
/// name's id fails here until the rule covers it, or it is listed below with why.
/// </summary>
public sealed class NameRowTests
{
    /// <summary>The events that carry a name's id and stay readable, by the property that holds it.</summary>
    private static readonly string[] ReadableOnPurpose =
    [
        // The arrested person and the cited one: the arrest and the citation keep the true name (the owner, 7 December 2026).
        "ArrestCreatedDomainEvent.NameId", "ArrestDetailsUpdatedDomainEvent.NameId", "CitationDetailsUpdatedDomainEvent.DefendantNameId",
        // A person on a report: withheld with the report where it is the protected one (AuditLogPseudonyms), and named by it elsewhere.
        // The same when one of theirs is moved to another name: the row is the arrest's, the citation's, the filing's or the report's.
        "NameLinkMovedDomainEvent.FromNameId", "NameLinkMovedDomainEvent.ToNameId",
        "InvolvementLinkedDomainEvent.IndexEntryId", "InvolvementUnlinkedDomainEvent.IndexEntryId",
        "ReportPersonDetailsUpdatedDomainEvent.NameId", "ReportPersonSnapshotRefreshedDomainEvent.NameId",
        // The people of a vehicle, shown by its own page.
        "VehiclePersonLinkedDomainEvent.NameId", "VehiclePersonLinkMovedDomainEvent.FromNameId", "VehiclePersonLinkMovedDomainEvent.ToNameId",
    ];

    /// <summary>The properties of an event that may hold a name's id: a name's own, and the owner, subject or index entry of a typed link.</summary>
    private static IEnumerable<PropertyInfo> NameIds(Type eventType) => eventType.GetProperties()
        .Where(p => (Nullable.GetUnderlyingType(p.PropertyType) ?? p.PropertyType) == typeof(Guid)
            && (p.Name.EndsWith("NameId", StringComparison.Ordinal)
                || (p.Name is "OwnerId" or "PreviousOwnerId" && MayOwnAName(eventType)) || p.Name is "SubjectId" or "IndexEntryId"));

    /// <summary>Files and photos are on a name; a narrative, an involvement, a hold and a pseudonym are never on one.</summary>
    private static bool MayOwnAName(Type eventType) =>
        eventType.Name.StartsWith("Attachment", StringComparison.Ordinal) || eventType.Name.StartsWith("Mugshot", StringComparison.Ordinal);

    [Fact]
    public void A_row_that_names_a_name_is_the_names_unless_it_is_another_records()
    {
        // No file is known to be on a name: the row itself says so.
        var none = Array.Empty<Guid>().AsQueryable();
        var isAbout = AuditLogNameRows.AboutAName(none).Compile();
        var carrying = new List<string>();
        var readable = new List<string>();
        foreach (var eventType in typeof(DomainEvent).Assembly.GetTypes()
            .Where(t => typeof(IDomainEvent).IsAssignableFrom(t) && t is { IsAbstract: false, IsInterface: false, IsGenericTypeDefinition: false }))
        {
            foreach (var property in NameIds(eventType))
            {
                var row = AuditLogEntryFactory.CreateFromDomainEvent(With(eventType, property), Guid.NewGuid(), Guid.NewGuid());
                carrying.Add($"{eventType.Name}.{property.Name}");
                if (!isAbout(row))
                    readable.Add(carrying[^1]);
            }
        }

        Assert.Equal(ReadableOnPurpose.Order(), readable.Order());
        // The kinds this change was made for are among those looked at.
        Assert.Superset(new HashSet<string>
        {
            "AttachmentMovedDomainEvent.PreviousOwnerId", "NameMergedDomainEvent.RetiredNameId", "MugshotUnlinkedFromOwnerDomainEvent.OwnerId",
            "RecordOutputRecordedDomainEvent.SubjectId", "NameDuplicateDismissedDomainEvent.SecondNameId",
        }, carrying.ToHashSet());
    }

    [Fact]
    public void A_row_that_says_which_record_a_warrant_or_an_order_goes_with_is_withheld_of_every_one()
    {
        // The log would mark one whose record is on a report that protects somebody, and the warrant or the order names a person. An event of either that says it by
        // another property fails here until the rule covers it.
        var isAbout = AuditLogNameRows.AboutAName(Array.Empty<Guid>().AsQueryable()).Compile();
        bool SaysARecord(PropertyInfo property) => (Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType) == typeof(Guid)
            && new[] { "IncidentId", "ArrestId", "CitationId", "CaseId" }.Any(record => property.Name.EndsWith(record, StringComparison.Ordinal));
        var events = typeof(DomainEvent).Assembly.GetTypes()
            .Where(t => typeof(IDomainEvent).IsAssignableFrom(t) && !t.IsAbstract
                && (t.Name.StartsWith("Warrant", StringComparison.Ordinal) || t.Name.StartsWith("ProtectionOrder", StringComparison.Ordinal)))
            .SelectMany(t => t.GetProperties().Where(SaysARecord).Select(p => (Event: t, Property: p))).ToList();
        Assert.All(events, e => Assert.True(
            isAbout(AuditLogEntryFactory.CreateFromDomainEvent(With(e.Event, e.Property), Guid.NewGuid(), Guid.NewGuid())), $"{e.Event.Name}.{e.Property.Name}"));
        Assert.Superset(new HashSet<string> { "WarrantHistoryRecordedDomainEvent.ArrestId", "ProtectionOrderHistoryRecordedDomainEvent.IncidentId" },
            events.Select(e => $"{e.Event.Name}.{e.Property.Name}").ToHashSet());
    }

    /// <summary>The events that carry a location's id and stay readable: a report says where by the id alone, and a property room's shelf is no place of the index.</summary>
    private static readonly string[] SayNothingOfALocation =
    [
        "ArrestDetailsUpdatedDomainEvent.LocationId", "CitationDetailsUpdatedDomainEvent.LocationId",
        "IncidentCreatedDomainEvent.LocationId", "IncidentDetailsUpdatedDomainEvent.LocationId",
        "EvidenceCustodyEventRecordedDomainEvent.FromLocationId", "EvidenceCustodyEventRecordedDomainEvent.ToLocationId",
        "EvidenceInventoryChangedDomainEvent.LocationId", "EvidenceLocationChangedDomainEvent.LocationId",
    ];

    [Fact]
    public void Every_change_to_a_location_is_a_row_about_one()
    {
        // A location's names and texts can say who lives there (the owner's ruling of 24 December 2026). An event of the index that is typed as
        // something else (a merge of two locations, say) fails here until the rule covers it.
        var isAbout = AuditLogNameRows.AboutAName(Array.Empty<Guid>().AsQueryable()).Compile();
        var readable = new List<string>();
        foreach (var eventType in typeof(DomainEvent).Assembly.GetTypes()
            .Where(t => typeof(IDomainEvent).IsAssignableFrom(t) && t is { IsAbstract: false, IsInterface: false, IsGenericTypeDefinition: false }))
            foreach (var property in eventType.GetProperties().Where(p => p.Name.EndsWith("LocationId", StringComparison.Ordinal)))
                if (!isAbout(AuditLogEntryFactory.CreateFromDomainEvent(With(eventType, property), Guid.NewGuid(), Guid.NewGuid())))
                    readable.Add($"{eventType.Name}.{property.Name}");
        Assert.Equal(SayNothingOfALocation.Order(), readable.Order());

        // A refused one is typed by its request: a save by the location it names, a creation by the first it was refused for.
        var untyped = typeof(SaveLocationCommand).Assembly.GetTypes()
            .Where(t => t.Namespace?.StartsWith("Modules.Records.Application.Locations", StringComparison.Ordinal) == true
                && t.GetCustomAttribute<AuditedAttribute>() is { Kind: AuditKind.Change, Subject: not AuditSubjects.Location })
            .Select(t => t.Name);
        Assert.Equal([nameof(CreateLocationCommand)], untyped);

        // So is a lock that ran out, which no event says.
        Assert.True(isAbout(AuditLogEntryFactory.CreateSystemLockExpired(
            Guid.NewGuid(), Guid.NewGuid(), 1, AuditSubjects.Location, DateTime.UnixEpoch, Guid.NewGuid(), DateTime.UnixEpoch)));

        // A file on one that was downloaded is no change to it: the row says which file of which location, and nothing either holds.
        var ofOne = (RecordOutputRecordedDomainEvent)With(typeof(RecordOutputRecordedDomainEvent),
            typeof(RecordOutputRecordedDomainEvent).GetProperty(nameof(RecordOutputRecordedDomainEvent.SubjectId))!);
        var download = AuditLogEntryFactory.CreateFromDomainEvent(
            ofOne with { OutputType = RecordOutputs.Attachment, SubjectRecordType = AuditSubjects.Location }, Guid.NewGuid(), Guid.NewGuid());
        Assert.Equal((AuditSubjects.Location, AuditCategories.Change, false), (download.RecordType, download.Category, isAbout(download)));
    }

    [Fact]
    public void Every_search_and_list_of_the_name_or_location_index_is_a_row_about_names()
    {
        // Those in the names' own folder, the search box's and the locations' (a place can be named for who lives there), and any other
        // request that takes one of theirs or their criteria, or a name read as theirs is (NameSearchTerm), which says so by the token of
        // the date of birth in it.
        AuditKind[] lookups = [AuditKind.Search, AuditKind.List, AuditKind.Export];
        var requests = typeof(GetNamesPageQuery).Assembly.GetTypes()
            .Where(t => t.GetCustomAttribute<AuditedAttribute>() is { } audited && lookups.Contains(audited.Kind))
            .Where(t => t.Namespace!.StartsWith("Modules.Records.Application.Names", StringComparison.Ordinal)
                || t.Namespace.StartsWith("Modules.Records.Application.Search", StringComparison.Ordinal)
                || t.Namespace.StartsWith("Modules.Records.Application.Locations", StringComparison.Ordinal)
                || t.GetProperties().Any(p => p.PropertyType == typeof(GetNamesPageQuery) || p.PropertyType == typeof(NameSearchCriteria)
                    || p.PropertyType == typeof(GetLocationsPageQuery)
                    || p.Name.EndsWith("DateOfBirthToken", StringComparison.Ordinal)))
            .Select(t => t.Name);

        // Not by a typed name: the first is asked for by its organization's id, so it is typed as a name; the second by its location's;
        // the third takes nothing and lists every location; the fourth takes the reasons to review one, which are no name.
        string[] nothingTyped =
        [
            nameof(GetOrganizationPeopleQuery), nameof(GetLocationOrganizationsQuery), nameof(GetLocationsByJurisdictionQuery),
            nameof(GetLocationReviewQueueQuery),
        ];
        Assert.Equal(AuditLogNameRows.NameLookups.Concat(nothingTyped).Order(), requests.Order());
    }

    [Fact]
    public void Every_list_of_other_records_asked_for_by_a_person_is_a_row_about_a_name()
    {
        AuditKind[] lists = [AuditKind.Search, AuditKind.List, AuditKind.Export];
        var requests = typeof(GetNamesPageQuery).Assembly.GetTypes()
            .Where(t => t.GetCustomAttribute<AuditedAttribute>() is { } audited && lists.Contains(audited.Kind) && audited.Subject != AuditSubjects.Name)
            .Where(t => t.GetProperties().Any(p => p.Name.EndsWith("NameId", StringComparison.Ordinal) || p.Name.EndsWith("NameIds", StringComparison.Ordinal)))
            .Select(t => t.Name)
            .Except(AuditLogNameRows.NameLookups);
        // The contacts of a person are typed as the name's (IAuditSubjectSource), whatever the list found.
        Assert.Equal(AuditLogNameRows.ListsByAPerson.Append(nameof(GetFieldContactsForNameQuery)).Order(), requests.Order());

        var isAbout = AuditLogNameRows.AboutAName(Array.Empty<Guid>().AsQueryable()).Compile();
        AuditLogReadModel Row(string request, string type, string payload) => AuditLogReadModel.Create(Guid.NewGuid(), Guid.NewGuid(), request,
            AuditLogSeverities.Information, DateTime.UtcNow, null, Guid.NewGuid(), 0, type, "List", null, "Listed", payload);
        foreach (var (request, type, asked) in new[]
        {
            (nameof(GetProtectionOrdersPageQuery), AuditSubjects.ProtectionOrder, nameof(GetProtectionOrdersPageQuery.NameId)),
            (nameof(GetPropertyItemsPageQuery), AuditSubjects.PropertyItem, nameof(GetPropertyItemsPageQuery.OwnerNameId)),
            (nameof(GetVehiclesPageQuery), AuditSubjects.Vehicle, nameof(GetVehiclesPageQuery.PersonNameId)),
            (nameof(GetWarrantsPageQuery), AuditSubjects.Warrant, nameof(GetWarrantsPageQuery.SubjectNameId)),
        })
        {
            Assert.True(isAbout(Row(request, type, $"{{\"{asked}\":\"{Guid.NewGuid()}\",\"SortField\":\"num\"}}")));
            // One that found nothing is about no record, and is withheld too.
            Assert.True(isAbout(Row(request, string.Empty, $"{{\"{asked}\":\"{Guid.NewGuid()}\",\"SortField\":\"num\"}}")));
            Assert.False(isAbout(Row(request, type, "{\"SortField\":\"num\"}")));
        }
        Assert.True(isAbout(Row(nameof(GetActiveWarrantsForNamesQuery), string.Empty, $"{{\"NameIds\":[\"{Guid.NewGuid()}\"]}}")));
    }

    [Fact]
    public void No_reference_read_names_a_name_or_a_file()
    {
        // Its row, written when it showed a holder a protected name, would be one no other name has (WithoutThoseOnlyAProtectedNameGets).
        string[] types = [AuditSubjects.Name, AuditSubjects.NameMerge, AuditSubjects.NameDuplicate, AuditSubjects.NameProposedUpdate, AuditSubjects.Mugshot, AuditSubjects.Attachment];
        var references = typeof(GetNamesPageQuery).Assembly.GetTypes()
            .Where(t => t.GetCustomAttribute<AuditedAttribute>() is { Kind: AuditKind.Reference }).ToList();

        Assert.NotEmpty(references);
        Assert.DoesNotContain(references, t => types.Contains(t.GetCustomAttribute<AuditedAttribute>()!.Subject));
    }

    /// <summary>
    /// An event whose <paramref name="property"/> holds a name's id, its other ids of their own, its texts and lists not null, and
    /// the record it is on, or is an output of, a name when that is what the property is.
    /// </summary>
    private static IDomainEvent With(Type eventType, PropertyInfo property)
    {
        var instance = RuntimeHelpers.GetUninitializedObject(eventType);
        foreach (var p in eventType.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            var field = p.DeclaringType!.GetField($"<{p.Name}>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);
            object? value = p.Name == property.Name || p.PropertyType == typeof(Guid) ? Guid.NewGuid()
                : (p.Name, property.Name) is ("OwnerType", "OwnerId" or "PreviousOwnerId") or ("SubjectRecordType", "SubjectId") ? "Name"
                : p.Name == "RecordType" && eventType == typeof(NameLinkMovedDomainEvent) ? NameLinkRecordTypes.Arrest
                : p.PropertyType == typeof(string) ? "Text"
                : p.PropertyType.IsAssignableFrom(typeof(string[])) && p.PropertyType != typeof(object) ? Array.Empty<string>()
                : null;
            if (value is not null)
                field?.SetValue(instance, value);
        }
        return (IDomainEvent)instance;
    }
}
