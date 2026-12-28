using Infrastructure.IntegrationTests.MasterIndices;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Admin.Queries.GetAuditLogs;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.ReadModels;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.Restrictions;

/// <summary>The audit log as a custodian of records reads it, and as somebody who manages it and is none.</summary>
public abstract class AuditLogOfRecordsHarness : MasterIndexHarness
{
    protected static readonly Guid Reader = Guid.NewGuid();
    protected static readonly Guid Custodian = Guid.NewGuid();

    protected const string Number = "26-FND07";

    protected void AsCustodian() { ActAs(Custodian, AgencyA); ActWith(Permissions.All.ToHashSet()); }

    protected void AsReaderWithout(params string[] permissions) { ActAs(Reader, AgencyA); ActWith(Permissions.All.Except(permissions).ToHashSet()); }

    protected static AuditLogSearchRequest Asked(AuditLogSearchRequest? asked = null) =>
        (asked ?? new()) with { PageSize = 200, FromUtc = DateTime.UtcNow.AddDays(-1), ToUtc = DateTime.UtcNow.AddDays(1) };

    protected async Task<IReadOnlyList<AuditLogEntryDto>> RowsAsync(AuditLogSearchRequest? asked = null) =>
        (await Send(new GetJurisdictionAuditLogsQuery(Asked(asked)))).Items;

    /// <summary>A report, an arrest and a citation of one number, which the search box finds in that order.</summary>
    protected async Task<Dictionary<string, (Guid Id, long Number)>> OfOneNumberAsync(string number = Number)
    {
        ActAs(UserA, AgencyA);
        ActWith(Permissions.All.ToHashSet());
        var incidentId = await CreateIncidentAsync(number: number);
        var arrest = new Arrest(JurisdictionId, AgencyA, await CreateNameAsync("MARLOW", "OTTO"), new DateTime(2026, 12, 1, 9, 0, 0), number, null);
        var citation = new Citation(JurisdictionId, AgencyA, "Speeding", new DateTime(2026, 12, 2), number);
        await using var db = CreateDb();
        db.Arrests.Add(arrest);
        db.Citations.Add(citation);
        await db.SaveChangesAsync();
        var incident = await db.Incidents.IgnoreQueryFilters().Where(i => i.Id == incidentId).Select(i => i.RecordNumber).SingleAsync();
        return new()
        {
            [AuditSubjects.Incident] = (incidentId, incident),
            [AuditSubjects.Arrest] = (arrest.Id, arrest.RecordNumber),
            [AuditSubjects.Citation] = (citation.Id, citation.RecordNumber),
        };
    }

    /// <summary>A victim's pseudonym in force on a report of its own: who does not hold <c>records.pseudonym</c> reads every search's row withheld.</summary>
    protected async Task<(Guid Victim, Guid Report)> PseudonymInForceAsync()
    {
        ActAs(UserA, AgencyA);
        ActWith(Permissions.All.ToHashSet());
        var (victim, report) = (await CreateNameAsync("HOLLAND", "VERA"), await CreateIncidentAsync());
        var involvement = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, report, victim,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim")));
        await Send(new RecordVictimPseudonymCommand(involvement, "V.H.", VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 20)));
        return (victim, report);
    }

    protected AuditLogReadModel Logged(AuditKind kind, string act, string request, params AuditSubject[] found) =>
        AuditLogReadModel.CreateAccess(Entry(kind, act, request, found), "Custodian");

    protected AuditAccessEntry Entry(AuditKind kind, string act, string request, params AuditSubject[] found) => new()
    {
        Category = AuditCategories.Of(kind), ActionType = act, EventType = request, RequestName = request,
        Outcome = AuditOutcomes.Succeeded, Severity = "Information", OccurredOnUtc = DateTime.UtcNow, JurisdictionId = JurisdictionId,
        AgencyId = AgencyA, UserId = Custodian, Source = "Web", Message = "Searched.", Payload = "{\"Term\":\"typed\"}", Subjects = found,
    };

    protected static void AssertSealed(AuditLogEntryDto full, AuditLogEntryDto shown)
    {
        Assert.Equal((AuditLogQueryExecutor.SealedRecordType, AuditLogQueryExecutor.SealedRecordType, full.Category),
            (shown.RecordType, shown.EventType, shown.ActionType));
        Assert.Equal((AuditLogQueryExecutor.SealedMessage, string.Empty), (shown.Message, shown.Payload));
        Assert.Equal((null, null, Guid.Empty, null), (shown.RecordNumber, shown.NavigationUrl, shown.AggregateId, shown.CorrelationId));
        Assert.True(shown.RecordRestricted);
        Assert.False(shown.NameDetailsWithheld);
        // Who, when and from where stay, so that somebody else can review the custodian.
        Assert.Equal((full.UserId, full.OccurredOnUtc, full.SessionId), (shown.UserId, shown.OccurredOnUtc, shown.SessionId));
    }
}
