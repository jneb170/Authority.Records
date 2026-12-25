using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Admin.Queries.GetAuditLogs;
using Modules.Records.Application.Arrests.Queries.GetArrestByRecordNumber;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Application.Incidents.Queries.GetIncidentsPage;
using Modules.Records.Application.Narratives.Commands.CreateNarrative;
using Modules.Records.Application.ReadModels;
using Modules.Records.Application.Restrictions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Restrictions;

/// <summary>
/// What the audit log offers to filter by (<see cref="AuditLogFilterLists"/>), which it finds without reading every row of the log: to each kind of
/// reader the severities, record types and actions of the rows they may see, and none that is only on rows left out for them.
/// </summary>
public sealed class AuditLogFilterListsTests : AuditLogOfRecordsHarness
{
    private static readonly Guid Author = Guid.NewGuid();
    private static readonly Guid Somebody = Guid.NewGuid();

    /// <summary>On rows that everybody who reads the log may see.</summary>
    private const string Late = "WrittenLate";

    private void As(Guid user, string role)
    {
        (UserRoles[user], UserAgencies[user]) = (role, AgencyA);
        ActAs(user, AgencyA);
        ActInRole(role);
    }

    private void AsAuthorWithout(params string[] permissions)
    {
        AsReaderWithout(permissions);
        ActAs(Author, AgencyA);
    }

    private void AsPlatformAdministrator()
    {
        ActAs(Guid.NewGuid(), Guid.Empty);
        ActInRole(RoleNames.Super);
    }

