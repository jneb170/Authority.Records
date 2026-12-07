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
/// decided and discarded rows, and a refused change to a copy or a pseudonym. No record was stamped on them when they were
/// written, so the audit viewer works out their incident when the log is read, as it does a filing's, and withholds their
/// text, and keeps the text search from matching it, as it does for every other row about that incident (the owner's
/// decision of 7 December 2026 on #583's question 1).
/// </summary>
public sealed partial class ReleaseCopyFlowTests
{
    /// <summary>What each row's action is: the copy's own rows, the refused changes, and the pseudonym's recording.</summary>
    private static readonly string[] CopyAndPseudonymRowKinds =
        ["Change", "Change", "Decided", "Discarded", "Prepared", "PseudonymRecorded", "View"];

    /// <summary>
    /// Searches that match these rows' text for a reader who may read it, and the rows each finds: "releasecopy" a view's and
    /// a refused change's message, "Release copy" the copy's own rows' messages, "victimpseudonym" the refused withdrawal's.
    /// </summary>
    private static readonly (string Text, string[] Kinds)[] CopyAndPseudonymSearches =
    [
        ("releasecopy", ["Change", "View"]),
        ("Release copy", ["Decided", "Discarded", "Prepared"]),
        ("victimpseudonym", ["Change"]),
    ];

    /// <summary>
    /// A report with a pseudonym in force, a copy of it viewed, decided and discarded, and a refused change to the copy and to
    /// the pseudonym by a clerk who may make neither; then every row about the copy or the pseudonym loses its stamped record,
    /// as such a row was written before #583.
    /// </summary>
    private async Task<(Report Report, Guid CopyId, Guid PseudonymId)> UnstampedCopyAndPseudonymRowsAsync()
    {
        var report = await ReportAsync(("Pseudovictim", "Alma", Adult, "Victim"));
        var pseudonymId = await Send(new RecordVictimPseudonymCommand(report.People[0], "A.B.", VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 20)));
        var copyId = await CopyAsync(report);
        await WorkbenchAsync(copyId);
        var decided = await DecideAsync(copyId, [Include("incident.number")]);
        await Send(new DiscardReleaseCopyCommand(copyId, Guid.Parse(decided), "Started under the wrong request."));

