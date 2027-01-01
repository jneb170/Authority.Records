using Infrastructure.IntegrationTests.Common;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Modules.Records.Application.Charges.Commands.CreateCharge;
using Modules.Records.Application.Charges.Commands.SeedCharges;
using Modules.Records.Application.Charges.Queries.SearchCharges;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.ValueObjects;
using Shared.Infrastructure.Identity;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// The behaviour the in-memory SQLite tests cannot show (roadmap 1.6D): the schema PostgreSQL accepts,
/// identity numbering, the concurrency token, timestamp kinds, and sorting. Each test class instance
/// gets its own database. Schemas come from <c>EnsureCreated()</c> until the PostgreSQL migration set
/// exists (the cutover in <c>Documents/specs/1.6D-postgresql.md</c>).
/// </summary>
public sealed class PostgresBehaviorTests : IDisposable
{
    private readonly PostgresTestDatabase? _database;

    public PostgresBehaviorTests()
    {
        if (!PostgresTestServer.IsConfigured)
            return;

        _database = new PostgresTestDatabase();
        try
        {
            using var app = _database.CreateAppContext();
            app.Database.EnsureCreated();
        }
        catch
        {
            // xUnit does not call Dispose when the constructor throws, and a schema PostgreSQL rejects
            // is exactly what these tests exist to catch: drop the database instead of leaving one
            // behind per test on the developer's server.
            _database.Dispose();
            throw;
        }
    }

    private PostgresTestDatabase Database => _database!;

    public void Dispose() => _database?.Dispose();

    private Citation NewCitation(string description, DateTime issueDate, string number) =>
        new(Database.TenantId, Database.AgencyId, description, issueDate, number);

    [PostgresFact]
    public void TheSchema_HasEveryTableOfTheModel()
    {
        using var app = Database.CreateAppContext();

        var expected = app.GetService<IDesignTimeModel>().Model.GetEntityTypes()
            .Select(e => e.GetTableName())
            .Where(t => t is not null)
            .Distinct()
            .Count();

        var actual = Database.Query("SELECT count(*) FROM pg_tables WHERE schemaname = 'public'").Single();

        Assert.Equal(expected.ToString(), actual);
    }

    [PostgresFact]
    public void TheDatabase_SortsWithTheEnUsIcuCollation()
    {
        // The locale column is daticulocale on PostgreSQL 15 and 16 and datlocale from 17. Read through
        // jsonb so the test runs on a developer's newer server as well as on the 16 that CI and the demo use.
        var provider = Database.Query(
            "SELECT d.datlocprovider::text || ':' || coalesce(to_jsonb(d)->>'daticulocale', to_jsonb(d)->>'datlocale') " +
            $"FROM pg_database d WHERE d.datname = '{Database.Name}'").Single();

        Assert.Equal("i:en-US", provider);
    }

    [PostgresFact]
    public void EveryFilteredIndex_IsAPartialIndexInTheDatabase()
    {
        using var app = Database.CreateAppContext();

        var filtered = app.GetService<IDesignTimeModel>().Model.GetEntityTypes()
            .SelectMany(e => e.GetDeclaredIndexes())
            .Where(i => i.GetFilter() is not null)
            .Select(i => i.GetDatabaseName()!)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();

        var partial = Database.Query(
                "SELECT c.relname FROM pg_index i JOIN pg_class c ON c.oid = i.indexrelid WHERE i.indpred IS NOT NULL")
            .Select(n => n!)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();

        Assert.NotEmpty(filtered);
        Assert.Equal(filtered, partial);
    }

    private const string UnsentNibrsSubmission =
        "((\"Status\")::text = ANY ((ARRAY['Preparing'::character varying, 'Prepared'::character varying])::text[]))";

    private const string OpenInterfaceRule =
        "((\"Status\")::text = ANY ((ARRAY['Draft'::character varying, 'Live'::character varying])::text[]))";

