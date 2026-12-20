using System.Text.Json;
using FluentValidation;
using FluentValidation.Results;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Names.Matching;
using Modules.Records.Application.Names.Profile;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Matching;

namespace Modules.Records.Application.Names.Commands.CreateName;

public sealed class CreateNameHandler : IRequestHandler<CreateNameCommand, CreateNameResult>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly IModificationContext _modificationContext;
    private readonly IAgencyWallClock _agencyClock;

    public CreateNameHandler(
        IApplicationDbContext dbContext, ITenantProvider tenantProvider, IModificationContext modificationContext, IAgencyWallClock agencyClock)
    {
        _dbContext           = dbContext;
        _tenantProvider      = tenantProvider;
        _modificationContext = modificationContext;
        _agencyClock         = agencyClock;
    }

    public async Task<CreateNameResult> Handle(CreateNameCommand request, CancellationToken cancellationToken)
    {
        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        var agencyId       = _tenantProvider.GetAgencyId();

        var linked = await TryAutoLinkAsync(request, jurisdictionId, agencyId, cancellationToken);
        if (linked is not null)
            return linked;

        await EnsureOrganizationFieldsAsync(request, jurisdictionId, agencyId, cancellationToken);
        await EnsureIdentifierTypesAsync(request, cancellationToken);
        var overridden = await CheckForDuplicatesAsync(request, jurisdictionId, agencyId, cancellationToken);

        var name = new Name(
            jurisdictionId,
            agencyId,
            request.NameType,
            request.LastOrBusinessName,
            request.FirstName,
            request.MiddleName,
            request.SexId,
            request.RaceId,
            request.DateOfBirth,
            request.DriversLicenseNumber,
            request.DriversLicenseStateId,
            request.HeightInches,
            request.WeightLbs,
            request.HairColorId,
            request.EyeColorId,
            request.SuffixId,
            request.PlaceOfBirth,
            request.FbiNumber,
            request.LocalNumber,
            request.SocialSecurityNumber,
            request.IsCitizen,
            request.DeceasedDate,
            request.PrimaryPhone,
            request.PrimaryPhoneExtension,
            request.WorkPhone,
            request.WorkPhoneExtension,
            request.OtherPhone,
            request.OtherPhoneExtension,
            request.EthnicityId,
            request.SkinToneId,
            request.IsUnidentified,
            request.FingerprintClassification,
            request.ModusOperandi,
            request.OrganizationType);

        // An organization's premises are its primary location (roadmap 1.13, D7).
        if (request.PremisesLocationId is { } premises)
            name.SetLocations(premises, secondaryLocationId: null, _modificationContext);

        // Its identifiers (D8), as the identifier save adds them: the same type, number and issuer twice is one row.
        foreach (var identifier in request.Identifiers ?? [])
            name.AddIdentifier(identifier.IdentifierTypeId!.Value, identifier.Value!, identifier.IssuingAuthority, source: null, _modificationContext);

        _dbContext.Names.Add(name);

        if (overridden.Count > 0)
            AddDuplicateOverrideAudit(name, overridden, request.NotDuplicateReason, jurisdictionId, agencyId);

        await _dbContext.SaveChangesAsync(cancellationToken);

        return new CreateNameResult(name.RecordNumber, LinkedToExisting: false);
    }

    /// <summary>
    /// An organization's premises must be a location in this jurisdiction's index (roadmap 1.13, D7), and with
    /// <see cref="CreateNameCommand.CheckOrganizationFields"/> it must carry what the agency's
    /// <c>OrganizationRequiredFields</c> ask (D18). Refused as validation errors on the fields, all at once.
    /// </summary>
    private async Task EnsureOrganizationFieldsAsync(
        CreateNameCommand request, Guid jurisdictionId, Guid agencyId, CancellationToken cancellationToken)
    {
        if (request.NameType != NameTypes.Business)
            return;

        var failures = new List<ValidationFailure>();
        if (request.PremisesLocationId is { } premises
            && !await _dbContext.Locations.AnyAsync(l => l.Id == premises && l.JurisdictionId == jurisdictionId, cancellationToken))
            failures.Add(new ValidationFailure(nameof(CreateNameCommand.PremisesLocationId),
                "The premises chosen are not a location in your jurisdiction's Master Location Index."));

        if (request.CheckOrganizationFields)
        {
            var settings = await AgencySettings.ReadAsync(_dbContext, agencyId, cancellationToken);
            var required = OrganizationRequiredFields.FromSetting(settings.Effective(ConfigurationKeys.OrganizationRequiredFields));
            if (required.Contains(OrganizationRequiredFields.Type) && string.IsNullOrWhiteSpace(request.OrganizationType))
                failures.Add(new ValidationFailure(nameof(CreateNameCommand.OrganizationType),
                    "This agency requires an organization's type."));
            if (required.Contains(OrganizationRequiredFields.Premises) && request.PremisesLocationId is null)
                failures.Add(new ValidationFailure(nameof(CreateNameCommand.PremisesLocationId),
                    "This agency requires an organization's premises: the address where it operates."));
            if (required.Contains(OrganizationRequiredFields.Phone)
                && new[] { request.PrimaryPhone, request.WorkPhone, request.OtherPhone }.All(string.IsNullOrWhiteSpace))
                failures.Add(new ValidationFailure(nameof(CreateNameCommand.PrimaryPhone),
                    "This agency requires a phone number for an organization."));
        }

        if (failures.Count > 0)
            throw new ValidationException(failures);
    }

    /// <summary>
    /// Each identifier's type is an active item of the agency's identifier type picklist, never the Social Security type, and
    /// one an organization holds (D8), as the identifier save checks it.
    /// </summary>
    private async Task EnsureIdentifierTypesAsync(CreateNameCommand request, CancellationToken cancellationToken)
    {
        foreach (var typeId in (request.Identifiers ?? []).Select(i => i.IdentifierTypeId!.Value).Distinct())
        {
            await NameProfileRules.EnsurePicklistItemAsync(_dbContext, _tenantProvider, PicklistTypes.NameIdentifierType,
                typeId, unchangedItemId: null, "identifier type", cancellationToken);
            await NameProfileRules.EnsureNotSocialSecurityTypeAsync(_dbContext, typeId, cancellationToken);
            await NameProfileRules.EnsureIdentifierTypeFitsNameAsync(_dbContext, request.NameType, typeId, cancellationToken);
        }
    }

    /// <summary>The most candidates listed when a create is stopped.</summary>
    internal const int MaxListedMatches = 10;

    /// <summary>
    /// Duplicate check on create (issue #128): scores the index against the entry the way the
    /// possible-matches panel does, and stops the create with a
    /// <see cref="PossibleDuplicateNameException"/> while a strong match has not been reviewed,
    /// lacks a reason the agency asks for, or blocks outright (<see cref="NameCreateDuplicateCheck"/>).
    /// Returns the strong matches the user reviewed and created past, for the audit entry.
    /// </summary>
    private async Task<IReadOnlyList<NameCreateMatch>> CheckForDuplicatesAsync(
        CreateNameCommand request, Guid jurisdictionId, Guid agencyId, CancellationToken cancellationToken)
    {
        var isPerson = request.NameType == NameTypes.Person;
        var probe = new NameMatchProfile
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
                : await OrganizationMatchInputs.ProbeIdentifiersAsync(_dbContext, jurisdictionId, request.Identifiers, cancellationToken)
        };

        var scored = await new NameMatchFinder(_dbContext, today: DateOnly.FromDateTime(_agencyClock.Now))
            .FindAsync(jurisdictionId, probe, excludeNameId: null, cancellationToken);
        if (scored.Count == 0)
            return [];

        string[] keys = [ConfigurationKeys.NameDuplicateIdentifierMatch, ConfigurationKeys.NameDuplicateStrongMatch];
        var settings = await _dbContext.AgencyConfigurations
            .AsNoTracking()
            .Where(c => c.AgencyId == agencyId && keys.Contains(c.Key))
            .Select(c => new { c.Key, c.Value })
            .ToListAsync(cancellationToken);
        string? Setting(string key) => settings.FirstOrDefault(s => s.Key == key)?.Value;
        var identifierBlocks = NameDuplicateIdentifierModes.Blocks(Setting(ConfigurationKeys.NameDuplicateIdentifierMatch));
        var strongNeedsReason = NameDuplicateStrongMatchModes.RequiresReason(Setting(ConfigurationKeys.NameDuplicateStrongMatch));

        var gated = scored
            .Select(s => new NameCreateMatch(
                NameMatchCandidateDto.From(s.Candidate, s.Result),
                NameCreateDuplicateCheck.ActionFor(s.Result, identifierBlocks, strongNeedsReason)))
            .Where(m => m.Action != NameCreateMatchAction.None)
            .OrderByDescending(m => m.Action == NameCreateMatchAction.Block) // a blocking match first, then by score
            .Take(MaxListedMatches)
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
    /// Records that a name was created although the user was shown strong matches: which ones,
    /// on what evidence (codes only, never the matched values) and the reason given.
    /// </summary>
    private void AddDuplicateOverrideAudit(
        Name name, IReadOnlyList<NameCreateMatch> matches, string? reason, Guid jurisdictionId, Guid agencyId)
    {
        var userId = _tenantProvider.GetUserId();
        _dbContext.AuditLogReadModels.Add(AuditLogReadModel.Create(
            id: Guid.NewGuid(),
            eventId: Guid.NewGuid(),
            eventType: NameDuplicateOverrideAudit.EventType,
            severity: "Information",
            occurredOnUtc: DateTime.UtcNow,
            jurisdictionId: jurisdictionId,
            aggregateId: name.Id,
            aggregateVersion: name.Version,
            recordType: "Name",
            actionType: NameDuplicateOverrideAudit.ActionType,
            userId: userId == Guid.Empty ? null : userId,
            message: NameDuplicateOverrideAudit.Message,
            payload: JsonSerializer.Serialize(new
            {
                NameId = name.Id,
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

    /// <summary>
    /// Automatic linking (master indices specification, section 11). Off unless an administrator
    /// switches it on. When on, an identified person whose FBI number matches exactly one existing
    /// identified person is not created again: the existing record is returned and an audit entry
    /// records the link. No match, or more than one, creates the record as usual. So does a match
    /// whose surname, date of birth or sex contradicts what was entered: a mistyped FBI number
    /// must not swallow the entry, and the duplicate review queue will show the pair instead.
    /// The existing record is not modified, so nobody editing it is disturbed; the result lists
    /// the entered details it does not hold, which were not saved.
    /// </summary>
    private async Task<CreateNameResult?> TryAutoLinkAsync(
        CreateNameCommand request, Guid jurisdictionId, Guid agencyId, CancellationToken cancellationToken)
    {
        if (request.NameType != NameTypes.Person || request.IsUnidentified)
            return null;

        var fbiKey = MatchNormalizer.Identifier(request.FbiNumber);
        if (fbiKey.Length == 0)
            return null;

        var enabled = await _dbContext.JurisdictionConfigurations
            .AsNoTracking()
            .Where(c => c.JurisdictionId == jurisdictionId)
            .Select(c => c.AutoLinkNamesOnDefinitiveIdentifier)
            .FirstOrDefaultAsync(cancellationToken);
        if (!enabled)
            return null;

        var candidateIds = await _dbContext.NameMatchKeyReadModels
            .AsNoTracking()
            .Where(k => k.JurisdictionId == jurisdictionId && k.FbiNumberKey == fbiKey)
            .Select(k => k.NameId)
            .Distinct()
            .ToListAsync(cancellationToken);
        if (candidateIds.Count == 0)
            return null;

        // The read model can hold keys for names since deleted; the Names filter removes them.
        var matches = await _dbContext.Names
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
        if (Contradicts(request, match))
            return null;

        var (fields, values) = DetailsNotHeld(request, match);
        var userId = _tenantProvider.GetUserId();
        Guid? actor = userId == Guid.Empty ? null : userId;

        // The FBI number itself stays out of the payload, as other identifiers do (rule 12).
        // The fields held for review are named, never their values.
        _dbContext.AuditLogReadModels.Add(AuditLogReadModel.Create(
            id: Guid.NewGuid(),
            eventId: Guid.NewGuid(),
            eventType: NameAutoLinkAudit.EventType,
            severity: "Information",
            occurredOnUtc: DateTime.UtcNow,
            jurisdictionId: jurisdictionId,
            aggregateId: match.Id,
            aggregateVersion: match.Version,
            recordType: "Name",
            actionType: NameAutoLinkAudit.ActionType,
            userId: actor,
            message: NameAutoLinkAudit.Message,
            payload: JsonSerializer.Serialize(new { NameId = match.Id, MatchedOn = "FbiNumber", DetailsProposed = fields }),
            agencyId: agencyId));

        // What the record does not hold is kept as a proposal on it, for someone who can edit
        // the record to copy in or dismiss. The record itself is not touched.
        if (fields.Count > 0)
            _dbContext.NameProposedUpdates.Add(NameProposedUpdate.FromAutoLink(
                jurisdictionId, match.Id, agencyId, actor, fields, values, DateTime.UtcNow));

        await _dbContext.SaveChangesAsync(cancellationToken);

        return new CreateNameResult(match.RecordNumber, LinkedToExisting: true, fields);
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

    /// <summary>
    /// The fields the entry filled in that the matched record does not hold with the same value,
    /// by display name in form order, and those entered values. A phone is proposed with its
    /// extension as one field.
    /// </summary>
    private static (IReadOnlyList<string> Fields, NameProposedValues Values) DetailsNotHeld(CreateNameCommand r, Name m)
    {
        var fields = new List<string>();
        var v = new NameProposedValues();
        static string Plain(string? value) => (value ?? string.Empty).Trim().ToUpperInvariant();
        bool Text(string label, string? entered, string? held, Func<string?, string> key)
        {
            var e = key(entered);
            if (e.Length == 0 || e == key(held)) return false;
            fields.Add(label);
            return true;
        }
        bool Value<T>(string label, T? entered, T? held) where T : struct
        {
            if (!entered.HasValue || entered.Equals(held)) return false;
            fields.Add(label);
            return true;
        }

        if (Text("First name", r.FirstName, m.FirstName, Plain)) v = v with { FirstName = r.FirstName!.Trim() };
        if (Text("Middle name", r.MiddleName, m.MiddleName, Plain)) v = v with { MiddleName = r.MiddleName!.Trim() };
        if (Value("Suffix", r.SuffixId, m.SuffixId)) v = v with { SuffixId = r.SuffixId };
        if (Value("Sex", r.SexId, m.SexId)) v = v with { SexId = r.SexId };
        if (Value("Race", r.RaceId, m.RaceId)) v = v with { RaceId = r.RaceId };
        if (Value("Ethnicity", r.EthnicityId, m.EthnicityId)) v = v with { EthnicityId = r.EthnicityId };
        if (Value("Date of birth", r.DateOfBirth?.Date, m.DateOfBirth?.Date)) v = v with { DateOfBirth = r.DateOfBirth!.Value.Date };
        if (Text("Place of birth", r.PlaceOfBirth, m.PlaceOfBirth, Plain)) v = v with { PlaceOfBirth = r.PlaceOfBirth!.Trim() };
        if (Value("Height", r.HeightInches, m.HeightInches)) v = v with { HeightInches = r.HeightInches };
        if (Value("Weight", r.WeightLbs, m.WeightLbs)) v = v with { WeightLbs = r.WeightLbs };
        if (Value("Hair color", r.HairColorId, m.HairColorId)) v = v with { HairColorId = r.HairColorId };
        if (Value("Eye color", r.EyeColorId, m.EyeColorId)) v = v with { EyeColorId = r.EyeColorId };
        if (Value("Skin tone", r.SkinToneId, m.SkinToneId)) v = v with { SkinToneId = r.SkinToneId };
        if (Text("Driver's license number", r.DriversLicenseNumber, m.DriversLicenseNumber, MatchNormalizer.Identifier))
            v = v with { DriversLicenseNumber = r.DriversLicenseNumber!.Trim() };
        if (Value("Driver's license state", r.DriversLicenseStateId, m.DriversLicenseStateId)) v = v with { DriversLicenseStateId = r.DriversLicenseStateId };
        if (Text("Social Security number", r.SocialSecurityNumber, m.SocialSecurityNumber, MatchNormalizer.Digits))
            v = v with { SocialSecurityNumber = r.SocialSecurityNumber!.Trim() };
        if (Text("Local number", r.LocalNumber, m.LocalNumber, MatchNormalizer.Identifier)) v = v with { LocalNumber = r.LocalNumber!.Trim() };
        if (Text("Primary phone", Join(r.PrimaryPhone, r.PrimaryPhoneExtension), Join(m.PrimaryPhone, m.PrimaryPhoneExtension), MatchNormalizer.Digits))
            v = v with { PrimaryPhone = r.PrimaryPhone, PrimaryPhoneExtension = r.PrimaryPhoneExtension };
        if (Text("Work phone", Join(r.WorkPhone, r.WorkPhoneExtension), Join(m.WorkPhone, m.WorkPhoneExtension), MatchNormalizer.Digits))
            v = v with { WorkPhone = r.WorkPhone, WorkPhoneExtension = r.WorkPhoneExtension };
        if (Text("Other phone", Join(r.OtherPhone, r.OtherPhoneExtension), Join(m.OtherPhone, m.OtherPhoneExtension), MatchNormalizer.Digits))
            v = v with { OtherPhone = r.OtherPhone, OtherPhoneExtension = r.OtherPhoneExtension };
        if (Value("Date of death", r.DeceasedDate?.Date, m.DeceasedDate?.Date)) v = v with { DeceasedDate = r.DeceasedDate!.Value.Date };
        if (r.IsCitizen && !m.IsCitizen) { fields.Add("Citizen"); v = v with { IsCitizen = true }; }
        if (Text("Fingerprint classification", r.FingerprintClassification, m.FingerprintClassification, Plain))
            v = v with { FingerprintClassification = r.FingerprintClassification!.Trim() };
        if (Text("Modus operandi", r.ModusOperandi, m.ModusOperandi, Plain)) v = v with { ModusOperandi = r.ModusOperandi!.Trim() };

        return (fields, v);
    }

    private static string? Join(string? number, string? extension) =>
        string.IsNullOrWhiteSpace(extension) ? number : $"{number} x{extension}";
}

/// <summary>Audit log values for a name created although strong matches were shown (issue #128).</summary>
public static class NameDuplicateOverrideAudit
{
    public const string EventType = "NameCreatedDespiteMatches";
    public const string ActionType = "CreatedDespiteMatches";
    public const string Message =
        "Name created after the user confirmed it is not the same as the existing names it matched.";
}

/// <summary>Audit log values for an automatic link made on name entry.</summary>
public static class NameAutoLinkAudit
{
    public const string EventType = "NameAutoLinked";
    public const string ActionType = "AutoLinked";
    public const string Message =
        "New name entry linked automatically to this existing name on an exact FBI number match; no duplicate was created.";
}
