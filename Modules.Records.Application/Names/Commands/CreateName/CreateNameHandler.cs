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
    /// records the link. No match, or more than one, creates the record as usual. The existing
    /// record is not modified, so nobody editing it is disturbed.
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
                        && !n.IsUnidentified)
            .Select(n => new { n.Id, n.RecordNumber, n.Version })
            .Take(2)
            .ToListAsync(cancellationToken);
        if (matches.Count != 1)
            return null;

        var match = matches[0];
        var userId = _tenantProvider.GetUserId();

        // The FBI number itself stays out of the payload, as other identifiers do (rule 12).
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
            userId: userId == Guid.Empty ? null : userId,
            message: NameAutoLinkAudit.Message,
            payload: JsonSerializer.Serialize(new { NameId = match.Id, MatchedOn = "FbiNumber" }),
            agencyId: agencyId));
        await _dbContext.SaveChangesAsync(cancellationToken);

        return new CreateNameResult(match.RecordNumber, LinkedToExisting: true);
    }
}

/// <summary>Audit log values for an automatic link made on name entry.</summary>
public static class NameAutoLinkAudit
{
    public const string EventType = "NameAutoLinked";
    public const string ActionType = "AutoLinked";
    public const string Message =
        "New name entry linked automatically to this existing name on an exact FBI number match; no duplicate was created.";
}
