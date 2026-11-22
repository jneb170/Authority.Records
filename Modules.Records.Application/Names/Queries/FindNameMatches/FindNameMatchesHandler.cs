using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Matching;

namespace Modules.Records.Application.Names.Queries.FindNameMatches;

/// <summary>
/// Narrows the index with indexed lookups on <see cref="NameMatchKeyReadModel"/> (and the
/// name read model for an SSN), then scores each candidate with <see cref="NameMatcher"/>.
/// Lookups run from the most specific to the broadest, so a common surname cannot crowd out
/// an exact identifier or name match before the candidate cap is reached.
/// </summary>
public sealed class FindNameMatchesHandler : IRequestHandler<FindNameMatchesQuery, IReadOnlyList<NameMatchCandidateDto>>
{
    /// <summary>The most candidates scored for one search.</summary>
    internal const int CandidateLimit = 500;

    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;

    public FindNameMatchesHandler(IApplicationDbContext dbContext, ITenantProvider tenantProvider)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
    }

    public async Task<IReadOnlyList<NameMatchCandidateDto>> Handle(
        FindNameMatchesQuery request,
        CancellationToken cancellationToken)
    {
        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        var candidateIds = await FindCandidateIdsAsync(request, jurisdictionId, cancellationToken);
        if (request.ExcludeNameId is { } excluded)
            candidateIds.Remove(excluded);
        if (candidateIds.Count == 0)
            return [];

        var candidates = await _dbContext.NameReadModels
            .AsNoTracking()
            .Where(n => n.JurisdictionId == jurisdictionId && candidateIds.Contains(n.Id))
            .ToListAsync(cancellationToken);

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
            LocationIds = request.LocationId is { } locationId ? [locationId] : []
        };

        return candidates
            .Select(c => (Candidate: c, Result: NameMatcher.Compare(probe, ToProfile(c))))
            .Where(x => x.Result.IsCandidate)
            .OrderByDescending(x => x.Result.Score)
            .ThenByDescending(x => x.Result.Strength)
            .ThenBy(x => x.Candidate.LastOrBusinessName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => x.Candidate.FirstName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => x.Candidate.RecordNumber)
            .Take(request.MaxResults)
            .Select(x => new NameMatchCandidateDto(
                x.Candidate.Id,
                x.Candidate.RecordNumber,
                x.Candidate.NameType,
                x.Candidate.LastOrBusinessName,
                x.Candidate.FirstName,
                x.Candidate.MiddleName,
                x.Candidate.DateOfBirth,
                x.Result.Score,
                x.Result.Strength,
                x.Result.HasConflicts,
                x.Result.Evidence
                    .Select(e => new MatchEvidenceDto(e.Code, e.Strength, e.Points, e.Description))
                    .ToList()))
            .ToList();
    }

    private async Task<HashSet<Guid>> FindCandidateIdsAsync(
        FindNameMatchesQuery request,
        Guid jurisdictionId,
        CancellationToken cancellationToken)
    {
        var ids = new HashSet<Guid>();

        // The whole name is looked up before its parts, so a common part ("LLC", "AUTO", or a
        // common half of a hyphenated surname) cannot fill the cap ahead of the exact name.
        // A business name is compared whole (NameMatcher), so its parts are not looked up.
        var lastForms = MatchNormalizer.NameForms(request.LastOrBusinessName);
        var wholeForms = lastForms.Take(1).ToList();
        List<string> partForms = request.NameType == NameTypes.Business ? [] : lastForms.Skip(1).ToList();
        var first = MatchNormalizer.Name(request.FirstName);
        var firstSoundex = Soundex.Encode(first);
        var dl = MatchNormalizer.Identifier(request.DriversLicenseNumber);
        var fbi = MatchNormalizer.Identifier(request.FbiNumber);
        var dob = request.DateOfBirth?.Date;

        var keys = _dbContext.NameMatchKeyReadModels
            .AsNoTracking()
            .Where(k => k.JurisdictionId == jurisdictionId && k.NameType == request.NameType);

        // 1. Identifiers.
        if (fbi.Length > 0)
            await AddAsync(ids, keys.Where(k => k.FbiNumberKey == fbi), cancellationToken);
        if (dl.Length > 0)
            await AddAsync(ids, keys.Where(k => k.DriversLicenseKey == dl), cancellationToken);
        await AddSsnMatchesAsync(ids, request, jurisdictionId, cancellationToken);

        // 2. The same name, or the same name with first and last swapped: the whole name, then
        //    its parts; within each, the same date of birth first.
        foreach (var forms in new[] { wholeForms, partForms }.Where(f => f.Count > 0))
        {
            var sameName = first.Length > 0
                ? keys.Where(k => forms.Contains(k.LastNameKey) && k.FirstNameKey == first
                                  || k.LastNameKey == first && forms.Contains(k.FirstNameKey!))
                : keys.Where(k => forms.Contains(k.LastNameKey));

            if (dob is not null)
                await AddAsync(ids, sameName.Where(k => k.DateOfBirth == dob), cancellationToken);
            await AddAsync(ids, sameName, cancellationToken);
        }

        // 3. Sound-alike names with the same date of birth, then any sound-alike name. A person
        //    entered with no first name is matched on the exact last name only (NameMatcher),
        //    so sound-alike lookups would only spend the cap.
        if (request.NameType == NameTypes.Business || first.Length > 0)
        {
            foreach (var forms in new[] { wholeForms, partForms }.Where(f => f.Count > 0))
            {
                var soundexes = forms.Select(Soundex.Encode).Where(c => c.Length > 0).Distinct().ToList();
                if (soundexes.Count == 0)
                    continue;

                var soundAlike = first.Length > 0
                    ? keys.Where(k => soundexes.Contains(k.LastNameSoundex) && k.FirstNameSoundex == firstSoundex)
                    : keys.Where(k => soundexes.Contains(k.LastNameSoundex));

                if (dob is not null)
                    await AddAsync(ids, soundAlike.Where(k => k.DateOfBirth == dob), cancellationToken);
                await AddAsync(ids, soundAlike, cancellationToken);
            }
        }

        return ids;
    }

    private async Task AddSsnMatchesAsync(
        HashSet<Guid> ids,
        FindNameMatchesQuery request,
        Guid jurisdictionId,
        CancellationToken cancellationToken)
    {
        var digits = MatchNormalizer.Digits(request.SocialSecurityNumber);
        if (digits.Length != 9 || ids.Count >= CandidateLimit)
            return;

        // Stored as entered by the name screens: normally XXX-XX-XXXX, possibly bare digits.
        var dashed = $"{digits[..3]}-{digits[3..5]}-{digits[5..]}";
        var matches = await _dbContext.NameReadModels
            .AsNoTracking()
            .Where(n => n.JurisdictionId == jurisdictionId
                        && n.NameType == request.NameType
                        && (n.SocialSecurityNumber == dashed || n.SocialSecurityNumber == digits))
            .OrderBy(n => n.Id)
            .Select(n => n.Id)
            .Take(CandidateLimit - ids.Count)
            .ToListAsync(cancellationToken);

        ids.UnionWith(matches);
    }

    private static async Task AddAsync(
        HashSet<Guid> ids,
        IQueryable<NameMatchKeyReadModel> keys,
        CancellationToken cancellationToken)
    {
        var remaining = CandidateLimit - ids.Count;
        if (remaining <= 0)
            return;

        var found = await keys
            .Select(k => k.NameId)
            .Distinct()
            .OrderBy(id => id)
            .Take(remaining + ids.Count) // ids already held may come back again
            .ToListAsync(cancellationToken);

        foreach (var id in found)
        {
            if (ids.Count >= CandidateLimit)
                break;
            ids.Add(id);
        }
    }

    private static NameMatchProfile ToProfile(NameReadModel n) => new()
    {
        NameType = n.NameType,
        LastOrBusinessName = n.LastOrBusinessName,
        FirstName = n.FirstName,
        DateOfBirth = n.DateOfBirth,
        SexId = n.SexId,
        DriversLicenseNumber = n.DriversLicenseNumber,
        DriversLicenseStateId = n.DriversLicenseStateId,
        FbiNumber = n.FbiNumber,
        SocialSecurityNumber = n.SocialSecurityNumber,
        Phones = [n.PrimaryPhone, n.WorkPhone, n.OtherPhone],
        LocationIds = new[] { n.PrimaryLocationId, n.SecondaryLocationId }
            .Where(id => id.HasValue)
            .Select(id => id!.Value)
            .ToList()
    };
}
