using Bunit;
using Microsoft.AspNetCore.Components;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Warrants;
using Modules.Records.Application.Warrants.Queries;
using Modules.Records.Domain.Warrants;
using Modules.Records.UI.Components;

namespace Modules.Records.UI.Tests.Names;

/// <summary>
/// The classic arrest page's warrant line (the classic citation page's went in classic retirement B6, the name page's in B8) (roadmap 1.16, D29): shown only to a user who may read
/// warrants, with the active warrants' cautions first and the server's sentences; withheld entirely from anyone else, who
/// is never told "none" and causes no read (so no audit row); D21's sentence when no active warrant is shown, the same
/// whatever is hidden; a restricted notice as its sentence alone; and a read that fails is said, never taken for none.
/// </summary>
public sealed class ActiveWarrantsLineTests : IDisposable
{
    private readonly BunitContext _context = new();
    private readonly FakeSender _sender = new();
    private readonly FakeUser _user = new();
    private static readonly Guid NameId = Guid.NewGuid();

    public ActiveWarrantsLineTests()
    {
        _context.Services.AddSingleton<ISender>(_sender);
        _context.Services.AddSingleton<ICurrentUserContext>(_user);
        _context.SetRendererInfo(new RendererInfo("Server", isInteractive: true));
    }

    [Fact]
    public void The_prerendered_page_asks_nothing_so_the_search_is_audited_once()
    {
        _user.Permissions = [Permissions.NameRead, Permissions.WarrantRead];
        _context.SetRendererInfo(new RendererInfo("Static", isInteractive: false));

        var line = _context.Render<ActiveWarrantsLine>(p => p.Add(c => c.NameId, NameId));

        Assert.Equal(string.Empty, line.Markup.Trim());
        Assert.Empty(_sender.Sent);
    }

    [Fact]
    public void A_record_merged_away_asks_nothing_and_sends_the_reader_to_the_surviving_name()
    {
        _user.Permissions = [Permissions.NameRead, Permissions.WarrantRead];

        var survivor = Guid.NewGuid();
        var line = _context.Render<ActiveWarrantsLine>(p => p.Add(c => c.NameId, NameId).Add(c => c.MergedIntoNameId, survivor));

        Assert.Contains("This record was merged away", line.Find("p[role=note]").TextContent);
        Assert.Equal($"/app/names/{survivor}", line.Find("a").GetAttribute("href"));
        Assert.DoesNotContain("bi-shield-check", line.Markup);
        Assert.DoesNotContain(ActiveWarrantsLine.NoWarrantShown, line.Markup);
        Assert.Empty(_sender.Sent);
    }

    [Fact]
    public void Without_warrant_read_nothing_is_shown_and_nothing_is_asked()
    {
        _user.Permissions = [Permissions.NameRead, Permissions.ArrestRead, Permissions.CitationRead];
        _sender.Answer = [Active(60012, "Capias pro fine", "Active warrant. Per this agency's records: confirm before acting.")];

        var line = _context.Render<ActiveWarrantsLine>(p => p.Add(c => c.NameId, NameId));

        Assert.Equal(string.Empty, line.Markup.Trim());
        Assert.Empty(_sender.Sent);
    }

    [Fact]
    public void Without_name_read_nothing_is_shown_and_nothing_is_asked_so_no_refusal_is_audited()
    {
        _user.Permissions = [Permissions.WarrantRead, Permissions.ArrestRead, Permissions.CitationRead];
        _sender.Answer = [Active(60012, "Capias pro fine", "Active warrant. Per this agency's records: confirm before acting.")];

        var line = _context.Render<ActiveWarrantsLine>(p => p.Add(c => c.NameId, NameId));

        Assert.Equal(string.Empty, line.Markup.Trim());
        Assert.Empty(_sender.Sent);
    }

