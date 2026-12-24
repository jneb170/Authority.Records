using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Names.Profile;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Names.Organizations.Contacts;

/// <summary>
/// Records that someone confirmed an organization's contact today, the agency's today (roadmap 1.13, D13), so it is no
/// longer due for review. Under the organization's lock rules, as every detail. Returns the row's id.
/// </summary>
[RequiresPermission(Permissions.NameWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Name, SubjectKey = nameof(NameId))]
public sealed record ReviewOrganizationContactCommand(Guid NameId, Guid ItemId) : IRequest<Guid>;

public sealed class ReviewOrganizationContactCommandValidator : AbstractValidator<ReviewOrganizationContactCommand>
{
    public ReviewOrganizationContactCommandValidator()
    {
        RuleFor(x => x.NameId).NotEmpty().WithMessage("Name is required.");
        RuleFor(x => x.ItemId).NotEmpty().WithMessage("The contact to review is required.");
    }
}

public sealed class ReviewOrganizationContactHandler : IRequestHandler<ReviewOrganizationContactCommand, Guid>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly IModificationContext _modificationContext;
    private readonly IAgencyWallClock _agencyClock;

    public ReviewOrganizationContactHandler(
        IApplicationDbContext dbContext,
        ITenantProvider tenantProvider,
        IModificationContext modificationContext,
        IAgencyWallClock agencyClock)
    {
        _dbContext           = dbContext;
        _tenantProvider      = tenantProvider;
        _modificationContext = modificationContext;
        _agencyClock         = agencyClock;
    }

    public async Task<Guid> Handle(ReviewOrganizationContactCommand request, CancellationToken cancellationToken)
    {
        var name = await NameProfileRules.LoadAsync(
            _dbContext, _tenantProvider, request.NameId, NameProfileItemKinds.OrganizationContact, cancellationToken);
        var itemId = await NameProfileRules.OpenItemAsync(_dbContext, name, NameProfileItemKinds.OrganizationContact, request.ItemId, cancellationToken) ?? Guid.Empty;
        NameProfileRules.EnsureItemOnName(itemId, name.OrganizationContacts.FirstOrDefault(i => i.Id == itemId),
            NameProfileItemKinds.OrganizationContact);

        if (name.ReviewOrganizationContact(itemId, DateOnly.FromDateTime(_agencyClock.Now), _modificationContext))
            await _dbContext.SaveChangesAsync(cancellationToken);
        return itemId;
    }
}
