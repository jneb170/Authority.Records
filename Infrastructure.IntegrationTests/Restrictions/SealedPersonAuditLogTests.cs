using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Admin.Queries.GetAuditLogs;
using Modules.Records.Application.Arrests.Commands.CreateArrest;
using Modules.Records.Application.Names.Commands.SaveNameAlias;
using Modules.Records.Application.Names.Queries.GetNameById;
using Modules.Records.Application.Names.Queries.GetNameByRecordNumber;
using Modules.Records.Application.Names.Queries.GetNamesPage;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.Restrictions;

/// <summary>
/// The audit log's rows about a person whom only sealed records name (roadmap 1.20 PR 10d; 3.3 D18, D25). "Restricted" there told whoever holds every
/// other category that it was a seal, and the row had the number of the name record.
/// </summary>
public sealed class SealedPersonAuditLogTests : AuditLogOfRecordsHarness
{
    private async Task<(Guid Id, long Number, Guid ArrestId)> ArrestedAsync(string last)
    {
        ActAs(UserA, AgencyA);
        ActWith(Permissions.All.ToHashSet());
        var name = await CreateNameAsync(last, "OTTO", new DateTime(1980, 2, 3));
        var number = await Send(new CreateArrestCommand(name, new DateTime(2026, 12, 1, 10, 0, 0), [], NextIncidentNumber("AR-")));
        await using var db = CreateDb();
        return (name, await db.Names.Where(n => n.Id == name).Select(n => (long)n.RecordNumber).SingleAsync(),
            await db.Arrests.Where(a => a.RecordNumber == number).Select(a => a.Id).SingleAsync());
    }