    [Fact]
    public void Without_a_person_nothing_is_shown_and_nothing_is_asked()
    {
        _user.Permissions = [Permissions.NameRead, Permissions.WarrantRead];

        var line = _context.Render<ActiveWarrantsLine>(p => p.Add(c => c.NameId, (Guid?)null));

        Assert.Equal(string.Empty, line.Markup.Trim());
        Assert.Empty(_sender.Sent);
    }

    [Fact]
    public void With_it_the_active_warrants_show_cautions_first_in_the_servers_words_and_link_to_the_profile()
    {
        _user.Permissions = [Permissions.NameRead, Permissions.WarrantRead];
        _sender.Answer =
        [
            Active(60012, "Warrant of arrest", "Active warrant. Entry not yet checked against the warrant. Per this agency's records: confirm before acting.",
                new WarrantCautionDto(Guid.NewGuid(), "00", "Armed and dangerous", true),
                new WarrantCautionDto(Guid.NewGuid(), "LOCAL1", "Known to flee", false)),
            Closed(60009, "Served: no longer active. Per this agency's records: confirm before acting."),
        ];

        var line = _context.Render<ActiveWarrantsLine>(p => p.Add(c => c.NameId, NameId));

        var note = line.Find("p[role=note]");
        Assert.Contains("alert-danger", note.GetAttribute("class"));
        Assert.Equal("Active warrant in this agency's file.", line.Find("strong").TextContent);
        Assert.Contains(
            "Caution: Armed and dangerous (CMC 00); Known to flee. Warrant #60012, Warrant of arrest: Active warrant. Entry not yet "
            + "checked against the warrant. Per this agency's records: confirm before acting.",
            note.TextContent);
        // A closed warrant is not on the line: the profile lists it.
        Assert.DoesNotContain("60009", note.TextContent);
        Assert.Equal($"/app/names/{NameId}", line.Find("a").GetAttribute("href"));
        Assert.Equal(NameId, Assert.IsType<GetWarrantsForNameQuery>(Assert.Single(_sender.Sent)).NameId);
    }

    [Fact]
    public void A_restricted_notice_is_its_sentence_alone_said_once_and_never_counted()
    {
        _user.Permissions = [Permissions.NameRead, Permissions.WarrantRead];
        _sender.Answer =
        [
            Restricted(),
            Restricted(),
            Active(60013, "Capias", "Active warrant. Per this agency's records: confirm before acting."),
        ];

        var line = _context.Render<ActiveWarrantsLine>(p => p.Add(c => c.NameId, NameId));

        var note = line.Find("p[role=note]");
        Assert.Contains("alert-danger", note.GetAttribute("class"));
        // The server sends one restricted item at most; were there two, the line would still say it once, and the count is
        // of the warrants the reader may see.
        Assert.Equal("Active warrant in this agency's file.", line.Find("strong").TextContent);
        Assert.Contains(
            "Restricted warrant on file: do not release; contact the warrants unit. Per this agency's records: confirm before acting. "
            + "Warrant #60013, Capias:",
            note.TextContent);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(note.TextContent, "Restricted warrant on file"));

