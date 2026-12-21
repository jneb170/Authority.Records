using Infrastructure.IntegrationTests.TestInfrastructure;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common.Primitives;

namespace Infrastructure.IntegrationTests.SoftDelete;

/// <summary>
/// Roadmap 1.3, D30: every soft-deletable type is in <see cref="DeletedRecordCatalog"/>, as a record type with the
/// permission that sees its deleted rows, as part of another type, as removed for everyone or as reference data. A new
/// entity with a soft-delete flag fails here until someone decides who sees it once deleted.
/// </summary>
public sealed class DeletedRecordCatalogTests
{
    [Fact]
    public void Every_entity_with_a_soft_delete_flag_is_in_the_catalog()
    {
        var missing = SoftDeletableTypes().Where(t => DeletedRecordCatalog.Find(t) is null).ToList();

        Assert.True(missing.Count == 0,
            "These entities have a soft-delete flag but are not in DeletedRecordCatalog (roadmap 1.3, D30). Add each as a " +
            "record type with the permission that sees its deleted rows, as part of another type, as removed for everyone, " +
            "or as reference data: " + string.Join(", ", missing));
    }

    [Fact]
    public void The_catalog_names_only_soft_deletable_entities_once_each()
    {
        var types = SoftDeletableTypes();
        Assert.Empty(DeletedRecordCatalog.All.Where(e => !types.Contains(e.Type)).Select(e => e.Type));
        Assert.Empty(DeletedRecordCatalog.All.GroupBy(e => e.Type).Where(g => g.Count() > 1).Select(g => g.Key));
    }

    [Fact]
    public void Each_entry_says_how_its_deleted_rows_are_seen()
    {
        foreach (var entry in DeletedRecordCatalog.All)
        {
            Assert.False(string.IsNullOrWhiteSpace(entry.Why), entry.Type);
            switch (entry.Kind)
            {
                case DeletedRecordCatalog.Kind.Record:
                    Assert.Contains(entry.Permission, Permissions.All);
                    Assert.Contains(entry.Scope, new[] { "Agency", "Jurisdiction" });
                    Assert.Null(entry.PartOf);
                    break;
                case DeletedRecordCatalog.Kind.PartOf:
                    Assert.False(string.IsNullOrWhiteSpace(entry.PartOf), entry.Type);
                    Assert.Null(entry.Permission);
                    break;
                default:
                    Assert.Null(entry.Permission);
                    Assert.Null(entry.PartOf);
                    break;
            }
        }
    }

    /// <summary>The record types the theory below checks against RecordAccess, and those restored by id only.</summary>
    private static readonly string[] CheckedRecordTypes = ["Incident", "Arrest", "Citation", "Narrative", "Attachment", "Name", "Location", "PropertyItem", "FieldContact"];

    // No list or read shows a deleted order (1.18), vehicle (1.9) or warrant (1.16): each is restored by id, by its delete permission, so
    // RecordAccess has no rule for it yet. A list of deleted ones would need one, and an entry in the theory.
    private static readonly string[] RestoredByIdOnly = ["ProtectionOrder", "Vehicle", "Warrant"];

