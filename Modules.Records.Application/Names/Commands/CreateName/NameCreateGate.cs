using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Attachments;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Names.Matching;
using Modules.Records.Application.Names.Organizations;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Matching;

namespace Modules.Records.Application.Names.Commands.CreateName;

/// <summary>
/// What a create of a name asks of the index before it saves, written once: the duplicate check and the lookup of the record
/// automatic linking would use. <see cref="CreateNameHandler"/> runs both as it always did. The request that saves a whole new
/// report (roadmap 4.13, entry by type, E21) asks the same two questions of each new person before anything is saved, so the
/// two cannot drift.
/// </summary>
internal static class NameCreateGate
{
    /// <summary>The entry as the matcher compares it.</summary>
    public static async Task<NameMatchProfile> ProbeOfAsync(
        IApplicationDbContext db, CreateNameCommand request, Guid jurisdictionId, CancellationToken cancellationToken)
    {
        var isPerson = request.NameType == NameTypes.Person;
        return new NameMatchProfile
        {
            NameType = request.NameType,
            LastOrBusinessName = request.LastOrBusinessName,
            FirstName = isPerson ? request.FirstName : null,
            DateOfBirth = isPerson ? request.DateOfBirth : null,
            SexId = isPerson ? request.SexId : null,
            DriversLicenseNumber = isPerson ? request.DriversLicenseNumber : null,
            DriversLicenseStateId = isPerson ? request.DriversLicenseStateId : null,
            FbiNumber = isPerson ? request.FbiNumber : null,
            SocialSecurityNumber = isPerson ? request.SocialSecurityNumber : null,
            Phones = [request.PrimaryPhone, request.WorkPhone, request.OtherPhone],
            IsUnidentified = isPerson && request.IsUnidentified,
            // An organization's premises and identifiers (roadmap 1.13, D9): the same name or company-wide number there is strong.
            LocationIds = !isPerson && request.PremisesLocationId is { } premises ? [premises] : [],
            OrganizationIdentifiers = isPerson
                ? []
                : await OrganizationMatchInputs.ProbeIdentifiersAsync(db, jurisdictionId, request.Identifiers, cancellationToken)
        };
    }

    /// <summary>What the agency's settings ask about a match (<see cref="NameCreateDuplicateCheck.ActionFor"/>).</summary>
    public static async Task<Func<NameMatchResult, NameCreateMatchAction>> ActionsAsync(
        IApplicationDbContext db, Guid agencyId, CancellationToken cancellationToken)
    {
        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        var identifierBlocks = NameDuplicateIdentifierModes.Blocks(settings.Effective(ConfigurationKeys.NameDuplicateIdentifierMatch));
        var strongNeedsReason = NameDuplicateStrongMatchModes.RequiresReason(settings.Effective(ConfigurationKeys.NameDuplicateStrongMatch));
        return result => NameCreateDuplicateCheck.ActionFor(result, identifierBlocks, strongNeedsReason);
    }

