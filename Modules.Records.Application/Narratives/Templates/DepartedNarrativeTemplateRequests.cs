using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Roles;
using Modules.Records.Application.Users;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Narratives.Templates;

/// <summary>What user administration may do with the templates a person keeps for themselves: count them and delete them, never read one.</summary>
public interface IPeoplesOwnTemplates
{
    Task<int> CountAsync(Guid userId, CancellationToken cancellationToken);

    /// <summary>How many each of these people keeps; one who keeps none is left out.</summary>
    Task<IReadOnlyDictionary<Guid, int>> CountsAsync(IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken);

    /// <summary>
    /// Deletes every template of the person's own for good, with one change row that says how many. All of them or, when one changes at
    /// the same moment, none (<see cref="RecordVersionConflictException"/>).
    /// </summary>
    Task DeleteAllAsync(Guid userId, CancellationToken cancellationToken);
}

internal sealed class PeoplesOwnTemplates(IApplicationDbContext db, ITenantProvider tenant, IAgencyRolePermissions roles, IAuditIdentifierTokenizer tokenizer)
    : IPeoplesOwnTemplates
{
    /// <summary>Whoever deletes them opened none, so there is no change of theirs to make again.</summary>
    public const string ChangedMeanwhile =
        "This person's narrative templates changed at the same moment, so nothing was deleted. Look at what is left now, then delete again if you still need to.";

    public Task<int> CountAsync(Guid userId, CancellationToken cancellationToken) => Of(userId).CountAsync(cancellationToken);

    public async Task<IReadOnlyDictionary<Guid, int>> CountsAsync(IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken) =>
        await TemplateLayers.OfPeople(db, userIds).IgnoreQueryFilters([QueryFilterNames.Jurisdiction])
            .GroupBy(t => t.UserId)
            .Select(g => new { UserId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(g => g.UserId, g => g.Count, cancellationToken);

    public async Task DeleteAllAsync(Guid userId, CancellationToken cancellationToken)
    {
        var templates = await Of(userId).ToListAsync(cancellationToken);
        if (templates.Count == 0)
            return;
        db.LayerNarrativeTemplates.RemoveRange(templates);
        db.AuditLogReadModels.Add(new TemplateChangeRows(tenant, roles, tokenizer).DeletedUnread(userId, templates.Count));
        await TemplateLayers.SaveAsync(db, cancellationToken, ChangedMeanwhile);
    }

    /// <summary>
    /// Past the jurisdiction's filter, so that none is left behind whatever jurisdiction it was saved in: the rows name their one
    /// owner. Whoever asks has checked that the caller manages that person.
    /// </summary>
    private IQueryable<LayerNarrativeTemplate> Of(Guid userId) =>
        TemplateLayers.Of(db, NarrativeTemplateOwner.User(userId)).IgnoreQueryFilters([QueryFilterNames.Jurisdiction]);
}

/// <param name="Count">How many templates of their own somebody who has left still has; null while they still write reports, when it is nobody else's business.</param>
public sealed record UserNarrativeTemplatesDto(int? Count);

/// <summary>
/// Whether somebody who has left still has narrative templates of their own (roadmap 3.11, D32), for the administrator who manages
/// their account. Only they could change or delete them, and that takes <c>records.write</c>, so once they no longer write reports
/// nobody can. It says how many, never what one is called or says.
/// </summary>
[RequiresPermission(Permissions.AdminUsers)]
[Audited(AuditKind.Admin, Subject = AuditSubjects.User, SubjectKey = nameof(UserId))]
public sealed record GetUserNarrativeTemplatesQuery(Guid UserId) : IRequest<UserNarrativeTemplatesDto>;

public sealed class GetUserNarrativeTemplatesValidator : AbstractValidator<GetUserNarrativeTemplatesQuery>
{
    public GetUserNarrativeTemplatesValidator() => RuleFor(x => x.UserId).NotEqual(Guid.Empty);
}

/// <summary>
/// Deletes, unread and for good, the narrative templates somebody who has left kept for themselves. Refused while they still write
/// reports, for a user the administrator does not manage, and for one whose roles grant more than the administrator holds in their
/// agencies, as deleting the account itself is.
/// </summary>
[RequiresPermission(Permissions.AdminUsers)]
[PrivilegedFunction]
[Audited(AuditKind.Admin, Subject = AuditSubjects.User, SubjectKey = nameof(UserId))]
public sealed record DeleteUserNarrativeTemplatesCommand(Guid UserId) : IRequest;

public sealed class DeleteUserNarrativeTemplatesValidator : AbstractValidator<DeleteUserNarrativeTemplatesCommand>
{
    public DeleteUserNarrativeTemplatesValidator() => RuleFor(x => x.UserId).NotEqual(Guid.Empty);
}

/// <summary>What the two requests share: the person, when the caller manages them, and whether they still write reports.</summary>
internal static class Departed
{
    public const string StillWritesCode = "narrative-template.still-writes";

    public static async Task<UserRoleAccount> FindAsync(
        IUserAccountAdministration users, IUserRoleStore store, Guid userId, CancellationToken cancellationToken)
    {
        _ = await users.FindManageableAsync(userId) ?? throw UserAccountRefusals.NotFound();
        return await store.FindAsync(userId, cancellationToken) ?? throw UserAccountRefusals.NotFound();
    }

    /// <summary>
    /// Their account is open, and a role they hold today, or from a later day, lets them write records in one of their agencies: then
    /// they reach their own templates, or will. An account with no home agency (a jurisdiction administrator's) works in none when it is a member of none that is
    /// active, and holds its roles' defaults there, whatever an agency made of them.
    /// </summary>
    public static bool StillWrites(UserRoleAccount account, IAgencyRolePermissions roles, IUserOrganization organization) =>
        account.IsActive && (account.HomeAgencyId == Guid.Empty ? account.Agencies.Append(Guid.Empty) : account.Agencies)
            .Any(agency => account.RolesFrom(agency, organization.TodayIn(agency)) is var held
                && roles.GrantedBy(agency, role => held.Contains(role, StringComparer.Ordinal)).Contains(Permissions.RecordsWrite));
}

public sealed class GetUserNarrativeTemplatesHandler(
    IUserAccountAdministration users, IUserRoleStore store, IAgencyRolePermissions roles, IUserOrganization organization,
    IPeoplesOwnTemplates templates)
    : IRequestHandler<GetUserNarrativeTemplatesQuery, UserNarrativeTemplatesDto>
{
    public async Task<UserNarrativeTemplatesDto> Handle(GetUserNarrativeTemplatesQuery request, CancellationToken cancellationToken)
    {
        var account = await Departed.FindAsync(users, store, request.UserId, cancellationToken);
        return new UserNarrativeTemplatesDto(
            Departed.StillWrites(account, roles, organization) ? null : await templates.CountAsync(request.UserId, cancellationToken));
    }
}

public sealed class DeleteUserNarrativeTemplatesHandler(
    IUserAccountAdministration users, IUserRoleStore store, UserRoleAssignment assignment, IAgencyRolePermissions roles,
    IUserOrganization organization, IPeoplesOwnTemplates templates)
    : IRequestHandler<DeleteUserNarrativeTemplatesCommand>
{
    public async Task Handle(DeleteUserNarrativeTemplatesCommand request, CancellationToken cancellationToken)
    {
        var account = await Departed.FindAsync(users, store, request.UserId, cancellationToken);
        if (await users.IsProtectedDemoAccountAsync(request.UserId))
            throw new DemoAccountRefusedException("A demo account's narrative templates can't be deleted while the demo is on.");
        if (Departed.StillWrites(account, roles, organization))
            throw new DomainException(Departed.StillWritesCode,
                "This person still writes reports, so their narrative templates are theirs to delete. Deactivate the account first if they have left.");
        await assignment.ThrowIfHoldsMoreAsync(account, UserRoleAssignmentRule.HoldsMoreTemplates, cancellationToken);
        await templates.DeleteAllAsync(request.UserId, cancellationToken);
    }
}
