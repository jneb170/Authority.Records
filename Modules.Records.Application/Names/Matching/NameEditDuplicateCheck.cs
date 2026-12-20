using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Names.Commands.CreateName;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Matching;

namespace Modules.Records.Application.Names.Matching;

/// <summary>
/// The duplicate check on create (<see cref="NameCreateDuplicateCheck"/>, issue #128) applied to an
/// edit that changes what a name is matched on, so that editing an existing record is not a way
/// around it. It runs only when the edit changes an identifier (driver licence number or state, SSN,
/// FBI number, SID) or the name, date of birth or sex, or an organization's premises or identifiers
/// (roadmap 1.13, D9), and with the same rules and agency settings as a create: the same identifier and
/// the same name blocks by default, the same SSN needs a reason, the same name and date of birth, or an
/// organization's same name or company-wide number at the same premises, needs confirming.
/// <para>
/// A match counts only when the edit makes it: when the record's stored values already matched that
/// name as strongly, the pair was there before the edit, and the duplicate review queue is where it is
/// worked. The record itself, and names merged into another record, are never candidates.
/// </para>
/// </summary>
internal sealed class NameEditDuplicateCheck
{
    private readonly IApplicationDbContext _db;
    private readonly ITenantProvider _tenantProvider;
    private readonly DateOnly _today;

    /// <param name="today">The agency's date, which an organization's premises row must not have ended before (D7).</param>
    public NameEditDuplicateCheck(IApplicationDbContext db, ITenantProvider tenantProvider, DateOnly today)
    {
        _db = db;
        _tenantProvider = tenantProvider;
        _today = today;
    }

    private NameMatchFinder Finder() => new(_db, today: _today);

    /// <summary>The record's profile as the index holds it now: its values before the edit. Null when the index has no entry for it.</summary>
    public Task<NameMatchProfile?> StoredProfileAsync(Guid jurisdictionId, Guid nameId, CancellationToken cancellationToken) =>
        Finder().ProfileOfAsync(jurisdictionId, nameId, cancellationToken);

    /// <summary>True when an edit from <paramref name="before"/> to <paramref name="after"/> changes a value the create check matches on.</summary>
    public static bool ChangesWhatIsMatched(NameMatchProfile? before, NameMatchProfile after)
    {
        if (before is null)
            return true;

        return before.NameType != after.NameType
               || before.IsUnidentified != after.IsUnidentified
               || MatchNormalizer.Name(before.LastOrBusinessName) != MatchNormalizer.Name(after.LastOrBusinessName)
               || MatchNormalizer.Name(before.FirstName) != MatchNormalizer.Name(after.FirstName)
               || before.DateOfBirth?.Date != after.DateOfBirth?.Date
               || before.SexId != after.SexId // a sex conflict lowers a match, so changing it can make one
               || MatchNormalizer.Identifier(before.DriversLicenseNumber) != MatchNormalizer.Identifier(after.DriversLicenseNumber)
               || before.DriversLicenseStateId != after.DriversLicenseStateId
               || MatchNormalizer.Digits(before.SocialSecurityNumber) != MatchNormalizer.Digits(after.SocialSecurityNumber)
               || MatchNormalizer.Identifier(before.FbiNumber) != MatchNormalizer.Identifier(after.FbiNumber)
               || !StateIdKeys(before).SetEquals(StateIdKeys(after))
               || (after.NameType == NameTypes.Business && ChangesWhatAnOrganizationIsMatchedOn(before, after));
    }

    /// <summary>
    /// An organization's own matching (roadmap 1.13, D9): its organization form, its premises (the primary and secondary
    /// location and the current premises rows) and its organization identifiers.
    /// </summary>
    private static bool ChangesWhatAnOrganizationIsMatchedOn(NameMatchProfile before, NameMatchProfile after) =>
        MatchNormalizer.OrganizationName(before.LastOrBusinessName) != MatchNormalizer.OrganizationName(after.LastOrBusinessName)
        || !PremisesOf(before).SetEquals(PremisesOf(after))
        || !OrganizationIdentifierKeys(before).SetEquals(OrganizationIdentifierKeys(after));

    private static HashSet<Guid> PremisesOf(NameMatchProfile profile) =>
        profile.LocationIds.Concat(profile.PremisesLocationIds).Where(id => id != Guid.Empty).ToHashSet();

