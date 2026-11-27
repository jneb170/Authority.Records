using Modules.Records.Application.Abstractions.Audit;
using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Application.DTOs;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Matching;

namespace Modules.Records.Application.PropertyItems.Queries.FindPropertyMatches;

/// <summary>
/// "Search before create" for the property index (roadmap 1.10): the items in the jurisdiction that
/// may be the item described, ranked, with the evidence. Numbers are compared in their normal form.
/// Writes nothing. The candidates carry no numbers, and <see cref="ToString"/> hides them from logs.
/// </summary>
[RequiresPermission(Permissions.PropertyRead)]
[Audited(AuditKind.Search)]
public sealed record FindPropertyMatchesQuery(
    [property: AuditRedact(AuditMask.Token, AuditIdentifier.SerialNumber)] string? SerialNumber = null,
    [property: AuditRedact(AuditMask.Token, AuditIdentifier.SerialNumber)] string? OwnerAppliedNumber = null,
    [property: AuditRedact(AuditMask.FreeText)] string? Make = null,
    [property: AuditKeep] string? GunMakeCode = null,
    [property: AuditKeep] string? PropertyDescriptionCode = null,
    Guid? ExcludePropertyItemId = null) : IRequest<IReadOnlyList<PropertyMatchCandidateDto>>
{
    public override string ToString() =>
        $"{nameof(FindPropertyMatchesQuery)} {{ Description = {PropertyDescriptionCode}, Exclude = {ExcludePropertyItemId} }}";
}

public sealed class FindPropertyMatchesQueryValidator : AbstractValidator<FindPropertyMatchesQuery>
{
    public FindPropertyMatchesQueryValidator()
    {
        RuleFor(x => x.SerialNumber).MaximumLength(PropertyItem.SerialNumberAsMarkedMaxLength);
        RuleFor(x => x.OwnerAppliedNumber).MaximumLength(PropertyItem.SerialNumberAsMarkedMaxLength);
        RuleFor(x => x.Make).MaximumLength(PropertyItem.MakeMaxLength);
        RuleFor(x => x.GunMakeCode).MaximumLength(PropertyItem.CodeMaxLength);
        RuleFor(x => x.PropertyDescriptionCode).MaximumLength(PropertyItem.CodeMaxLength);
        RuleFor(x => x)
            .Must(x => PropertyNumbers.IsMatchable(PropertyNumbers.Normalize(x.SerialNumber))
                       || PropertyNumbers.IsMatchable(PropertyNumbers.Normalize(x.OwnerAppliedNumber)))
            .WithName(nameof(FindPropertyMatchesQuery.SerialNumber))
            .WithMessage($"Enter a serial number or an owner-applied number of at least {PropertyNumbers.MinimumMatchLength} letters and digits.");
    }
}

public sealed class FindPropertyMatchesHandler
    : IRequestHandler<FindPropertyMatchesQuery, IReadOnlyList<PropertyMatchCandidateDto>>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly ICaseAssigneeDirectory _directory;

    public FindPropertyMatchesHandler(IApplicationDbContext dbContext, ITenantProvider tenantProvider, ICaseAssigneeDirectory directory)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
        _directory = directory;
    }

    public async Task<IReadOnlyList<PropertyMatchCandidateDto>> Handle(
        FindPropertyMatchesQuery request, CancellationToken cancellationToken)
    {
        var probe = new PropertyMatchProfile
        {
            PropertyDescriptionCode = string.IsNullOrWhiteSpace(request.PropertyDescriptionCode)
                ? null : request.PropertyDescriptionCode.Trim().ToUpperInvariant(),
            Make = PropertyNumbers.NormalizeMake(request.Make),
            GunMakeCode = string.IsNullOrWhiteSpace(request.GunMakeCode) ? null : request.GunMakeCode.Trim().ToUpperInvariant(),
            SerialNumber = PropertyNumbers.Normalize(request.SerialNumber),
            OwnerAppliedNumber = PropertyNumbers.Normalize(request.OwnerAppliedNumber)
        };

        var scored = await new PropertyMatchFinder(_dbContext).FindAsync(
            _tenantProvider.GetJurisdictionId(), probe, request.ExcludePropertyItemId, cancellationToken);
        return await PropertyStolenNotices.WithNoticesAsync(_dbContext, _directory,
            scored.Take(PropertyMatchFinder.MaxCandidatesReturned).Select(PropertyMatchFinder.ToDto),
            _tenantProvider.GetAgencyId(), cancellationToken);
    }
}
