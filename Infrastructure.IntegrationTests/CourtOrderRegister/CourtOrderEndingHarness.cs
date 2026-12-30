using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Domain.Common;
using Shared.Infrastructure.CourtOrderRegister;

namespace Infrastructure.IntegrationTests.CourtOrderRegister;

/// <summary>How an order ends (roadmap 1.20 PR 10): its letters, its verification, and a later order that destroys what it was about.</summary>
public abstract class CourtOrderEndingHarness : CourtOrderRetainedLineHarness
{
    protected override void ConfigureServices(IServiceCollection services)
    {
        base.ConfigureServices(services);
        services.AddSingleton<ICourtOrderHostFacts>(new CourtOrderHostFacts(Options.Create(new CourtOrderOptions())));
    }

    /// <summary>An arrest whose report says nothing for anybody to read.</summary>
    protected async Task<Record> QuietArrestAsync(string number, string last = "Quillfeather", string first = "Marlowe")
    {
        var arrest = await ArrestAsync(number, last, first);
        await WithoutTextAsync(arrest.IncidentId);
        return arrest;
    }

    /// <summary>An order to destroy the arrests, carried out by the custodian who is signed in.</summary>
    protected async Task<Guid> DestroyedAsync(params Guid[] arrests)
    {
        var orderId = await ConfirmedAsync([.. arrests.Select(a => (CourtOrders.ArrestRecord, a))]);
        await CarryOutAsync(orderId);
        return orderId;
    }

    /// <summary>An order on which nothing was found, closed by two people: the supervisor confirms it.</summary>
    protected async Task<Guid> ClosedAsync(string kind, string outcome)
    {
        var orderId = await LogAsync(Today.AddDays(-5), kind);
        await Send(new ProposeCourtOrderCloseCommand(orderId, null, outcome, "Searched by name and date of birth."));
        var asker = Acting;
        ActAs(Supervisor, AgencyA);
        await Send(new ConfirmCourtOrderCloseCommand(orderId, outcome, await VersionAsync(orderId)));
        ActAs(asker.UserId, asker.AgencyId);
        return orderId;
    }

    protected async Task<Guid> VersionAsync(Guid orderId) => Guid.Parse((await GetAsync(orderId)).Version);

    protected async Task SentAsync(Guid orderId, string kind, DateOnly? on = null) =>
        await Send(new RecordCourtOrderLetterCommand(orderId, await VersionAsync(orderId), kind, on ?? Today, CourtOrders.CertifiedMail));

    protected async Task VerifyAsync(Guid orderId) => await Send(new VerifyCourtOrderCommand(orderId, await VersionAsync(orderId)));

    /// <summary>Every letter the law asks for goes, and somebody verifies the order.</summary>
    protected async Task EndAsync(Guid orderId)
    {
        foreach (var kind in (await GetAsync(orderId)).LettersOwed)
            await SentAsync(orderId, kind);
        await VerifyAsync(orderId);
    }
}