    [PostgresFact]
    public void EachPartialIndex_CoversTheRowsItIsMeantTo()
    {
        // The filters are written in the entity configurations. These are their meanings, written out
        // independently of them and read back from PostgreSQL itself, so a wrong filter (the two charge
        // filters swapped, say) fails here.
        var predicates = Database.Query(
                "SELECT c.relname || ' => ' || pg_get_expr(i.indpred, i.indrelid) " +
                "FROM pg_index i JOIN pg_class c ON c.oid = i.indexrelid WHERE i.indpred IS NOT NULL")
            .Select(row => row!.Split(" => "))
            .ToDictionary(parts => parts[0], parts => parts[1]);

        // Agency-defined charges (no DPS list version) are unique by state, code and name.
        Assert.Equal("(\"DpsListVersion\" IS NULL)", predicates["IX_Charges_JurisdictionId_AgencyId_State_UcrCode_OffenseName"]);
        // Charges from a DPS list are unique by DPS code and effective date.
        Assert.Equal("(\"DpsListVersion\" IS NOT NULL)", predicates["IX_Charges_JurisdictionId_AgencyId_DpsOffenseCode_EffectiveFrom"]);
        // Only live links are unique, so a person can be linked again after the link was removed.
        Assert.Equal("(\"IsDeleted\" = false)", predicates["IX_NameInvolvements_OwnerType_OwnerId_NameId_RoleId"]);
        Assert.Equal("(\"IsDeleted\" = false)", predicates["IX_LocationInvolvements_OwnerType_OwnerId_LocationId_RoleId"]);
        // Incidents with no number yet are not compared with each other.
        Assert.Equal("(\"IncidentNum\" <> ''::text)", predicates["IX_Incidents_JurisdictionId_AgencyId_IncidentNum"]);
        // The records whose number another record of their type had first: what the clerk's list looks for (roadmap 3.10).
        Assert.Equal("(\"Occurrence\" > 1)", predicates["IX_RecordNumbersInUse_Shared"]);
        // At most one victim pseudonym in force per person on a report; withdrawn ones are kept beside it (roadmap 1.19).
        Assert.Equal("(\"WithdrawnAtUtc\" IS NULL)", predicates["IX_VictimPseudonyms_InvolvementId"]);
        // At most one request to reopen a closed report waits at a time; decided ones are kept beside it (roadmap 1.1 PR 8).
        Assert.Equal("((\"Outcome\")::text = 'Pending'::text)", predicates["IX_IncidentReopenRequests_IncidentId_Pending"]);
        // One restriction of a category in force per record; lifted ones are kept beside it (roadmap 1.3 PR 4c).
        Assert.Equal("(\"LiftedAtUtc\" IS NULL)", predicates["IX_RecordRestrictionLedger_RecordId_Category"]);
        // Each user and each unit is on a record's access list once; a row names one or the other (roadmap 1.3 PR 4c).
        Assert.Equal("(\"UserId\" IS NOT NULL)", predicates["IX_RecordAccessListEntries_RecordId_UserId"]);
        Assert.Equal("(\"UnitId\" IS NOT NULL)", predicates["IX_RecordAccessListEntries_RecordId_UnitId"]);
        // A sequence is used once per audit chain, among sealed rows; the sealer reads the unsealed ones oldest first
        // (roadmap 1.4 PR 5a).
        Assert.Equal("(\"ChainSequence\" IS NOT NULL)", predicates["IX_AuditTrailEntries_ChainId_ChainSequence"]);
        Assert.Equal("(\"ChainSequence\" IS NULL)", predicates["IX_AuditTrailEntries_Unsealed"]);
        // One unsent NIBRS submission per agency, preparing or prepared; failed, discarded, sent, withdrawn and closed ones
        // are kept beside it (roadmap 1.15, D17).
        Assert.Equal(UnsentNibrsSubmission, predicates["IX_NibrsSubmissions_AgencyId_Unsent"]);
        // A live response's place is unique; removed ones keep theirs beside it (roadmap 1.15).
        Assert.Equal("(\"RemovedAtUtc\" IS NULL)", predicates["IX_NibrsSubmissionResponses_SubmissionId_Sequence_Live"]);
        // At most one active evidence item of an agency per property item; disposed ones are kept beside it (roadmap 1.11, D1).
        Assert.Equal("((\"Status\")::text <> 'Disposed'::text)", predicates["IX_EvidenceItems_AgencyId_PropertyItemId_Active"]);
        // An item is on one open disposition request at a time; those it left are kept beside it (roadmap 1.11, D14).
        Assert.Equal("((\"State\")::text = 'Open'::text)", predicates["IX_EvidenceDispositionItems_EvidenceItemId_Open"]);
        // One reporting officer per record; assisting officers are any number beside it (post-MVP item 1).
        Assert.Equal("((\"Role\")::text = 'Reporting'::text)", predicates["IX_OfficersOfRecord_OneReporting"]);
        // One arresting and one transporting officer per arrest; assisting officers are any number beside them (PR 2).
        Assert.Equal("((\"Role\")::text = ANY ((ARRAY['Arresting'::character varying, 'Transporting'::character varying])::text[]))",
            predicates["IX_OfficersOfRecord_OneArrestingOneTransporting"]);
        // A badge or ID number is one person's in the agency; people with none are any number (post-MVP item 1).
        Assert.Equal("(\"BadgeNumber\" IS NOT NULL)", predicates["IX_Personnel_OneBadge"]);
        // A source's own message identifier is received once per connection and mode; messages from a source that gives none
        // are any number (roadmap 1G.0, D8).
        Assert.Equal("(\"SourceMessageId\" IS NOT NULL)", predicates["IX_InterfaceMessages_Connection_Mode_SourceMessageId"]);
        // The inbound worker reads only the messages waiting, oldest first; processed ones are kept beside them (roadmap 1G.0, D8).
        Assert.Equal("((\"Outcome\")::text = 'Waiting'::text)", predicates["IX_InterfaceMessages_Waiting"]);
        // The message monitor and its alert read the messages that need a person, of every connection; the rest are kept beside
        // them (roadmap 1G.0 PR 9).
        Assert.Equal("((\"Outcome\")::text = ANY ((ARRAY['Held'::character varying, 'Failed'::character varying])::text[]))", predicates["IX_InterfaceMessages_NeedsPerson"]);
        // The messages of one uploaded file; one handed in on its own is in none (roadmap 1G.0 PR 5a).
        Assert.Equal("(\"BatchId\" IS NOT NULL)", predicates["IX_InterfaceMessages_Batch"]);
        // One draft and one live version of a rule per connection and message type; earlier and discarded ones are kept
        // beside them (roadmap 1G.0 PR 12b-1).
        Assert.Equal(OpenInterfaceRule, predicates["IX_InterfaceRules_Connection_Type_Open"]);
        // The delivery worker reads only the records that are due, oldest first; those with nothing to send are kept beside
        // them (roadmap 1G.0 PR 12b-1).
        Assert.Equal("(\"DueSinceUtc\" IS NOT NULL)", predicates["IX_InterfaceSendStates_Due"]);
        // The draft worker reads only the suggestions it is to make a draft of, the one asked for first leading (roadmap 1G.0, D17).
        Assert.Equal("(\"DraftDueUtc\" IS NOT NULL)", predicates["IX_InterfaceSuggestions_DraftDueUtc"]);
        // The messages and the changes of what is accepted together by its count; live traffic is in none (roadmap 1G.0 PR 23, A28).
        Assert.Equal("(\"AcceptanceBatchId\" IS NOT NULL)", predicates["IX_InterfaceMessages_AcceptanceBatchId"]);
        Assert.Equal("(\"AcceptanceBatchId\" IS NOT NULL)", predicates["IX_InterfaceSuggestions_AcceptanceBatchId"]);
        // A record that could not be sent and changed since waits again: it is no longer one that needs a person.
        Assert.Equal("(((\"Outcome\")::text = 'Failed'::text) AND (\"DueSinceUtc\" IS NULL))", predicates["IX_InterfaceSendStates_Failed"]);
        // One operator record in force for a person, and for a state-issued ID; ended ones are kept beside it. One live connection to
        // the state's switch for an agency. The sweep reads only the lookups that have not ended (roadmap 1G.1 PR 18a, D7, D28, D33).
        Assert.Equal("(\"EndedAtUtc\" IS NULL)", predicates["UX_LookupOperators_OnePerson"]);
        Assert.Equal("(\"EndedAtUtc\" IS NULL)", predicates["UX_LookupOperators_OneStateUserId"]);
        Assert.Equal("(((\"SystemKind\")::text = 'StateSwitch'::text) AND ((\"Status\")::text = 'Live'::text))", predicates["UX_InterfaceConnections_OneLiveStateSwitch"]);
        Assert.Equal("((\"Outcome\")::text = 'Asked'::text)", predicates["IX_Lookups_NotEnded"]);
        // Carried out with files still to delete: none or a few, and the after-commit service asks for them on every pass; an
        // order whose work is finished has moved on to CarriedOut (roadmap 1.20 PR 4b).
        Assert.Equal("((\"CarriedOutAtUtc\" IS NOT NULL) AND ((\"Status\")::text = 'Confirmed'::text))", predicates["IX_CourtOrders_CarriedOutAtUtc"]);
        // One re-derive of a layer's areas waits at a time; those carried out, and the layer's first pass, are kept beside it
        // (roadmap 1.12 PR 6a, D22).
        Assert.Equal("(\"CompletedAtUtc\" IS NULL)", predicates["IX_AreaStampRuns_OneWaiting"]);
        // Whether a field contact past its period is on hold is asked of every contact listed: only a hold not released can keep one; the
        // released ones are kept beside them (roadmap 1.17 PR 6a, D19).
        Assert.Equal("(\"ReleasedAtUtc\" IS NULL)", predicates["IX_FieldContactHolds_FieldContactId_ReviewOn"]);
        // A report begun in one save carries the key the browser made for that start, once per agency, so the same start sent
        // twice is one report; every other report has none and they are any number (4.13 entry by type, E22).
        Assert.Equal("(\"StartKey\" IS NOT NULL)", predicates["IX_Incidents_AgencyId_StartKey"]);
        // A letter carries one estimate or charge; those told without a letter have none and are any number (post-MVP 17 PR 2).
        Assert.Equal("(\"LetterId\" IS NOT NULL)", predicates["IX_ReleaseFeeStatements_LetterId"]);

        // Few past values of an index record are of a detail row, or from a report, a merge, a proposal or an import (roadmap 1.29, D23).
        foreach (var column in new[] { "SourceOwnerId", "AlsoSourceOwnerId", "MergeId", "ProposalId", "RefersToNameId", "CorrectsFactId", "ClosedByOrderLineId" })
            Assert.Equal($"(\"{column}\" IS NOT NULL)", predicates[$"IX_IndexFacts_{column}"]);
        Assert.Equal("(\"ItemId\" IS NOT NULL)", predicates["IX_IndexFacts_ItemId_Field"]);
        Assert.Equal("(\"ImportProjectId\" IS NOT NULL)", predicates["IX_IndexFacts_ImportProjectId_ImportRowKey_SubjectId_Field"]);

        // An index added since, with a filter already known (another involvement link, say), needs no
        // entry here. One with a predicate not seen above is a new kind of filter, and its meaning
        // should be written down beside the others.
        var known = new HashSet<string>
        {
            "(\"DpsListVersion\" IS NULL)",
            "(\"DpsListVersion\" IS NOT NULL)",
            "(\"IsDeleted\" = false)",
            "(\"IncidentNum\" <> ''::text)",
            "(\"WithdrawnAtUtc\" IS NULL)",
            "((\"Outcome\")::text = 'Pending'::text)",
            "(\"LiftedAtUtc\" IS NULL)",
            "(\"UserId\" IS NOT NULL)",
            "(\"UnitId\" IS NOT NULL)",
            "(\"ChainSequence\" IS NOT NULL)",
            "(\"ChainSequence\" IS NULL)",
            UnsentNibrsSubmission,
            "(\"RemovedAtUtc\" IS NULL)",
            "((\"Status\")::text <> 'Disposed'::text)",
            "((\"State\")::text = 'Open'::text)",
            "((\"Role\")::text = 'Reporting'::text)",
            "((\"Role\")::text = ANY ((ARRAY['Arresting'::character varying, 'Transporting'::character varying])::text[]))",
            "(\"BadgeNumber\" IS NOT NULL)",
            "((\"Outcome\")::text = ANY ((ARRAY['Held'::character varying, 'Failed'::character varying])::text[]))",
            "(\"SourceMessageId\" IS NOT NULL)",
            "((\"Outcome\")::text = 'Waiting'::text)",
            "(\"BatchId\" IS NOT NULL)",
            OpenInterfaceRule,
            "(\"DueSinceUtc\" IS NOT NULL)",
            "(\"DraftDueUtc\" IS NOT NULL)",
            "(\"AcceptanceBatchId\" IS NOT NULL)",
            "(((\"Outcome\")::text = 'Failed'::text) AND (\"DueSinceUtc\" IS NULL))",
            "(\"EndedAtUtc\" IS NULL)",
            "(((\"SystemKind\")::text = 'StateSwitch'::text) AND ((\"Status\")::text = 'Live'::text))",
            "((\"Outcome\")::text = 'Asked'::text)",
            "((\"CarriedOutAtUtc\" IS NOT NULL) AND ((\"Status\")::text = 'Confirmed'::text))",
            "(\"CompletedAtUtc\" IS NULL)",
            "(\"ReleasedAtUtc\" IS NULL)",
            "(\"Occurrence\" > 1)",
            "(\"StartKey\" IS NOT NULL)",
            "(\"LetterId\" IS NOT NULL)",
            "(\"SourceOwnerId\" IS NOT NULL)", "(\"AlsoSourceOwnerId\" IS NOT NULL)", "(\"MergeId\" IS NOT NULL)", "(\"ProposalId\" IS NOT NULL)",
            "(\"RefersToNameId\" IS NOT NULL)", "(\"CorrectsFactId\" IS NOT NULL)", "(\"ClosedByOrderLineId\" IS NOT NULL)", "(\"ItemId\" IS NOT NULL)",
            "(\"ImportProjectId\" IS NOT NULL)",
        };
        var unknown = predicates.Where(p => !known.Contains(p.Value)).Select(p => $"{p.Key}: {p.Value}").ToList();
        Assert.True(
            unknown.Count == 0,
            "These partial indexes have a predicate this test does not know: " + string.Join("; ", unknown) + ". " +
            "Add each to EachPartialIndex_CoversTheRowsItIsMeantTo with the rows it is meant to cover, " +
            "so its filter in the entity configuration is checked against its meaning.");
    }