    /// <summary>
    /// Duplicate check on create (issue #128): scores the index against the entry the way the
    /// possible-matches panel does, and stops the create with a
    /// <see cref="PossibleDuplicateNameException"/> while a strong match has not been reviewed,
    /// lacks a reason the agency asks for, or blocks outright (<see cref="NameCreateDuplicateCheck"/>).
    /// Returns the strong matches the user reviewed and created past, for the audit entry.
    /// </summary>
    public static async Task<IReadOnlyList<NameCreateMatch>> CheckForDuplicatesAsync(
        IApplicationDbContext db, IAgencyWallClock agencyClock, CreateNameCommand request, Guid jurisdictionId, Guid agencyId, CancellationToken cancellationToken)
    {
        var probe = await ProbeOfAsync(db, request, jurisdictionId, cancellationToken);

        var scored = await new NameMatchFinder(db, today: DateOnly.FromDateTime(agencyClock.Now))
            .FindAsync(jurisdictionId, probe, excludeNameId: null, cancellationToken);
        if (scored.Count == 0)
            return [];

        var actionFor = await ActionsAsync(db, agencyId, cancellationToken);

        var gated = scored
            .Select(s => new NameCreateMatch(
                NameMatchCandidateDto.From(s.Candidate, s.Result),
                actionFor(s.Result)))
            .Where(m => m.Action != NameCreateMatchAction.None)
            .OrderByDescending(m => m.Action == NameCreateMatchAction.Block) // a blocking match first, then by score
            .Take(CreateNameHandler.MaxListedMatches)
            .ToList();
        if (gated.Count == 0)
            return [];

        if (gated.Any(m => m.Action == NameCreateMatchAction.Block))
            throw new PossibleDuplicateNameException(gated, reasonMissing: false);

        // Confirmation covers the candidates the user was shown. One that has appeared since
        // (another user's entry, or a change to this one) is shown before anything is created.
        var reviewed = request.ReviewedMatchNameIds ?? [];
        if (gated.Any(m => !reviewed.Contains(m.Candidate.NameId)))
            throw new PossibleDuplicateNameException(gated, reasonMissing: false);

        if (gated.Any(m => m.Action == NameCreateMatchAction.ConfirmWithReason)
            && string.IsNullOrWhiteSpace(request.NotDuplicateReason))
            throw new PossibleDuplicateNameException(gated, reasonMissing: true);

        return gated;
    }

    /// <summary>
    /// The record automatic linking would use in place of a new one (master indices specification, section 11), or null: it is
    /// off unless an administrator switches it on, and then an identified person whose FBI number matches exactly one existing
    /// identified person, whose surname, date of birth and sex do not contradict the entry, is that person. Only reads.
    /// </summary>
    public static async Task<Name?> FindAutoLinkAsync(
        IApplicationDbContext db, CreateNameCommand request, Guid jurisdictionId, Guid agencyId, CancellationToken cancellationToken)
    {
        if (request.NameType != NameTypes.Person || request.IsUnidentified)
            return null;

        var fbiKey = MatchNormalizer.Identifier(request.FbiNumber);
        if (fbiKey.Length == 0)
            return null;

        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        if (settings.Effective(ConfigurationKeys.AutoLinkNamesOnDefinitiveIdentifier) != AttachmentSettingValues.On)
            return null;

        var candidateIds = await db.NameMatchKeyReadModels
            .AsNoTracking()
            .Where(k => k.JurisdictionId == jurisdictionId && k.FbiNumberKey == fbiKey)
            .Select(k => k.NameId)
            .Distinct()
            .ToListAsync(cancellationToken);
        if (candidateIds.Count == 0)
            return null;

        // The read model can hold keys for names since deleted; the Names filter removes them.
        var matches = await db.Names
            .AsNoTracking()
            .Where(n => n.JurisdictionId == jurisdictionId
                        && candidateIds.Contains(n.Id)
                        && n.NameType == NameTypes.Person
                        && !n.IsUnidentified
                        && n.MergedIntoNameId == null) // a merged-away record is read only
            .OrderBy(n => n.Id) // only whether there is one matters; ordered, so EF logs no "Take without OrderBy" warning
            .Take(2)
            .ToListAsync(cancellationToken);
        if (matches.Count != 1)
            return null;

        var match = matches[0];
        return Contradicts(request, match) ? null : match;
    }

    /// <summary>
    /// True when the entry and the matched record cannot be the same person as written: a
    /// different surname, or a date of birth or sex both give and differ on. First names are
    /// not compared, because nicknames and aliases differ legitimately (Lou and Luis).
    /// </summary>
    private static bool Contradicts(CreateNameCommand request, Name match) =>
        MatchNormalizer.Name(request.LastOrBusinessName) != MatchNormalizer.Name(match.LastOrBusinessName)
        || (request.DateOfBirth.HasValue && match.DateOfBirth.HasValue && request.DateOfBirth.Value.Date != match.DateOfBirth.Value.Date)
        || (request.SexId.HasValue && match.SexId.HasValue && request.SexId != match.SexId);
}