    [Fact]
    public void Every_record_type_in_the_catalog_is_checked_against_RecordAccess_or_said_to_be_restored_by_id_only()
    {
        var recordTypes = DeletedRecordCatalog.All.Where(e => e.Kind == DeletedRecordCatalog.Kind.Record).Select(e => e.Type);
        Assert.Equal(recordTypes.Order(StringComparer.Ordinal),
            CheckedRecordTypes.Concat(RestoredByIdOnly).Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("Incident", Permissions.IncidentRead)]
    [InlineData("Arrest", Permissions.ArrestRead)]
    [InlineData("Citation", Permissions.CitationRead)]
    [InlineData("Narrative", Permissions.RecordsRead)]
    [InlineData("Attachment", Permissions.RecordsRead)]
    [InlineData("Name", Permissions.NameRead)]
    [InlineData("Location", Permissions.LocationRead)]
    [InlineData("PropertyItem", Permissions.PropertyRead)]
    [InlineData("FieldContact", Permissions.FieldContactRead)]
    public void A_record_types_permission_is_what_lets_RecordAccess_see_its_deleted_rows(string type, string read)
    {
        var entry = DeletedRecordCatalog.Find(type);
        Assert.NotNull(entry);
        Assert.Equal(DeletedRecordCatalog.Kind.Record, entry.Kind);

        var withDelete = RecordAccess.For(Guid.NewGuid(), Guid.NewGuid(), p => p == read || p == entry.Permission);
        var readOnly = RecordAccess.For(Guid.NewGuid(), Guid.NewGuid(), p => p == read);
        var deleteOnly = RecordAccess.For(Guid.NewGuid(), Guid.NewGuid(), p => p == entry.Permission);

        Assert.True(SeesDeleted(withDelete, type));
        Assert.False(SeesDeleted(readOnly, type));
        // Deleting is not reading: the delete permission alone shows no deleted record of a type the user cannot read. A
        // narrative or an attachment is read through its record, whose owner check is asked as well (roadmap 1.8, D8).
        if (type is not ("Narrative" or "Attachment"))
            Assert.False(SeesDeleted(deleteOnly, type));
    }

    [Fact]
    public void A_case_follows_its_incident()
    {
        Assert.Equal("Incident", DeletedRecordCatalog.Find("Case")!.PartOf);
        var access = RecordAccess.For(Guid.NewGuid(), Guid.NewGuid(),
            p => p is Permissions.IncidentRead or Permissions.CaseRead or Permissions.IncidentDelete);
        Assert.True(access.CanSeeDeletedIncidents);
    }

    [Fact]
    public void A_nibrs_report_state_is_not_part_of_its_source()
    {
        // The ruling of 2026-11-29: the state must be asked to delete the report of a deleted record, so the report
        // outlives its source in the NIBRS queue. Were it part of its source it would be hidden with it.
        var entry = DeletedRecordCatalog.Find("NibrsReportState");
        Assert.NotNull(entry);
        Assert.NotEqual(DeletedRecordCatalog.Kind.PartOf, entry.Kind);
        Assert.Null(entry.PartOf);
    }

    private static bool SeesDeleted(RecordAccess access, string type) => type switch
    {
        "Incident" => access.CanSeeDeletedIncidents,
        "Arrest" => access.CanSeeDeletedArrests,
        "Citation" => access.CanSeeDeletedCitations,
        "Narrative" => access.CanSeeDeletedNarratives,
        "Attachment" => access.CanSeeDeletedAttachments,
        "Name" => access.CanSeeDeletedNames,
        "Location" => access.CanSeeDeletedLocations,
        "PropertyItem" => access.CanSeeDeletedPropertyItems,
        "FieldContact" => access.CanSeeDeletedFieldContacts,
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, null),
    };

    /// <summary>
    /// The entity types of the EF model with a soft-delete flag (an <c>IsDeleted</c> property: every aggregate, and
    /// any read model or entity that carries one), and every concrete aggregate of the domain, mapped or not.
    /// </summary>
    private static HashSet<string> SoftDeletableTypes()
    {
        using var factory = new SqliteTestDbContextFactory(Guid.NewGuid());
        using var db = factory.CreateContext();

        var fromModel = db.Model.GetEntityTypes()
            .Where(e => !e.IsOwned() && e.FindProperty(nameof(AggregateRoot.IsDeleted)) is not null)
            .Select(e => e.ClrType);
        var fromDomain = typeof(AggregateRoot).Assembly.GetTypes()
            .Where(t => t is { IsClass: true, IsAbstract: false } && typeof(AggregateRoot).IsAssignableFrom(t));

        return fromModel.Concat(fromDomain).Select(t => t.Name).ToHashSet(StringComparer.Ordinal);
    }
}