    [PostgresFact]
    public async Task AReport_HasAtMostOneReopenRequestWaiting()
    {
        // Two authors asking at the same moment both pass the aggregate's check; the index keeps one (roadmap 1.1 PR 8).
        var incident = new IncidentFactory().Create(new CreateIncidentRequest
        {
            JurisdictionId = Database.TenantId,
            AgencyId = Database.AgencyId,
            Details = new IncidentDetails { IncidentNum = "26-000777", LocalNum = "", Description = "Test", CFSNum = "" },
        });
        await using (var app = Database.CreateAppContext())
        {
            app.Incidents.Add(incident);
            await app.SaveChangesAsync();
        }

        await using var db = Database.CreateAppContext();
        Task<int> Insert(string outcome) => db.Database.ExecuteSqlAsync(
            $"INSERT INTO \"IncidentReopenRequests\" (\"Id\", \"IncidentId\", \"RequestedByUserId\", \"RequestedAtUtc\", \"Reason\", \"Outcome\") VALUES ({Guid.NewGuid()}, {incident.Id}, {Guid.NewGuid()}, {DateTime.UtcNow}, {"Reason."}, {outcome})");
        await Insert(ReopenRequestOutcomes.Declined);
        await Insert(ReopenRequestOutcomes.Pending);
        await Insert(ReopenRequestOutcomes.Withdrawn);

        var error = await Assert.ThrowsAnyAsync<Exception>(() => Insert(ReopenRequestOutcomes.Pending));
        Assert.Contains("IX_IncidentReopenRequests_IncidentId_Pending", error.Message);
    }