        var (userId, agencyId, permissions) = Acting;
        ActAs(Guid.NewGuid(), AgencyA);
        ActWith(Clerk.Where(p => p != Permissions.ReleasePrepare && p != Permissions.RecordsPseudonym).ToHashSet());
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => DecideAsync(copyId, [Include("incident.status")]));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new WithdrawVictimPseudonymCommand(pseudonymId, null, "In error")));
        ActAs(userId, agencyId);
        ActWith(permissions);

        await using var db = CreateDb();
        var unstamped = await db.AuditLogReadModels.IgnoreQueryFilters()
            .Where(a => a.AggregateId == copyId || a.AggregateId == pseudonymId)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.RestrictedRecordId, (Guid?)null));
        Assert.Equal(CopyAndPseudonymRowKinds.Length, unstamped);
        return (report, copyId, pseudonymId);
    }

    /// <summary>The rows about the copy or the pseudonym the reader finds in their agency's viewer, with the text searched for if any.</summary>
    private async Task<IReadOnlyList<AuditLogEntryDto>> CopyAndPseudonymRowsAsync(Guid copyId, Guid pseudonymId, string? text = null) =>
        (await Send(new GetJurisdictionAuditLogsQuery(new AuditLogSearchRequest(SearchText: text, PageSize: 200)))).Items
            .Where(r => r.AggregateId == copyId || r.AggregateId == pseudonymId)
            .ToList();

    /// <summary>Each search finds exactly its rows for a reader who may read them all.</summary>
    private async Task SearchesFindTheirRowsAsync(Guid copyId, Guid pseudonymId)
    {
        foreach (var (text, kinds) in CopyAndPseudonymSearches)
            Assert.Equal(kinds, (await CopyAndPseudonymRowsAsync(copyId, pseudonymId, text)).Select(r => r.ActionType).Order());
    }

    [Fact]
    public async Task Rows_naming_a_copy_or_a_pseudonym_and_no_incident_are_withheld_with_their_restricted_report_and_never_matched_by_the_search()
    {
        var (report, copyId, pseudonymId) = await UnstampedCopyAndPseudonymRowsAsync();
        await Send(new RestrictRecordCommand(RestrictableRecordTypes.Incident, report.IncidentId, RestrictionCategories.Sensitive, "Informant."));

        // An audit reader of the agency who does not qualify for the restriction and took no part in the report: who did what
        // to which record, and when, stays; the text does not, and a search for it finds none of the rows.
        ActAs(Guid.NewGuid(), AgencyA);
        ActWith(Clerk.Where(p => p != Permissions.RestrictedSensitive).ToHashSet());
        var rows = await CopyAndPseudonymRowsAsync(copyId, pseudonymId);
        Assert.Equal(CopyAndPseudonymRowKinds, rows.Select(r => r.ActionType).Order());
        Assert.All(rows, r =>
        {
            Assert.True(r.RecordRestricted, $"{r.RecordType} {r.ActionType}: {r.Message}");
            Assert.Equal(AuditLogQueryExecutor.RestrictedMessage, r.Message);
            Assert.Empty(r.Payload);
            Assert.Null(r.NavigationUrl);
        });
        foreach (var (text, _) in CopyAndPseudonymSearches)
            Assert.Empty(await CopyAndPseudonymRowsAsync(copyId, pseudonymId, text));

        // A reader who qualifies reads them in full, and each search finds its rows.
        ActWith(Clerk);
        Assert.All(await CopyAndPseudonymRowsAsync(copyId, pseudonymId), r =>
        {
            Assert.False(r.RecordRestricted, $"{r.RecordType} {r.ActionType}");
            Assert.NotEmpty(r.Payload);
        });
        await SearchesFindTheirRowsAsync(copyId, pseudonymId);
    }

    [Fact]
    public async Task Rows_naming_a_copy_or_a_pseudonym_and_no_incident_are_withheld_from_a_reader_without_records_pseudonym_and_never_matched_by_the_search()
    {
        var (_, copyId, pseudonymId) = await UnstampedCopyAndPseudonymRowsAsync();

        // No restriction: the report has a pseudonym in force (1.27 PR 3), which keeps these rows' text from an audit reader
        // without records.pseudonym, and a search for it finds none of them.
        ActAs(Guid.NewGuid(), AgencyA);
        ActWith(Clerk.Where(p => p != Permissions.RecordsPseudonym).ToHashSet());
        var rows = await CopyAndPseudonymRowsAsync(copyId, pseudonymId);
        Assert.Equal(CopyAndPseudonymRowKinds, rows.Select(r => r.ActionType).Order());
        Assert.All(rows, r =>
        {
            Assert.False(r.RecordRestricted, $"{r.RecordType} {r.ActionType}");
            Assert.True(r.VictimPseudonymWithheld, $"{r.RecordType} {r.ActionType}: {r.Message}");
            Assert.Equal(AuditLogPseudonyms.WithheldMessage, r.Message);
            Assert.Empty(r.Payload);
        });
        foreach (var (text, _) in CopyAndPseudonymSearches)
            Assert.Empty(await CopyAndPseudonymRowsAsync(copyId, pseudonymId, text));

        // A holder reads them in full, and each search finds its rows.
        ActWith(Clerk);
        Assert.All(await CopyAndPseudonymRowsAsync(copyId, pseudonymId), r =>
        {
            Assert.False(r.VictimPseudonymWithheld, $"{r.RecordType} {r.ActionType}");
            Assert.NotEmpty(r.Payload);
        });
        await SearchesFindTheirRowsAsync(copyId, pseudonymId);

        // The super-user's viewer, which has no agency, works out the copy's and the pseudonym's incident past the tenant
        // filters too, and withholds the rows and keeps the search from their text.
        ActInRole(RoleNames.Super);
        ActAs(UserB, Guid.Empty);
        async Task<IReadOnlyList<AuditLogEntryDto>> SuperRowsAsync(string? text = null) =>
            (await Send(new GetSuperAuditLogsQuery(new AuditLogSearchRequest(SearchText: text, PageSize: 200)))).Items
                .Where(r => r.AggregateId == copyId || r.AggregateId == pseudonymId)
                .ToList();
        var super = await SuperRowsAsync();
        Assert.Equal(CopyAndPseudonymRowKinds, super.Select(r => r.ActionType).Order());
        Assert.All(super, r => Assert.True(r.VictimPseudonymWithheld && r.Payload.Length == 0, $"{r.RecordType} {r.ActionType}: {r.Message}"));
        foreach (var (text, _) in CopyAndPseudonymSearches)
            Assert.Empty(await SuperRowsAsync(text));
    }
}
