using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Admin.Queries.GetAuditLogs;
using Modules.Records.Application.Release.Copies;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Application.Restrictions;
using Modules.Records.Domain.Common;

namespace Infrastructure.IntegrationTests.Release;

/// <summary>
/// Audit rows written before #583 that name a release copy or a victim pseudonym and no incident: a copy's views, its
/// decided and discarded rows, its print (issuing it) and the download of its stored file, and a refused change to a copy
/// or a pseudonym. No record was stamped on them when they were written, so the audit viewer works out their incident when
/// the log is read, as it does a filing's, and withholds their text, and keeps the text search from matching it, as it does
/// for every other row about that incident (the owner's decision of 7 December 2026 on #583's question 1).
/// </summary>
public sealed partial class ReleaseCopyFlowTests
{
    /// <summary>
    /// What each row's action is: the copies' own rows (each prepared, viewed and decided; the first discarded; the second
    /// viewed again to issue it, printed as issued, and its stored file exported), the refused changes, and the pseudonym's
    /// recording.
    /// </summary>
    private static readonly string[] CopyAndPseudonymRowKinds =
    [
        "Prepared", "View", "Decided", "Discarded", "Prepared", "View", "Decided", "View", "Print", "Export", "Change", "Change",
        "PseudonymRecorded",
    ];

    /// <summary>
    /// Searches that match these rows' messages for a reader who may read them, in any letter case (roadmap 1.4 PR 6b2), and
    /// the rows each finds: "releasecopy" a view's, a print's and a refused change's message, and the file download's, which
    /// names GetReleaseCopyFile; "Release copy" the copies' own rows' messages, "victimpseudonym" the refused withdrawal's, and
    /// "Exported" the file download's.
    /// </summary>
    private static readonly (string Text, string[] Kinds)[] CopyAndPseudonymSearches =
    [
        ("releasecopy", ["View", "View", "View", "Print", "Change", "Export"]),
        ("Release copy", ["Prepared", "Decided", "Discarded", "Prepared", "Decided"]),
        ("victimpseudonym", ["Change"]),
        ("Exported", ["Export"]),
    ];

    /// <summary>
    /// A report with a pseudonym in force; a copy of it viewed, decided and discarded; another decided in full, issued by
    /// another clerk and its stored file downloaded; and a refused change to the first copy and to the pseudonym by a clerk
    /// who may make neither. Then every row about a copy or the pseudonym loses its stamped record, as such a row was written
    /// before #583. Returns the report and the ids the rows are about.
    /// </summary>
    private async Task<(Report Report, Guid[] Ids)> UnstampedCopyAndPseudonymRowsAsync()
    {
        var report = await ReportAsync(("Pseudovictim", "Alma", Adult, "Victim"));
        var pseudonymId = await Send(new RecordVictimPseudonymCommand(report.People[0], "A.B.", VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 20)));
        var copyId = await CopyAsync(report);
        await WorkbenchAsync(copyId);
        var decided = await DecideAsync(copyId, [Include("incident.number")]);
        await Send(new DiscardReleaseCopyCommand(copyId, Guid.Parse(decided), "Started under the wrong request."));
        var issuedId = await CopyAsync(report);
        await DecideAllAsync(issuedId);

        var (userId, agencyId, permissions) = Acting;
        ActAs(UserB, AgencyA);
        await IssueAsync(issuedId);
        Assert.NotNull(await Send(new GetReleaseCopyFileQuery(issuedId)));