        _sender.Answer = [Restricted(), Restricted()];
        var onlyRestricted = _context.Render<ActiveWarrantsLine>(p => p.Add(c => c.NameId, Guid.NewGuid()));
        Assert.Empty(onlyRestricted.FindAll("strong"));
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(onlyRestricted.Find("p[role=note]").TextContent, "Restricted warrant on file"));
        Assert.DoesNotMatch("[0-9]", onlyRestricted.Find("p[role=note]").TextContent);
    }

    [Fact]
    public void A_sealed_warrant_the_reader_may_read_says_it_is_sealed()
    {
        _user.Permissions = [Permissions.NameRead, Permissions.WarrantRead, Permissions.WarrantConfidential];
        _sender.Answer =
        [
            Active(60021, "Warrant of arrest", "Active warrant. Per this agency's records: confirm before acting.", isSealed: true),
            Active(60022, "Capias", "Active warrant. Per this agency's records: confirm before acting."),
        ];

        var note = _context.Render<ActiveWarrantsLine>(p => p.Add(c => c.NameId, NameId)).Find("p[role=note]");

        Assert.Contains("Warrant #60021, Warrant of arrest (sealed): Active warrant.", note.TextContent);
        Assert.Contains("Warrant #60022, Capias: Active warrant.", note.TextContent);
    }

    [Fact]
    public void With_no_active_warrant_the_line_says_D21s_sentence_whatever_is_hidden()
    {
        _user.Permissions = [Permissions.NameRead, Permissions.WarrantRead];
        _sender.Answer = [Closed(60009, "Recalled by the court: no longer active. Per this agency's records: confirm before acting.")];
        var closedOnly = _context.Render<ActiveWarrantsLine>(p => p.Add(c => c.NameId, NameId));

        _sender.Answer = [];
        var none = _context.Render<ActiveWarrantsLine>(p => p.Add(c => c.NameId, Guid.NewGuid()));

        // Null: the name was deleted since the page read it, so the server tells it apart from one with none; the line
        // says the same sentence, not a failure.
        _sender.Answer = null;
        var deleted = _context.Render<ActiveWarrantsLine>(p => p.Add(c => c.NameId, Guid.NewGuid()));

        foreach (var line in new[] { closedOnly, none, deleted })
        {
            var note = line.Find("p[role=note]");
            Assert.Contains("alert-secondary", note.GetAttribute("class"));
            Assert.Contains(ActiveWarrantsLine.NoWarrantShown, note.TextContent);
            Assert.Empty(line.FindAll("strong"));
        }
    }

    [Fact]
    public void A_read_that_fails_is_said_and_a_refused_one_withheld()
    {
        _user.Permissions = [Permissions.NameRead, Permissions.WarrantRead];
        _sender.Failure = new InvalidOperationException("Audit unavailable.");
        var failed = _context.Render<ActiveWarrantsLine>(p => p.Add(c => c.NameId, NameId));
        var note = failed.Find("p[role=note]");
        Assert.Contains("could not be loaded", note.TextContent);
        Assert.Contains("alert-danger", note.GetAttribute("class"));

        _sender.Failure = new UnauthorizedAccessException("You don't have permission to do this.");
        var refused = _context.Render<ActiveWarrantsLine>(p => p.Add(c => c.NameId, Guid.NewGuid()));
        Assert.Equal(string.Empty, refused.Markup.Trim());
    }

    [Fact]
    public void A_name_merged_away_while_shown_stops_asking_and_links_to_the_name_kept()
    {
        _user.Permissions = [Permissions.NameRead, Permissions.WarrantRead];
        _sender.Answer = [Active(60014, "Bench warrant", "Active warrant. Per this agency's records: confirm before acting.")];
        var line = _context.Render<ActiveWarrantsLine>(p => p.Add(c => c.NameId, NameId));
        Assert.Contains("Warrant #60014", line.Find("p[role=note]").TextContent);

        var survivor = Guid.NewGuid();
        line.Render(p => p.Add(c => c.NameId, NameId).Add(c => c.MergedIntoNameId, survivor));

        Assert.Contains("This record was merged away", line.Find("p[role=note]").TextContent);
        Assert.DoesNotContain("60014", line.Markup);
        Assert.Single(_sender.Sent);
    }

    [Fact]
    public void Another_person_is_read_again()
    {
        _user.Permissions = [Permissions.NameRead, Permissions.WarrantRead];
        _sender.Answer = [];
        var line = _context.Render<ActiveWarrantsLine>(p => p.Add(c => c.NameId, NameId));

        var other = Guid.NewGuid();
        _sender.Answer = [Active(60014, "Bench warrant", "Active warrant. Per this agency's records: confirm before acting.")];
        line.Render(p => p.Add(c => c.NameId, other));

        Assert.Contains("Warrant #60014", line.Find("p[role=note]").TextContent);
        Assert.Equal([NameId, other], _sender.Sent.Cast<GetWarrantsForNameQuery>().Select(q => q.NameId));
    }

    [Fact]
    public void A_failure_for_the_person_before_does_not_overwrite_the_line_of_the_person_now()
    {
        _user.Permissions = [Permissions.NameRead, Permissions.WarrantRead];
        var first = new TaskCompletionSource<IReadOnlyList<WarrantOnNameDto>>();
        _sender.Pending = first.Task;
        var line = _context.Render<ActiveWarrantsLine>(p => p.Add(c => c.NameId, NameId));

        _sender.Pending = null;
        _sender.Answer = [Active(60014, "Bench warrant", "Active warrant. Per this agency's records: confirm before acting.")];
        line.Render(p => p.Add(c => c.NameId, Guid.NewGuid()));
        first.SetException(new InvalidOperationException("Audit unavailable."));

        line.WaitForAssertion(() => Assert.Contains("Warrant #60014", line.Find("p[role=note]").TextContent));
        Assert.DoesNotContain("could not be loaded", line.Markup);
    }

    public void Dispose() => _context.Dispose();

    private static WarrantOnNameDto Active(long number, string type, string sentence, params WarrantCautionDto[] cautions) =>
        Active(number, type, sentence, isSealed: false, cautions);

    private static WarrantOnNameDto Active(long number, string type, string sentence, bool isSealed, params WarrantCautionDto[] cautions) => new(
        Guid.NewGuid(), number, Restricted: false, isSealed, WarrantStatus.Active, IsActive: true, sentence, type, "CPF-26-01142",
        "Plano Municipal Court", new DateOnly(2026, 11, 1), cautions, ["Failure to appear"],
        new WarrantBondDto(WarrantBondKind.Amount, 412m, null, "Cash", null), "Pickup within the state only", WarrantLevel.Misdemeanor);

    private static WarrantOnNameDto Closed(long number, string sentence) => new(
        Guid.NewGuid(), number, Restricted: false, IsSealed: false, WarrantStatus.Served, IsActive: false, sentence, "Warrant of arrest", "W-26-00871",
        "Demo County District Court", new DateOnly(2026, 10, 1), [], ["Burglary of a building"], null, "Full extradition",
        WarrantLevel.Felony);

    private static WarrantOnNameDto Restricted() => new(
        null, null, Restricted: true, IsSealed: false, WarrantStatus.Active, IsActive: true,
        "Restricted warrant on file: do not release; contact the warrants unit. Per this agency's records: confirm before acting.",
        null, null, null, null, [], [], null, null, null);

    private sealed class FakeUser : ICurrentUserContext
    {
        public IReadOnlyCollection<string> Permissions { get; set; } = [];
        public bool IsInRole(string roleName) => false;
        public bool IsDemoUser => false;
        public bool HasPermission(string permission) => Permissions.Contains(permission);
    }

    private sealed class FakeSender : ISender
    {
        public List<object> Sent { get; } = [];
        public IReadOnlyList<WarrantOnNameDto>? Answer { get; set; } = [];
        public Exception? Failure { get; set; }
        /// <summary>When set, the next answers wait on it (a read still out when the page moves on).</summary>
        public Task<IReadOnlyList<WarrantOnNameDto>>? Pending { get; set; }

        public Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default)
        {
            Sent.Add(request);
            if (Pending is { } pending)
                return Later<TResponse>(pending);
            if (Failure is not null)
                return Task.FromException<TResponse>(Failure);
            return Task.FromResult((TResponse)(object?)Answer!);
        }

        private static async Task<TResponse> Later<TResponse>(Task<IReadOnlyList<WarrantOnNameDto>> pending) =>
            (TResponse)(object)await pending;

        public Task Send<TRequest>(TRequest request, CancellationToken cancellationToken = default) where TRequest : IRequest =>
            throw new NotSupportedException();

        public Task<object?> Send(object request, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public IAsyncEnumerable<TResponse> CreateStream<TResponse>(IStreamRequest<TResponse> request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public IAsyncEnumerable<object?> CreateStream(object request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