    [PostgresFact]
    public async Task IncidentNumbers_AreUniquePerAgency_ExceptWhileBlank()
    {
        Incident NewIncident(Guid agencyId, string number) => new IncidentFactory().Create(new CreateIncidentRequest
        {
            JurisdictionId = Database.TenantId,
            AgencyId = agencyId,
            Details = new IncidentDetails { IncidentNum = number, LocalNum = "", Description = "Test", CFSNum = "" },
        });

        await using (var app = Database.CreateAppContext())
        {
            // Two rows with a blank number, and the same number at another agency: all allowed. The
            // factory refuses a blank number, so the blanks are set on the tracked entities; the index
            // is what is under test, not the factory.
            var blankOne = NewIncident(Database.AgencyId, "placeholder-1");
            var blankTwo = NewIncident(Database.AgencyId, "placeholder-2");
            app.Incidents.AddRange(
                blankOne,
                blankTwo,
                NewIncident(Database.AgencyId, "26-000001"),
                NewIncident(Guid.NewGuid(), "26-000001"));
            app.Entry(blankOne).Property(i => i.IncidentNum).CurrentValue = "";
            app.Entry(blankTwo).Property(i => i.IncidentNum).CurrentValue = "";
            await app.SaveChangesAsync();
        }

        await using var duplicate = Database.CreateAppContext();
        duplicate.Incidents.Add(NewIncident(Database.AgencyId, "26-000001"));

        // The reports' own index stays beside the list of numbers in use (roadmap 3.10), for the image before it; it answers in the list's words.
        var error = await Assert.ThrowsAsync<DomainException>(() => duplicate.SaveChangesAsync());
        Assert.Equal("incident.number.taken", error.Code);
        Assert.Contains("IX_Incidents_JurisdictionId_AgencyId_IncidentNum", error.InnerException?.InnerException?.Message);
    }