    private static HashSet<(string Key, string Issuer)> OrganizationIdentifierKeys(NameMatchProfile profile) =>
        profile.OrganizationIdentifiers
            .Select(i => (Key: NameMatchKeyReadModel.OrganizationIdentifierKeyOf(i.TypeCode, i.Number), Issuer: MatchNormalizer.Identifier(i.IssuingAuthority)))
            .Where(k => k.Key is not null)
            .Select(k => (k.Key!, k.Issuer))
            .ToHashSet();

    /// <summary>
    /// Stops the edit with a <see cref="PossibleDuplicateNameException"/> while a match it makes has
    /// not been reviewed, lacks a reason the agency or the match asks for, or blocks outright. Returns
    /// the matches the user reviewed and saved past, for <see cref="AddOverrideAudit"/>; empty when the
    /// edit changes nothing that is matched on, or makes no match.
    /// </summary>
    public async Task<IReadOnlyList<NameCreateMatch>> CheckAsync(
        Guid jurisdictionId,
        Guid agencyId,
        Guid nameId,
        NameMatchProfile? before,
        NameMatchProfile after,
        IReadOnlyList<Guid>? reviewedMatchNameIds,
        string? notDuplicateReason,
        CancellationToken cancellationToken)
    {
        if (!ChangesWhatIsMatched(before, after))
            return [];

        var finder = Finder();
        var scored = await finder.FindAsync(jurisdictionId, after, excludeNameId: nameId, cancellationToken);
        if (scored.Count == 0)
            return [];

        string[] keys = [ConfigurationKeys.NameDuplicateIdentifierMatch, ConfigurationKeys.NameDuplicateStrongMatch];
        var settings = await _db.AgencyConfigurations
            .AsNoTracking()
            .Where(c => c.AgencyId == agencyId && keys.Contains(c.Key))
            .Select(c => new { c.Key, c.Value })
            .ToListAsync(cancellationToken);
        string? Setting(string key) => settings.FirstOrDefault(s => s.Key == key)?.Value;
        var identifierBlocks = NameDuplicateIdentifierModes.Blocks(Setting(ConfigurationKeys.NameDuplicateIdentifierMatch));
        var strongNeedsReason = NameDuplicateStrongMatchModes.RequiresReason(Setting(ConfigurationKeys.NameDuplicateStrongMatch));
        NameCreateMatchAction ActionFor(NameMatchResult result) =>
            NameCreateDuplicateCheck.ActionFor(result, identifierBlocks, strongNeedsReason);

        var already = new Dictionary<Guid, NameCreateMatchAction>();
        if (before is not null)
        {
            foreach (var s in await finder.FindAsync(jurisdictionId, before, excludeNameId: nameId, cancellationToken))
                already[s.Candidate.Id] = ActionFor(s.Result);
        }

        var gated = scored
            .Select(s => new NameCreateMatch(NameMatchCandidateDto.From(s.Candidate, s.Result), ActionFor(s.Result)))
            .Where(m => m.Action > already.GetValueOrDefault(m.Candidate.NameId, NameCreateMatchAction.None))
            .OrderByDescending(m => m.Action == NameCreateMatchAction.Block) // a blocking match first, then by score
            .Take(CreateNameHandler.MaxListedMatches)
            .ToList();
        if (gated.Count == 0)
            return [];

        if (gated.Any(m => m.Action == NameCreateMatchAction.Block))
            throw new PossibleDuplicateNameException(gated, reasonMissing: false, onEdit: true);

        // As on create: confirmation covers the candidates the user was shown.
        var reviewed = reviewedMatchNameIds ?? [];
        if (gated.Any(m => !reviewed.Contains(m.Candidate.NameId)))
            throw new PossibleDuplicateNameException(gated, reasonMissing: false, onEdit: true);

        if (gated.Any(m => m.Action == NameCreateMatchAction.ConfirmWithReason) && string.IsNullOrWhiteSpace(notDuplicateReason))
            throw new PossibleDuplicateNameException(gated, reasonMissing: true, onEdit: true);

        return gated;
    }

