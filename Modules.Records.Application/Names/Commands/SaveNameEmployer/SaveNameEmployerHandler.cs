using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Names.Profile;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Names.Commands.SaveNameEmployer;

public sealed class SaveNameEmployerHandler : IRequestHandler<SaveNameEmployerCommand, Guid>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly IModificationContext _modificationContext;

    public SaveNameEmployerHandler(
        IApplicationDbContext dbContext,
        ITenantProvider tenantProvider,
        IModificationContext modificationContext)
    {
        _dbContext           = dbContext;
        _tenantProvider      = tenantProvider;
        _modificationContext = modificationContext;
    }

    public async Task<Guid> Handle(SaveNameEmployerCommand request, CancellationToken cancellationToken)
    {
        var name = await NameProfileRules.LoadAsync(_dbContext, _tenantProvider, request.NameId, NameProfileItemKinds.Employer, cancellationToken);
        var existing = name.Employers.FirstOrDefault(i => i.Id == request.ItemId);
        await NameProfileRules.EnsureBusinessNameAsync(_dbContext, _tenantProvider, request.EmployerNameId, cancellationToken,
            unchanged: existing?.EmployerNameId);
        var source = await NameProfileRules.ResolveSourceAsync(_dbContext, request.SourceOwnerType, request.SourceOwnerId, cancellationToken);

        Guid id;
        if (request.ItemId is { } itemId)
        {
            name.UpdateEmployer(itemId, request.EmployerName, request.EmployerNameId, request.Occupation,
                request.FromDate, request.ToDate, source, _modificationContext);
            id = itemId;
        }
        else
        {
            id = name.AddEmployer(request.EmployerName, request.EmployerNameId, request.Occupation,
                request.FromDate, request.ToDate, source, _modificationContext).Id;
        }

        await _dbContext.SaveChangesAsync(cancellationToken);
        return id;
    }
}
