using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.CourtOrderRegister;

namespace Infrastructure.IntegrationTests.CourtOrderRegister;

/// <summary>
/// "Reaches every copy" (roadmap 3.3) as a property of the build: every table of the records database is classified
/// by how a court order reaches it (<see cref="CourtOrderStoreCatalog"/>, decision D22 of
/// <c>Documents/specs/3.3-sealing-and-expunction.md</c>). A table added later must take its place in the catalog before
/// it can merge, so an expunction cannot miss it unnoticed.
/// </summary>
public sealed class CourtOrderStoreCatalogTests
{
    private static Dictionary<string, List<Microsoft.EntityFrameworkCore.Metadata.IEntityType>> TablesOfTheModel()
    {
        using var factory = new SqliteTestDbContextFactory(Guid.NewGuid());
        using var db = factory.CreateContext();
        return db.Model.GetEntityTypes()
            .Where(t => t.GetTableName() is not null)
            .GroupBy(t => t.GetTableName()!)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
    }

    [Fact]
    public void Every_table_of_the_model_is_classified()
    {
        var missing = TablesOfTheModel().Keys.Where(t => CourtOrderStoreCatalog.Find(t) is null).Order().ToList();

        Assert.True(missing.Count == 0,
            "These tables are not in CourtOrderStoreCatalog. Say how a court order reaches each (Documents/specs/3.3-sealing-and-expunction.md, " +
            "\"What each disposition does to every store\"): " + string.Join(", ", missing));
    }

    [Fact]
    public void The_catalog_names_no_table_that_is_gone_and_none_twice()
    {
        var tables = TablesOfTheModel();
        var gone = CourtOrderStoreCatalog.All.Select(s => s.Table).Where(t => !tables.ContainsKey(t)).ToList();
        Assert.True(gone.Count == 0, "CourtOrderStoreCatalog names tables the model no longer has: " + string.Join(", ", gone));
        Assert.Equal(CourtOrderStoreCatalog.All.Count, CourtOrderStoreCatalog.All.Select(s => s.Table).Distinct().Count());

        var unknownParents = CourtOrderStoreCatalog.All
            .Where(s => s.BelongsTo is not null && !tables.ContainsKey(s.BelongsTo))
            .Select(s => $"{s.Table} -> {s.BelongsTo}").ToList();
        Assert.True(unknownParents.Count == 0, "These rows belong to a table the model does not have: " + string.Join(", ", unknownParents));
    }

    [Fact]
    public void Every_free_text_column_the_catalog_names_exists()
    {
        var tables = TablesOfTheModel();
        var missing = (
            from store in CourtOrderStoreCatalog.All
            from column in store.FreeText
            where !tables[store.Table].Any(t => t.GetProperties().Any(p => p.GetColumnName() == column || p.Name == column))
            select $"{store.Table}.{column}").ToList();

        Assert.True(missing.Count == 0, "CourtOrderStoreCatalog names free-text columns the model does not have: " + string.Join(", ", missing));
    }

    [Fact]
    public void A_table_said_to_hold_nothing_about_a_subject_points_at_no_record()
    {
        var tables = TablesOfTheModel();
        var pointing = (
            from store in CourtOrderStoreCatalog.All
            where store.Class == CourtOrderStoreClass.NoPersonData
            from type in tables[store.Table]
            from property in type.GetProperties()
            where CourtOrderStoreCatalog.PointerColumns.Contains(property.Name)
            select $"{store.Table}.{property.Name}").Distinct().ToList();

        Assert.True(pointing.Count == 0,
            "These tables are classed NoPersonData but have a column that points at a record or an index entry, which a court order " +
            "has to follow: " + string.Join(", ", pointing));
    }

    [Fact]
    public void A_long_text_column_of_a_table_that_holds_a_persons_record_is_free_text_or_explained()
    {
        // Prose is where a person's name survives a removal (D23). Any text column of 300 characters or more, or with no
        // limit, on a table that belongs to a record must be listed for review, or be explained here as not prose.
        var notProse = new HashSet<string>(StringComparer.Ordinal)
        {
            "ArrestNameSnapshots.PrimaryLocationAddress", "ArrestNameSnapshots.SecondaryLocationAddress", // structured: deleted or replaced with the snapshot
            "CitationNameSnapshots.PrimaryLocationAddress", "CitationNameSnapshots.SecondaryLocationAddress",
            "NameInvolvements.Address",          // the report's copy of the person: deleted with the involvement
            "FieldContactPersons.Address",       // the contact's copy of the person: removed with the person
            "Incidents.IncidentNum",             // a number
            "Incidents.PreviousIncidentNum",     // the number a correction replaced
            "Mugshots.PublicUrl", "Mugshots.StoragePath", // file locations: deleted with the file
            "NameDuplicateCandidates.EvidenceCodes", "NameMerges.EvidenceCodes", // codes
            "NameProposedUpdates.FieldNames",    // field names
            "CaseSolvabilityAssessments.Factors", // codes
            "NibrsReportStates.AcceptedProjection", // the stated report, deleted whole (D24)
            "VehicleStatusEntries.Remarks", "VehicleStatusEntries.RemovedReason", "Vehicles.Features", // about the vehicle
            "Locations.Address", "Locations.Comments", "PropertyItems.Description", // about the place and the item
            "ProtectionOrderProtectedContacts.ChildCareOrSchool", // a protected person's place, not the subject of an order
            "ProtectionOrderCustodyNotices.WithdrawReason", "ProtectionOrderExpiryChanges.WithdrawReason",
            "ProtectionOrderModifications.WithdrawReason", "ProtectionOrderServiceEntries.WithdrawReason",
            "ProtectionOrderTerminations.WithdrawReason", // protection orders are not a scope line yet (Out of Scope)
            "ReleaseRequests.RequesterContact",  // the requester's details, removed with the request when the clerk deletes it
            "EvidenceItems.LocationPath", "EvidenceCustodyEvents.FromLocationPath", "EvidenceCustodyEvents.ToLocationPath", // locations' codes and names
            "EvidenceInventories.LocationPath", "EvidenceInventoryLines.ItemLocationPath", "EvidenceInventoryLines.ScannedLocationPath", // the same
        };
        CourtOrderStoreClass[] holdsRecords =
        [
            CourtOrderStoreClass.Subject, CourtOrderStoreClass.PartOf, CourtOrderStoreClass.Link, CourtOrderStoreClass.Shared,
            CourtOrderStoreClass.SourcedDetail, CourtOrderStoreClass.Index, CourtOrderStoreClass.OtherRecord,
        ];
        var tables = TablesOfTheModel();

        var unexplained = (
            from store in CourtOrderStoreCatalog.All
            where holdsRecords.Contains(store.Class)
            from type in tables[store.Table]
            from property in type.GetProperties()
            where property.ClrType == typeof(string) && (property.GetMaxLength() is null or >= 300)
            let name = property.GetColumnName()
            // An owned value object's columns carry its navigation as a prefix (Snapshot_Address): compare the last part.
            let column = name.Contains('_') ? name[(name.LastIndexOf('_') + 1)..] : name
            where !store.FreeText.Contains(column) && !notProse.Contains($"{store.Table}.{column}")
            select $"{store.Table}.{column}").Distinct().Order().ToList();

        Assert.True(unexplained.Count == 0,
            "These long text columns are neither listed as free text in CourtOrderStoreCatalog nor explained in this test: " +
            string.Join(", ", unexplained));
    }
}