    [PostgresFact]
    public async Task RecordNumbers_StartAtTheSeed_AndIncreaseByOne()
    {
        await using var app = Database.CreateAppContext();

        var first = NewCitation("First", new DateTime(2026, 1, 1), "CT-1");
        var second = NewCitation("Second", new DateTime(2026, 1, 2), "CT-2");

        app.Citations.Add(first);
        await app.SaveChangesAsync();
        app.Citations.Add(second);
        await app.SaveChangesAsync();

        Assert.Equal(10000, first.RecordNumber);
        Assert.Equal(10001, second.RecordNumber);
    }

    [PostgresFact]
    public async Task AStaleRowVersion_IsRefused()
    {
        Guid id;
        await using (var seed = Database.CreateAppContext())
        {
            var citation = NewCitation("Original", new DateTime(2026, 1, 1), "CT-1");
            seed.Citations.Add(citation);
            await seed.SaveChangesAsync();
            id = citation.Id;
        }

        await using var first = Database.CreateAppContext();
        await using var second = Database.CreateAppContext();
        var mine = await first.Citations.SingleAsync(c => c.Id == id);
        var theirs = await second.Citations.SingleAsync(c => c.Id == id);

        first.Entry(mine).Property(c => c.Description).CurrentValue = "Mine";
        await first.SaveChangesAsync();

        second.Entry(theirs).Property(c => c.Description).CurrentValue = "Theirs";
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => second.SaveChangesAsync());