    /// <summary>
    /// Records that a name was saved although the edit made it match existing names: which ones, on
    /// what evidence (codes only, never the matched values) and the reason given.
    /// </summary>
    public void AddOverrideAudit(
        Guid jurisdictionId, Guid agencyId, Guid nameId, long version, IReadOnlyList<NameCreateMatch> matches, string? reason)
    {
        if (matches.Count == 0)
            return;

        var userId = _tenantProvider.GetUserId();
        _db.AuditLogReadModels.Add(AuditLogReadModel.Create(
            id: Guid.NewGuid(),
            eventId: Guid.NewGuid(),
            eventType: NameDuplicateEditOverrideAudit.EventType,
            severity: "Information",
            occurredOnUtc: DateTime.UtcNow,
            jurisdictionId: jurisdictionId,
            aggregateId: nameId,
            aggregateVersion: version,
            recordType: "Name",
            actionType: NameDuplicateEditOverrideAudit.ActionType,
            userId: userId == Guid.Empty ? null : userId,
            message: NameDuplicateEditOverrideAudit.Message,
            payload: JsonSerializer.Serialize(new
            {
                NameId = nameId,
                Matches = matches.Select(m => new
                {
                    m.Candidate.NameId,
                    m.Candidate.RecordNumber,
                    Action = m.Action.ToString(),
                    Evidence = m.Candidate.Evidence.Select(e => e.Code).ToList()
                }).ToList(),
                Reason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim()
            }),
            agencyId: agencyId));
    }

    /// <summary>A SID as the index compares it: number and issuer, upper-case letters and digits only.</summary>
    public static (string Number, string Issuer) StateIdKey(NameMatchStateId stateId) =>
        (MatchNormalizer.Identifier(stateId.Number), MatchNormalizer.Identifier(stateId.IssuingAuthority));

    /// <summary>The same profile with other SIDs.</summary>
    public static NameMatchProfile WithStateIds(NameMatchProfile p, IReadOnlyCollection<NameMatchStateId> stateIds) =>
        With(p, stateIds: stateIds);

    /// <summary>
    /// The same profile with other SIDs, premises rows (<see cref="NameMatchProfile.PremisesLocationIds"/>) or organization
    /// identifiers: each left null is kept.
    /// </summary>
    public static NameMatchProfile With(
        NameMatchProfile p,
        IReadOnlyCollection<NameMatchStateId>? stateIds = null,
        IReadOnlyCollection<Guid>? premisesLocationIds = null,
        IReadOnlyCollection<NameMatchOrganizationIdentifier>? organizationIdentifiers = null) => new()
    {
        NameType = p.NameType,
        LastOrBusinessName = p.LastOrBusinessName,
        FirstName = p.FirstName,
        DateOfBirth = p.DateOfBirth,
        SexId = p.SexId,
        DriversLicenseNumber = p.DriversLicenseNumber,
        DriversLicenseStateId = p.DriversLicenseStateId,
        FbiNumber = p.FbiNumber,
        SocialSecurityNumber = p.SocialSecurityNumber,
        Phones = p.Phones,
        LocationIds = p.LocationIds,
        IsUnidentified = p.IsUnidentified,
        Aliases = p.Aliases,
        AdditionalDatesOfBirth = p.AdditionalDatesOfBirth,
        StateIds = stateIds ?? p.StateIds,
        PremisesLocationIds = premisesLocationIds ?? p.PremisesLocationIds,
        OrganizationIdentifiers = organizationIdentifiers ?? p.OrganizationIdentifiers
    };

    /// <summary>
    /// A name's own fields as a profile, for when the index has no entry for it yet (a read-model
    /// rebuild in progress): its SIDs and other detail rows are left out.
    /// </summary>
    public static NameMatchProfile PrimaryProfileOf(Domain.Entities.Name n) => new()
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
            .ToList(),
        IsUnidentified = n.IsUnidentified
    };

    private static HashSet<(string Number, string Issuer)> StateIdKeys(NameMatchProfile profile) =>
        profile.StateIds
            .Select(StateIdKey)
            .Where(k => k.Number.Length > 0)
            .ToHashSet();
}

/// <summary>Audit log values for a name saved although the edit made it match existing names (issue #128).</summary>
public static class NameDuplicateEditOverrideAudit
{
    public const string EventType = "NameEditedDespiteMatches";
    public const string ActionType = "EditedDespiteMatches";
    public const string Message =
        "Name saved after the user confirmed it is not the same as the existing names the change made it match.";
}
