using System.Text.Json;
using FluentValidation;
using FluentValidation.Results;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Arrests.Commands.CreateArrest;
using Modules.Records.Application.Cases.Commands.CancelCaseTask;
using Modules.Records.Application.Citations.Commands.CreateCitation;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Application.Common.Behaviors;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Incidents.Commands.StartReport;
using Modules.Records.Application.Release.Copies;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Application.Release.Requests;
using Modules.Records.Application.Search;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.Names.Queries.GetNamesPage;
using Modules.Records.Application.Names.Queries.SearchNames;
using Modules.Records.Application.Vehicles.Commands;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.ValueObjects;

namespace Modules.Records.Application.Tests.Audit;

/// <summary>
/// <see cref="AuditBehavior{TRequest,TResponse}"/> (roadmap 1.4): what each kind of request writes, how its outcome is
/// classified, what its criteria keep, and what happens when the audit row cannot be written.
/// </summary>
public sealed class AuditBehaviorTests
{
    private static readonly Guid Jurisdiction = Guid.NewGuid();
    private static readonly Guid Agency = Guid.NewGuid();
    private static readonly Guid User = Guid.NewGuid();

    private readonly RecordingWriter _writer = new();
    private readonly AuditReadCoalescer _coalescer = new();

    // --- What is written --------------------------------------------------------------------------------------

    [Fact]
    public async Task A_view_writes_one_row_naming_its_record_and_the_actor()
    {
        await Run(new ViewThing(10023), "the record");

        var entry = Assert.Single(_writer.Entries);
        Assert.Equal("View", entry.Category);
        Assert.Equal(AuditOutcomes.Succeeded, entry.Outcome);
        Assert.Equal(nameof(ViewThing), entry.RequestName);
        Assert.Equal([AuditSubject.ByNumber(AuditSubjects.Incident, 10023)], entry.Subjects);
        Assert.Equal((Jurisdiction, Agency, User), (entry.JurisdictionId!.Value, entry.AgencyId!.Value, entry.UserId!.Value));
        Assert.Equal("Web", entry.Source);
        Assert.Equal("203.0.113.9", entry.ClientAddress);
        Assert.Equal("session-1", entry.SessionId);
        Assert.NotNull(entry.CorrelationId);
        Assert.Equal("{}", entry.Payload);
        Assert.Equal("Viewed incident 10023 (ViewThing).", entry.Message);
    }

    [Fact]
    public async Task A_search_about_a_record_that_is_not_there_is_recorded_as_not_found_and_an_empty_one_as_succeeded()
    {
        // A search about one record answers null when that record is not there (a name's warrants, Fixes F1).
        await Run(new SearchMany(["a"]), (IReadOnlyList<Item>?)null);
        await Run(new SearchMany(["b"]), (IReadOnlyList<Item>?)[]);

        Assert.Equal([AuditOutcomes.NotFound, AuditOutcomes.Succeeded], _writer.Entries.Select(e => e.Outcome));
    }

    [Fact]
    public async Task A_view_that_finds_nothing_is_recorded_as_not_found()
    {
        await Run(new ViewThing(99), (string?)null);

        Assert.Equal(AuditOutcomes.NotFound, Assert.Single(_writer.Entries).Outcome);
    }

    [Fact]
    public async Task A_search_keeps_its_criteria_and_the_records_it_returned()
    {
        var found = new List<Item> { new(Guid.NewGuid(), 1), new(Guid.NewGuid(), 2) };

        await Run(new SearchThing("Doe", Ssn: "123-45-6789", Photo: [1, 2, 3]), (IReadOnlyList<Item>)found);

        var entry = Assert.Single(_writer.Entries);
        Assert.Equal(2, entry.ResultCount);
        Assert.Equal(found.Select(i => i.GetAuditSubject()), entry.Subjects);
        using var criteria = JsonDocument.Parse(entry.Payload);
        Assert.Equal("Doe", criteria.RootElement.GetProperty("Name").GetString());
        // No tokenizer key: the identifier is only recorded as given, and file content never.
        Assert.Equal(AuditCriteria.Provided, criteria.RootElement.GetProperty("Ssn").GetString());
        Assert.False(criteria.RootElement.TryGetProperty("Photo", out _));
        Assert.DoesNotContain("6789", entry.Payload);
    }

