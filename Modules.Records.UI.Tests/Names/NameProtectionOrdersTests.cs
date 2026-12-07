using Bunit;
using MediatR;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.ProtectionOrders;
using Modules.Records.Application.ProtectionOrders.Queries;
using Modules.Records.Domain.ProtectionOrders;
using Modules.Records.UI.Pages.Names;

namespace Modules.Records.UI.Tests.Names;

/// <summary>
/// The classic name page's protection order line (roadmap 1.18): shown, with the count and the most urgent order, only
/// to a user who may read protection orders; withheld entirely from anyone else, who is never told "none"; a read that
/// fails is said, never taken for no orders; and asked only once the page is interactive, so one view of the name writes
/// one Search row (the prerendered page asked too, and wrote a second).
/// </summary>
public sealed class NameProtectionOrdersTests : IDisposable
{
    private readonly BunitContext _context = new();
    private readonly FakeSender _sender = new();
    private readonly FakeUser _user = new();
    private static readonly Guid NameId = Guid.NewGuid();

    public NameProtectionOrdersTests()
    {
        _context.Services.AddSingleton<ISender>(_sender);
        _context.Services.AddSingleton<ICurrentUserContext>(_user);
        _context.SetRendererInfo(new RendererInfo("Server", isInteractive: true));
    }

    [Fact]
    public void One_view_asks_once_so_the_search_is_audited_once()
    {
        _user.Permissions = [Permissions.NameRead, Permissions.ProtectionOrderRead];
        _sender.Answer = [Order(1042, "In effect.")];

        // The prerendered page: nothing asked, nothing shown.
        _context.SetRendererInfo(new RendererInfo("Static", isInteractive: false));
        var prerendered = _context.Render<NameProtectionOrders>(p => p.Add(c => c.NameId, NameId));
        Assert.Equal(string.Empty, prerendered.Markup.Trim());
        Assert.Empty(_sender.Sent);

        // The same view once the circuit starts: asked once, and the line shown.
        _context.SetRendererInfo(new RendererInfo("Server", isInteractive: true));
        var interactive = _context.Render<NameProtectionOrders>(p => p.Add(c => c.NameId, NameId));
        Assert.Contains("1 protection order on record in this agency.", interactive.Find("p[role=note]").TextContent);
        Assert.Equal(NameId, Assert.IsType<GetProtectionOrdersForNameQuery>(Assert.Single(_sender.Sent)).NameId);

        // Rendering again for the same person asks nothing more.
        interactive.Render(p => p.Add(c => c.NameId, NameId));
        Assert.Single(_sender.Sent);
    }

    [Fact]
    public void Without_protection_order_read_nothing_is_shown_and_nothing_is_asked()
    {
        _user.Permissions = [Permissions.NameRead];
        _sender.Answer = [Order(1042, "In effect.")];

        var line = _context.Render<NameProtectionOrders>(p => p.Add(c => c.NameId, NameId));

        Assert.Equal(string.Empty, line.Markup.Trim());
        Assert.Empty(_sender.Sent);
    }

    [Fact]
    public void With_it_the_count_and_the_most_urgent_order_link_to_the_profile()
    {
        _user.Permissions = [Permissions.NameRead, Permissions.ProtectionOrderRead];
        _sender.Answer = [Order(1042, "In effect. Expires 2027-01-15."), Order(1043, "Expired.")];

        var line = _context.Render<NameProtectionOrders>(p => p.Add(c => c.NameId, NameId));

        var note = line.Find("p[role=note]");
        Assert.Contains("2 protection orders on record in this agency. Order #1042: In effect. Expires 2027-01-15.", note.TextContent);
        Assert.Equal($"/app/names/{NameId}", line.Find("a").GetAttribute("href"));
        Assert.Equal(NameId, Assert.IsType<GetProtectionOrdersForNameQuery>(Assert.Single(_sender.Sent)).NameId);
    }

