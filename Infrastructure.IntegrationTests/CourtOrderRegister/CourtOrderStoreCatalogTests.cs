using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Domain.Common;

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
            "ArrestAffidavits.ChargeLineIds",    // the ids of the arrest's charge lines the affidavit alleges, nothing typed
            "CitationNameSnapshots.PrimaryLocationAddress", "CitationNameSnapshots.SecondaryLocationAddress",
            "NameInvolvements.Address",          // the report's copy of the person: deleted with the involvement
            "FieldContactPersons.Address",       // the contact's copy of the person: removed with the person
            "IndexFacts.Value",                  // a code, a date, a number or the parts of a name: what was typed as prose is in Text
            "Incidents.IncidentNum",             // a number
            "Incidents.PreviousIncidentNum",     // the number a correction replaced
            "RecordNumbersInUse.Number",         // the number a record has, as it is compared
            "Mugshots.PublicUrl", "Mugshots.StoragePath", // file locations: deleted with the file
            "NameDuplicateCandidates.EvidenceCodes", "NameMerges.EvidenceCodes", // codes
            "NameProposedUpdates.FieldNames",    // field names
            "CaseSolvabilityAssessments.Factors", // codes
            "NibrsReportStates.AcceptedProjection", // the stated report, deleted whole (D24)
            "Vehicles.Features", // about the vehicle
            "Locations.Address", "Locations.Comments", "Locations.PlaceDescription", "PropertyItems.Description", // about the place and the item
            "ProtectionOrderProtectedContacts.ChildCareOrSchool", // a protected person's place, not the subject of an order
            "ProtectionOrderCustodyNotices.WithdrawReason", "ProtectionOrderExpiryChanges.WithdrawReason",
            "ProtectionOrderModifications.WithdrawReason", "ProtectionOrderServiceEntries.WithdrawReason",
            "ProtectionOrderTerminations.WithdrawReason", // protection orders are not a scope line yet (Out of Scope)
            "ReleaseRequests.RequesterContact",  // the requester's details, removed with the request when the clerk deletes it
            // The agency's own wording of that kind of letter as it stood when this one was made final (3.4): a copy of
            // ReleaseLetterWordings, the same for every requester, which holds no person's data.
            "ReleaseLetters.Opening", "ReleaseLetters.Closing",
            // A cost statement (3.4): the agency's rates as codes and cents, the ids of the requests counted with it, and the
            // application's own sentence about why the state's law changed a line. Nobody typed any of them.
            "ReleaseFeeStatements.Rates", "ReleaseFeeStatements.CombinedRequestIds", "ReleaseFeeLines.Rule",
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

    /// <summary>The effects under which rows of a table are deleted for good.</summary>
    private static bool Deletes(CourtOrderStore store) =>
        CourtOrderStoreRules.For(store, CourtOrders.Remove) is CourtOrderStoreEffect.Deleted or CourtOrderStoreEffect.DeletedWithLastLink
            or CourtOrderStoreEffect.Searched or CourtOrderStoreEffect.StateReports or CourtOrderStoreEffect.PublicOutputs;

    [Fact]
    public void Every_column_a_removal_walks_by_exists_and_names_a_table_that_exists()
    {
        var tables = TablesOfTheModel();
        bool Has(string table, string column) =>
            tables[table].Any(t => t.GetProperties().Any(p => p.Name == column || p.GetColumnName() == column));
        var missing = (
            from store in CourtOrderStoreCatalog.All
            from key in store.Keys
            from problem in new[]
            {
                Has(store.Table, key.Column) ? null : $"{store.Table}.{key.Column}",
                key.TypeColumn is null || Has(store.Table, key.TypeColumn) ? null : $"{store.Table}.{key.TypeColumn}",
            }.Concat(key.Of.Select(of => tables.ContainsKey(of) ? null : $"{store.Table}.{key.Column} -> {of}"))
            where problem is not null
            select problem)
            // The column that keeps a row closed once its sealed record is gone (PR 10d) is a yes or no beside a pointer that is emptied.
            .Concat(CourtOrderStoreCatalog.All.Where(s => s.SealedColumn is { } column
                    && !(tables[s.Table].Any(t => t.FindProperty(column)?.ClrType == typeof(bool)) && s.Keys.Any(k => k.Rule == CourtOrderKeyRule.Empties)))
                .Select(s => $"{s.Table}.{s.SealedColumn}")).ToList();

        Assert.True(missing.Count == 0, "CourtOrderStoreCatalog follows columns or tables the model does not have: " + string.Join(", ", missing));
    }

    /// <summary>
    /// A name record is the jurisdiction's, and rows that name another agency go with it. A table added here decides whether such a row is a reason to refuse the
    /// order, as a file or a print of that agency's own is, or goes whoever's it is.
    /// </summary>
    [Fact]
    public void Every_agency_column_of_what_goes_with_a_name_says_whether_another_agencys_row_stops_the_order()
    {
        var tables = TablesOfTheModel();
        var with = new HashSet<string>(StringComparer.Ordinal) { "Names" };
        while (CourtOrderStoreCatalog.All.Where(s => s.Keys.Any(k => k.Rule == CourtOrderKeyRule.GoesWith && k.Of.Any(with.Contains)))
                   .Select(s => s.Table).Where(with.Add).ToList().Count > 0) { }
        var columns = (
            from table in with
            from column in new[] { "AgencyId", "RecordedByAgencyId", "ProposedByAgencyId" }
            where tables[table].Any(t => t.GetProperties().Any(p => p.GetColumnName() == column))
            select (Table: table, Column: column)).ToList();

        Assert.Equal(
            [
                "IndexFacts.RecordedByAgencyId", "JuvenileOnlyNameRecords.AgencyId", "NameReadModels.AgencyId", "Names.AgencyId", "PinnedRecords.AgencyId",
                "RecentRecords.AgencyId", "RestrictedRecords.AgencyId", "UserRecordChanges.AgencyId",
            ],
            columns.Where(c => !CourtOrderStoreRules.SaysWhoseRowItIs(c.Table, c.Column) || CourtOrderStoreRules.ListsOfPeople.Contains(c.Table))
                .Select(c => $"{c.Table}.{c.Column}").Order(StringComparer.Ordinal));
        Assert.Equal(
            [
                "Attachments.AgencyId", "InterfaceLedgerEntries.AgencyId", "InterfaceOutsideReferences.AgencyId", "InterfaceSendStates.AgencyId",
                "InterfaceSentContents.AgencyId", "NameOrganizationContacts.RecordedByAgencyId", "NameProposedUpdates.ProposedByAgencyId",
                "RecordOutputSubjects.AgencyId", "RecordOutputs.AgencyId", "ReportFactsQueue.AgencyId", "WorkNotices.AgencyId",
            ],
            columns.Where(c => CourtOrderStoreRules.SaysWhoseRowItIs(c.Table, c.Column) && !CourtOrderStoreRules.ListsOfPeople.Contains(c.Table))
                .Select(c => $"{c.Table}.{c.Column}").Order(StringComparer.Ordinal));

        // No column of these says whose a row is. Most are the record's own, which every agency reads, or go with a row above. Two can be of another agency's work, and no count
        // says that they went: whom a message named (CourtOrderRemoval.SetApartRowsOfOthersAsync), and what another order held (CourtOrderStoreRules.SaysThereIsAnotherOrder).
        Assert.Equal(
            [
                "CaseFilingDisclosedItems", "CourtOrderLineNameFields", "InterfaceLedgerPeople", "MugshotLinkReadModels", "MugshotLinks", "NameAdditionalDatesOfBirth",
                "NameAddresses", "NameAliases", "NameDescriptorHistory", "NameDuplicateCandidates", "NameEmails", "NameEmployers", "NameIdentifiers", "NameMatchKeyReadModels",
                "NameMergeEntries", "NameMerges", "NameScarsMarksTattoos",
            ],
            with.Except(columns.Select(c => c.Table)).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Removing_and_keeping_have_a_rule_for_every_table_and_what_is_not_built_has_none()
    {
        // A table with no rule stops the order (D31), so a missing one would show only when a court is waiting.
        var without = CourtOrderStoreCatalog.All.Where(s => CourtOrderStoreRules.For(s, CourtOrders.Remove) is null).Select(s => s.Table).ToList();
        Assert.True(without.Count == 0, "Say what removing a record does to these tables: " + string.Join(", ", without));

        Assert.All(CourtOrderStoreCatalog.All, s => Assert.Equal(CourtOrderStoreEffect.LeftAlone, CourtOrderStoreRules.For(s, CourtOrders.Retain)));
        // A record retained and closed is sealed (D16, PR 7b-3): its rule is the seal's, table by table.
        Assert.All(CourtOrderStoreCatalog.All, s => Assert.Equal(CourtOrderStoreRules.For(s, CourtOrders.Seal), CourtOrderStoreRules.For(s, CourtOrders.Retain, retainClosed: true)));
        Assert.True(CourtOrderStoreRules.IsBuilt(CourtOrders.Retain, retainClosed: true));
        // Taking a person out of a record leaves the record, and does to every other table what removing one does.
        foreach (var disposition in new[] { CourtOrders.Obliterate, CourtOrders.ReIdentify })
        {
            Assert.True(CourtOrderStoreRules.IsBuilt(disposition, null));
            Assert.All(CourtOrderStoreCatalog.All, s => Assert.Equal(
                s.Class == CourtOrderStoreClass.Subject ? CourtOrderStoreEffect.Stays : CourtOrderStoreRules.For(s, CourtOrders.Remove),
                CourtOrderStoreRules.For(s, disposition)));
        }
        // An order of nondisclosure leaves every table alone but the one of the marks (D15).
        Assert.True(CourtOrderStoreRules.IsBuilt(CourtOrders.Restrict, null));
        Assert.Contains(CourtOrderStoreCatalog.All, s => s.Table == CourtOrderStoreRules.RestrictionMarks);
        Assert.All(CourtOrderStoreCatalog.All, s => Assert.Equal(
            s.Table == CourtOrderStoreRules.RestrictionMarks ? CourtOrderStoreEffect.Marked : CourtOrderStoreEffect.LeftAlone,
            CourtOrderStoreRules.For(s, CourtOrders.Restrict)));
        // A seal marks the record as well (D18), and on the name records that stay in use it empties what a custodian decided (B7): the rows stay.
        Assert.True(CourtOrderStoreRules.IsBuilt(CourtOrders.Seal, null));
        Assert.Contains(CourtOrderStoreCatalog.All, s => s.Table == CourtOrderStoreRules.NamesOfSealedRecords);
        Assert.All(CourtOrderStoreCatalog.All, s => Assert.Equal(
            s.Table == CourtOrderStoreRules.RestrictionMarks ? CourtOrderStoreEffect.Marked
            : s.Table == CourtOrderStoreRules.NamesOfSealedRecords ? CourtOrderStoreEffect.Stays
            : CourtOrderStoreEffect.LeftAlone,
            CourtOrderStoreRules.For(s, CourtOrders.Seal)));
        // A record the order exempts is left as it is (B15 e).
        Assert.True(CourtOrderStoreRules.IsBuilt(CourtOrders.Exempt, null));
        Assert.All(CourtOrderStoreCatalog.All, s => Assert.Equal(CourtOrderStoreEffect.LeftAlone, CourtOrderStoreRules.For(s, CourtOrders.Exempt)));
        foreach (var disposition in CourtOrders.Dispositions.Except(
                     [CourtOrders.Remove, CourtOrders.Obliterate, CourtOrders.ReIdentify, CourtOrders.Restrict, CourtOrders.Retain, CourtOrders.Seal, CourtOrders.Exempt]))
        {
            Assert.False(CourtOrderStoreRules.IsBuilt(disposition, null));
            Assert.All(CourtOrderStoreCatalog.All, s => Assert.Null(CourtOrderStoreRules.For(s, disposition)));
        }
    }

    [Fact]
    public void Every_column_that_points_at_a_record_says_what_happens_when_the_record_goes()
    {
        // A pointer nobody declared is a row left behind that names an expunged record, or a delete the database refuses.
        var explained = new HashSet<string>(StringComparer.Ordinal)
        {
            // A read model goes with its own record and is written again from it when that stays: the record's pointer decides.
            "ArrestReadModels.NameId", "ArrestReadModels.PrimaryIncidentId", "CitationReadModels.DefendantNameId", "NameReadModels.MergedIntoNameId",
            "InvolvementReadModels.IndexEntryId", "ArrestFacts.PersonNameId", "ArrestChargeFacts.PersonNameId", "CitationFacts.PersonNameId",
            "ViolationFacts.PersonNameId",
            // Which records an order names is the order's, until it is reduced (D28); it is never another order's to change.
            "CourtOrderScopeLines.RecordId", "CourtOrderScopeLines.PersonNameId", "CourtOrderScopeLines.SubstituteNameId", "CourtOrderSetAsides.RecordId",
            "VehicleInvolvements.PlateId", // a plate goes only with its vehicle, which is never in a scope
        };
        string[] endings = ["ArrestId", "CitationId", "IncidentId", "CaseId", "NameId", "MugshotId", "NarrativeId", "FilingId"];
        var tables = TablesOfTheModel();
        var silent = (
            from store in CourtOrderStoreCatalog.All
            where store.Class != CourtOrderStoreClass.NoPersonData && store.OwnRule is null
            from type in tables[store.Table]
            from property in type.GetProperties()
            where CourtOrderStoreCatalog.PointerColumns.Contains(property.Name) && !property.Name.EndsWith("Type", StringComparison.Ordinal)
                  || endings.Any(e => property.Name.EndsWith(e, StringComparison.Ordinal))
                  || property.GetContainingForeignKeys().Any(k => k.PrincipalEntityType.GetTableName() is { } principal && principal != store.Table
                                                                 && CourtOrderStoreCatalog.Find(principal) is { } of && Deletes(of))
            let name = $"{store.Table}.{property.Name}"
            where store.Keys.All(k => k.Column != property.Name && k.Column != property.GetColumnName()) && !explained.Contains(name)
            select name).Distinct().Order(StringComparer.Ordinal).ToList();

        Assert.True(silent.Count == 0,
            "CourtOrderStoreCatalog does not say what happens to these rows when the record the column names is removed: " + string.Join(", ", silent));
    }
}