        ActAs(Guid.NewGuid(), AgencyA);
        ActWith(Clerk.Where(p => p != Permissions.ReleasePrepare && p != Permissions.RecordsPseudonym).ToHashSet());
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => DecideAsync(copyId, [Include("incident.status")]));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new WithdrawVictimPseudonymCommand(pseudonymId, null, "In error")));
        ActAs(userId, agencyId);
        ActWith(permissions);

        Guid[] ids = [copyId, issuedId, pseudonymId];
        await using var db = CreateDb();
        var unstamped = await db.AuditLogReadModels.IgnoreQueryFilters()
            .Where(a => ids.Contains(a.AggregateId))
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.RestrictedRecordId, (Guid?)null));
        Assert.Equal(CopyAndPseudonymRowKinds.Length, unstamped);
        return (report, ids);
    }

    /// <summary>The rows about the copies or the pseudonym the reader finds in their agency's viewer, with the text searched for if any.</summary>
    private async Task<IReadOnlyList<AuditLogEntryDto>> CopyAndPseudonymRowsAsync(Guid[] ids, string? text = null) =>
        (await Send(new GetJurisdictionAuditLogsQuery(new AuditLogSearchRequest(SearchText: text, FromUtc: DateTime.UtcNow.AddDays(-15), ToUtc: DateTime.UtcNow.AddDays(15), PageSize: 200)))).Items
            .Where(r => ids.Contains(r.AggregateId))
            .ToList();

    /// <summary>Each search finds exactly its rows for a reader who may read them all.</summary>
    private async Task SearchesFindTheirRowsAsync(Guid[] ids)
    {
        foreach (var (text, kinds) in CopyAndPseudonymSearches)
            Assert.Equal(kinds.Order(), (await CopyAndPseudonymRowsAsync(ids, text)).Select(r => r.ActionType).Order());
    }

    [Fact]
    public async Task Rows_naming_a_copy_or_a_pseudonym_and_no_incident_are_withheld_with_their_restricted_report_and_never_matched_by_the_search()
    {
        var (report, ids) = await UnstampedCopyAndPseudonymRowsAsync();
        await Send(new RestrictRecordCommand(RestrictableRecordTypes.Incident, report.IncidentId, RestrictionCategories.Sensitive, "Informant."));

        // An audit reader of the agency who does not qualify for the restriction and took no part in the report: who did what
        // to which record, and when, stays; the text does not, and a search for it finds none of the rows.
        ActAs(Guid.NewGuid(), AgencyA);
        ActWith(Clerk.Where(p => p != Permissions.RestrictedSensitive).ToHashSet());
        var rows = await CopyAndPseudonymRowsAsync(ids);
        Assert.Equal(CopyAndPseudonymRowKinds.Order(), rows.Select(r => r.ActionType).Order());
        Assert.All(rows, r =>
        {
            Assert.True(r.RecordRestricted, $"{r.RecordType} {r.ActionType}: {r.Message}");
            Assert.Equal(AuditLogQueryExecutor.RestrictedMessage, r.Message);
            Assert.Empty(r.Payload);
            Assert.Null(r.NavigationUrl);
        });
        foreach (var (text, _) in CopyAndPseudonymSearches)
            Assert.Empty(await CopyAndPseudonymRowsAsync(ids, text));

        // A reader who qualifies reads them in full, and each search finds its rows.
        ActWith(Clerk);
        Assert.All(await CopyAndPseudonymRowsAsync(ids), r =>
        {
            Assert.False(r.RecordRestricted, $"{r.RecordType} {r.ActionType}");
            Assert.NotEmpty(r.Payload);
        });
        await SearchesFindTheirRowsAsync(ids);
    }

    [Fact]
    public async Task Rows_naming_a_copy_or_a_pseudonym_and_no_incident_are_withheld_from_a_reader_without_records_pseudonym_and_never_matched_by_the_search()
    {
        var (_, ids) = await UnstampedCopyAndPseudonymRowsAsync();

        // No restriction: the report has a pseudonym in force (1.27 PR 3), which keeps these rows' text from an audit reader
        // without records.pseudonym, and a search for it finds none of them.
        ActAs(Guid.NewGuid(), AgencyA);
        ActWith(Clerk.Where(p => p != Permissions.RecordsPseudonym).ToHashSet());
        var rows = await CopyAndPseudonymRowsAsync(ids);
        Assert.Equal(CopyAndPseudonymRowKinds.Order(), rows.Select(r => r.ActionType).Order());
        Assert.All(rows, r =>
        {
            Assert.False(r.RecordRestricted, $"{r.RecordType} {r.ActionType}");
            Assert.True(r.VictimPseudonymWithheld, $"{r.RecordType} {r.ActionType}: {r.Message}");
            Assert.Equal(AuditLogPseudonyms.WithheldMessage, r.Message);
            Assert.Empty(r.Payload);
        });
        foreach (var (text, _) in CopyAndPseudonymSearches)
            Assert.Empty(await CopyAndPseudonymRowsAsync(ids, text));

        // A holder reads them in full, and each search finds its rows.
        ActWith(Clerk);
        Assert.All(await CopyAndPseudonymRowsAsync(ids), r =>
        {
            Assert.False(r.VictimPseudonymWithheld, $"{r.RecordType} {r.ActionType}");
            Assert.NotEmpty(r.Payload);
        });
        await SearchesFindTheirRowsAsync(ids);

        // The super-user's viewer, which has no agency, works out the copies' and the pseudonym's incident past the tenant
        // filters too, and withholds the rows and keeps the search from their text.
        ActInRole(RoleNames.Super);
        ActAs(UserB, Guid.Empty);
        async Task<IReadOnlyList<AuditLogEntryDto>> SuperRowsAsync(string? text = null) =>
            (await Send(new GetSuperAuditLogsQuery(new AuditLogSearchRequest(SearchText: text, FromUtc: DateTime.UtcNow.AddDays(-15), ToUtc: DateTime.UtcNow.AddDays(15), PageSize: 200)))).Items
                .Where(r => ids.Contains(r.AggregateId))
                .ToList();
        var super = await SuperRowsAsync();
        Assert.Equal(CopyAndPseudonymRowKinds.Order(), super.Select(r => r.ActionType).Order());
        Assert.All(super, r => Assert.True(r.VictimPseudonymWithheld && r.Payload.Length == 0, $"{r.RecordType} {r.ActionType}: {r.Message}"));
        foreach (var (text, _) in CopyAndPseudonymSearches)
            Assert.Empty(await SuperRowsAsync(text));
    }
}