    private async Task<AuditLogEntryDto> NewestAsync(string eventType) => (await RowsAsync()).First(r => r.EventType == eventType);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task What_others_did_with_a_person_known_only_from_a_sealed_record_reads_as_a_sealed_records(bool seesNames)
    {
        await PseudonymInForceAsync();
        var hidden = await ArrestedAsync("ONLYSEALED");
        var known = await ArrestedAsync("OPENTOO");
        await SealAsync(AuditSubjects.Arrest, hidden.ArrestId);

        AsCustodian();
        var before = (await RowsAsync()).Select(r => r.Id).ToHashSet();
        foreach (var person in new[] { hidden, known })
        {
            Assert.NotNull(await Send(new GetNameByRecordNumberQuery(person.Number)));
            Assert.NotNull(await Send(new GetNameByIdQuery(person.Id)));
            await Send(new SaveNameAliasCommand(person.Id, null, null, "ALIAS", "O", null));
        }
        // The list is filed under the first of the names, whom nothing closes.
        Assert.Contains((await Send(new GetNamesPageQuery(PageSize: 50))).Items, n => n.Id == hidden.Id);
        var full = (await RowsAsync()).Where(r => !before.Contains(r.Id) && r.Category != AuditCategories.AuditRead).ToDictionary(r => r.Id);
        List<Guid> naming;
        await using (var db = CreateDb())
        {
            var id = hidden.Id.ToString("D");
            naming = await db.AuditLogReadModels.IgnoreQueryFilters().Where(r => full.Keys.Contains(r.Id)
                    && (r.AggregateId == hidden.Id || r.RecordNumber == hidden.Number || r.Payload.Contains(id) || r.Subjects.Any(s => s.RecordId == hidden.Id)))
                .Select(r => r.Id).ToListAsync();
        }
        Assert.Contains(naming, id => full[id].RecordNumber == hidden.Number);
        Assert.Contains(naming, id => full[id].Category == AuditCategories.Change);
        var list = full.Values.Single(r => r.EventType == nameof(GetNamesPageQuery));
        Assert.Contains(list.Id, naming);

        AsReaderWithout(seesNames ? [Permissions.RestrictedSealed] : [Permissions.RestrictedSealed, Permissions.RecordsPseudonym]);
        var shown = (await RowsAsync()).ToDictionary(r => r.Id);
        foreach (var row in full.Values)
        {
            if (naming.Contains(row.Id))
                AssertSealed(row, shown[row.Id]);
            else
                Assert.Equal((row.RecordType, false), (shown[row.Id].RecordType, shown[row.Id].RecordRestricted));
        }

        // Found by who and when, and by nothing that the page leaves out.
        var edit = full[naming.First(id => full[id].Category == AuditCategories.Change)];
        foreach (var asked in (AuditLogSearchRequest[])
                 [
                     new(RecordNumber: hidden.Number), new(RecordNumber: hidden.Number, SubjectRecordType: AuditSubjects.Name), new(RecordType: AuditSubjects.Name),
                     new(ActionType: edit.ActionType), new(CorrelationId: edit.CorrelationId), new(SearchText: "ALIAS"), new(SearchText: hidden.Number.ToString(CultureInfo.InvariantCulture)),
                     new(SortField: AuditLogSortFields.RecordType), new(SortField: AuditLogSortFields.ActionType), new(SortField: AuditLogSortFields.EventType),
                 ])
            Assert.DoesNotContain(await RowsAsync(asked), r => naming.Contains(r.Id));
        Assert.Equal(naming.Order(), (await RowsAsync(new(UserId: Custodian))).Select(r => r.Id).Where(naming.Contains).Order());
        // A read of the log that somebody else narrowed to the number says it too.
        AsCustodian();
        Assert.NotEmpty(await RowsAsync(new(RecordNumber: hidden.Number)));
        var read = await NewestAsync(nameof(GetJurisdictionAuditLogsQuery));
        AsReaderWithout(Permissions.RestrictedSealed);
        AssertSealed(read, (await RowsAsync()).Single(r => r.Id == read.Id));

        // An open record of the person shows whom they are, and every row of theirs.
        AsCustodian();
        await Send(new CreateArrestCommand(hidden.Id, new DateTime(2026, 12, 2, 10, 0, 0), [], NextIncidentNumber("AR-")));
        AsReaderWithout(Permissions.RestrictedSealed);
        shown = (await RowsAsync()).ToDictionary(r => r.Id);
        Assert.All(naming, id => Assert.Equal((full[id].RecordType, full[id].RecordNumber, full[id].Message), (shown[id].RecordType, shown[id].RecordNumber, shown[id].Message)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task What_somebody_did_themselves_with_such_a_person_reads_as_of_a_number_no_record_has(bool seesNames)
    {
        await PseudonymInForceAsync();
        var hidden = await ArrestedAsync("ONLYSEALED");
        string[] lacking = seesNames ? [Permissions.RestrictedSealed] : [Permissions.RestrictedSealed, Permissions.RecordsPseudonym];
        AsReaderWithout(lacking);
        await Send(new SaveNameAliasCommand(hidden.Id, null, null, "ALIAS", "O", null));
        Assert.Contains(await RowsAsync(new(UserId: Reader)), r => r.Category == AuditCategories.Change);
        await SealAsync(AuditSubjects.Arrest, hidden.ArrestId);

        var none = (Id: Guid.NewGuid(), Number: hidden.Number + 4000);
        async Task<List<string>> AskAsync((Guid Id, long Number) asked)
        {
            var before = (await RowsAsync(new(UserId: Reader))).Select(r => r.Id).ToHashSet();
            Assert.Null(await Send(new GetNameByRecordNumberQuery(asked.Number)));
            Assert.Null(await Send(new GetNameByIdQuery(asked.Id)));
            await DrainRefusalChecksAsync();
            return (await RowsAsync(new(UserId: Reader))).Where(r => !before.Contains(r.Id) && r.Category != AuditCategories.AuditRead)
                .OrderBy(r => r.EventType, StringComparer.Ordinal)
                .Select(r => JsonSerializer.Serialize(r with { Id = Guid.Empty, OccurredOnUtc = default, CorrelationId = r.CorrelationId is null ? null : Guid.Empty })
                    .Replace(asked.Id.ToString(), "their id", StringComparison.OrdinalIgnoreCase)
                    .Replace(asked.Number.ToString(CultureInfo.InvariantCulture), "their number", StringComparison.Ordinal))
                .ToList();
        }
        var ofNone = await AskAsync(none);
        Assert.Equal(2, ofNone.Count);
        Assert.Equal(ofNone, await AskAsync((hidden.Id, hidden.Number)));

        // Their change of the name holds what the record says: it is not listed, and is there again once the seal is lifted.
        Assert.DoesNotContain(await RowsAsync(new(UserId: Reader)), r => r.Category == AuditCategories.Change);
        await SealAsync(AuditSubjects.Arrest, hidden.ArrestId, sealedNow: false);
        Assert.Contains(await RowsAsync(new(UserId: Reader)), r => r.Category == AuditCategories.Change);
    }

    /// <summary>A child whom only their own ordinary arrest names is closed to who may not see a juvenile's: that is "restricted", and says nothing of a seal.</summary>
    [Fact]
    public async Task A_person_whom_another_mark_closes_too_stays_restricted()
    {
        ActAs(UserA, AgencyA);
        ActWith(Permissions.All.ToHashSet());
        var child = await CreateNameAsync("YOUNGER", "OTTO", DateTime.UtcNow.Date.AddYears(-14));
        await Send(new CreateArrestCommand(child, DateTime.UtcNow.Date.AddDays(-3), [], NextIncidentNumber("AR-")));
        var second = await Send(new CreateArrestCommand(child, DateTime.UtcNow.Date.AddDays(-2), [], NextIncidentNumber("AR-")));
        await using (var db = CreateDb())
            await SealAsync(AuditSubjects.Arrest, await db.Arrests.IgnoreQueryFilters().Where(a => a.RecordNumber == second).Select(a => a.Id).SingleAsync());
        AsCustodian();
        await Send(new GetNameByIdQuery(child));
        var view = await NewestAsync(nameof(GetNameByIdQuery));

        AsReaderWithout(Permissions.RestrictedSealed, Permissions.RestrictedJuvenile);
        var shown = (await RowsAsync()).Single(r => r.Id == view.Id);
        Assert.Equal((AuditSubjects.Name, AuditLogQueryExecutor.RestrictedMessage, true), (shown.RecordType, shown.Message, shown.RecordRestricted));
        AsReaderWithout(Permissions.RestrictedSealed);
        Assert.Equal(view.Message, (await RowsAsync()).Single(r => r.Id == view.Id).Message);
    }
}