    [Fact]
    public async Task An_administrative_read_that_lists_records_names_them_and_one_that_lists_none_is_recorded_as_before()
    {
        // Classic B1a: the users an administrator manages, as the administration proxy's row named them for the Users page.
        var shown = new List<Item> { new(Guid.NewGuid(), 1), new(Guid.NewGuid(), 2), new(Guid.NewGuid(), 3) };
        await Run(new AdminListThingQuery(), new Modules.Records.Application.Common.Paging.PagedResult<Item>(shown, 7, 1, 3));

        var entry = Assert.Single(_writer.Entries);
        Assert.Equal((AuditCategories.Of(AuditKind.Admin), AuditOutcomes.Succeeded, 3), (entry.Category, entry.Outcome, entry.ResultCount));
        Assert.Equal(shown.Select(i => i.GetAuditSubject()), entry.Subjects);

        // A read of settings or roles names no record and counts nothing, as it never did.
        _writer.Entries.Clear();
        await Run(new AdminSettingsThingQuery(), (IReadOnlyList<string>)["a", "b"]);
        var settings = Assert.Single(_writer.Entries);
        Assert.Empty(settings.Subjects);
        Assert.Null(settings.ResultCount);

        // A refused one showed nothing, so it names nothing.
        _writer.Entries.Clear();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Behavior<AdminListThingQuery, Modules.Records.Application.Common.Paging.PagedResult<Item>>()
            .Handle(new AdminListThingQuery(), _ => throw new UnauthorizedAccessException("no"), default));
        Assert.Equal((AuditOutcomes.Denied, 0), (Assert.Single(_writer.Entries).Outcome, _writer.Entries[0].Subjects.Count));
    }

    [Fact]
    public async Task A_tokenized_identifier_is_stored_as_its_token_never_its_digits()
    {
        var behavior = Behavior<SearchThing, IReadOnlyList<Item>>(tokenizer: new PrefixTokenizer());

        await behavior.Handle(new SearchThing("Doe", Ssn: "123-45-6789", Photo: null), _ => Task.FromResult<IReadOnlyList<Item>>([]), default);

        var payload = Assert.Single(_writer.Entries).Payload;
        Assert.Contains("token:SocialSecurityNumber", payload);
        Assert.DoesNotContain("6789", payload);
    }

    [Fact]
    public async Task A_search_that_showed_a_protected_true_name_keeps_its_typed_text_only_as_its_token()
    {
        // Roadmap 1.14, D16: a holder's search that showed a victim's true name behind a pseudonym names the pseudonym on
        // its row, so the text typed beside it is kept as its token, never readable; a code the request keeps stays.
        var behavior = Behavior<SearchAllQuery, SearchAllResult>(tokenizer: new PrefixTokenizer());
        var pseudonym = AuditSubject.ById(AuditSubjects.VictimPseudonym, Guid.NewGuid());
        var result = new SearchAllResult([], [SearchKinds.Person], 1, 25);

        await behavior.Handle(new SearchAllQuery("Garcia, Maria 4/1/1985", SearchKinds.Person), _ =>
        {
            AuditScope.Current!.RecordProtectedShown(pseudonym);
            AuditScope.Current.WithholdTypedCriteria();
            return Task.FromResult(result);
        }, default);

        var entry = Assert.Single(_writer.Entries);
        var criteria = JsonDocument.Parse(entry.Payload).RootElement;
        Assert.Equal($"token:{AuditIdentifier.SearchTerm}:{"Garcia, Maria 4/1/1985".Length}", criteria.GetProperty("Term").GetString());
        Assert.Equal(SearchKinds.Person, criteria.GetProperty("Kind").GetString());
        Assert.Equal($"token:{AuditIdentifier.DateOfBirth}:10", criteria.GetProperty("DateOfBirthToken").GetString());
        Assert.DoesNotContain("Garcia", entry.Payload, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(pseudonym, entry.Subjects);

        // The same search that showed no protected name keeps its term readable (Q3).
        _writer.Entries.Clear();
        await behavior.Handle(new SearchAllQuery("Garcia, Maria", SearchKinds.Person), _ => Task.FromResult(result), default);
        Assert.Equal("Garcia, Maria", JsonDocument.Parse(Assert.Single(_writer.Entries).Payload).RootElement.GetProperty("Term").GetString());
    }

    /// <summary>Whoever reads the log may not know the name: the message is the one of any other record's view.</summary>
    [Fact]
    public async Task The_message_does_not_say_that_a_record_showed_a_protected_name()
    {
        var pseudonym = AuditSubject.ById(AuditSubjects.VictimPseudonym, Guid.NewGuid());
        await Behavior<ViewThing, string?>().Handle(new ViewThing(10023), _ =>
        {
            AuditScope.Current!.RecordProtectedShown(pseudonym);
            return Task.FromResult<string?>("the record");
        }, default);

        var entry = Assert.Single(_writer.Entries);
        Assert.Contains(pseudonym, entry.Subjects);
        Assert.Equal("Viewed incident 10023 (ViewThing).", entry.Message);
    }

    [Fact]
    public async Task A_names_list_that_showed_a_protected_true_name_keeps_its_typed_filter_only_as_its_token()
    {
        var behavior = Behavior<GetNamesPageQuery, PagedResult<NameDto>>(tokenizer: new PrefixTokenizer());
        var query = new GetNamesPageQuery(
            new NameSearchCriteria(NameType: "Person", NameContains: "Garcia Maria"));
        var page = new PagedResult<NameDto>([], 0, 1, 25);

        await behavior.Handle(query, _ =>
        {
            AuditScope.Current!.WithholdTypedCriteria();
            return Task.FromResult(page);
        }, default);

        var criteria = JsonDocument.Parse(Assert.Single(_writer.Entries).Payload).RootElement.GetProperty("Criteria");
        Assert.Equal($"token:{AuditIdentifier.SearchTerm}:12", criteria.GetProperty("NameContains").GetString());
        Assert.Equal("Person", criteria.GetProperty("NameType").GetString());
        Assert.DoesNotContain("Garcia", _writer.Entries[0].Payload, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task An_export_writes_one_row_with_every_record_and_the_file_size()
    {
        var rows = Enumerable.Range(1, 3).Select(n => AuditSubject.ByNumber(AuditSubjects.Incident, n)).ToList();

        await Run(new ExportThing(), new ExportFile(rows, new byte[] { 1, 2, 3, 4 }));

        var entry = Assert.Single(_writer.Entries);
        Assert.Equal("Export", entry.Category);
        Assert.Equal(rows, entry.Subjects);
        Assert.Equal(3, entry.ResultCount);
        Assert.Equal(4, entry.ResponseBytes);
    }

    [Fact]
    public async Task A_reference_read_about_one_record_that_is_not_there_is_recorded_as_not_found()
    {
        var id = Guid.NewGuid();
        await Run(new ReferenceOfRecord(id), "held");
        Assert.Empty(_writer.Entries);

        await Run(new ReferenceOfRecord(id), (string?)null);

        var entry = Assert.Single(_writer.Entries);
        Assert.Equal((AuditOutcomes.NotFound, nameof(AuditKind.Reference)), (entry.Outcome, entry.Category));
        Assert.Equal([AuditSubject.ById(AuditSubjects.FieldContact, id)], entry.Subjects);
    }

    /// <summary>A program with a key that asks by guessed ids adds no row with every call (roadmap 1G.0 PR 11); a person's misses stay a row each.</summary>
    [Fact]
    public async Task What_an_outside_system_does_not_find_is_one_row_whatever_it_asks_for_and_from_where()
    {
        async Task Ask(string key, string address) =>
            await new AuditBehavior<ReferenceOfRecord, string?>(_writer, new SystemOrigin(key, address), new Tenant(Jurisdiction, Agency, User),
                new NoAuditIdentifierTokenizer(), _coalescer).Handle(new ReferenceOfRecord(Guid.NewGuid()), _ => Task.FromResult<string?>(null), default);
        await Ask("key-1", "203.0.113.9");
        await Ask("key-1", "203.0.113.9");
        await Ask("key-1", "198.51.100.7");
        await Ask("key-2", "203.0.113.9");
        Assert.Equal(["key-1", "key-2"], _writer.Entries.Select(e => e.SessionId));
        Assert.All(_writer.Entries, e => Assert.Equal((AuditOutcomes.NotFound, 1, $$"""{"ConnectionId":"{{SystemOrigin.Connection}}"}"""),
            (e.Outcome, e.Subjects.Count, e.Payload)));

        await Run(new ReferenceOfRecord(Guid.NewGuid()), (string?)null);
        await Run(new ReferenceOfRecord(Guid.NewGuid()), (string?)null);
        Assert.Equal(4, _writer.Entries.Count);
    }

    private sealed class SystemOrigin(string key, string address) : IAuditOrigin
    {
        public static readonly Guid Connection = Guid.NewGuid();
        public string Source => AuditSources.Interface;
        public string? ClientAddress => address;
        public string? SessionId => key;
        public Guid? InterfaceConnectionId => Connection;
    }

    [Fact]
    public async Task A_successful_reference_lookup_writes_nothing()
    {
        await Run(new ReferenceThing(), 5);

        Assert.Empty(_writer.Entries);
    }

    [Fact]
    public async Task A_successful_reference_read_is_recorded_where_the_agency_records_every_read_and_coalesced_as_a_view()
    {
        var on = new ReferenceReads(true);
        await Referencing<ReferenceThing, int>(on).Handle(new ReferenceThing(), _ => Task.FromResult(5), default);
        await Referencing<ReferenceThing, int>(on).Handle(new ReferenceThing(), _ => Task.FromResult(5), default);

        var row = Assert.Single(_writer.Entries);
        Assert.Equal((AuditOutcomes.Succeeded, nameof(AuditKind.Reference), Agency), (row.Outcome, row.ActionType, row.AgencyId));
        Assert.Equal([Agency, Agency], on.AskedFor);
    }

    [Fact]
    public async Task Two_different_reference_reads_are_two_rows_however_close_together()
    {
        var on = new ReferenceReads(true);
        await Referencing<ReferenceLookup, int>(on).Handle(new ReferenceLookup("Sex"), _ => Task.FromResult(1), default);
        await Referencing<ReferenceLookup, int>(on).Handle(new ReferenceLookup("Race"), _ => Task.FromResult(1), default);
        await Referencing<ReferenceLookup, int>(on).Handle(new ReferenceLookup("Race"), _ => Task.FromResult(1), default);

        Assert.Equal(2, _writer.Entries.Count);
        Assert.All(_writer.Entries, e => Assert.DoesNotContain("Race", e.Payload));
    }

    [Fact]
    public async Task A_successful_reference_read_writes_nothing_where_the_agency_did_not_ask_and_a_reference_command_never_does()
    {
        await Referencing<ReferenceThing, int>(new ReferenceReads(false)).Handle(new ReferenceThing(), _ => Task.FromResult(5), default);
        await Referencing<RenewThingCommand, Unit>(new ReferenceReads(true)).Handle(new RenewThingCommand(), _ => Task.FromResult(Unit.Value), default);

        Assert.Empty(_writer.Entries);
    }

    [Fact]
    public async Task A_reference_read_whose_agency_setting_cannot_be_read_is_recorded()
    {
        var broken = new ReferenceReads(null);
        Assert.Equal(5, await Referencing<ReferenceThing, int>(broken).Handle(new ReferenceThing(), _ => Task.FromResult(5), default));
        Assert.Single(_writer.Entries);
    }

    [Fact]
    public async Task A_recorded_reference_read_whose_row_cannot_be_written_is_refused()
    {
        _writer.FailWith = new InvalidOperationException("The audit store is down.");

        await Assert.ThrowsAsync<AuditUnavailableException>(() =>
            Referencing<ReferenceThing, int>(new ReferenceReads(true)).Handle(new ReferenceThing(), _ => Task.FromResult(5), default));
    }

    private AuditBehavior<TRequest, TResponse> Referencing<TRequest, TResponse>(IAuditReferenceReads referenceReads) where TRequest : notnull =>
        new(_writer, new Origin(), new Tenant(Jurisdiction, Agency, User), new NoAuditIdentifierTokenizer(), _coalescer, null, null, referenceReads);

    /// <summary>An agency's AuditRecordReferenceReads: on, off, or (null) one that cannot be read.</summary>
    private sealed class ReferenceReads(bool? recorded) : IAuditReferenceReads
    {
        public List<Guid> AskedFor { get; } = [];

        public ValueTask<bool> RecordedForAsync(Guid agencyId, CancellationToken cancellationToken)
        {
            AskedFor.Add(agencyId);
            return recorded is { } value ? ValueTask.FromResult(value) : throw new InvalidOperationException("The settings cannot be read.");
        }
    }

    [Fact]
    public async Task A_request_of_a_locked_session_is_recorded_refused_and_says_why()
    {
        // Roadmap 1.5 PR 3a: SessionGateBehavior's refusal is an attempt, recorded Denied, and not "no permission".
        var id = Guid.NewGuid();
        await Assert.ThrowsAsync<Modules.Records.Application.Common.Exceptions.SessionLockedException>(() => Behavior<ChangeThing, Unit>()
            .Handle(new ChangeThing(id), _ => throw new Modules.Records.Application.Common.Exceptions.SessionLockedException(), default));

        var entry = Assert.Single(_writer.Entries);
        Assert.Equal(AuditOutcomes.Denied, entry.Outcome);
        Assert.Equal("Warning", entry.Severity);
        Assert.StartsWith("Refused (session locked): ", entry.Message);
        Assert.Equal([AuditSubject.ById(AuditSubjects.Incident, id)], entry.Subjects);
    }

    [Fact]
    public async Task A_refused_reference_lookup_is_recorded()
    {
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            Behavior<ReferenceThing, int>().Handle(new ReferenceThing(), _ => throw new UnauthorizedAccessException("no"), default));

        Assert.Equal(AuditOutcomes.Denied, Assert.Single(_writer.Entries).Outcome);
    }

    [Fact]
    public async Task A_command_whose_save_wrote_change_rows_writes_no_access_row()
    {
        await Behavior<ChangeThing, Unit>().Handle(new ChangeThing(Guid.NewGuid()), _ =>
        {
            AuditScope.Current!.MarkChangeRowsWritten();
            return Task.FromResult(Unit.Value);
        }, default);

        Assert.Empty(_writer.Entries);
    }

    [Fact]
    public async Task A_print_names_what_its_response_says_it_printed_beside_what_was_asked_for()
    {
        // Labels asked for by tag (roadmap 1.11 PR 7a): only the response knows which items they were. Each is named once.
        var first = new Item(Guid.NewGuid(), 812).GetAuditSubject();
        var second = new Item(Guid.NewGuid(), 977).GetAuditSubject();

        await Behavior<PrintShowing, Showing>().Handle(new PrintShowing([first]), _ => Task.FromResult(new Showing([first, second])), default);

        var entry = Assert.Single(_writer.Entries);
        Assert.Equal(("Print", AuditOutcomes.Succeeded), (entry.ActionType, entry.Outcome));
        Assert.Equal([first, second], entry.Subjects);
        Assert.Null(entry.ResultCount);
    }

    [Fact]
    public async Task A_command_that_showed_other_records_writes_its_row_beside_its_change_rows()
    {
        // A property save shows other agencies' items with the same serial number (its cross-references).
        var shown = new[] { new Item(Guid.NewGuid(), 812).GetAuditSubject(), new Item(Guid.NewGuid(), 977).GetAuditSubject() };

        await Behavior<SaveShowing, Showing>().Handle(new SaveShowing(Guid.NewGuid()), _ =>
        {
            AuditScope.Current!.MarkChangeRowsWritten();
            return Task.FromResult(new Showing(shown));
        }, default);

        var entry = Assert.Single(_writer.Entries);
        Assert.Equal(AuditCategories.Command, entry.Category);
        Assert.Equal(AuditOutcomes.Succeeded, entry.Outcome);
        Assert.Equal(shown, entry.Subjects.Skip(1));
        Assert.EndsWith("Showed name 812 and 1 more.", entry.Message);
    }

    [Fact]
    public async Task A_command_that_recorded_nothing_writes_an_access_row()
    {
        var id = Guid.NewGuid();

        await Run(new ChangeThing(id), Unit.Value);

        var entry = Assert.Single(_writer.Entries);
        Assert.Equal(AuditCategories.Command, entry.Category);
        Assert.Equal([AuditSubject.ById(AuditSubjects.Incident, id)], entry.Subjects);
    }

    // --- A refused change names its record (the owner's ruling on #500) ------------------------------------------------

    private static Exception Refusal(string refusal) => refusal switch
    {
        "permission" => new UnauthorizedAccessException("no"),
        "validation" => new ValidationException([new ValidationFailure("Reason", "Required.") { ErrorCode = "NotEmptyValidator" }]),
        "lock" => new DomainException("record.locked", "Someone is editing this record."),
        "state" => new DomainException("case.task.closed", "The task is closed."),
        "not found" => NotFoundFromOurCode(),
        "conflict" => new DbUpdateConcurrencyException("Changed by someone else."),
        _ => throw new ArgumentOutOfRangeException(nameof(refusal), refusal, null),
    };

    [Theory]
    [InlineData("permission", AuditOutcomes.Denied, "Refused (no permission): change to casetask (CancelCaseTask).")]
    [InlineData("validation", AuditOutcomes.Rejected, "Rejected: change to casetask (CancelCaseTask).")]
    [InlineData("lock", AuditOutcomes.Rejected, "Rejected: change to casetask (CancelCaseTask).")]
    [InlineData("state", AuditOutcomes.Rejected, "Rejected: change to casetask (CancelCaseTask).")]
    [InlineData("not found", AuditOutcomes.NotFound, "Not found: change to casetask (CancelCaseTask).")]
    [InlineData("conflict", AuditOutcomes.Conflict, "Conflict (changed by someone else): change to casetask (CancelCaseTask).")]
    public async Task A_refused_change_names_the_record_it_asked_for_whatever_refused_it(string refusal, string outcome, string message)
    {
        var taskId = Guid.NewGuid();

        await Assert.ThrowsAnyAsync<Exception>(() => Behavior<CancelCaseTaskCommand, Unit>()
            .Handle(new CancelCaseTaskCommand(taskId, "Entered twice"), _ => throw Refusal(refusal), default));

        var entry = Assert.Single(_writer.Entries);
        Assert.Equal(outcome, entry.Outcome);
        Assert.Equal([AuditSubject.ById(AuditSubjects.CaseTask, taskId)], entry.Subjects);
        // By id, as sent: the row never gains a number or anything else looked up about the record.
        Assert.Equal(message, entry.Message);
        Assert.DoesNotContain("Entered twice", entry.Payload);
    }

    [Fact]
    public async Task A_refused_change_to_a_release_copy_or_a_pseudonym_names_it()
    {
        var copyId = Guid.NewGuid();
        var pseudonymId = Guid.NewGuid();

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Behavior<SetReleaseCopyDecisionsCommand, string>()
            .Handle(new SetReleaseCopyDecisionsCommand(copyId, null, []), _ => throw new UnauthorizedAccessException("no"), default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Behavior<WithdrawVictimPseudonymCommand, Unit>()
            .Handle(new WithdrawVictimPseudonymCommand(pseudonymId, null, "In error"), _ => throw NotFoundFromOurCode(), default));

        Assert.Equal(
            [[AuditSubject.ById(AuditSubjects.ReleaseCopy, copyId)], [AuditSubject.ById(AuditSubjects.VictimPseudonym, pseudonymId)]],
            _writer.Entries.Select(e => e.Subjects.ToArray()));
    }

    [Fact]
    public async Task A_refused_create_names_the_reports_it_was_to_be_attached_to_as_sent()
    {
        var primary = Guid.NewGuid();
        var copyIncident = Guid.NewGuid();
        var requestId = Guid.NewGuid();

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Behavior<CreateArrestCommand, long>().Handle(
            new CreateArrestCommand(Guid.NewGuid(), DateTime.UtcNow, [10023, 10024, 10023], PrimaryIncidentId: primary),
            _ => throw new UnauthorizedAccessException("no"), default));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Behavior<CreateReleaseCopyCommand, Guid>().Handle(
            new CreateReleaseCopyCommand(requestId, copyIncident, "Report"), _ => throw new UnauthorizedAccessException("no"), default));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Behavior<LogReleaseRequestCommand, LoggedReleaseRequest>().Handle(
            new LogReleaseRequestCommand("Requester", null, null, "Public", "Email", "Records", IncidentIds: [Guid.Empty, copyIncident]),
            _ => throw new UnauthorizedAccessException("no"), default));

        var arrest = _writer.Entries[0];
        Assert.Equal(
            [AuditSubject.ByNumber(AuditSubjects.Incident, 10023), AuditSubject.ByNumber(AuditSubjects.Incident, 10024), AuditSubject.ById(AuditSubjects.Incident, primary)],
            arrest.Subjects);
        Assert.Equal("Refused (no permission): change to incident 10023 and 2 more (CreateArrest).", arrest.Message);
        Assert.Equal([AuditSubject.ById(AuditSubjects.Incident, copyIncident), AuditSubject.ById(AuditSubjects.ReleaseRequest, requestId)],
            _writer.Entries[1].Subjects);
        // An empty id is the request's own mistake, answered by validation: never a record.
        Assert.Equal([AuditSubject.ById(AuditSubjects.Incident, copyIncident)], _writer.Entries[2].Subjects);
        Assert.DoesNotContain("Requester", _writer.Entries[2].Payload);
    }

    [Fact]
    public async Task A_create_names_at_most_a_page_of_the_records_it_sent()
    {
        // The request, not the database, says how many: a refused one cannot make its row list more than a page of a list.
        var numbers = Enumerable.Range(1, AuditSubjects.MaxNamedByRequest * 5).Select(n => (long)n).ToList();

        await Assert.ThrowsAsync<ValidationException>(() => Behavior<CreateCitationCommand, long>().Handle(
            new CreateCitationCommand("Speeding", DateTime.UtcNow, numbers), _ => throw Refusal("validation"), default));

        var entry = Assert.Single(_writer.Entries);
        Assert.Equal(AuditSubjects.MaxNamedByRequest, entry.Subjects.Count);
        Assert.Equal(numbers.Take(AuditSubjects.MaxNamedByRequest), entry.Subjects.Select(s => s.RecordNumber!.Value));
    }

    [Fact]
    public async Task A_vehicle_create_names_the_candidates_it_showed_as_its_own_records_not_the_report_it_was_entered_from()
    {
        // A new vehicle is attached to no report: its row's own record stays the first candidate it showed.
        var candidate = AuditSubject.ById(AuditSubjects.Vehicle, Guid.NewGuid());

        await Assert.ThrowsAsync<DisclosingRefusal>(() => Behavior<CreateVehicleCommand, CreateVehicleResult>().Handle(
            new CreateVehicleCommand(new VehicleDetailsInput(), CreatedFromOwnerType: "Incident", CreatedFromOwnerId: Guid.NewGuid()),
            _ => throw new DisclosingRefusal([candidate]), default));

        var entry = Assert.Single(_writer.Entries);
        Assert.Equal([candidate], entry.Subjects);
        Assert.StartsWith("Failed: change (CreateVehicle). Showed vehicle", entry.Message);
    }

    [Fact]
    public async Task A_refused_arrest_names_a_report_sent_both_by_number_and_as_its_primary_both_ways()
    {
        // The usual create sends the incident's number and its id as the primary: a subject is never looked up, so the row
        // names it both ways, the number first so the row shows it.
        var incidentId = Guid.NewGuid();

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Behavior<CreateArrestCommand, long>().Handle(
            new CreateArrestCommand(Guid.NewGuid(), DateTime.UtcNow, [10023], PrimaryIncidentId: incidentId),
            _ => throw new UnauthorizedAccessException("no"), default));

        var entry = Assert.Single(_writer.Entries);
        Assert.Equal([AuditSubject.ByNumber(AuditSubjects.Incident, 10023), AuditSubject.ById(AuditSubjects.Incident, incidentId)], entry.Subjects);
        Assert.Equal("Refused (no permission): change to incident 10023 and 1 more (CreateArrest).", entry.Message);
    }

    [Fact]
    public async Task A_command_cancelled_after_its_save_says_its_change_was_saved()
    {
        // The client went away after the commit: the change rows are in the trail, so the access row must not read as if
        // nothing happened. Its outcome stays what the caller got.
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            Behavior<ChangeThing, Unit>().Handle(new ChangeThing(Guid.NewGuid()), _ =>
            {
                AuditScope.Current!.MarkChangeRowsWritten();
                throw new OperationCanceledException();
            }, default));

        var entry = Assert.Single(_writer.Entries);
        Assert.Equal(AuditOutcomes.Cancelled, entry.Outcome);
        Assert.EndsWith(AuditMessages.ChangesCommitted, entry.Message);
        Assert.True(JsonDocument.Parse(entry.Payload).RootElement.GetProperty("ChangesCommitted").GetBoolean());
    }

    [Fact]
    public async Task A_command_that_failed_before_its_save_does_not_say_its_change_was_saved()
    {
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            Behavior<ChangeThing, Unit>().Handle(new ChangeThing(Guid.NewGuid()), _ => throw new OperationCanceledException(), default));

        var entry = Assert.Single(_writer.Entries);
        Assert.Equal(AuditOutcomes.Cancelled, entry.Outcome);
        Assert.DoesNotContain(AuditMessages.ChangesCommitted, entry.Message);
        Assert.False(JsonDocument.Parse(entry.Payload).RootElement.TryGetProperty("ChangesCommitted", out _));
    }

    [Fact]
    public async Task A_print_writes_its_row_even_when_its_save_recorded_the_output()
    {
        // 1.7's prints record a RecordOutput (a change row); the access row still carries the session and size (D5).
        await Behavior<PrintThing, byte[]>().Handle(new PrintThing(7), _ =>
        {
            AuditScope.Current!.MarkChangeRowsWritten();
            return Task.FromResult(new byte[] { 9, 9 });
        }, default);

        var entry = Assert.Single(_writer.Entries);
        Assert.Equal("Print", entry.Category);
        Assert.Equal(2, entry.ResponseBytes);
    }

    // --- Outputs confirmed with their row (1.7's output log) -----------------------------------------------------

    [Fact]
    public async Task A_print_confirms_the_output_it_prepared_in_its_row()
    {
        var output = Guid.NewGuid();

        await Behavior<PrintThing, byte[]>().Handle(new PrintThing(7), _ =>
        {
            AuditScope.Current!.ConfirmOutput(output);
            AuditScope.Current!.MarkChangeRowsWritten();
            return Task.FromResult(new byte[] { 1 });
        }, default);

        Assert.Equal([output], Assert.Single(_writer.Entries).ConfirmsOutputs);
    }

    [Fact]
    public async Task A_print_that_failed_after_preparing_its_output_confirms_nothing()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Behavior<PrintThing, byte[]>().Handle(new PrintThing(7), _ =>
            {
                AuditScope.Current!.ConfirmOutput(Guid.NewGuid());
                throw new InvalidOperationException("The logo could not be read.");
            }, default));

        var entry = Assert.Single(_writer.Entries);
        Assert.NotEqual(AuditOutcomes.Succeeded, entry.Outcome);
        Assert.Empty(entry.ConfirmsOutputs);
    }

    [Fact]
    public async Task A_change_that_prepared_an_output_writes_its_row_beside_its_change_rows()
    {
        // A change whose change rows record it writes no access row (D5), unless it prepared an output to confirm.
        var output = Guid.NewGuid();

        await Behavior<ChangeThing, Unit>().Handle(new ChangeThing(Guid.NewGuid()), _ =>
        {
            AuditScope.Current!.ConfirmOutput(output);
            AuditScope.Current!.MarkChangeRowsWritten();
            return Task.FromResult(Unit.Value);
        }, default);

        Assert.Equal([output], Assert.Single(_writer.Entries).ConfirmsOutputs);
    }

    [Fact]
    public async Task A_change_that_prepared_an_output_is_refused_when_its_row_cannot_be_written()
    {
        // Not a read, but its output may not be handed over without the row that confirms it.
        _writer.FailWith = new InvalidOperationException("database is locked");

        await Assert.ThrowsAsync<AuditUnavailableException>(() =>
            Behavior<ChangeThing, Unit>().Handle(new ChangeThing(Guid.NewGuid()), _ =>
            {
                AuditScope.Current!.ConfirmOutput(Guid.NewGuid());
                return Task.FromResult(Unit.Value);
            }, default));
    }

    [Fact]
    public async Task A_view_that_prepared_an_output_is_never_coalesced()
    {
        await Run(new ViewThing(10023), "the record");
        await Behavior<ViewThing, string?>().Handle(new ViewThing(10023), _ =>
        {
            AuditScope.Current!.ConfirmOutput(Guid.NewGuid());
            return Task.FromResult<string?>("the record");
        }, default);

        Assert.Equal(2, _writer.Entries.Count);
        Assert.Single(_writer.Entries[1].ConfirmsOutputs);
    }

    [Fact]
    public async Task A_nested_request_is_covered_by_the_outer_one()
    {
        var inner = Behavior<ViewThing, string?>();
        await Behavior<ChangeThing, Unit>().Handle(new ChangeThing(Guid.NewGuid()), async _ =>
        {
            await inner.Handle(new ViewThing(1), _ => Task.FromResult<string?>("x"), default);
            return Unit.Value;
        }, default);

        var entry = Assert.Single(_writer.Entries);
        Assert.Equal(nameof(ChangeThing), entry.RequestName);
    }

    // --- Outcomes ---------------------------------------------------------------------------------------------

    public static TheoryData<Exception, string> Failures() => new()
    {
        { new UnauthorizedAccessException("You don't have permission to do this."), AuditOutcomes.Denied },
        { new Modules.Records.Application.Common.Exceptions.SessionLockedException(), AuditOutcomes.Denied },
        { new ValidationException([new ValidationFailure("Ssn", "SSN 123-45-6789 is not valid") { ErrorCode = "NotValid" }]), AuditOutcomes.Rejected },
        { new DomainException("record.locked", "Locked by another user."), AuditOutcomes.Rejected },
        { new DbUpdateConcurrencyException("changed"), AuditOutcomes.Conflict },
        { new OperationCanceledException(), AuditOutcomes.Cancelled },
        { new TimeoutException("boom"), AuditOutcomes.Failed },
    };

    [Theory]
    [MemberData(nameof(Failures))]
    public async Task A_failed_request_is_recorded_with_its_outcome_and_rethrown(Exception failure, string outcome)
    {
        var thrown = await Assert.ThrowsAnyAsync<Exception>(() =>
            Behavior<ViewThing, string?>().Handle(new ViewThing(1), _ => throw failure, default));

        Assert.Same(failure, thrown);
        var entry = Assert.Single(_writer.Entries);
        Assert.Equal(outcome, entry.Outcome);
        // Codes only: a validation or domain message can quote what was typed.
        Assert.DoesNotContain("6789", entry.Payload);
        if (failure is not OperationCanceledException)
            Assert.DoesNotContain(failure.Message, entry.Payload);
    }

    [Fact]
    public void A_refusal_over_a_court_order_is_kept_as_that_of_an_item_on_hold()
    {
        // The row names the items beside it, and the trail never says that an order of the register is the basis of a disposition (3.3, D21).
        const string order = Modules.Records.Domain.Evidence.EvidenceDispositionCodes.Order;
        static string Kept(Exception refusal) => JsonSerializer.Serialize(RequestExceptionClassifier.Describe(refusal));
        static Exception Batch(string code) => new Modules.Records.Application.Evidence.Items.EvidenceBatchRefusedException([new("26-000001", code, "Refused.")], []);

        // Letter for letter, or the row would mark the item all the same.
        var held = Kept(Batch("evidence.on-hold"));
        Assert.Contains("evidence.on-hold", held);
        Assert.Equal(held, Kept(Batch(order)));
        Assert.Equal(held, Kept(new DomainException(order, "The court order named is not an open one of the register.")));
    }

    [Fact]
    public void A_refusal_that_asks_about_evidence_is_kept_as_that_of_an_order_that_cannot_be_finished()
    {
        // The row names the order, and the trail does not say that evidence is in custody on one of its records.
        static string Kept(string code) => JsonSerializer.Serialize(RequestExceptionClassifier.Describe(new DomainException(code, "Refused.")));

        Assert.Equal("{\"Error\":\"DomainException\",\"Code\":\"court-order.cannot-finish\"}",
            Kept(Modules.Records.Application.CourtOrderRegister.CarryOutCourtOrderHandler.CannotFinishCode));
        Assert.Equal(Kept(Modules.Records.Application.CourtOrderRegister.CarryOutCourtOrderHandler.CannotFinishCode),
            Kept(Modules.Records.Application.CourtOrderRegister.CarryOutCourtOrderHandler.EvidenceUnansweredCode));
        Assert.Equal(Kept(Modules.Records.Application.CourtOrderRegister.CarryOutCourtOrderHandler.CannotFinishCode),
            Kept(Modules.Records.Application.CourtOrderRegister.CarryOutCourtOrderHandler.EvidenceStillHeldCode));
    }

    [Fact]
    public void A_refusal_over_an_order_that_forgot_the_person_is_kept_as_that_of_any_order_that_has_ended()
    {
        static string Kept(string code) => JsonSerializer.Serialize(RequestExceptionClassifier.Describe(new DomainException(code, "Refused.")));

        Assert.Equal("{\"Error\":\"DomainException\",\"Code\":\"court-order.status\"}", Kept(Modules.Records.Domain.Common.CourtOrders.ReducedCode));
        // And so is one over an item named in what was answered of evidence: there would be evidence.
        Assert.Equal(Kept("court-order.status"), Kept(Modules.Records.Domain.Common.CourtOrders.EvidenceAnswerCode));
    }

    [Fact]
    public void A_refused_custody_record_does_not_tell_that_the_person_is_a_foreign_national()
    {
        // Only a foreign national has a country or a consulate to tell (post-MVP item 5, D16).
        static string Kept(Exception refusal) => JsonSerializer.Serialize(RequestExceptionClassifier.Describe(refusal));
        foreach (var field in new[] { "foreign-national", "country", "consular-rights-at", "consulate-told-at" })
            Assert.Equal("{\"Error\":\"DomainException\",\"Code\":\"arrest.custody.nationality-and-consulate\"}", Kept(new DomainException($"arrest.custody.{field}", "Refused.")));
        foreach (var property in new[] { "ConsularRightsAt", "ConsulateToldAt" })
            Assert.Contains("\"PropertyName\":\"NationalityAndConsulate\"", Kept(new FluentValidation.ValidationException([new(property, "This time happens twice.")])));

        Assert.Contains("arrest.custody.booked-at", Kept(new DomainException("arrest.custody.booked-at", "Refused.")));
        Assert.Contains("\"PropertyName\":\"BookedAt\"", Kept(new FluentValidation.ValidationException([new("BookedAt", "This time happens twice.")])));
    }

    [Fact]
    public void A_handlers_not_found_is_classified_as_not_found()
    {
        // Handlers in this assembly say "X not found." (the convention ApiProblems maps to 404).
        Assert.Equal(AuditOutcomes.NotFound, RequestExceptionClassifier.Classify(NotFoundFromOurCode()));
        Assert.Equal(AuditOutcomes.Rejected, RequestExceptionClassifier.Classify(
            new Modules.Records.Application.Charges.Commands.ImportDpsOffenseCodes.DpsOffenseCodeFileException("Not a DPS workbook.")));
        Assert.True(RequestExceptionClassifier.IsNotFound("Incident record not found."));
        Assert.Equal("property item", RequestExceptionClassifier.NotFoundRecordType("Property item not found."));
        Assert.Equal("protection order", RequestExceptionClassifier.NotFoundRecordType("Protection order not found."));
        // The register's own message (CourtOrderRules.NotFound): two words before "record".
        Assert.Equal("court order", RequestExceptionClassifier.NotFoundRecordType("Court order record not found."));
        // 1.21's issued file (PublicOutputRules.IssuedNotFound): the 404 says "No issued output with that id".
        Assert.Equal("issued output", RequestExceptionClassifier.NotFoundRecordType("Issued output not found."));
        Assert.Equal("evidence location", RequestExceptionClassifier.NotFoundRecordType("Evidence location record not found."));
        Assert.Equal("evidence inventory", RequestExceptionClassifier.NotFoundRecordType("Evidence inventory record not found."));
        Assert.Equal("digital evidence reference", RequestExceptionClassifier.NotFoundRecordType("Digital evidence reference not found."));
        Assert.Equal("picklist item", RequestExceptionClassifier.NotFoundRecordType("Picklist item not found."));
        Assert.Equal("added field", RequestExceptionClassifier.NotFoundRecordType("Added field not found."));
        Assert.False(RequestExceptionClassifier.IsNotFound("One or more charges were not found."));
    }

    // --- When the audit row cannot be written ------------------------------------------------------------------

    [Fact]
    public async Task A_read_is_refused_when_its_row_cannot_be_written()
    {
        _writer.FailWith = new InvalidOperationException("database is locked");

        await Assert.ThrowsAsync<AuditUnavailableException>(() => Run(new ViewThing(1), "the record"));
    }

    [Fact]
    public async Task A_write_still_returns_when_its_extra_row_cannot_be_written()
    {
        _writer.FailWith = new InvalidOperationException("database is locked");

        await Run(new ChangeThing(Guid.NewGuid()), Unit.Value);
    }

    [Fact]
    public async Task A_failed_request_rethrows_its_own_exception_even_when_its_row_cannot_be_written()
    {
        _writer.FailWith = new InvalidOperationException("database is locked");

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            Behavior<ViewThing, string?>().Handle(new ViewThing(1), _ => throw new UnauthorizedAccessException("no"), default));
    }

    [Fact]
    public async Task A_row_that_cannot_be_written_alerts_audit_staff()
    {
        // CJIS AU-5: a lost row is always a critical, whatever the request.
        var logger = new ListLogger<AuditBehavior<ViewThing, string?>>();
        _writer.FailWith = new InvalidOperationException("database is locked");

        await Assert.ThrowsAsync<AuditUnavailableException>(() =>
            Behavior<ViewThing, string?>(logger: logger).Handle(new ViewThing(1), _ => Task.FromResult<string?>("the record"), default));

        var alert = Assert.Single(logger.Entries, e => e.Level == LogLevel.Critical);
        Assert.Contains("CJIS AU-5", alert.Message);
        Assert.IsType<InvalidOperationException>(alert.Exception);
    }

    // --- When the caller leaves ------------------------------------------------------------------------------------

    [Fact]
    public async Task A_read_that_fails_after_its_circuit_closed_is_cancelled_and_raises_no_alert()
    {
        // The tab was closed while the page loaded: Blazor disposed the circuit's scope, and the context the handler was
        // reading through with it, so the handler threw what the disposal broke.
        var logger = new ListLogger<AuditBehavior<ViewThing, string?>>();

        await Assert.ThrowsAsync<ObjectDisposedException>(() =>
            Behavior<ViewThing, string?>(callerLeft: true, logger: logger)
                .Handle(new ViewThing(1), _ => ReadThroughADisposedScope(), default));

        var entry = Assert.Single(_writer.Entries);
        Assert.Equal(AuditOutcomes.Cancelled, entry.Outcome);
        Assert.Equal("Information", entry.Severity);
        using var payload = JsonDocument.Parse(entry.Payload);
        Assert.Equal(nameof(ObjectDisposedException), payload.RootElement.GetProperty("Error").GetString());
        Assert.True(payload.RootElement.GetProperty("CallerLeft").GetBoolean());
        Assert.DoesNotContain(logger.Entries, e => e.Level == LogLevel.Critical);
    }

    [Fact]
    public async Task The_same_failure_with_the_caller_still_there_is_failed()
    {
        await Assert.ThrowsAsync<ObjectDisposedException>(() =>
            Behavior<ViewThing, string?>().Handle(new ViewThing(1), _ => ReadThroughADisposedScope(), default));

        var entry = Assert.Single(_writer.Entries);
        Assert.Equal(AuditOutcomes.Failed, entry.Outcome);
        Assert.Equal("Warning", entry.Severity);
        using var payload = JsonDocument.Parse(entry.Payload);
        Assert.False(payload.RootElement.TryGetProperty("CallerLeft", out _));
    }

    [Fact]
    public async Task A_cancelled_token_alone_does_not_make_a_failure_a_cancellation()
    {
        // The token says only that someone cancelled (the page itself, for a superseded search); a request it cancels
        // throws OperationCanceledException, which is Cancelled anyway. Anything else it throws is still a failure.
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Assert.ThrowsAsync<IOException>(() =>
            Behavior<ViewThing, string?>().Handle(new ViewThing(1), _ => throw new IOException("Unable to read data from the transport connection"), cancelled.Token));

        var entry = Assert.Single(_writer.Entries);
        Assert.Equal(AuditOutcomes.Failed, entry.Outcome);
        using var payload = JsonDocument.Parse(entry.Payload);
        Assert.False(payload.RootElement.TryGetProperty("CallerLeft", out _));
    }

    [Fact]
    public async Task A_command_cut_short_by_its_circuit_closing_after_its_save_says_its_change_was_saved()
    {
        // The tab closed after the commit, and the disposed scope broke what the handler did next: the change rows are in
        // the trail, so the cancelled access row must say the change was saved.
        await Assert.ThrowsAsync<ObjectDisposedException>(() =>
            Behavior<ChangeThing, Unit>(callerLeft: true).Handle(new ChangeThing(Guid.NewGuid()), _ =>
            {
                AuditScope.Current!.MarkChangeRowsWritten();
                ReadThroughADisposedScope();
                return Task.FromResult(Unit.Value);
            }, default));

        var entry = Assert.Single(_writer.Entries);
        Assert.Equal(AuditOutcomes.Cancelled, entry.Outcome);
        Assert.EndsWith(AuditMessages.ChangesCommitted, entry.Message);
        using var payload = JsonDocument.Parse(entry.Payload);
        Assert.True(payload.RootElement.GetProperty("ChangesCommitted").GetBoolean());
        Assert.True(payload.RootElement.GetProperty("CallerLeft").GetBoolean());
    }

    public static TheoryData<Exception, string> Refusals => new()
    {
        { new UnauthorizedAccessException("no"), AuditOutcomes.Denied },
        { new DomainException("record.locked", "Locked by another user."), AuditOutcomes.Rejected },
        { new InvalidOperationException("Incident not found."), AuditOutcomes.NotFound },
        { new DbUpdateConcurrencyException("changed"), AuditOutcomes.Conflict },
    };

    [Theory]
    [MemberData(nameof(Refusals))]
    public async Task A_refusal_keeps_its_outcome_when_the_caller_left(Exception refusal, string outcome)
    {
        // A refused attempt is what the security officer looks for, so closing the tab at that moment must not hide it.
        // (Thrown here, in this assembly, so the "not found" reads as this application's own, as a handler's does.)
        var thrown = await Assert.ThrowsAnyAsync<Exception>(() =>
            Behavior<ViewThing, string?>(callerLeft: true).Handle(new ViewThing(1), _ => throw refusal, default));

        Assert.Same(refusal, thrown);
        Assert.Equal(outcome, Assert.Single(_writer.Entries).Outcome);
    }

    [Fact]
    public async Task A_row_that_cannot_be_written_still_alerts_when_the_caller_left()
    {
        // The caller leaving explains the request's failure, never the row's: a row that is lost is a real audit loss.
        var logger = new ListLogger<AuditBehavior<ViewThing, string?>>();
        _writer.FailWith = new InvalidOperationException("database is down");

        await Assert.ThrowsAsync<ObjectDisposedException>(() =>
            Behavior<ViewThing, string?>(callerLeft: true, logger: logger)
                .Handle(new ViewThing(1), _ => ReadThroughADisposedScope(), default));

        var alert = Assert.Single(logger.Entries, e => e.Level == LogLevel.Critical);
        Assert.Contains("CJIS AU-5", alert.Message);
    }

    [Fact]
    public async Task An_origin_that_cannot_say_whether_its_caller_left_is_taken_to_mean_it_has_not()
    {
        await Assert.ThrowsAsync<ObjectDisposedException>(() =>
            new AuditBehavior<ViewThing, string?>(_writer, new BrokenOrigin(), new Tenant(Jurisdiction, Agency, User),
                    new NoAuditIdentifierTokenizer(), _coalescer)
                .Handle(new ViewThing(1), _ => ReadThroughADisposedScope(), default));

        Assert.Equal(AuditOutcomes.Failed, Assert.Single(_writer.Entries).Outcome);
    }

    // --- Restricted records (1.3, D22) -------------------------------------------------------------------------

    private AuditBehavior<TRequest, TResponse> Restricted<TRequest, TResponse>(IRestrictedRecordAccessLog log) where TRequest : notnull =>
        new(_writer, new Origin(), new Tenant(Jurisdiction, Agency, User), new NoAuditIdentifierTokenizer(), _coalescer, null, log);

    [Fact]
    public async Task An_open_whose_restricted_access_row_cannot_be_written_fails_and_releases_what_it_read()
    {
        var log = new FakeRestrictedLog { FailOpen = true };
        var opened = new OpenedThing();

        await Assert.ThrowsAsync<AuditUnavailableException>(() =>
            Restricted<OpenThing, OpenedThing?>(log).Handle(new OpenThing(Guid.NewGuid()), _ => Task.FromResult<OpenedThing?>(opened), default));

        Assert.True(opened.Disposed);
        Assert.Equal(AuditOutcomes.Failed, Assert.Single(_writer.Entries).Outcome);
    }

    [Fact]
    public async Task An_open_answered_not_found_queues_the_check_of_whether_it_was_a_refused_attempt_with_its_row()
    {
        var log = new FakeRestrictedLog();
        var id = Guid.NewGuid();

        await Restricted<OpenThing, OpenedThing?>(log).Handle(new OpenThing(id), _ => Task.FromResult<OpenedThing?>(null), default);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Restricted<OpenThing, OpenedThing?>(log)
            .Handle(new OpenThing(id), _ => { RequestExceptionClassifierProbe.ThrowNotFound(); return Task.FromResult<OpenedThing?>(null); }, default));

        Assert.Empty(log.Opened);
        Assert.Equal(2, log.Refused.Count);
        Assert.All(log.Refused, r => Assert.Equal([AuditSubject.ById(AuditSubjects.Incident, id)], r.Subjects));
        Assert.All(log.Refused, r => Assert.Equal((Agency, User), (r.Attempt.AgencyId!.Value, r.Attempt.UserId!.Value)));

        // Each "not found" row carries its check, at the row's own time, so the two are saved together (#505); nothing is
        // decided while answering.
        Assert.Equal(2, _writer.Entries.Count);
        Assert.All(_writer.Entries, e => Assert.Equal(AuditOutcomes.NotFound, e.Outcome));
        Assert.All(_writer.Entries, e => Assert.Equal(e.OccurredOnUtc, Assert.IsType<RestrictedRefusalCheck>(e.QueuesRefusalCheck).OccurredOnUtc));
        Assert.Equal(log.Queued, _writer.Entries.Select(e => e.QueuesRefusalCheck!));
        Assert.Equal(0, log.Decided);
    }

    [Fact]
    public async Task Only_a_not_found_open_queues_a_refusal_check()
    {
        var log = new FakeRestrictedLog();

        // Found, refused for want of a permission, a part of a record, and a record with no row of its own to name.
        await Restricted<OpenThing, OpenedThing?>(log).Handle(new OpenThing(Guid.NewGuid()), _ => Task.FromResult<OpenedThing?>(new OpenedThing()), default);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Restricted<OpenThing, OpenedThing?>(log)
            .Handle(new OpenThing(Guid.NewGuid()), _ => throw new UnauthorizedAccessException(), default));
        await Restricted<ViewThing, string?>(log).Handle(new ViewThing(10025), _ => Task.FromResult<string?>(null), default);

        Assert.Empty(log.Refused);
        Assert.All(_writer.Entries, e => Assert.Null(e.QueuesRefusalCheck));
    }

    [Fact]
    public async Task A_part_of_a_record_is_not_an_open_but_an_export_is_with_every_record_it_holds()
    {
        var log = new FakeRestrictedLog();
        await Restricted<ViewThing, string?>(log).Handle(new ViewThing(10023), _ => Task.FromResult<string?>("a part"), default);
        await Restricted<ViewThing, string?>(log).Handle(new ViewThing(10024), _ => Task.FromResult<string?>(null), default);
        Assert.Empty(log.Opened);
        Assert.Empty(log.Refused);

        var held = new[] { AuditSubject.ById(AuditSubjects.Incident, Guid.NewGuid()), AuditSubject.ById(AuditSubjects.Arrest, Guid.NewGuid()) };
        await Restricted<ExportThing, ExportFile>(log).Handle(new ExportThing(), _ => Task.FromResult(new ExportFile(held, [1, 2])), default);
        Assert.Equal(held, Assert.Single(log.Opened).Subjects);
    }

    private sealed class FakeRestrictedLog : IRestrictedRecordAccessLog
    {
        public bool FailOpen { get; init; }
        public List<(RestrictedAccessAttempt Attempt, IReadOnlyList<AuditSubject> Subjects)> Opened { get; } = [];
        public List<(RestrictedAccessAttempt Attempt, IReadOnlyList<AuditSubject> Subjects)> Refused { get; } = [];

        public Task RecordOpenedAsync(RestrictedAccessAttempt attempt, IReadOnlyList<AuditSubject> opened, CancellationToken cancellationToken)
        {
            if (FailOpen)
                throw new AuditUnavailableException(new InvalidOperationException("The audit store is unavailable."));
            Opened.Add((attempt, opened));
            return Task.CompletedTask;
        }

        /// <summary>The checks handed to the behavior, in order.</summary>
        public List<RestrictedRefusalCheck> Queued { get; } = [];

        /// <summary>How many checks were decided: none, while answering.</summary>
        public int Decided { get; private set; }

        public RestrictedRefusalCheck? RefusalCheck(RestrictedAccessAttempt attempt, IReadOnlyList<AuditSubject> asked, DateTime occurredOnUtc)
        {
            Refused.Add((attempt, asked));
            var check = RestrictedRefusalCheck.Create(occurredOnUtc, attempt.JurisdictionId!.Value, attempt.AgencyId!.Value,
                attempt.UserId!.Value, attempt.RequestName, attempt.Kind, attempt.Source, attempt.ClientAddress, attempt.SessionId,
                attempt.CorrelationId, asked, []);
            Queued.Add(check);
            return check;
        }

        public Task<AuditAccessEntry?> DecideRefusalAsync(RestrictedRefusalCheck check, CancellationToken cancellationToken)
        {
            Decided++;
            return Task.FromResult<AuditAccessEntry?>(null);
        }
    }

    // --- Reports (1.21, D30) ------------------------------------------------------------------------------------

    [Fact]
    public async Task A_report_keeps_its_parameters_and_its_run_and_names_no_record()
    {
        // Even a response that carried records would not name them: a report counts records and shows none.
        var response = new ReportThing(1234, [new Item(Guid.NewGuid(), 7)]);

        await Run(new RunThingQuery("offenses-by-period-and-area", new DateOnly(2026, 1, 1), new DateOnly(2026, 11, 30), ["13A", "120"]), response);

        var entry = Assert.Single(_writer.Entries);
        Assert.Equal("Report", entry.Category);
        Assert.Equal("Report", entry.ActionType);
        Assert.Equal(AuditOutcomes.Succeeded, entry.Outcome);
        Assert.Empty(entry.Subjects);
        Assert.Equal(1234, entry.ResultCount);
        Assert.Equal("Ran a report (RunThing): 1234 records counted.", entry.Message);

        using var payload = JsonDocument.Parse(entry.Payload);
        var criteria = payload.RootElement.GetProperty("Criteria");
        Assert.Equal("offenses-by-period-and-area", criteria.GetProperty("Key").GetString());
        Assert.Equal("2026-01-01", criteria.GetProperty("From").GetString());
        Assert.Equal(["13A", "120"], criteria.GetProperty("Codes").EnumerateArray().Select(c => c.GetString()));
        var run = payload.RootElement.GetProperty("Report");
        Assert.Equal("offenses-by-period-and-area", run.GetProperty("DefinitionKey").GetString());
        Assert.Equal(3, run.GetProperty("DefinitionVersion").GetInt32());
        Assert.Equal("Internal", run.GetProperty("Audience").GetString());
        Assert.Equal(ReportThing.AsOf, run.GetProperty("AsOfUtc").GetDateTime().ToUniversalTime());
        Assert.Equal(1234, run.GetProperty("RecordsCounted").GetInt32());
        Assert.Equal(48, run.GetProperty("Cells").GetInt32());
        Assert.Equal(2, run.GetProperty("CellsSuppressed").GetInt32());
    }

    [Fact]
    public async Task A_refused_report_keeps_its_parameters()
    {
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Behavior<RunThingQuery, ReportThing>().Handle(
            new RunThingQuery("citations-by-officer", new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 31), []),
            _ => throw new UnauthorizedAccessException("This report needs reports.officer."), default));

        var entry = Assert.Single(_writer.Entries);
        Assert.Equal("Report", entry.Category);
        Assert.Equal(AuditOutcomes.Denied, entry.Outcome);
        Assert.Null(entry.ResultCount);
        Assert.Equal("Refused (no permission): ran a report (RunThing).", entry.Message);
        using var payload = JsonDocument.Parse(entry.Payload);
        Assert.Equal("citations-by-officer", payload.RootElement.GetProperty("Criteria").GetProperty("Key").GetString());
    }

    [Fact]
    public async Task A_report_is_refused_when_its_row_cannot_be_written()
    {
        _writer.FailWith = new InvalidOperationException("audit store down");

        await Assert.ThrowsAsync<AuditUnavailableException>(() =>
            Run(new RunThingQuery("daily", new DateOnly(2026, 11, 29), new DateOnly(2026, 11, 29), []), new ReportThing(3, [])));
    }

    [Fact]
    public async Task An_identical_report_moments_later_is_coalesced_but_other_parameters_or_other_figures_are_not()
    {
        var request = new RunThingQuery("offenses-by-period-and-area", new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 31), []);

        await Run(request, new ReportThing(10, []));
        await Run(request, new ReportThing(10, []));                                            // the same run again
        await Run(request with { To = new DateOnly(2026, 2, 28) }, new ReportThing(10, []));    // another period
        await Run(request, new ReportThing(11, []));                                            // a record saved since

        Assert.Equal([10, 10, 11], _writer.Entries.Select(e => e.ResultCount));
    }

    [Fact]
    public async Task A_report_whose_summary_cannot_be_read_still_writes_its_row()
    {
        var logger = new ListLogger<AuditBehavior<RunThingQuery, ReportThing>>();

        await Behavior<RunThingQuery, ReportThing>(logger: logger).Handle(
            new RunThingQuery("daily", new DateOnly(2026, 11, 29), new DateOnly(2026, 11, 29), []),
            _ => Task.FromResult(new ReportThing(5, [], Broken: true)), default);

        var entry = Assert.Single(_writer.Entries);
        Assert.Equal(AuditOutcomes.Succeeded, entry.Outcome);
        Assert.Null(entry.ResultCount);
        using var payload = JsonDocument.Parse(entry.Payload);
        Assert.Equal(JsonValueKind.Null, payload.RootElement.GetProperty("Report").ValueKind);
        Assert.Equal("daily", payload.RootElement.GetProperty("Criteria").GetProperty("Key").GetString());
        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("report summary"));
    }

    [Fact]
    public void A_report_is_a_read_that_keeps_its_criteria_under_its_own_category()
    {
        var rule = AuditRequestRule.For(typeof(RunThingQuery));
        Assert.True(rule.IsRead);
        Assert.True(rule.KeepsCriteria);
        Assert.Equal("Report", AuditCategories.Of(AuditKind.Report));
    }

    [Fact]
    public async Task A_command_audited_as_a_report_is_not_refused_after_its_save_nor_coalesced()
    {
        // A public statistics table is prepared and stored as a Report (D40): its change is saved before its row is
        // written, so a row that cannot be written must not refuse it, and two prepares are two acts.
        var rule = AuditRequestRule.For(typeof(PrepareThingCommand));
        Assert.False(rule.IsRead);
        Assert.True(rule.KeepsCriteria);

        await Run(new PrepareThingCommand("offenses-by-category"), new ReportThing(10, []));
        await Run(new PrepareThingCommand("offenses-by-category"), new ReportThing(10, []));
        Assert.Equal(2, _writer.Entries.Count);
        Assert.All(_writer.Entries, e => Assert.Equal(("Report", 10), (e.Category, e.ResultCount!.Value)));

        _writer.FailWith = new InvalidOperationException("audit store down");
        var response = await Run(new PrepareThingCommand("offenses-by-category"), new ReportThing(11, []));
        Assert.Equal(11, response.Counted);
    }

    [Fact]
    public async Task Two_runs_of_a_relative_period_either_side_of_midnight_are_two_rows()
    {
        var request = new RunThingQuery("daily", new DateOnly(2026, 11, 29), new DateOnly(2026, 11, 29), []);

        await Run(request, new ReportThing(4, []));
        await Run(request, new ReportThing(4, []) { AppliedTo = ReportThing.To.AddDays(1) });

        Assert.Equal(2, _writer.Entries.Count);
        using var payload = JsonDocument.Parse(_writer.Entries[1].Payload);
        Assert.Equal("2026-12-01", payload.RootElement.GetProperty("Report").GetProperty("To").GetString());
    }

    // --- Coalescing (D18) ---------------------------------------------------------------------------------------

    [Fact]
    public async Task An_identical_read_moments_later_is_coalesced_but_a_different_one_is_not()
    {
        await Run(new ViewThing(1), "x");   // prerender
        await Run(new ViewThing(1), "x");   // the circuit, same session
        await Run(new ViewThing(2), "y");

        Assert.Equal(2, _writer.Entries.Count);
    }

    [Fact]
    public async Task A_read_whose_row_failed_is_not_coalesced_away_next_time()
    {
        _writer.FailWith = new InvalidOperationException("busy");
        await Assert.ThrowsAsync<AuditUnavailableException>(() => Run(new ViewThing(1), "x"));

        _writer.FailWith = null;
        await Run(new ViewThing(1), "x");

        Assert.Single(_writer.Entries);
    }

    [Fact]
    public async Task The_same_read_from_another_address_is_not_coalesced()
    {
        await Run(new ViewThing(1), "x");
        await new AuditBehavior<ViewThing, string?>(_writer, new AddressOrigin("198.51.100.7"), new Tenant(Jurisdiction, Agency, User),
            new NoAuditIdentifierTokenizer(), _coalescer).Handle(new ViewThing(1), _ => Task.FromResult<string?>("x"), default);

        Assert.Equal(["203.0.113.9", "198.51.100.7"], _writer.Entries.Select(e => e.ClientAddress));
    }

    [Fact]
    public async Task An_account_change_saved_inside_a_request_takes_the_requests_actor_and_origin()
    {
        // PR 4b part 2: an account change saved through a scope of its own reads its caller here (AccountAuditContext).
        // The scope is the request's own, so it ends with the request; nothing here needs to restore it.
        AccountAuditContext.Caller? seen = null;
        await new AuditBehavior<ChangeThing, Unit>(_writer, new AddressOrigin("198.51.100.7"), new Tenant(Jurisdiction, Agency, User),
            new NoAuditIdentifierTokenizer(), _coalescer).Handle(new ChangeThing(Guid.NewGuid()), _ =>
        {
            seen = AccountAuditContext.Current;
            return Task.FromResult(Unit.Value);
        }, default);

        Assert.NotNull(seen);
        Assert.Equal(((Guid?)Jurisdiction, (Guid?)Agency, (Guid?)User), seen.Actor);
        Assert.Equal((AuditSources.Web, "198.51.100.7"), (seen.Source, seen.ClientAddress));
    }

    [Fact]
    public async Task Two_long_searches_of_the_same_length_are_not_coalesced()
    {
        // Both are cut to the same "Truncated, Length" note on the row; coalescing compares them in full.
        var terms = Enumerable.Range(0, 40).Select(i => new string('a', 150)).ToList();
        var other = terms.Take(39).Append(new string('b', 150)).ToList();

        await Run(new SearchMany(terms), (IReadOnlyList<Item>)[]);
        await Run(new SearchMany(other), (IReadOnlyList<Item>)[]);

        Assert.Equal(2, _writer.Entries.Count);
        Assert.All(_writer.Entries, e => Assert.Contains("Truncated", e.Payload));
    }

    [Fact]
    public async Task Two_lists_differing_only_in_a_redacted_value_are_not_coalesced()
    {
        // A list filtered by an identifier: both rows say "provided"; the comparison uses an in-memory digest of each.
        await Run(new ListThing(Ssn: "111-11-1111"), (IReadOnlyList<Item>)[]);
        await Run(new ListThing(Ssn: "222-22-2222"), (IReadOnlyList<Item>)[]);
        await Run(new ListThing(Ssn: "222-22-2222"), (IReadOnlyList<Item>)[]);

        Assert.Equal(2, _writer.Entries.Count);
        Assert.All(_writer.Entries, e => Assert.DoesNotContain("1111", e.Payload));
        Assert.All(_writer.Entries, e => Assert.DoesNotContain("2222", e.Payload));
    }

    [Fact]
    public async Task A_search_is_never_coalesced()
    {
        // A search is the user's act each time; only a page load's views and lists repeat themselves (D18).
        await Run(new SearchThing("Doe", Ssn: null, Photo: null), (IReadOnlyList<Item>)[]);
        await Run(new SearchThing("Doe", Ssn: null, Photo: null), (IReadOnlyList<Item>)[]);

        Assert.Equal(2, _writer.Entries.Count);
    }

    // --- Attribution (D19) --------------------------------------------------------------------------------------

    [Fact]
    public async Task A_caller_with_no_agency_gets_no_jurisdiction_either()
    {
        var behavior = new AuditBehavior<ViewThing, string?>(_writer, new Origin(), new Tenant(Jurisdiction, Guid.Empty, User),
            new NoAuditIdentifierTokenizer(), _coalescer);

        await behavior.Handle(new ViewThing(1), _ => Task.FromResult<string?>("x"), default);

        var entry = Assert.Single(_writer.Entries);
        Assert.Null(entry.AgencyId);
        Assert.Null(entry.JurisdictionId);
        Assert.Equal(User, entry.UserId);
    }

    // --- Refusals ------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_refused_search_keeps_its_criteria_redacted()
    {
        var behavior = Behavior<SearchThing, IReadOnlyList<Item>>();

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => behavior.Handle(
            new SearchThing("Doe", Ssn: "123-45-6789", Photo: null), _ => throw new UnauthorizedAccessException("no"), default));

        var entry = Assert.Single(_writer.Entries);
        Assert.Equal(AuditOutcomes.Denied, entry.Outcome);
        using var payload = JsonDocument.Parse(entry.Payload);
        Assert.Equal(nameof(UnauthorizedAccessException), payload.RootElement.GetProperty("Error").GetString());
        Assert.Equal("Doe", payload.RootElement.GetProperty("Criteria").GetProperty("Name").GetString());
        Assert.Equal(AuditCriteria.Provided, payload.RootElement.GetProperty("Criteria").GetProperty("Ssn").GetString());
        Assert.DoesNotContain("6789", entry.Payload);
    }

    [Fact]
    public async Task A_refused_search_with_long_criteria_keeps_its_error()
    {
        var behavior = Behavior<SearchMany, IReadOnlyList<Item>>();
        var terms = Enumerable.Range(0, 40).Select(_ => new string('a', 150)).ToList();

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            behavior.Handle(new SearchMany(terms), _ => throw new UnauthorizedAccessException("no"), default));

        using var payload = JsonDocument.Parse(Assert.Single(_writer.Entries).Payload);
        Assert.Equal(nameof(UnauthorizedAccessException), payload.RootElement.GetProperty("Error").GetString());
        Assert.True(payload.RootElement.GetProperty("Criteria").GetProperty("Truncated").GetBoolean());
    }

    [Fact]
    public async Task A_refusal_that_showed_the_caller_records_names_them()
    {
        // The name duplicate check refuses the create and shows the matching people.
        var shown = new Item(Guid.NewGuid(), 41);
        var behavior = Behavior<ChangeThing, Unit>();

        await Assert.ThrowsAsync<DisclosingRefusal>(() => behavior.Handle(
            new ChangeThing(Guid.NewGuid()), _ => throw new DisclosingRefusal([shown.GetAuditSubject()]), default));

        var entry = Assert.Single(_writer.Entries);
        Assert.Equal(AuditOutcomes.Failed, entry.Outcome);
        Assert.Contains(shown.GetAuditSubject(), entry.Subjects);
        // Shown, not changed: the message says the refusal showed the record.
        Assert.EndsWith("Showed name 41.", entry.Message);
        Assert.StartsWith("Failed: change to incident", entry.Message);
    }

    [Fact]
    public async Task A_refusal_names_every_record_it_showed_though_they_are_more_than_a_page()
    {
        // A whole report with 50 new people asks about up to ten matches of each at once (roadmap 4.13, E21).
        var shown = Enumerable.Range(1, 530).Select(n => new Item(Guid.NewGuid(), n).GetAuditSubject()).ToList();

        await Assert.ThrowsAsync<DisclosingRefusal>(() => Behavior<ChangeThing, Unit>().Handle(
            new ChangeThing(Guid.NewGuid()), _ => throw new DisclosingRefusal(shown), default));

        Assert.Superset(shown.ToHashSet(), Assert.Single(_writer.Entries).Subjects.ToHashSet());
    }

    [Fact]
    public void A_whole_report_names_no_more_people_than_it_may_carry()
    {
        // The row is written before the size of the request is refused.
        var people = Enumerable.Range(0, 2_000).Select(_ => new StartReportPerson(null, NameId: Guid.NewGuid())).ToList();

        Assert.Equal(StartReportCommand.MaxPeople, new StartReportCommand(Guid.NewGuid(), new IncidentDetails { IncidentNum = "", LocalNum = "" }, People: people).GetAuditSubjects().Count());
    }

    [Fact]
    public async Task The_actor_is_the_one_who_sent_the_request_even_if_it_changes_while_it_runs()
    {
        var tenant = new MutableTenant(Jurisdiction, Agency, User);
        var behavior = new AuditBehavior<ViewThing, string?>(_writer, new Origin(), tenant, new NoAuditIdentifierTokenizer(), _coalescer);

        await behavior.Handle(new ViewThing(1), _ =>
        {
            tenant.User = Guid.Empty; // the circuit's principal revalidated away
            return Task.FromResult<string?>("x");
        }, default);

        Assert.Equal(User, Assert.Single(_writer.Entries).UserId);
    }

    [Fact]
    public async Task A_search_or_a_list_names_every_record_it_returned()
    {
        // An unpaged search (the name picker) shows everything it found, and so does an unpaged list (the dashboard map,
        // a case queue of 500); a paged list returns only its page, so it names that.
        var found = Enumerable.Range(0, 450).Select(i => new Item(Guid.NewGuid(), i)).ToList();

        await Run(new SearchThing("Doe", Ssn: null, Photo: null), (IReadOnlyList<Item>)found);
        await Run(new ListThing(Ssn: null), (IReadOnlyList<Item>)found);

        Assert.Equal([450, 450], _writer.Entries.Select(e => e.ResultCount!.Value));
        Assert.Equal(found.Select(i => i.GetAuditSubject()), _writer.Entries[0].Subjects);
        Assert.Equal(found.Select(i => i.GetAuditSubject()), _writer.Entries[1].Subjects);
    }

    [Fact]
    public async Task An_unbounded_list_names_up_to_its_cap_and_counts_the_rest()
    {
        // The incident picker on the arrest and citation pages lists every incident of the jurisdiction.
        var shown = Enumerable.Range(0, AuditBehavior<ListThing, IReadOnlyList<Item>>.MaxListSubjects + 1)
            .Select(i => new Item(Guid.NewGuid(), i)).ToList();

        await Run(new ListThing(Ssn: null), (IReadOnlyList<Item>)shown);

        var entry = Assert.Single(_writer.Entries);
        Assert.Equal(shown.Count, entry.ResultCount);
        Assert.Equal(shown.Take(AuditBehavior<ListThing, IReadOnlyList<Item>>.MaxListSubjects).Select(i => i.GetAuditSubject()), entry.Subjects);
    }

    [Fact]
    public async Task A_refused_view_releases_the_file_it_opened()
    {
        _writer.FailWith = new InvalidOperationException("audit store down");
        var file = new MemoryStream([1, 2, 3]);
        var behavior = Behavior<ViewFile, Modules.Records.Application.Mugshots.Queries.GetMugshotContent.MugshotContent?>();

        await Assert.ThrowsAsync<AuditUnavailableException>(() => behavior.Handle(new ViewFile(Guid.NewGuid()),
            _ => Task.FromResult<Modules.Records.Application.Mugshots.Queries.GetMugshotContent.MugshotContent?>(new(file, "image/png")),
            default));

        Assert.False(file.CanRead);
    }

    // --- Helpers ------------------------------------------------------------------------------------------------

    private Task<TResponse> Run<TRequest, TResponse>(TRequest request, TResponse response) where TRequest : notnull =>
        Behavior<TRequest, TResponse>().Handle(request, _ => Task.FromResult(response), default);

    private AuditBehavior<TRequest, TResponse> Behavior<TRequest, TResponse>(
        IAuditIdentifierTokenizer? tokenizer = null, bool callerLeft = false, ILogger<AuditBehavior<TRequest, TResponse>>? logger = null)
        where TRequest : notnull =>
        new(_writer, new Origin { CallerLeft = callerLeft }, new Tenant(Jurisdiction, Agency, User),
            tokenizer ?? new NoAuditIdentifierTokenizer(), _coalescer, logger);

    /// <summary>
    /// What a disposed scope does to a request still running on it: the framework throws (as the DI container, EF Core
    /// and Npgsql throw theirs), and the exception reaches the behavior with the framework's frame on top. One thrown in
    /// this assembly would read as this application's own refusal.
    /// </summary>
    private static Task<string?> ReadThroughADisposedScope()
    {
        var stream = new MemoryStream();
        stream.Dispose();
        stream.ReadByte();
        return Task.FromResult<string?>(null);
    }

    private static InvalidOperationException NotFoundFromOurCode()
    {
        try
        {
            RequestExceptionClassifierProbe.ThrowNotFound();
        }
        catch (InvalidOperationException e)
        {
            return e;
        }
        throw new InvalidOperationException("unreachable");
    }

    private sealed class RecordingWriter : IAuditWriter
    {
        public List<AuditAccessEntry> Entries { get; } = [];
        public Exception? FailWith { get; set; }

        public Task WriteAsync(AuditAccessEntry entry, CancellationToken cancellationToken)
        {
            if (FailWith is not null)
                throw FailWith;
            Entries.Add(entry);
            return Task.CompletedTask;
        }
    }

    private sealed class AddressOrigin(string address) : IAuditOrigin
    {
        public string Source => AuditSources.Web;
        public string? ClientAddress => address;
        public string? SessionId => null;
    }

    private sealed class MutableTenant(Guid jurisdiction, Guid agency, Guid user) : ITenantProvider
    {
        public Guid User { get; set; } = user;
        public Guid GetJurisdictionId() => jurisdiction;
        public Guid GetAgencyId() => agency;
        public Guid GetUserId() => User;
        public void SetJurisdictionId(Guid jurisdictionId) { }
    }

    private sealed class DisclosingRefusal(IReadOnlyList<AuditSubject> shown) : Exception("refused"), IAuditSubjects
    {
        public IEnumerable<AuditSubject> GetAuditSubjects() => shown;
    }

    private sealed class Origin : IAuditOrigin
    {
        public string Source => AuditSources.Web;
        public string? ClientAddress => "203.0.113.9";
        public string? SessionId => "session-1";
        public bool CallerLeft { get; init; }
    }

    private sealed class BrokenOrigin : IAuditOrigin
    {
        public string Source => AuditSources.Web;
        public string? ClientAddress => null;
        public string? SessionId => null;
        public bool CallerLeft => throw new ObjectDisposedException("CircuitClientAddress");
    }

    private sealed class ListLogger<T> : ILogger<T>
    {
        public List<(LogLevel Level, string Message, Exception? Exception)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Entries.Add((logLevel, formatter(state, exception), exception));
    }

    private sealed class Tenant(Guid jurisdiction, Guid agency, Guid user) : ITenantProvider
    {
        public Guid GetJurisdictionId() => jurisdiction;
        public Guid GetAgencyId() => agency;
        public Guid GetUserId() => user;
        public void SetJurisdictionId(Guid jurisdictionId) { }
    }

    private sealed class PrefixTokenizer : IAuditIdentifierTokenizer
    {
        public string? Tokenize(AuditIdentifier identifier, string value) => $"token:{identifier}:{value.Length}";
    }
}

