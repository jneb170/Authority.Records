using MediatR;
using Microsoft.Extensions.Logging.Abstractions;
using Modules.Records.Application.Configurations;
using Modules.Records.Application.Configurations.Queries.GetAgencyStateSettings;
using Modules.Records.UI.Services;

namespace Modules.Records.UI.Tests.Services;

public sealed class AgencyStateServiceTests
{
    [Fact]
    public async Task A_failed_load_fails_closed_and_is_retried()
    {
        var sender = new StubSender { Fail = true };
        var service = new AgencyStateService(sender, NullLogger<AgencyStateService>.Instance);

        // A failure must not fall back to Texas: no state's forms or statutes.
        var failed = await service.GetAsync();
        Assert.Same(AgencyStateSettings.Unknown, failed);
        Assert.False(failed.State.HasTexasCitationForm);

        // ...and is not kept for the circuit.
        sender.Fail = false;
        sender.Result = AgencyStateSettings.From("TX", null, null);
        Assert.True((await service.GetAsync()).State.HasTexasCitationForm);
        Assert.Equal(2, sender.Calls);
    }

    [Fact]
    public async Task A_successful_load_is_cached_until_reset()
    {
        var sender = new StubSender { Result = AgencyStateSettings.From("TX", null, null) };
        var service = new AgencyStateService(sender, NullLogger<AgencyStateService>.Instance);

        Assert.True((await service.GetAsync()).State.IsTexas);
        sender.Result = AgencyStateSettings.From("CA", null, null);
        Assert.True((await service.GetAsync()).State.IsTexas);
        Assert.Equal(1, sender.Calls);

        // An agency switch resets it, and the new agency's state is read.
        service.Reset();
        Assert.Equal("CA", (await service.GetAsync()).State.Code);
        Assert.Equal(2, sender.Calls);
    }

    private sealed class StubSender : ISender
    {
        public bool Fail { get; set; }
        public AgencyStateSettings Result { get; set; } = AgencyStateSettings.From(null, null, null);
        public int Calls { get; private set; }

        public Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default)
        {
            Assert.IsType<GetAgencyStateSettingsQuery>(request);
            Calls++;
            return Fail
                ? Task.FromException<TResponse>(new InvalidOperationException("database is locked"))
                : Task.FromResult((TResponse)(object)Result);
        }

        public Task Send<TRequest>(TRequest request, CancellationToken cancellationToken = default) where TRequest : IRequest
            => throw new NotSupportedException();

        public Task<object?> Send(object request, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public IAsyncEnumerable<TResponse> CreateStream<TResponse>(IStreamRequest<TResponse> request, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public IAsyncEnumerable<object?> CreateStream(object request, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();
    }
}
