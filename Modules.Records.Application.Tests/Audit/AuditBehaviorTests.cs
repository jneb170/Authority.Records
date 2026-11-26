using System.Text.Json;
using FluentValidation;
using FluentValidation.Results;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Application.Common.Behaviors;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Exceptions;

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
    public async Task A_tokenized_identifier_is_stored_as_its_token_never_its_digits()
    {
        var behavior = Behavior<SearchThing, IReadOnlyList<Item>>(tokenizer: new PrefixTokenizer());

        await behavior.Handle(new SearchThing("Doe", Ssn: "123-45-6789", Photo: null), _ => Task.FromResult<IReadOnlyList<Item>>([]), default);

        var payload = Assert.Single(_writer.Entries).Payload;
        Assert.Contains("token:SocialSecurityNumber", payload);
        Assert.DoesNotContain("6789", payload);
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
    public async Task A_successful_reference_lookup_writes_nothing()
    {
        await Run(new ReferenceThing(), 5);

        Assert.Empty(_writer.Entries);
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
    public async Task A_command_that_recorded_nothing_writes_an_access_row()
    {
        var id = Guid.NewGuid();

        await Run(new ChangeThing(id), Unit.Value);

        var entry = Assert.Single(_writer.Entries);
        Assert.Equal(AuditCategories.Command, entry.Category);
        Assert.Equal([AuditSubject.ById(AuditSubjects.Incident, id)], entry.Subjects);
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
    public void A_handlers_not_found_is_classified_as_not_found()
    {
        // Handlers in this assembly say "X not found." (the convention ApiProblems maps to 404).
        Assert.Equal(AuditOutcomes.NotFound, RequestExceptionClassifier.Classify(NotFoundFromOurCode()));
        Assert.True(RequestExceptionClassifier.IsNotFound("Incident record not found."));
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

    // --- Helpers ------------------------------------------------------------------------------------------------

    private Task<TResponse> Run<TRequest, TResponse>(TRequest request, TResponse response) where TRequest : notnull =>
        Behavior<TRequest, TResponse>().Handle(request, _ => Task.FromResult(response), default);

    private AuditBehavior<TRequest, TResponse> Behavior<TRequest, TResponse>(IAuditIdentifierTokenizer? tokenizer = null)
        where TRequest : notnull =>
        new(_writer, new Origin(), new Tenant(Jurisdiction, Agency, User), tokenizer ?? new NoAuditIdentifierTokenizer(), _coalescer);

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

    private sealed class Origin : IAuditOrigin
    {
        public string Source => AuditSources.Web;
        public string? ClientAddress => "203.0.113.9";
        public string? SessionId => "session-1";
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

[Audited(AuditKind.Change, Subject = AuditSubjects.Incident, SubjectKey = nameof(Id))]
public sealed record ChangeThing(Guid Id) : IRequest<Unit>;

/// <summary>Throws as a handler does when its record is gone or in another agency.</summary>
internal static class RequestExceptionClassifierProbe
{
    public static void ThrowNotFound() => throw new InvalidOperationException("Incident not found.");
}
