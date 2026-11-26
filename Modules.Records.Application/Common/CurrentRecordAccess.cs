using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Common;

/// <summary>
/// The current user's <see cref="RecordAccess"/>, from <see cref="ICurrentUserContext.HasPermission"/> (the agency's
/// roles and modules) and the tenant's active agency. Resolves both on each read, lazily, so the database context
/// can depend on it without a cycle through the role and module caches, which load with a context of their own.
/// </summary>
internal sealed class CurrentRecordAccess(IServiceProvider services) : IRecordAccessContext
{
    public RecordAccess Current
    {
        get
        {
            var user = services.GetRequiredService<ICurrentUserContext>();
            return RecordAccess.For(AgencyId(), UserId(), user.HasPermission);
        }
    }

    private Guid UserId()
    {
        try
        {
            return services.GetRequiredService<ITenantProvider>().GetUserId();
        }
        catch (InvalidOperationException)
        {
            return Guid.Empty;
        }
    }

    // HttpTenantProvider throws for a user with no agency claim (Super), who sees no agency's records.
    private Guid AgencyId()
    {
        try
        {
            return services.GetRequiredService<ITenantProvider>().GetAgencyId();
        }
        catch (InvalidOperationException)
        {
            return Guid.Empty;
        }
    }
}
