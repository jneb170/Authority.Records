using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Names.Nicknames.Queries.GetNicknames;

/// <summary>
/// A page of the jurisdiction's nickname table for the admin Nicknames page, in given-name
/// order. <see cref="Search"/> matches either name, ignoring case and punctuation.
/// </summary>
[RequiresPermission(Permissions.AdminNameIndex)]
[Audited(AuditKind.Admin)]
public sealed record GetNicknamesQuery(
    [property: AuditRedact(AuditMask.FreeText)] string? Search = null,
    bool IncludeInactive = true,
    int Skip = 0,
    int Take = GetNicknamesQuery.DefaultPageSize) : IRequest<NicknamePageDto>
{
    public const int DefaultPageSize = 50;
    public const int MaxPageSize = 200;
}

public sealed record NicknameDto(
    Guid Id,
    string GivenName,
    string Nickname,
    bool IsActive,
    bool IsStandard);

/// <param name="TotalCount">Pairs matching the search.</param>
/// <param name="TableCount">Every pair in the table, active or not.</param>
/// <param name="ActiveCount">Pairs in the table that are switched on.</param>
public sealed record NicknamePageDto(
    IReadOnlyList<NicknameDto> Items,
    int TotalCount,
    int TableCount,
    int ActiveCount);
