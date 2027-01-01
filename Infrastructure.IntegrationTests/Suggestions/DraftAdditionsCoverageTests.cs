using System.Collections.Concurrent;
using System.Data.Common;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Interfaces.Suggestions;
using Modules.Records.Application.Reports.Facts;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Interfaces;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Suggestions;

/// <summary>
/// Undoing an accept deletes the draft it made only while nothing was added to it (roadmap 1G.0, D16). A table added later that names
/// an incident or any record must be asked about by <see cref="DraftAdditions"/>, be part of what the report says (so changing it
/// writes a contributor, which is asked about), or be listed here with why it is nobody's work on the draft.
/// </summary>
public sealed class DraftAdditionsCoverageTests : SuggestionHarness
{
    private readonly CommandLog _log = new();

    protected override void ConfigureServices(IServiceCollection services)
    {
        base.ConfigureServices(services);
        services.ConfigureDbContext<SqliteTestAppDbContext>((_, o) => o.AddInterceptors(_log));
    }

    private static readonly Dictionary<Type, string> NobodysWorkOnTheDraft = new()
    {
        [typeof(IncidentAmendment)] = "opened only on an approved report, which has a review, and that is asked about",
        [typeof(IncidentReopenRequest)] = "asked for only on a closed report, which is not a draft",
        [typeof(IncidentRecordsCheck)] = "Records' check of an approved report (post-MVP item 14), which is not a draft",
        [typeof(CaseActivity)] = "part of the case, which is asked about",
        [typeof(CaseTask)] = "part of the case, which is asked about",
        [typeof(CaseSolvabilityAssessment)] = "part of the case, which is asked about",
        [typeof(CaseFiling)] = "part of the case, which is asked about",
        [typeof(CaseFilingExport)] = "part of the case, which is asked about",
        [typeof(ArrestAffidavitFile)] = "the kept print of an affidavit of an arrest that has the report as its incident (post-MVP item 12, PR 2), and the arrest is asked about",
        [typeof(MugshotLink)] = "owned by a name or an arrest only (MugshotOwnerTypes has no incident)",
        [typeof(InterfaceSuggestion)] = "a system's proposal about the report; an accepted one changed the report as its reviewer, a contributor",
        [typeof(InterfaceRecordSource)] = "where the draft came from, written with it; a later accept's change makes its reviewer a contributor",
        [typeof(InterfaceMessageRecord)] = "which message sent the report out (D4), written by the engine",
        [typeof(InterfaceLedgerEntry)] = "that a record left the agency or was held back (1G.0, D33), written by the engine and kept whatever becomes of the draft",
        [typeof(InterfaceSentContent)] = "a copy of what a connection was sent of the record (1G.0, D32), written by the engine and deleted after a while",
        [typeof(InterfaceOutsideReference)] = "what another system says of a record it was sent (1G.0, D24), written by the engine: arrests only so far",
        [typeof(InterfaceSendState)] = "what of a record a connection was sent and is still owed (1G.0, D21), written by the engine",
        [typeof(CourtOrderScopeLine)] = "a court's order about the record, deleted or not (3.3); refusing for it would tell its reader there is one",
        [typeof(CourtOrderSetAside)] = "a court's order that does not cover the record",
        [typeof(CourtOrderCopyLeft)] = "what an order's list says left the agency (3.3), written by the system; refusing for it would tell its reader there is one",
        [typeof(PinnedRecord)] = "a user's bookmark (5.5), which drops out when the record goes",
        [typeof(RecentRecord)] = "that a user opened the draft lately (5.1), which drops out when the record goes",
        [typeof(RecordNumberInUse)] = "that the draft has its number (3.10), written with it by the save",
        [typeof(WorkNotice)] = "what a user was told of the draft (4.4), written by its own events, which drops out when the record goes",
        [typeof(RestrictedRecord)] = "kept from the restriction ledger, which is asked about",
        [typeof(RecordAccessGrant)] = "kept from who took part in the record: its author, and those the other questions find",
        [typeof(JuvenileOnlyNameRecord)] = "kept from the people on the report, whose links write a contributor",
        [typeof(UserRecordChange)] = "whose recent work the report is (2.2), written with the change that makes a contributor",
        [typeof(RecordOutput)] = "who printed or exported the draft (1.7): a record of the copy, kept whatever becomes of the draft",
        [typeof(RecordOutputSubject)] = "what an evidence label or receipt was printed for (1.11): never a report",
        [typeof(NameDescriptorEntry)] = "a person's own history: its subject is the name",
        [typeof(Modules.Records.Domain.Common.History.IndexFact)] = "what an index record said before (1.29): its subject is a name, a vehicle, property or a location, never a report",
        [typeof(ReportFactsQueueEntry)] = "a request to the fact builder",
        [typeof(IncidentFact)] = "a report fact, written by the fact builder",
        [typeof(OffenseFact)] = "a report fact, written by the fact builder",
        [typeof(VictimFact)] = "a report fact, written by the fact builder",
        [typeof(ClearanceFact)] = "a report fact, written by the fact builder",
        [typeof(CaseFact)] = "a report fact, written by the fact builder",
        [typeof(ReportFactArea)] = "a report fact, written by the fact builder",
        [typeof(Modules.Records.Domain.Entities.Areas.ReportAreaStamp)] = "which beat and district the draft was in, written with it and by the background job (1.12, D19)",
        [typeof(Modules.Records.Domain.Entities.Areas.ReportAreaStampHistory)] = "what an area said before a re-derive changed it (1.12, D22), written with it",
    };

