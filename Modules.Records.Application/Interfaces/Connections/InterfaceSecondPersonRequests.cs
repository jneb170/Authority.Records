using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Interfaces.Connections;

// The agency's requirement that a second person puts interface changes live (D35), and its end, which takes a second person too (roadmap 1G.0 PR 23,
// automatic acceptance, A13). It is switched on like any setting; AgencyConfiguration refuses every other way of switching it off.

/// <summary>A proposal to end the requirement, which waits for someone else.</summary>
/// <param name="ByMe">True for the proposer, who can take it back and cannot confirm it.</param>
/// <param name="LapsesUtc">When it is read as absent (7 days after it was proposed).</param>
public sealed record InterfaceSecondPersonProposalDto(string ProposedBy, bool ByMe, DateTime ProposedAtUtc, DateTime LapsesUtc);

/// <param name="Required">A second person must put a connection, a matching, a rule or more automatic acceptance live.</param>
public sealed record InterfaceSecondPersonDto(bool Required, InterfaceSecondPersonProposalDto? EndProposal);

/// <summary>Whether the agency requires a second person for its interfaces, and a proposal to end that.</summary>
[RequiresPermission(Permissions.InterfaceRead)]
[Audited(AuditKind.Reference)]
public sealed record GetInterfaceSecondPersonQuery : IRequest<InterfaceSecondPersonDto>;

/// <summary>Proposes to end the requirement, with the permissions that change the setting: it stands until someone else confirms.</summary>
[RequiresPermission(Permissions.AdminConfig)]
[Audited(AuditKind.Admin)]
public sealed record ProposeInterfaceSecondPersonEndCommand : IRequest;

/// <summary>The second person's confirmation: the requirement ends now. Never the proposer's.</summary>
/// <param name="ProposedAtUtc">When the proposal that was read was made.</param>
[RequiresPermission(Permissions.InterfaceActivate)]
[Audited(AuditKind.Admin)]
public sealed record ConfirmInterfaceSecondPersonEndCommand(DateTime ProposedAtUtc) : IRequest;

/// <summary>Takes the proposal back: the requirement stands.</summary>
[RequiresPermission(Permissions.InterfaceActivate)]
[Audited(AuditKind.Admin)]
public sealed record TakeBackInterfaceSecondPersonEndCommand : IRequest;

public sealed class ConfirmInterfaceSecondPersonEndValidator : AbstractValidator<ConfirmInterfaceSecondPersonEndCommand>
{
    public ConfirmInterfaceSecondPersonEndValidator() => RuleFor(x => x.ProposedAtUtc).NotEmpty();
}

public sealed class InterfaceSecondPersonHandler(
    IApplicationDbContext db, ITenantProvider tenant, IUserLookupService users, ICurrentUserContext currentUser, TimeProvider clock)
    : IRequestHandler<GetInterfaceSecondPersonQuery, InterfaceSecondPersonDto>, IRequestHandler<ProposeInterfaceSecondPersonEndCommand>,
        IRequestHandler<ConfirmInterfaceSecondPersonEndCommand>, IRequestHandler<TakeBackInterfaceSecondPersonEndCommand>
{
    public async Task<InterfaceSecondPersonDto> Handle(GetInterfaceSecondPersonQuery request, CancellationToken cancellationToken)
    {
        var agencyId = InterfaceConnectionRules.RequireAgency(tenant);
        var required = InterfaceConnectionRules.SecondPersonRequired(await AgencySettings.ReadAsync(db, agencyId, cancellationToken));
        if (!required || (await FindAsync(agencyId, cancellationToken))?.EndProposalAt(clock.GetUtcNow().UtcDateTime) is not { } proposal)
            return new(required, null);
        return new(true, new(
            await users.GetDisplayNameAsync(proposal.ByUserId, cancellationToken) ?? "A former user", proposal.ByUserId == tenant.GetUserId(),
            proposal.AtUtc, proposal.LapsesUtc));
    }

    public async Task Handle(ProposeInterfaceSecondPersonEndCommand request, CancellationToken cancellationToken)
    {
        SetAgencyConfigurationHandler.EnsureMayChange(SettingsCatalog.Get(ConfigurationKeys.InterfaceSecondPersonActivates), currentUser);
        (await RequireAsync(cancellationToken)).ProposeEnd(tenant.GetUserId(), clock.GetUtcNow().UtcDateTime);
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task Handle(ConfirmInterfaceSecondPersonEndCommand request, CancellationToken cancellationToken)
    {
        (await RequireAsync(cancellationToken)).ConfirmEnd(request.ProposedAtUtc, tenant.GetUserId(), clock.GetUtcNow().UtcDateTime);
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task Handle(TakeBackInterfaceSecondPersonEndCommand request, CancellationToken cancellationToken)
    {
        (await RequireAsync(cancellationToken)).TakeBackEndProposal();
        await db.SaveChangesAsync(cancellationToken);
    }

    private Task<AgencyConfiguration?> FindAsync(Guid agencyId, CancellationToken cancellationToken) =>
        db.AgencyConfigurations.FirstOrDefaultAsync(
            c => c.AgencyId == agencyId && c.Key == ConfigurationKeys.InterfaceSecondPersonActivates, cancellationToken);

    /// <summary>The setting's own row: the requirement is off by default, so where it holds there is one.</summary>
    private async Task<AgencyConfiguration> RequireAsync(CancellationToken cancellationToken) =>
        await FindAsync(InterfaceConnectionRules.RequireAgency(tenant), cancellationToken)
        ?? throw new DomainException(AgencyConfiguration.NoEndProposalCode, "Your agency does not require a second person for its interfaces, so there is nothing to switch off.");
}
