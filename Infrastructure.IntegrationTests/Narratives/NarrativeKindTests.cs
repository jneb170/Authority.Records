using FluentValidation;
using Infrastructure.IntegrationTests.Arrests;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Narratives.DomainEventHandlers;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Narratives;
using Modules.Records.Application.Narratives.Commands.CreateNarrative;
using Modules.Records.Application.Narratives.Commands.UpdateNarrativeContent;
using Modules.Records.Application.Narratives.Queries.GetNarrativeById;
using Modules.Records.Application.Narratives.Queries.GetNarrativesByOwner;
using Modules.Records.Application.Picklists.Commands.DeactivatePicklistItem;
using Modules.Records.Application.Picklists.Queries.GetPicklistItems;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Organization;

namespace Infrastructure.IntegrationTests.Narratives;

/// <summary>
/// Post-MVP item 12, PR 1: a narrative says what kind it is (an item of the agency's Narrative Kind list, never required and never
/// guessed) and who wrote it. The kind is content of the narrative: its lock, the record's review and the history treat a change
/// of kind as a change of the text.
/// </summary>
public sealed class NarrativeKindTests : ArrestCustodyHarness
{
    private static readonly IReadOnlySet<string> Holder = Permissions.All.ToHashSet();
    private static readonly IReadOnlySet<string> NonHolder = Permissions.All.Except([Permissions.RecordsPseudonym]).ToHashSet();

    public NarrativeKindTests() => ActWith(Holder);

    /// <summary>The acting agency's item of this value (the list is supplied on first reading).</summary>
    private async Task<Guid> KindAsync(string value) =>
        (await Send(new GetPicklistItemsQuery(PicklistTypes.NarrativeKind, ActiveOnly: false))).Single(i => i.Value == value).Id;

    private async Task<Guid> CitationAsync()
    {
        await using var db = CreateDb();
        var citation = new Citation(JurisdictionId, Acting.AgencyId, "Speeding", new DateTime(2026, 6, 2), NextIncidentNumber("CT-"));
        db.Citations.Add(citation);
        await db.SaveChangesAsync();
        return citation.Id;
    }

    private async Task<Guid> WriteAsync(string ownerType, Guid ownerId, Guid? kindId, string title = "Account", bool supplement = false)
    {
        var number = await Send(new CreateNarrativeCommand(ownerType, ownerId, title, "He ran north.", supplement, kindId));
        await using var db = CreateDb();
        return await db.Narratives.Where(n => n.RecordNumber == number).Select(n => n.Id).SingleAsync();
    }

    private async Task<NarrativeDto> ReadAsync(Guid id) => (await Send(new GetNarrativeByIdQuery(id)))!;

    private Task ChangeKindAsync(NarrativeDto read, Guid? kindId) =>
        Send(new UpdateNarrativeContentCommand(read.Id, read.Title, read.Content, read.Version, kindId, ChangeKind: true));

    private static async Task AssertKindRefusedAsync(string message, Func<Task> send)
    {
        var refused = await Assert.ThrowsAsync<ValidationException>(send);
        var failure = Assert.Single(refused.Errors);
        Assert.Equal(("KindId", message), (failure.PropertyName, failure.ErrorMessage));
    }