[Audited(AuditKind.View, Subject = AuditSubjects.Incident, SubjectKey = nameof(RecordNumber))]
public sealed record ViewThing(long RecordNumber) : IRequest<string?>;

[Audited(AuditKind.Change, Subject = AuditSubjects.Incident, SubjectKey = nameof(Id))]
public sealed record SaveShowing(Guid Id) : IRequest<Showing>;

[Audited(AuditKind.Print)]
public sealed record PrintShowing(IReadOnlyList<AuditSubject> Asked) : IRequest<Showing>, IAuditSubjectSource
{
    public IEnumerable<AuditSubject> GetAuditSubjects() => Asked;
}

public sealed record Showing(IReadOnlyList<AuditSubject> Shown) : IAuditSubjects
{
    public IEnumerable<AuditSubject> GetAuditSubjects() => Shown;
}

[Audited(AuditKind.Admin)]
public sealed record AdminListThingQuery : IRequest<Modules.Records.Application.Common.Paging.PagedResult<Item>>;

[Audited(AuditKind.Admin)]
public sealed record AdminSettingsThingQuery : IRequest<IReadOnlyList<string>>;

[Audited(AuditKind.List)]
public sealed record ListThing(
    [property: AuditRedact(AuditMask.Token, AuditIdentifier.SocialSecurityNumber)] string? Ssn) : IRequest<IReadOnlyList<Item>>;

