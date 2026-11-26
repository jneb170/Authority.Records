using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Users.Queries.GetUserDisplayNames;

/// <summary>
/// The names of the users a record names (who created it, changed it, holds its lock), as the record pages show them
/// beside the record. Only users in the caller's jurisdiction, whose agencies share the names and locations indices;
/// only their names, never an e-mail address. Asks <see cref="Permissions.RecordsRead"/>: whoever reads a record
/// reads who wrote it.
/// </summary>
[RequiresPermission(Permissions.RecordsRead)]
public sealed record GetUserDisplayNamesQuery(IReadOnlyList<Guid> UserIds) : IRequest<Dictionary<Guid, string>>
{
    /// <summary>At most this many ids in one request: a page of records names a handful of users.</summary>
    public const int MaxIds = 100;
}

public sealed class GetUserDisplayNamesQueryValidator : AbstractValidator<GetUserDisplayNamesQuery>
{
    public GetUserDisplayNamesQueryValidator()
    {
        RuleFor(x => x.UserIds)
            .Must(ids => ids.Count <= GetUserDisplayNamesQuery.MaxIds)
            .WithMessage($"Ask for at most {GetUserDisplayNamesQuery.MaxIds} users at a time.");
    }
}

public sealed class GetUserDisplayNamesHandler(IUserLookupService users, ITenantProvider tenantProvider)
    : IRequestHandler<GetUserDisplayNamesQuery, Dictionary<Guid, string>>
{
    public Task<Dictionary<Guid, string>> Handle(GetUserDisplayNamesQuery request, CancellationToken cancellationToken) =>
        users.GetNamesInJurisdictionAsync(request.UserIds, tenantProvider.GetJurisdictionId(), cancellationToken);
}
