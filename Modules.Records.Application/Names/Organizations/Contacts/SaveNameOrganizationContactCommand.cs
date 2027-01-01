using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Names.Organizations.People;
using Modules.Records.Application.Names.Profile;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Names.Organizations.Contacts;

/// <summary>
/// Adds or corrects a contact of an organization (roadmap 1.13, D11): another name of the index, a person or an
/// organization, in one of <see cref="OrganizationContactRoles"/> the organization's type allows (D12). Without
/// <see cref="ItemId"/> it adds a row (the same name in the same role, with the same dates and phone, answers that row);
/// with it, it corrects that row. Choosing a contact who is not on the row already needs <c>name.read</c>, as an employer
/// does. Returns the row's id. Under the organization's lock rules, as every detail.
/// </summary>
[RequiresPermission(Permissions.NameWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Name, SubjectKey = nameof(NameId))]
public sealed record SaveNameOrganizationContactCommand(
    Guid NameId,
    Guid? ItemId,
    Guid ContactNameId,
    string Role,
    DateTime? FromDate,
    DateTime? ToDate,
    [property: AuditRedact(AuditMask.Token, AuditIdentifier.Phone)] string? Phone,
    string? SourceOwnerType = null,
    Guid? SourceOwnerId = null) : IRequest<Guid>, INameProfileCommand;

public sealed class SaveNameOrganizationContactCommandValidator : NameProfileCommandValidator<SaveNameOrganizationContactCommand>
{
    public SaveNameOrganizationContactCommandValidator(IAgencyWallClock agencyClock)
    {
        RuleFor(x => x.ContactNameId).NotEmpty().WithMessage("Choose the contact from the name index.");
        RuleFor(x => x.ContactNameId)
            .NotEqual(x => x.NameId).WithMessage("An organization cannot be its own contact.")
            .When(x => x.ContactNameId != Guid.Empty);
        RuleFor(x => x.Role)
            .Must(r => OrganizationContactRoles.Find(r) is not null)
            .WithMessage($"Role must be one of: {string.Join(", ", OrganizationContactRoles.All)}.");
        RuleFor(x => x.Phone)
            .MaximumLength(NameOrganizationContact.PhoneMaxLength)
            .WithMessage($"Phone must not exceed {NameOrganizationContact.PhoneMaxLength} characters.");

        RuleFor(x => x.FromDate).Must(d => NotFuture(d, agencyClock)).WithMessage("The start date cannot be in the future.")
            .When(x => x.ItemId is null);
        RuleFor(x => x.ToDate).Must(d => NotFuture(d, agencyClock)).WithMessage("The end date cannot be in the future.")
            .When(x => x.ItemId is null);
        RuleFor(x => x.ToDate)
            .GreaterThanOrEqualTo(x => x.FromDate).WithMessage("The end date cannot be before the start date.")
            .When(x => x.FromDate.HasValue && x.ToDate.HasValue);
    }
}

public sealed class SaveNameOrganizationContactHandler : IRequestHandler<SaveNameOrganizationContactCommand, Guid>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly IModificationContext _modificationContext;
    private readonly IAgencyWallClock _clock;

    public SaveNameOrganizationContactHandler(
        IApplicationDbContext dbContext,
        ITenantProvider tenantProvider,
        IModificationContext modificationContext,
        IAgencyWallClock clock)
    {
        _dbContext           = dbContext;
        _tenantProvider      = tenantProvider;
        _modificationContext = modificationContext;
        _clock               = clock;
    }

    public async Task<Guid> Handle(SaveNameOrganizationContactCommand request, CancellationToken cancellationToken)
    {
        var name = await NameProfileRules.LoadAsync(
            _dbContext, _tenantProvider, request.NameId, NameProfileItemKinds.OrganizationContact, cancellationToken);
        request = request with { ItemId = await NameProfileRules.OpenItemAsync(_dbContext, name, NameProfileItemKinds.OrganizationContact, request.ItemId, cancellationToken) };
        var item = name.OrganizationContacts.FirstOrDefault(i => i.Id == request.ItemId);
        NameProfileRules.EnsureItemOnName(request.ItemId, item, NameProfileItemKinds.OrganizationContact);
        // A row a person merge left naming the merged record shows as the record it was merged into (D14): choosing that
        // record keeps the row's contact, so a correction of its dates or phone is not a change of person.
        var contactNameId = request.ContactNameId;
        if (item is { IsRemoved: false } && item.ContactNameId != contactNameId
            && (await OrganizationPeopleRules.NamesNowAsync(_dbContext, _tenantProvider.GetJurisdictionId(), [item.ContactNameId], cancellationToken))
                .TryGetValue(item.ContactNameId, out var shown)
            && shown.Id == contactNameId)
            contactNameId = item.ContactNameId;
        // The contact this row already names is kept without name.read (1.25 PR 12a); a new one needs it.
        await NameProfileRules.EnsureContactNameAsync(_dbContext, _tenantProvider, contactNameId, cancellationToken,
            held: item is { IsRemoved: false } ? item.ContactNameId : null);
        var source = await NameProfileRules.ResolveSourceAsync(_dbContext, request.SourceOwnerType, request.SourceOwnerId, cancellationToken);

        Guid id;
        if (request.ItemId is { } itemId)
        {
            name.UpdateOrganizationContact(itemId, contactNameId, request.Role, request.FromDate, request.ToDate,
                request.Phone, source, _clock.Calendar, _modificationContext);
            id = itemId;
        }
        else
        {
            id = name.AddOrganizationContact(request.ContactNameId, request.Role, request.FromDate, request.ToDate, request.Phone,
                _tenantProvider.GetAgencyId(), source, _clock.Calendar, _modificationContext).Id;
        }

        await _dbContext.SaveChangesAsync(cancellationToken);
        return id;
    }
}
