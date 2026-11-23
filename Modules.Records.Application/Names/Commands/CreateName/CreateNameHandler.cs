using System.Text.Json;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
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

    public CreateNameHandler(IApplicationDbContext dbContext, ITenantProvider tenantProvider)
    {
        _dbContext      = dbContext;
        _tenantProvider = tenantProvider;
    }

    public async Task<CreateNameResult> Handle(CreateNameCommand request, CancellationToken cancellationToken)
    {
        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        var agencyId       = _tenantProvider.GetAgencyId();

        var linked = await TryAutoLinkAsync(request, jurisdictionId, agencyId, cancellationToken);
        if (linked is not null)
            return linked;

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
            request.ModusOperandi);

        _dbContext.Names.Add(name);
        await _dbContext.SaveChangesAsync(cancellationToken);

        return new CreateNameResult(name.RecordNumber, LinkedToExisting: false);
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
        if (Value("Hair colour", r.HairColorId, m.HairColorId)) v = v with { HairColorId = r.HairColorId };
        if (Value("Eye colour", r.EyeColorId, m.EyeColorId)) v = v with { EyeColorId = r.EyeColorId };
        if (Value("Skin tone", r.SkinToneId, m.SkinToneId)) v = v with { SkinToneId = r.SkinToneId };
        if (Text("Driver's licence number", r.DriversLicenseNumber, m.DriversLicenseNumber, MatchNormalizer.Identifier))
            v = v with { DriversLicenseNumber = r.DriversLicenseNumber!.Trim() };
        if (Value("Driver's licence state", r.DriversLicenseStateId, m.DriversLicenseStateId)) v = v with { DriversLicenseStateId = r.DriversLicenseStateId };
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

/// <summary>Audit log values for an automatic link made on name entry.</summary>
public static class NameAutoLinkAudit
{
    public const string EventType = "NameAutoLinked";
    public const string ActionType = "AutoLinked";
    public const string Message =
        "New name entry linked automatically to this existing name on an exact FBI number match; no duplicate was created.";
}