    [Fact]
    public async Task Every_table_that_names_a_record_is_asked_about_covered_or_explained()
    {
        await using var db = CreateDb();
        var pointing = db.Model.GetEntityTypes()
            .Where(t => !t.ClrType.Name.EndsWith("ReadModel", StringComparison.Ordinal) && t.ClrType != typeof(Incident) && t.GetTableName() is not null)
            .Where(t => t.GetProperties().Any(p => p.Name is "RecordId" or "SubjectId" || p.Name.EndsWith("IncidentId", StringComparison.Ordinal))
                        || t.GetForeignKeys().Any(fk => fk.PrincipalEntityType.ClrType == typeof(Incident))
                        || (t.FindProperty("OwnerType") is not null && t.FindProperty("OwnerId") is not null))
            .DistinctBy(t => t.ClrType).ToList();

        // Nothing is added to a report that isn't there, so every question is asked.
        AsAdmin();
        _log.Texts.Clear();
        using (var scope = Provider.CreateScope())
            Assert.False(await DraftAdditions.AnyAsync(scope.ServiceProvider.GetRequiredService<IApplicationDbContext>(), Guid.NewGuid(), Guid.NewGuid(), default));
        var asked = string.Join('\n', _log.Texts);
        bool Asked(Microsoft.EntityFrameworkCore.Metadata.IEntityType t) => asked.Contains($"\"{t.GetTableName()}\"", StringComparison.Ordinal);

        var missed = pointing.Where(t => !Asked(t) && !IncidentReviewFreeze.CoveredChildTypes.Any(c => c.IsAssignableFrom(t.ClrType))
                                                   && !NobodysWorkOnTheDraft.ContainsKey(t.ClrType)).Select(t => t.ClrType.Name).Order().ToList();
        Assert.True(missed.Count == 0,
            "These types name a record but undoing an accepted suggestion doesn't ask about them (DraftAdditions): " + string.Join(", ", missed));
        // And no reason is kept for a type that is asked about or names no record.
        Assert.Empty(NobodysWorkOnTheDraft.Keys.Where(k => !pointing.Any(t => t.ClrType == k && !Asked(t))).Select(k => k.Name));
    }

    private sealed class CommandLog : DbCommandInterceptor
    {
        public ConcurrentQueue<string> Texts { get; } = new();

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Texts.Enqueue(command.CommandText);
            return ValueTask.FromResult(result);
        }
    }
}