    [Fact]
    public void A_restricted_item_is_its_sentence_alone_said_first_and_never_counted()
    {
        // Roadmap 1.3, decision 6c: an order in force on a person hidden from this reader whose name matches this one.
        _user.Permissions = [Permissions.NameRead, Permissions.ProtectionOrderRead];
        var notice = ProtectionOrderPresenter.Restricted(Guid.NewGuid());
        _sender.Answer = [notice];

        var alone = _context.Render<NameProtectionOrders>(p => p.Add(c => c.NameId, NameId));
        Assert.Contains(ProtectionOrderPresenter.RestrictedSentence, alone.Find("p[role=note]").TextContent);
        Assert.DoesNotContain("No protection orders", alone.Markup);

        _sender.Answer = [notice, Order(1042, "In effect.")];
        var beside = _context.Render<NameProtectionOrders>(p => p.Add(c => c.NameId, Guid.NewGuid()));
        Assert.Contains($"{ProtectionOrderPresenter.RestrictedSentence} 1 protection order on record in this agency. Order #1042: In effect.",
            beside.Find("p[role=note]").TextContent);
    }

    [Fact]
    public void A_person_on_no_order_is_told_so_to_a_reader_of_orders()
    {
        _user.Permissions = [Permissions.NameRead, Permissions.ProtectionOrderRead];
        _sender.Answer = [];

        var line = _context.Render<NameProtectionOrders>(p => p.Add(c => c.NameId, NameId));

        Assert.Contains("No protection orders on record for this person in this agency.", line.Find("p[role=note]").TextContent);
    }

    [Fact]
    public void A_name_deleted_since_the_page_read_it_has_none_on_record()
    {
        // The query answers null, rather than reading the name (a View of the person), when the name is no longer there.
        _user.Permissions = [Permissions.NameRead, Permissions.ProtectionOrderRead];
        _sender.Answer = null;

        var line = _context.Render<NameProtectionOrders>(p => p.Add(c => c.NameId, NameId));

        Assert.Contains("No protection orders on record for this person in this agency.", line.Find("p[role=note]").TextContent);
    }

    [Fact]
    public void A_read_that_fails_is_said_and_a_refused_one_withheld()
    {
        _user.Permissions = [Permissions.NameRead, Permissions.ProtectionOrderRead];
        _sender.Failure = new InvalidOperationException("Audit unavailable.");
        var failed = _context.Render<NameProtectionOrders>(p => p.Add(c => c.NameId, NameId));
        Assert.Contains("could not be loaded", failed.Find("p[role=note]").TextContent);

        _sender.Failure = new UnauthorizedAccessException("You don't have permission to do this.");
        var refused = _context.Render<NameProtectionOrders>(p => p.Add(c => c.NameId, Guid.NewGuid()));
        Assert.Equal(string.Empty, refused.Markup.Trim());
    }

    [Fact]
    public void An_answer_for_the_person_before_does_not_overwrite_the_line_of_the_person_now()
    {
        _user.Permissions = [Permissions.NameRead, Permissions.ProtectionOrderRead];
        var first = new TaskCompletionSource<IReadOnlyList<ProtectionOrderOnNameDto>>();
        _sender.Pending = first.Task;
        var line = _context.Render<NameProtectionOrders>(p => p.Add(c => c.NameId, NameId));

        _sender.Pending = null;
        _sender.Answer = [];
        line.Render(p => p.Add(c => c.NameId, Guid.NewGuid()));
        first.SetResult([Order(1042, "In effect.")]);

        line.WaitForAssertion(() => Assert.Contains("No protection orders on record", line.Find("p[role=note]").TextContent));
        Assert.DoesNotContain("1042", line.Markup);
    }

    public void Dispose() => _context.Dispose();

    private static ProtectionOrderOnNameDto Order(long number, string sentence) => new(
        Guid.NewGuid(), number, Restricted: false, ProtectionOrderPartyRole.Restrained, "Protective order", ProtectionOrderStatus.InEffect,
        false, true, sentence, ProtectionOrderExpiryKind.Date, new DateOnly(2027, 1, 15), null, [], [], [], [],
        ProtectionOrderServiceState.Served, null);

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
        /// <summary>The query's answer: null for a name no longer there for the user.</summary>
        public IReadOnlyList<ProtectionOrderOnNameDto>? Answer { get; set; } = [];
        public Exception? Failure { get; set; }
        /// <summary>When set, the next answers wait on it (a read still out when the page moves on).</summary>
        public Task<IReadOnlyList<ProtectionOrderOnNameDto>>? Pending { get; set; }

        public Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default)
        {
            Sent.Add(request);
            if (Pending is { } pending)
                return Later<TResponse>(pending);
            if (Failure is not null)
                return Task.FromException<TResponse>(Failure);
            return Task.FromResult((TResponse)(object?)Answer!);
        }

        private static async Task<TResponse> Later<TResponse>(Task<IReadOnlyList<ProtectionOrderOnNameDto>> pending) =>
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