[Audited(AuditKind.Search)]
public sealed record SearchMany(IReadOnlyList<string> Terms) : IRequest<IReadOnlyList<Item>>;

[Audited(AuditKind.View, Subject = AuditSubjects.Mugshot, SubjectKey = nameof(Id))]
public sealed record ViewFile(Guid Id) : IRequest<Modules.Records.Application.Mugshots.Queries.GetMugshotContent.MugshotContent?>;

[Audited(AuditKind.Search)]
public sealed record SearchThing(
    string? Name,
    [property: AuditRedact(AuditMask.Token, AuditIdentifier.SocialSecurityNumber)] string? Ssn,
    byte[]? Photo) : IRequest<IReadOnlyList<Item>>;

public sealed record Item(Guid Id, long RecordNumber) : IAuditSubject
{
    public AuditSubject GetAuditSubject() => new(AuditSubjects.Name, Id, RecordNumber);
}

[Audited(AuditKind.Export)]
public sealed record ExportThing : IRequest<ExportFile>;

public sealed record ExportFile(IReadOnlyList<AuditSubject> Rows, byte[] Content) : IAuditSubjects
{
    public IEnumerable<AuditSubject> GetAuditSubjects() => Rows;
}

[Audited(AuditKind.Print, Subject = AuditSubjects.Citation, SubjectKey = nameof(RecordNumber))]
public sealed record PrintThing(long RecordNumber) : IRequest<byte[]>;

