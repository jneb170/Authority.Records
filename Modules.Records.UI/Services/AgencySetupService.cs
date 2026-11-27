using MediatR;
using Modules.Records.Application.Configurations.Setup;

namespace Modules.Records.UI.Services;

/// <summary>Agency setup from the defaults (roadmap 1.26) for the Agencies page: the same requests as <c>/api/v1/agencies</c>.</summary>
public interface IAgencySetupService
{
    Task<AgencySetupDefaults> GetDefaultsAsync();
    Task<AgencySetUpResult> SetUpAsync(SetUpAgencyCommand command);
}

public sealed class AgencySetupService(ISender sender) : IAgencySetupService
{
    public Task<AgencySetupDefaults> GetDefaultsAsync() => sender.Send(new GetAgencySetupDefaultsQuery());

    public Task<AgencySetUpResult> SetUpAsync(SetUpAgencyCommand command) => sender.Send(command);
}
