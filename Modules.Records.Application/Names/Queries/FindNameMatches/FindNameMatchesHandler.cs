using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Names.Matching;
using Modules.Records.Application.Names.Nicknames.Commands.LoadStandardNicknames;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Matching;

namespace Modules.Records.Application.Names.Queries.FindNameMatches;

/// <summary>
/// Scores the index against the name being entered with <see cref="NameMatchFinder"/>. The
/// first search in a jurisdiction loads the standard nickname list, the way picklist defaults
/// are seeded when first read.
/// </summary>
public sealed class FindNameMatchesHandler : IRequestHandler<FindNameMatchesQuery, IReadOnlyList<NameMatchCandidateDto>>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly IMediator _mediator;
    private readonly IAgencyWallClock _agencyClock;

    public FindNameMatchesHandler(
        IApplicationDbContext dbContext, ITenantProvider tenantProvider, IMediator mediator, IAgencyWallClock agencyClock)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
        _mediator = mediator;
        _agencyClock = agencyClock;
    }

    public async Task<IReadOnlyList<NameMatchCandidateDto>> Handle(
        FindNameMatchesQuery request,
        CancellationToken cancellationToken)
    {
        var jurisdictionId = _tenantProvider.GetJurisdictionId();

        if (request.NameType == NameTypes.Person
            && !await _dbContext.NameNicknames.AnyAsync(n => n.JurisdictionId == jurisdictionId, cancellationToken))
        {
            await _mediator.Send(new LoadStandardNicknamesCommand(OnlyWhenEmpty: true), cancellationToken);
        }

        var probe = new NameMatchProfile
        {
            NameType = request.NameType,
            LastOrBusinessName = request.LastOrBusinessName,
            FirstName = request.FirstName,
            DateOfBirth = request.DateOfBirth,
            SexId = request.SexId,
            DriversLicenseNumber = request.DriversLicenseNumber,
            DriversLicenseStateId = request.DriversLicenseStateId,
            FbiNumber = request.FbiNumber,
            SocialSecurityNumber = request.SocialSecurityNumber,
            Phones = [request.Phone],
            LocationIds = request.LocationId is { } locationId ? [locationId] : [],
            IsUnidentified = request.IsUnidentified && request.NameType == NameTypes.Person,
            // An organization's identifiers (roadmap 1.13, D9); its premises are the location above.
            OrganizationIdentifiers = request.NameType == NameTypes.Business
                ? await OrganizationMatchInputs.ProbeIdentifiersAsync(_dbContext, jurisdictionId, request.Identifiers, cancellationToken)
                : []
        };

        var scored = await new NameMatchFinder(_dbContext, today: DateOnly.FromDateTime(_agencyClock.Now))
            .FindAsync(jurisdictionId, probe, request.ExcludeNameId, cancellationToken);

        return scored
            .Take(request.MaxResults)
            .Select(x => NameMatchCandidateDto.From(x.Candidate, x.Result))
            .ToList();
    }
}