[Audited(AuditKind.Reference)]
public sealed record ReferenceThing : IRequest<int>;

[Audited(AuditKind.Reference)]
public sealed record RenewThingCommand : IRequest<Unit>;

[Audited(AuditKind.Reference)]
public sealed record ReferenceLookup(string Type) : IRequest<int>;

[Audited(AuditKind.Reference, Subject = AuditSubjects.FieldContact, SubjectKey = nameof(Id))]
public sealed record ReferenceOfRecord(Guid Id) : IRequest<string?>;

[Audited(AuditKind.Change, Subject = AuditSubjects.Incident, SubjectKey = nameof(Id))]
public sealed record ChangeThing(Guid Id) : IRequest<Unit>;

[Audited(AuditKind.Report)]
public sealed record RunThingQuery(
    [property: AuditKeep] string Key, DateOnly From, DateOnly To, [property: AuditKeep] IReadOnlyList<string> Codes) : IRequest<ReportThing>;

[Audited(AuditKind.Report)]
public sealed record PrepareThingCommand([property: AuditKeep] string Table) : IRequest<ReportThing>;

/// <summary>A report's response. <see cref="Items"/> stands for anything a response might carry; a report names none.</summary>
public sealed record ReportThing(int Counted, IReadOnlyList<Item> Items, bool Broken = false) : IAuditReportSummary
{
    /// <summary>The last day of the period as applied: another for a relative period run after midnight.</summary>
    public DateOnly AppliedTo { get; init; } = To;

    public static readonly DateTime AsOf = new(2026, 11, 30, 12, 0, 0, DateTimeKind.Utc);
    public static readonly DateOnly From = new(2026, 1, 1);
    public static readonly DateOnly To = new(2026, 11, 30);

    public AuditReportSummary GetAuditReportSummary() => Broken
        ? throw new InvalidOperationException("broken")
        : new("offenses-by-period-and-area", null, 3, ReportAudience.Internal, From, AppliedTo, AsOf, Counted, 48, 2);
}

/// <summary>Throws as a handler does when its record is gone or in another agency.</summary>
internal static class RequestExceptionClassifierProbe
{
    public static void ThrowNotFound() => throw new InvalidOperationException("Incident not found.");
}

[Audited(AuditKind.View, Subject = AuditSubjects.Incident, SubjectKey = nameof(Id), OpensRecord = true)]
public sealed record OpenThing(Guid Id) : IRequest<OpenedThing?>;

public sealed class OpenedThing : IDisposable
{
    public bool Disposed { get; private set; }
    public void Dispose() => Disposed = true;
}