    /// <summary>
    /// A log with every kind of row that is left out for somebody: an arrest that was read and a report that its author wrote on, both sealed since, a
    /// report marked Sensitive, a victim's name in force as a pseudonym, a report to the state, and the log read and filtered by a sealed record's number.
    /// </summary>
    private async Task WriteAsync()
    {
        await PseudonymInForceAsync();
        var records = await OfOneNumberAsync();
        AsAuthorWithout();
        var (closed, marked) = (await CreateIncidentAsync(), await CreateIncidentAsync());
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, closed, "Report", "The suspect was found at the scene."));
        await Send(new GetIncidentsPageQuery());
        AsCustodian();
        await Send(new GetArrestByRecordNumberQuery(records[AuditSubjects.Arrest].Number));
        await Send(new RestrictRecordCommand(RestrictableRecordTypes.Incident, marked, RestrictionCategories.Sensitive, "An officer is looked into."));
        await RowsAsync(new(RecordNumber: records[AuditSubjects.Arrest].Number));
        await using var db = CreateDb();
        db.AuditLogReadModels.AddRange(
            Row(AuditCategories.Change, "NibrsReport", "NibrsReportAccepted", "Information", TimeSpan.Zero),
            // Kept from everybody who does not manage the log, whichever severity is on no other row.
            Row(AuditCategories.Integrity, AuditSubjects.AuditEntry, "BreakDetected", "Critical", TimeSpan.Zero),
            Row(AuditCategories.Of(AuditKind.Search), "OnlyOfTheSealed", "OnlyOfTheSealed", "Notice", TimeSpan.Zero, new AuditSubject(AuditSubjects.Arrest, records[AuditSubjects.Arrest].Id, null)));
        await db.SaveChangesAsync();
        await SealAsync(AuditSubjects.Incident, closed);
        await SealAsync(AuditSubjects.Arrest, records[AuditSubjects.Arrest].Id);
    }

    /// <summary>The severities, types and actions of every row the reader who is acting may see, as the page shows them; those of a sealed record's, which it shows without, are left out.</summary>
    private async Task<(List<string> Severities, List<string> Types, List<string> Actions)> ShownAsync(Func<AuditLogSearchRequest, Task<AuditLogQueryResult>> read, string? category)
    {
        var rows = new List<AuditLogEntryDto>();
        // Up to now: each of these looks writes a row of its own.
        var asked = new AuditLogSearchRequest(PageSize: 200, Category: category, ToUtc: DateTime.UtcNow.AddMinutes(30), SortDescending: false);
        while (true)
        {
            var page = await read(asked);
            rows.AddRange(page.Items);
            if (page.Items.Count == 0 || page.PageNumber * page.PageSize >= page.TotalCount)
                break;
            asked = asked with { PageNumber = asked.PageNumber + 1 };
        }
        static List<string> Of(IEnumerable<string> values) => values.Distinct().Order(StringComparer.Ordinal).ToList();
        var told = rows.Where(r => r.RecordType != AuditLogQueryExecutor.SealedRecordType).ToList();
        // A row about no record has no type, and no filter finds the rows without one: it is not offered.
        return (Of(rows.Select(r => r.Severity)), Of(told.Select(r => r.RecordType).Where(type => type.Length > 0)), Of(told.Select(r => r.ActionType)));
    }

    /// <summary>
    /// First with a short log, which is read whole, and then with so many later rows that none of these is among those read first.
    /// </summary>
    [Fact]
    public async Task Each_kind_of_reader_is_offered_what_the_rows_they_may_see_say_and_nothing_else()
    {
        await WriteAsync();
        Task<AuditLogQueryResult> OfTheAgency(AuditLogSearchRequest asked) => Send(new GetJurisdictionAuditLogsQuery(asked));
        Task<AuditLogQueryResult> OfThePlatform(AuditLogSearchRequest asked) => Send(new GetSuperAuditLogsQuery(asked));
        // Who reads, and what is in the log that they are not offered.
        (string Who, Action Act, Func<AuditLogSearchRequest, Task<AuditLogQueryResult>> Read, string[] Withheld)[] readers =
        [
            ("a custodian of records", AsCustodian, OfTheAgency, []),
            ("an administrator", () => As(Somebody, RoleNames.Admin), OfTheAgency, ["OnlyOfTheSealed"]),
            ("an auditor", () => As(Somebody, RoleNames.Auditor), OfTheAgency, ["OnlyOfTheSealed", "NibrsReport", "NibrsReportAccepted"]),
            ("command staff", () => As(Somebody, RoleNames.Command), OfTheAgency,
                ["OnlyOfTheSealed", "NibrsReport", "NibrsReportAccepted", "BreakDetected", "Critical", nameof(AuditKind.AuditRead)]),
            ("a platform administrator", AsPlatformAdministrator, OfThePlatform, ["OnlyOfTheSealed", "NibrsReport", "NibrsReportAccepted"]),
            ("who wrote a report that is sealed", () => AsAuthorWithout(Permissions.RestrictedSealed), OfTheAgency, ["OnlyOfTheSealed"]),
            ("who took part in a marked record", () => AsAuthorWithout(Permissions.RestrictedSealed, Permissions.RestrictedSensitive, Permissions.RestrictedInternal),
                OfTheAgency, ["OnlyOfTheSealed", "RecordRestrictionApplied"]),
            ("who is not told of protected names", () => AsReaderWithout(Permissions.RestrictedSealed, Permissions.RecordsPseudonym), OfTheAgency, ["OnlyOfTheSealed"]),
        ];

        foreach (var late in new[] { false, true })
        {
            if (late)
            {
                await using var db = CreateDb();
                db.AuditLogReadModels.AddRange(Enumerable.Range(0, AuditLogFilterLists.Sample + 1).Select(_ => Row(AuditCategories.Change, Late, Late, Late, TimeSpan.FromHours(1))));
                await db.SaveChangesAsync();
            }
            foreach (var (who, act, read, withheld) in readers)
            {
                foreach (var category in new[] { null, AuditLogCategoryFilters.Changes, AuditLogCategoryFilters.Access })
                {
                    act();
                    var (severities, types, actions) = await ShownAsync(read, category);
                    if (late && category != AuditLogCategoryFilters.Access)
                        foreach (var values in new[] { severities, types, actions })
                        {
                            values.Add(Late);
                            values.Sort(StringComparer.Ordinal);
                        }
                    // The dates asked for do not decide what is offered.
                    var offered = await read(new(PageSize: 1, Category: category, ToUtc: DateTime.UtcNow.AddYears(-1)));
                    static string All(IEnumerable<string> severities, IEnumerable<string> types, IEnumerable<string> actions) =>
                        $"{string.Join(", ", severities)}\n{string.Join(", ", types)}\n{string.Join(", ", actions)}";
                    Assert.True(All(severities, types, actions) == All(offered.AvailableSeverities, offered.AvailableRecordTypes, offered.AvailableActionTypes),
                        $"To {who}, {category ?? "every kind"}{(late ? ", in a long log" : "")}, the rows say\n{All(severities, types, actions)}\nand offered are\n"
                        + All(offered.AvailableSeverities, offered.AvailableRecordTypes, offered.AvailableActionTypes));
                    Assert.Empty(withheld.Intersect([.. offered.AvailableSeverities, .. offered.AvailableRecordTypes, .. offered.AvailableActionTypes]));
                }
            }
        }

        // Each of those is in the log, on a row that the custodian is given.
        AsCustodian();
        var everything = await OfTheAgency(new());
        Assert.Empty(readers.SelectMany(r => r.Withheld).Except([.. everything.AvailableSeverities, .. everything.AvailableRecordTypes, .. everything.AvailableActionTypes]));
    }

    [Fact]
    public async Task However_few_rows_are_read_first_the_lists_are_each_columns_values()
    {
        await using var db = CreateDb();
        await db.AuditLogReadModels.ExecuteDeleteAsync(); // those of the agency's settings
        await AssertAreEachColumnsValuesAsync(db, JurisdictionId, AgencyA);
    }

    /// <summary>
    /// An empty log, and one of three months in which some values are common, some are on a single row and some are on none that is asked for, read by several filters,
    /// with some rows shown without their type: what <see cref="AuditLogFilterLists"/> finds against each column's distinct values in the database's own order.
    /// </summary>
    internal static async Task AssertAreEachColumnsValuesAsync(AppDbContext db, Guid jurisdictionId, Guid agencyId)
    {
        var log = db.AuditLogReadModels.AsNoTracking();
        var ofNothing = await AuditLogFilterLists.OfAsync(db, log, log, CancellationToken.None);
        Assert.Empty(ofNothing.Severities.Concat(ofNothing.RecordTypes).Concat(ofNothing.ActionTypes));

        string[] types = [string.Empty, "Incident", "incident", "Incident report", "Zone", "Ärende", "arrest", "_note"];
        var newest = new DateTime(2026, 12, 20, 12, 0, 0, DateTimeKind.Utc);
        var mine = Guid.NewGuid();
        db.AuditLogReadModels.AddRange(Enumerable.Range(0, 400).Select(n => AuditLogReadModel.Create(Guid.NewGuid(), Guid.NewGuid(), "Event",
            // Three rows at a time have the same time; the last fifty are one piece of work of a moment.
            n % 97 == 5 ? "Warning" : n == 201 ? "Critical" : "Information", n < 50 ? newest : newest.AddHours(-(n / 3) * 16), jurisdictionId, Guid.NewGuid(), 1,
            n < 50 ? "Incident" : n == 333 ? "Once" : types[n * 7 % types.Length], n < 50 ? "Update" : n == 77 ? "Once" : $"Act {n * 5 % 11}", n % 4 == 0 ? mine : null, "Written.", "{}",
            agencyId: agencyId)));
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        (string Name, IQueryable<AuditLogReadModel> Rows, IQueryable<AuditLogReadModel> SayingTheirType)[] readers =
        [
            ("all", log, log),
            ("none", log.Where(x => x.EventType == "None"), log.Where(x => x.EventType == "None")),
            ("without a type and an action", log.Where(x => x.RecordType != "Zone" && x.ActionType != "Act 3"), log.Where(x => x.RecordType != "Zone" && x.ActionType != "Act 3")),
            ("only the rare", log.Where(x => x.Severity != "Information"), log.Where(x => x.Severity != "Information")),
            ("one user's, some without a type", log.Where(x => x.UserId == mine), log.Where(x => x.UserId == mine && x.RecordType != "arrest")),
            ("all, none with a type", log, log.Where(x => x.EventType == "None")),
        ];
        foreach (var (name, rows, sayingTheirType) in readers)
        {
            var before = string.Join("\n",
                string.Join('|', await rows.Select(x => x.Severity).Distinct().OrderBy(x => x).ToListAsync()),
                string.Join('|', await sayingTheirType.Select(x => x.RecordType).Distinct().OrderBy(x => x).ToListAsync()),
                string.Join('|', await sayingTheirType.Select(x => x.ActionType).Distinct().OrderBy(x => x).ToListAsync()));
            foreach (var sample in new[] { 0, 1, 7, 60, AuditLogFilterLists.Sample })
            {
                var lists = await AuditLogFilterLists.OfAsync(db, rows, sayingTheirType, CancellationToken.None, sample);
                Assert.Equal((name, sample, before),
                    (name, sample, string.Join("\n", string.Join('|', lists.Severities), string.Join('|', lists.RecordTypes), string.Join('|', lists.ActionTypes))));
            }
        }

        // Without an index of its own a column's values are read from every row, once for each value.
        foreach (var column in new[] { nameof(AuditLogReadModel.Severity), nameof(AuditLogReadModel.RecordType), nameof(AuditLogReadModel.ActionType) })
            Assert.Contains(db.Model.FindEntityType(typeof(AuditLogReadModel))!.GetIndexes(), i => i.Properties.Count == 1 && i.Properties[0].Name == column);
    }

    /// <summary>
    /// A change is told for a sealed record's by its text alone where the row was filed under something else. Each id in the text counts, written as the log writes ids.
    /// </summary>
    [Fact]
    public async Task A_change_that_names_a_sealed_record_in_its_text_alone_is_left_out_for_who_made_it()
    {
        var records = await OfOneNumberAsync();
        var (closed, open) = (records[AuditSubjects.Citation].Id, records[AuditSubjects.Arrest].Id);
        AuditLogReadModel Changed(string payload, Guid by) => AuditLogReadModel.Create(Guid.NewGuid(), Guid.NewGuid(), "SomethingChanged", "Information", DateTime.UtcNow,
            JurisdictionId, Guid.NewGuid(), 1, AuditSubjects.Location, "Update", by, "Changed.", payload, agencyId: AgencyA);
        AuditLogReadModel[] naming =
        [
            Changed($$"""{"OwnerId":"{{closed}}"}""", Reader), Changed($$"""{"First":"{{open}}","Then":["{{Guid.NewGuid()}}","{{closed}}"]}""", Reader), Changed($"ab{closed}cd", Reader),
        ];
        AuditLogReadModel[] others =
            [Changed($$"""{"OwnerId":"{{open}}"}""", Reader), Changed("{}", Reader), Changed($$"""{"OwnerId":"{{closed:N}}"}""", Reader), Changed($$"""{"OwnerId":"{{closed}}"}""", Custodian)];
        await using (var db = CreateDb())
        {
            db.AuditLogReadModels.AddRange([.. naming, .. others]);
            await db.SaveChangesAsync();
        }
        async Task<HashSet<Guid>> ListedAsync() => (await RowsAsync()).Select(r => r.Id).Where(id => naming.Concat(others).Any(r => r.Id == id)).ToHashSet();
        AsReaderWithout(Permissions.RestrictedSealed);
        Assert.Equal(naming.Concat(others).Select(r => r.Id).ToHashSet(), await ListedAsync());
        await SealAsync(AuditSubjects.Citation, closed);
        AsReaderWithout(Permissions.RestrictedSealed);
        Assert.Equal(others.Select(r => r.Id).ToHashSet(), await ListedAsync());
        AsCustodian();
        Assert.Equal(naming.Concat(others).Select(r => r.Id).ToHashSet(), await ListedAsync());
    }

    /// <summary>A read of the log that was filtered by a sealed record's number is looked for among these requests alone.</summary>
    [Fact]
    public void The_requests_that_read_the_log_by_a_number_are_all_known() =>
        Assert.Equal(AuditLogQueryExecutor.ReadsOfThisLog.Order(StringComparer.Ordinal), typeof(AuditLogSearchRequest).Assembly.GetTypes()
            .Where(t => typeof(MediatR.IBaseRequest).IsAssignableFrom(t) && t.GetProperties().Any(p => p.PropertyType == typeof(AuditLogSearchRequest)))
            .Select(t => t.Name).Order(StringComparer.Ordinal));

    private AuditLogReadModel Row(string category, string type, string act, string severity, TimeSpan later, params AuditSubject[] found) =>
        AuditLogReadModel.CreateAccess(new AuditAccessEntry
        {
            Category = category, ActionType = act, EventType = act, RequestName = act, Outcome = AuditOutcomes.Succeeded, Severity = severity,
            OccurredOnUtc = DateTime.UtcNow + later, JurisdictionId = JurisdictionId, AgencyId = AgencyA, UserId = Custodian, Source = AuditSources.Web,
            Message = "Written by the test.", Payload = "{}", Subjects = found.Length > 0 ? found : [AuditSubject.ById(type, Guid.NewGuid())],
        }, "Custodian");
}