    [Fact]
    public async Task The_list_is_supplied_with_five_kinds_and_no_affidavit()
    {
        var items = await Send(new GetPicklistItemsQuery(PicklistTypes.NarrativeKind));

        Assert.Equal(
            [NarrativeKinds.Report, NarrativeKinds.ArrestNarrative, NarrativeKinds.Statement, NarrativeKinds.FollowUp, NarrativeKinds.Other],
            items.Select(i => i.Value));
        Assert.DoesNotContain(items, i => i.Label.Contains("affidavit", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task A_narrative_on_an_incident_an_arrest_and_a_citation_reads_with_the_kind_it_was_given()
    {
        var (report, arrestNarrative, statement) = (await KindAsync(NarrativeKinds.Report), await KindAsync(NarrativeKinds.ArrestNarrative), await KindAsync(NarrativeKinds.Statement));
        var incidentId = await CreateIncidentAsync(open: false);
        var arrestId = await ArrestAsync();
        var citationId = await CitationAsync();

        await WriteAsync(NarrativeOwnerTypes.Incident, incidentId, report);
        await WriteAsync(NarrativeOwnerTypes.Arrest, arrestId, arrestNarrative);
        await WriteAsync(NarrativeOwnerTypes.Citation, citationId, statement);

        Assert.Equal((report, "Report"), Kind(await Send(new GetNarrativesByOwnerQuery(NarrativeOwnerTypes.Incident, incidentId))));
        Assert.Equal((arrestNarrative, "Arrest narrative"), Kind(await Send(new GetNarrativesByOwnerQuery(NarrativeOwnerTypes.Arrest, arrestId))));
        Assert.Equal((statement, "Statement"), Kind(await Send(new GetNarrativesByOwnerQuery(NarrativeOwnerTypes.Citation, citationId))));

        static (Guid?, string?) Kind(IReadOnlyList<NarrativeDto> list) => (Assert.Single(list).KindId, list[0].Kind);
    }

    /// <summary>Never guessed: nothing sent is nothing stored, whatever the title says, and a save of the text gives it none.</summary>
    [Fact]
    public async Task A_narrative_given_no_kind_has_none_and_a_save_of_its_text_gives_it_none()
    {
        var incidentId = await CreateIncidentAsync(open: false);
        var id = await WriteAsync(NarrativeOwnerTypes.Incident, incidentId, null, title: "Witness statement");

        var read = await ReadAsync(id);
        Assert.Equal((null, null), (read.KindId, read.Kind));

        await Send(new UpdateNarrativeContentCommand(id, "Witness statement", "She saw him leave.", read.Version));
        Assert.Null((await ReadAsync(id)).KindId);
        await using var db = CreateDb();
        Assert.Null(await db.NarrativeReadModels.Where(n => n.Id == id).Select(n => n.KindId).SingleAsync());
    }

    [Fact]
    public async Task A_supplement_takes_a_kind_and_stays_a_supplement()
    {
        var followUp = await KindAsync(NarrativeKinds.FollowUp);
        var incidentId = await CreateIncidentAsync();

        var id = await WriteAsync(NarrativeOwnerTypes.Incident, incidentId, followUp, supplement: true);

        var read = Assert.Single(await Send(new GetNarrativesByOwnerQuery(NarrativeOwnerTypes.Incident, incidentId)), n => n.Id == id);
        Assert.True(read.IsSupplement);
        Assert.Equal((followUp, "Follow-up"), (read.KindId, read.Kind));
    }

    /// <summary>
    /// A save says whether it changes the kind. One that does not (an older screen, or one whose writer left the kind alone) leaves
    /// the kind as it is, also when somebody else gave the narrative another meanwhile.
    /// </summary>
    [Fact]
    public async Task A_save_that_does_not_say_it_changes_the_kind_leaves_it_alone()
    {
        var report = await KindAsync(NarrativeKinds.Report);
        var incidentId = await CreateIncidentAsync(open: false);
        var id = await WriteAsync(NarrativeOwnerTypes.Incident, incidentId, report);

        var read = await ReadAsync(id);
        await Send(new UpdateNarrativeContentCommand(id, read.Title, "He ran south.", read.Version));
        read = await ReadAsync(id);
        await Send(new UpdateNarrativeContentCommand(id, read.Title, "He ran east.", read.Version, KindId: null, ChangeKind: false));

        read = await ReadAsync(id);
        Assert.Equal(("He ran east.", report), (read.Content, read.KindId));
    }

    [Fact]
    public async Task A_kind_is_changed_and_cleared_and_the_history_names_each_change_by_what_the_list_calls_them()
    {
        var (report, statement) = (await KindAsync(NarrativeKinds.Report), await KindAsync(NarrativeKinds.Statement));
        var incidentId = await CreateIncidentAsync(open: false);
        var id = await WriteAsync(NarrativeOwnerTypes.Incident, incidentId, report);

        await ChangeKindAsync(await ReadAsync(id), statement);
        Assert.Equal((statement, "Statement"), ((await ReadAsync(id)).KindId, (await ReadAsync(id)).Kind));
        // The same kind again is no change.
        await ChangeKindAsync(await ReadAsync(id), statement);
        await ChangeKindAsync(await ReadAsync(id), null);
        Assert.Null((await ReadAsync(id)).KindId);

        await using var db = CreateDb();
        var rows = await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking().Where(r => r.AggregateId == id).OrderBy(r => r.OccurredOnUtc).ToListAsync();
        Assert.Equal(
            ["Narrative kind: Report to Statement.", "Narrative kind: Statement to none."],
            rows.Where(r => r.Message.StartsWith("Narrative kind", StringComparison.Ordinal)).Select(r => r.Message));
    }

    [Fact]
    public async Task Another_agencys_kind_and_an_item_of_another_list_are_refused()
    {
        ActAs(UserB, AgencyB);
        var theirs = await KindAsync(NarrativeKinds.Report);
        ActAs(UserA, AgencyA);
        var report = await KindAsync(NarrativeKinds.Report);
        var otherList = await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim");
        var incidentId = await CreateIncidentAsync(open: false);

        foreach (var wrong in new[] { theirs, otherList, Guid.NewGuid() })
            await AssertKindRefusedAsync(NarrativeKindChoice.NotOffered, () => WriteAsync(NarrativeOwnerTypes.Incident, incidentId, wrong));
        Assert.Empty(await Send(new GetNarrativesByOwnerQuery(NarrativeOwnerTypes.Incident, incidentId)));

        var id = await WriteAsync(NarrativeOwnerTypes.Incident, incidentId, report);
        var read = await ReadAsync(id);
        await AssertKindRefusedAsync(NarrativeKindChoice.NotOffered, () => ChangeKindAsync(read, theirs));
        Assert.Equal(report, (await ReadAsync(id)).KindId);
    }

    /// <summary>An item is switched off, never removed: what it was given to keeps saying so, and nothing new is given it.</summary>
    [Fact]
    public async Task A_kind_switched_off_stays_on_its_narratives_and_is_given_to_no_other()
    {
        var (other, report) = (await KindAsync(NarrativeKinds.Other), await KindAsync(NarrativeKinds.Report));
        var incidentId = await CreateIncidentAsync(open: false);
        var id = await WriteAsync(NarrativeOwnerTypes.Incident, incidentId, other);
        var second = await WriteAsync(NarrativeOwnerTypes.Incident, incidentId, report, title: "Second");

        await Send(new DeactivatePicklistItemCommand(other));

        Assert.DoesNotContain(await Send(new GetPicklistItemsQuery(PicklistTypes.NarrativeKind)), i => i.Id == other);
        var read = await ReadAsync(id);
        Assert.Equal((other, "Other"), (read.KindId, read.Kind));
        // Its own kind sent back with new text is no choice of a kind that is off.
        await Send(new UpdateNarrativeContentCommand(id, read.Title, "He ran west.", read.Version, other, ChangeKind: true));
        Assert.Equal(other, (await ReadAsync(id)).KindId);

        await AssertKindRefusedAsync(NarrativeKindChoice.NotOffered, () => WriteAsync(NarrativeOwnerTypes.Incident, incidentId, other, title: "Third"));
        var secondRead = await ReadAsync(second);
        await AssertKindRefusedAsync(NarrativeKindChoice.NotOffered, () => ChangeKindAsync(secondRead, other));
    }

    /// <summary>The kind is content: a report waiting for review, and an approved one, refuse a change of kind as they refuse a change of the text.</summary>
    [Theory]
    [InlineData(ReviewStatuses.Pending, "incident.review.pending")]
    [InlineData(ReviewStatuses.Approved, "incident.narrative.approved")]
    public async Task A_report_in_review_or_approved_refuses_a_change_of_kind(string status, string code)
    {
        var (report, statement) = (await KindAsync(NarrativeKinds.Report), await KindAsync(NarrativeKinds.Statement));
        var incidentId = await CreateIncidentAsync();
        var id = await WriteAsync(NarrativeOwnerTypes.Incident, incidentId, report);
        var read = await ReadAsync(id);
        await using (var db = CreateDb())
            await db.Incidents.Where(i => i.Id == incidentId).ExecuteUpdateAsync(u => u.SetProperty(i => i.ReviewStatus, status));

        var refused = await Assert.ThrowsAsync<DomainException>(() => ChangeKindAsync(read, statement));

        Assert.Equal(code, refused.Code);
        await using var after = CreateDb();
        Assert.Equal(report, await after.Narratives.Where(n => n.Id == id).Select(n => n.KindId).SingleAsync());
    }

    [Fact]
    public async Task An_arrest_report_waiting_for_review_refuses_a_change_of_kind_and_another_persons_change_makes_them_a_contributor()
    {
        var (arrestNarrative, statement) = (await KindAsync(NarrativeKinds.ArrestNarrative), await KindAsync(NarrativeKinds.Statement));
        var arrestId = await ArrestAsync();
        var id = await WriteAsync(NarrativeOwnerTypes.Arrest, arrestId, arrestNarrative);

        ActAs(UserB, AgencyA);
        ActWith(Holder);
        await ChangeKindAsync(await ReadAsync(id), statement);
        await using (var db = CreateDb())
        {
            Assert.True(await db.ArrestContributors.AnyAsync(c => c.ArrestId == arrestId && c.UserId == UserB));
            await db.Arrests.Where(a => a.Id == arrestId).ExecuteUpdateAsync(u => u.SetProperty(a => a.ReviewStatus, ReviewStatuses.Pending));
        }

        var read = await ReadAsync(id);
        var refused = await Assert.ThrowsAsync<DomainException>(() => ChangeKindAsync(read, arrestNarrative));
        Assert.Equal("arrest.review.pending", refused.Code);
        Assert.Equal(statement, (await ReadAsync(id)).KindId);
    }

    /// <summary>
    /// A reader shown the text with a victim's details replaced sends that copy back with any save. The text is kept as stored, and
    /// the kind is no more theirs to change than the words: the same refusal, on the kind.
    /// </summary>
    [Fact]
    public async Task A_change_of_kind_alone_is_refused_to_a_reader_who_was_shown_the_text_with_a_victims_name_replaced()
    {
        var (arrestNarrative, statement) = (await KindAsync(NarrativeKinds.ArrestNarrative), await KindAsync(NarrativeKinds.Statement));
        var arrestId = await ArrestAsync();
        await LinkedWithVictimAsync(arrestId, "Pseudovictim", "Alma", "A.B.");
        var number = await Send(new CreateNarrativeCommand(
            NarrativeOwnerTypes.Arrest, arrestId, "Arrest", "Alma Pseudovictim said he followed her home.", KindId: arrestNarrative));
        Guid id;
        await using (var db = CreateDb())
            id = await db.Narratives.Where(n => n.RecordNumber == number).Select(n => n.Id).SingleAsync();

        ActWith(NonHolder);
        var shown = await ReadAsync(id);
        Assert.True(shown.TextWithheld);
        Assert.Equal((arrestNarrative, "Arrest narrative"), (shown.KindId, shown.Kind));
        var refused = await Assert.ThrowsAsync<ValidationException>(() => ChangeKindAsync(shown, statement));
        var failure = Assert.Single(refused.Errors);
        Assert.Equal(("KindId", PseudonymScreens.TextWithheldCode), (failure.PropertyName, failure.ErrorCode));

        // The same save without the change of kind keeps the text as stored, as it always did.
        await Send(new UpdateNarrativeContentCommand(id, shown.Title, shown.Content, shown.Version, statement, ChangeKind: false));
        ActWith(Holder);
        var stored = await ReadAsync(id);
        Assert.Equal(("Alma Pseudovictim said he followed her home.", arrestNarrative), (stored.Content, stored.KindId));
        await ChangeKindAsync(stored, statement);
        Assert.Equal(statement, (await ReadAsync(id)).KindId);
    }

    /// <summary>
    /// The read copy of a narrative is written again from the narrative as it stands (its projection, a lock event, a court order's
    /// resync): one that lost its kind, and one that is gone, come back with the kind the narrative has, and none for one with none.
    /// </summary>
    [Fact]
    public async Task Writing_the_read_copy_again_gives_it_the_same_kind_and_a_narrative_without_one_stays_without()
    {
        var statement = await KindAsync(NarrativeKinds.Statement);
        var incidentId = await CreateIncidentAsync(open: false);
        var lost = await WriteAsync(NarrativeOwnerTypes.Incident, incidentId, statement);
        var gone = await WriteAsync(NarrativeOwnerTypes.Incident, incidentId, statement, title: "Second");
        var without = await WriteAsync(NarrativeOwnerTypes.Incident, incidentId, null, title: "Older");
        await using (var db = CreateDb())
        {
            await db.NarrativeReadModels.Where(n => n.Id == lost).ExecuteUpdateAsync(u => u.SetProperty(n => n.KindId, (Guid?)null));
            await db.NarrativeReadModels.Where(n => n.Id == gone).ExecuteDeleteAsync();
        }

        foreach (var id in new[] { lost, gone, without })
        {
            await using var db = CreateDb();
            await NarrativeReadModelSync.SyncAsync(db, id, CancellationToken.None);
            await db.SaveChangesAsync();
        }

        await using var after = CreateDb();
        var kinds = await after.NarrativeReadModels.Where(n => n.Id == lost || n.Id == gone || n.Id == without).ToDictionaryAsync(n => n.Id, n => n.KindId);
        Assert.Equal((statement, statement, null), (kinds[lost], kinds[gone], kinds[without]));
        Assert.Equal(["Statement", "Statement", null], (await Send(new GetNarrativesByOwnerQuery(NarrativeOwnerTypes.Incident, incidentId))).Select(n => n.Kind));
    }

    /// <summary>
    /// Who wrote it and who changed it last, as members of staff: the name the account holds and the badge number of the record's
    /// agency. Nothing else of the person is in the answer, and one with no name on file has none (never an e-mail address).
    /// </summary>
    [Fact]
    public async Task A_narrative_names_its_writer_with_their_badge_and_whoever_else_changed_it_last()
    {
        UserNames[UserA] = "Rosa Morales";
        await using (var db = CreateDb())
        {
            var personnel = Personnel.Create(JurisdictionId, AgencyA, UserA);
            personnel.SetBadgeNumber("4127", "Rosa Morales");
            db.Personnel.Add(personnel);
            await db.SaveChangesAsync();
        }
        var incidentId = await CreateIncidentAsync(open: false);
        var id = await WriteAsync(NarrativeOwnerTypes.Incident, incidentId, null);

        var written = await ReadAsync(id);
        Assert.Equal(new NarrativeWriterDto("Rosa Morales", "4127"), written.WrittenBy);
        Assert.Null(written.ChangedBy);
        // Her own change names nobody else.
        await Send(new UpdateNarrativeContentCommand(id, written.Title, "He ran south.", written.Version));
        Assert.Null((await ReadAsync(id)).ChangedBy);

        // Somebody with no name on file and no badge: named as nobody, with nothing else of the account.
        ActAs(UserB, AgencyA);
        ActWith(Holder);
        var read = await ReadAsync(id);
        await Send(new UpdateNarrativeContentCommand(id, read.Title, "He ran east.", read.Version));

        var listed = Assert.Single(await Send(new GetNarrativesByOwnerQuery(NarrativeOwnerTypes.Incident, incidentId)));
        Assert.Equal(new NarrativeWriterDto("Rosa Morales", "4127"), listed.WrittenBy);
        Assert.Equal(new NarrativeWriterDto(null, null), listed.ChangedBy);
    }
}