        await using var check = Database.CreateAppContext();
        Assert.Equal("Mine", (await check.Citations.AsNoTracking().SingleAsync(c => c.Id == id)).Description);
    }

    [PostgresFact]
    public async Task AnInstant_ComesBackAsUtc_AndALocalValueAsUnspecified_WithTheSameDigits()
    {
        // Microsecond precision: PostgreSQL keeps six fractional digits, .NET seven.
        var created = new DateTime(2026, 11, 26, 14, 30, 15, 123, DateTimeKind.Unspecified).AddTicks(4560);
        var issued = new DateTime(2026, 11, 26, 8, 45, 0, DateTimeKind.Unspecified);
        Guid id;

        await using (var write = Database.CreateAppContext())
        {
            var citation = NewCitation("Kinds", issued, "CT-K");
            write.Citations.Add(citation);
            // No audit interceptor in this bare context, so the stamp is set by hand, with the kind
            // every existing caller has used: Unspecified, meaning UTC.
            write.Entry(citation).Property(c => c.CreatedAt).CurrentValue = created;
            await write.SaveChangesAsync();
            id = citation.Id;
        }

        await using var read = Database.CreateAppContext();
        var stored = await read.Citations.AsNoTracking().SingleAsync(c => c.Id == id);

        Assert.Equal(DateTimeKind.Utc, stored.CreatedAt.Kind);
        Assert.Equal(created.Ticks, stored.CreatedAt.Ticks);
        Assert.Equal(DateTimeKind.Unspecified, stored.IssueDate.Kind);
        Assert.Equal(issued.Ticks, stored.IssueDate.Ticks);

        // And the database holds them as the instant and the wall-clock time they are.
        Assert.Equal(
            "2026-11-26 14:30:15.123456",
            Database.Query($"SELECT to_char(\"CreatedAt\" AT TIME ZONE 'UTC', 'YYYY-MM-DD HH24:MI:SS.US') FROM \"Citations\" WHERE \"Id\" = '{id}'").Single());
        Assert.Equal(
            "2026-11-26 08:45:00",
            Database.Query($"SELECT to_char(\"IssueDate\", 'YYYY-MM-DD HH24:MI:SS') FROM \"Citations\" WHERE \"Id\" = '{id}'").Single());
        Assert.Equal(
            new[] { "timestamp with time zone", "timestamp without time zone" },
            Database.Query(
                "SELECT data_type FROM information_schema.columns WHERE table_name = 'Citations' " +
                "AND column_name IN ('CreatedAt', 'IssueDate') ORDER BY column_name").ToArray());
    }

    [PostgresFact]
    public async Task AUtcAndALocalInstant_AreStoredAsTheSameMoment()
    {
        // On a machine whose own zone is UTC (CI is one) a Local value has the same digits as its UTC
        // one, so this shows only that a Local kind is accepted. That it is converted, not relabelled,
        // is shown in a fixed zone by DateTimeKindConventionTests.ALocalInstant_IsConvertedToUtc.
        var utc = new DateTime(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc);
        Guid utcId, localId;

        await using (var write = Database.CreateAppContext())
        {
            var fromUtc = NewCitation("Utc", new DateTime(2026, 6, 1), "CT-U");
            var fromLocal = NewCitation("Local", new DateTime(2026, 6, 1), "CT-L");
            write.Citations.AddRange(fromUtc, fromLocal);
            write.Entry(fromUtc).Property(c => c.CreatedAt).CurrentValue = utc;
            write.Entry(fromLocal).Property(c => c.CreatedAt).CurrentValue = utc.ToLocalTime();
            await write.SaveChangesAsync();
            (utcId, localId) = (fromUtc.Id, fromLocal.Id);
        }

        await using var read = Database.CreateAppContext();
        var stored = await read.Citations.AsNoTracking()
            .Where(c => c.Id == utcId || c.Id == localId)
            .Select(c => c.CreatedAt)
            .ToListAsync();

        Assert.All(stored, value => Assert.Equal(utc, value));
    }

    [PostgresFact]
    public async Task QueryParameters_OfEitherKind_AreAccepted()
    {
        await using (var write = Database.CreateAppContext())
        {
            var citation = NewCitation("Filtered", new DateTime(2026, 3, 1, 9, 0, 0), "CT-F");
            write.Citations.Add(citation);
            write.Entry(citation).Property(c => c.CreatedAt).CurrentValue = new DateTime(2026, 3, 1, 15, 0, 0, DateTimeKind.Utc);
            await write.SaveChangesAsync();
        }

        // What callers pass today: DateTime.UtcNow (Utc), a value built from parts (Unspecified), and a
        // wall-clock bound. Each goes through its column's converter.
        var utcBound = new DateTime(2026, 3, 2, 0, 0, 0, DateTimeKind.Utc);
        var unspecifiedBound = new DateTime(2026, 3, 1, 0, 0, 0);
        var wallClockBound = new DateTime(2026, 3, 1, 12, 0, 0);

        await using var read = Database.CreateAppContext();
        var found = await read.Citations.AsNoTracking()
            .Where(c => c.CreatedAt < utcBound && c.CreatedAt >= unspecifiedBound && c.IssueDate < wallClockBound)
            .OrderBy(c => c.CreatedAt).ThenBy(c => c.IssueDate)
            .Select(c => c.Description)
            .ToListAsync();

        Assert.Equal(new[] { "Filtered" }, found);
    }

    [PostgresFact]
    public async Task Text_SortsAsPeopleExpect_NotByCodePoint()
    {
        await using (var write = Database.CreateAppContext())
        {
            var day = new DateTime(2026, 1, 1);
            write.Citations.AddRange(
                NewCitation("baker", day, "CT-1"),
                NewCitation("Adams", day, "CT-2"),
                NewCitation("adams", day, "CT-3"),
                NewCitation("Baker", day, "CT-4"));
            await write.SaveChangesAsync();
        }

        await using var read = Database.CreateAppContext();
        var sorted = await read.Citations.AsNoTracking()
            .OrderBy(c => c.Description)
            .Select(c => c.Description)
            .ToListAsync();

        // SQLite would give Adams, Baker, adams, baker.
        Assert.Equal(new[] { "adams", "Adams", "baker", "Baker" }, sorted);
    }

    [PostgresFact]
    public async Task TextComparison_IsCaseSensitive_UnlessTheQueryLowerCasesBothSides()
    {
        await using (var write = Database.CreateAppContext())
        {
            write.Citations.Add(NewCitation("Speeding in a School Zone", new DateTime(2026, 1, 1), "CT-1"));
            await write.SaveChangesAsync();
        }

        await using var read = Database.CreateAppContext();
        var term = "school";

        Assert.False(await read.Citations.AnyAsync(c => EF.Functions.Like(c.Description, "%" + term + "%")));
        Assert.False(await read.Citations.AnyAsync(c => c.Description.Contains(term)));
        Assert.True(await read.Citations.AnyAsync(c => c.Description.ToLower().Contains(term.ToLower())));
    }

    [PostgresFact]
    public async Task TheChargeSearch_IgnoresCase_AndTakesWildcardsLiterally()
    {
        var tenant = new TestTenantProvider(Database.TenantId, Database.AgencyId);
        await using (var write = Database.CreateAppContext())
        {
            await new SeedChargesHandler(write, tenant).Handle(
                new SeedChargesCommand(File.ReadAllText(ChargeSeedFile.Path)), CancellationToken.None);
        }

        // This row's section has an upper-case letter where the search below has a lower-case one, so it shows the
        // column is lower-cased too.
        await using (var write = Database.CreateAppContext())
        {
            await new CreateChargeHandler(write, tenant).Handle(
                new CreateChargeCommand("Possession of a Controlled Substance", "", "Group A", "Society", "35A",
                    OffenseLevel.StateJailFelony, false, StatuteCode: "HSC", StatuteCitation: "481.115(B)"),
                CancellationToken.None);
        }

        async Task<int> CountAsync(string term)
        {
            await using var read = Database.CreateAppContext();
            return (await new SearchChargesHandler(read, tenant).Handle(new SearchChargesQuery(term), CancellationToken.None)).Count;
        }

        // PostgreSQL's LIKE is case-sensitive; the search lower-cases both sides.
        Assert.NotEqual(0, await CountAsync("disorderly CONDUCT"));
        Assert.NotEqual(0, await CountAsync("pc 38.02(B-1)"));
        Assert.Equal(1, await CountAsync("HSC 481.115(b)"));
        // _ and % are literal, as on SQLite.
        Assert.Equal(0, await CountAsync("PC 32._1"));
        Assert.Equal(0, await CountAsync("Dis_rderly"));
        Assert.Equal(0, await CountAsync("Disorderly%Conduct"));
    }

    /// <summary>
    /// PostgreSQL's collation sorts "Burglary" before "BURGLARY OF HABITATION" (case is weighed last), so by name alone
    /// the generic row came first in the picker (write-flow audit item 6). The rows that cite a statute come first, and
    /// a DPS generic Class C code (statute "X CLASS C") counts as citing none.
    /// </summary>
    [PostgresFact]
    public async Task TheChargeSearch_ListsTheRowsThatCiteAStatute_First()
    {
        var tenant = new TestTenantProvider(Database.TenantId, Database.AgencyId);
        var listDate = new DateOnly(2025, 9, 1);
        await using (var write = Database.CreateAppContext())
        {
            write.Charges.AddRange(
                new Charge(Database.TenantId, Database.AgencyId, UsStates.Texas, "Burglary", "", "", "", "220",
                    OffenseLevel.FelonyUnspecified, false),
                Charge.FromDpsList(Database.TenantId, Database.AgencyId, "22990003", "BURGLARY OF HABITATION", "PC", "30.02(c)(2)",
                    OffenseLevel.SecondDegreeFelony, 20, listDate),
                Charge.FromDpsList(Database.TenantId, Database.AgencyId, "23999999", "THEFT CLASS C", "X", "CLASS C",
                    OffenseLevel.ClassCMisdemeanor, 20, listDate),
                Charge.FromDpsList(Database.TenantId, Database.AgencyId, "23990011", "THEFT PROP >=$100<$750", "PC", "31.03(e)(2)",
                    OffenseLevel.ClassBMisdemeanor, 20, listDate));
            await write.SaveChangesAsync();
        }

        async Task<IReadOnlyList<string>> NamesAsync(string term)
        {
            await using var read = Database.CreateAppContext();
            return (await new SearchChargesHandler(read, tenant).Handle(new SearchChargesQuery(term), CancellationToken.None))
                .Select(c => c.OffenseName).ToList();
        }

        Assert.Equal(["BURGLARY OF HABITATION", "Burglary"], await NamesAsync("burglary"));
        Assert.Equal(["THEFT PROP >=$100<$750", "THEFT CLASS C"], await NamesAsync("theft"));
    }

    [PostgresFact]
    public async Task TheAccountsSchema_Builds_AndSavesAJurisdictionAnAgencyAndAUser()
    {
        using var accounts = new PostgresTestDatabase();
        await using (var write = accounts.CreateAuthContext())
        {
            await write.Database.EnsureCreatedAsync();

            var jurisdiction = Jurisdiction.Create("Demo County", "TX", "DEMO");
            var agency = Agency.Create(jurisdiction.Id, "Demo Police Department", "DPD");
            var user = new ApplicationUser
            {
                UserName = "officer@example.test",
                NormalizedUserName = "OFFICER@EXAMPLE.TEST",
                Email = "officer@example.test",
                NormalizedEmail = "OFFICER@EXAMPLE.TEST",
                FirstName = "Test",
                LastName = "Officer",
                IsActive = true,
                JurisdictionId = jurisdiction.Id,
                AgencyId = agency.Id,
                LockoutEnd = DateTimeOffset.UtcNow.AddYears(100),
            };

            write.Jurisdictions.Add(jurisdiction);
            write.Agencies.Add(agency);
            write.Users.Add(user);
            write.UserAgencies.Add(ApplicationUserAgency.Create(user.Id, agency.Id));
            write.UserClaims.Add(new IdentityUserClaim<string> { UserId = user.Id, ClaimType = "demo", ClaimValue = "1" });
            await write.SaveChangesAsync();
        }

        await using var read = accounts.CreateAuthContext();
        var stored = await read.Users.AsNoTracking().SingleAsync();

        Assert.Equal("officer@example.test", stored.Email);
        Assert.Equal(TimeSpan.Zero, stored.LockoutEnd!.Value.Offset);
        Assert.Equal(TimeSpan.Zero, (await read.Agencies.AsNoTracking().SingleAsync()).CreatedAtUtc.Offset);
        Assert.Equal(1, await read.UserClaims.CountAsync());
        // AuthDbContext keeps its tables in their own schema.
        Assert.Equal("auth", accounts.Query("SELECT DISTINCT schemaname FROM pg_tables WHERE tablename = 'Agencies'").Single());
    }
}
