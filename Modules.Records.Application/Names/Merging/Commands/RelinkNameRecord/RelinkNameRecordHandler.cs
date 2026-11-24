using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Application.Incidents.Nibrs;
using Modules.Records.Application.Involvements;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Names.Merging.Commands.RelinkNameRecord;

public sealed class RelinkNameRecordHandler : IRequestHandler<RelinkNameRecordCommand, RelinkNameRecordResult>
{
    private readonly IApplicationDbContext _db;
    private readonly ITenantProvider _tenantProvider;

    public RelinkNameRecordHandler(IApplicationDbContext db, ITenantProvider tenantProvider)
    {
        _db = db;
        _tenantProvider = tenantProvider;
    }

    public async Task<RelinkNameRecordResult> Handle(RelinkNameRecordCommand request, CancellationToken cancellationToken)
    {
        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        var userId = _tenantProvider.GetUserId();
        var reason = request.Reason.Trim();
        var lockTimeout = await LockTimeoutResolver.ResolveAsync(_db, _tenantProvider.GetAgencyId(), cancellationToken);

        // A retired target resolves to the record it was merged into.
        var target = await ActiveNames.FindAsync(_db, request.ToNameId, jurisdictionId, cancellationToken)
            ?? throw new DomainException("name.link.target", "The name to move the record to was not found.");
        if (target.Id == request.FromNameId)
            throw new DomainException("name.link.same", "That record already points at that name.");

        // The agency filter stays on: a reviewer moves their own agency's records only.
        switch (request.RecordType)
        {
            case NameLinkRecordTypes.Arrest:
                var arrest = await _db.Arrests.FirstOrDefaultAsync(a => a.Id == request.RecordId, cancellationToken)
                    ?? throw NotFound();
                arrest.MoveNameLink(request.FromNameId, target.Id, null, reason, userId, lockTimeout);
                await _db.SaveChangesAsync(cancellationToken);
                break;

            case NameLinkRecordTypes.Citation:
                var citation = await _db.Citations.FirstOrDefaultAsync(c => c.Id == request.RecordId, cancellationToken)
                    ?? throw NotFound();
                citation.MoveDefendantLink(request.FromNameId, target.Id, null, reason, userId, lockTimeout);
                await _db.SaveChangesAsync(cancellationToken);
                break;

            case NameLinkRecordTypes.CaseFiling:
                var filing = await _db.CaseFilings.FirstOrDefaultAsync(f => f.Id == request.RecordId, cancellationToken)
                    ?? throw NotFound();
                filing.MoveDefendantLink(request.FromNameId, target.Id, null, reason, userId);
                await _db.SaveChangesAsync(cancellationToken);
                break;

            case NameLinkRecordTypes.Involvement:
                var involvement = await _db.NameInvolvements.FirstOrDefaultAsync(i => i.Id == request.RecordId, cancellationToken)
                    ?? throw NotFound();
                // Refuses a voided incident, as any change to its involvements is refused.
                await InvolvementRules.ResolveWritableOwnerAgencyAsync(_db, involvement.OwnerType, involvement.OwnerId, cancellationToken);
                if (await InvolvementRules.ExistsAsync(_db, MasterIndexTypes.Name, involvement.OwnerType, involvement.OwnerId,
                        target.Id, involvement.RoleId, cancellationToken))
                    throw new DomainException("name.link.duplicate", "The report already lists that name in this role.");
                involvement.MoveToName(request.FromNameId, target.Id, null, reason, userId);
                await InvolvementRules.SaveAsync(_db, cancellationToken);
                break;

            case NameLinkRecordTypes.IncidentVictim:
                var victimIncident = await _db.Incidents
                    .FirstOrDefaultAsync(i => i.Victims.Any(v => v.Id == request.RecordId), cancellationToken)
                    ?? throw NotFound();
                var (victimFrom, victimTo) = await NibrsDescriptorsAsync(victimIncident, request.FromNameId, target, allowInfantCodes: true, cancellationToken);
                victimIncident.MoveVictimNameLink(request.RecordId, request.FromNameId, target.Id, victimFrom, victimTo, reason, userId, lockTimeout);
                await _db.SaveChangesAsync(cancellationToken);
                break;

            case NameLinkRecordTypes.IncidentOffender:
                var offenderIncident = await _db.Incidents
                    .FirstOrDefaultAsync(i => i.Offenders.Any(o => o.Id == request.RecordId), cancellationToken)
                    ?? throw NotFound();
                var (offenderFrom, offenderTo) = await NibrsDescriptorsAsync(offenderIncident, request.FromNameId, target, allowInfantCodes: false, cancellationToken);
                offenderIncident.MoveOffenderNameLink(request.RecordId, request.FromNameId, target.Id, offenderFrom, offenderTo, reason, userId, lockTimeout);
                await _db.SaveChangesAsync(cancellationToken);
                break;

            default:
                throw new DomainException("name.link.type", "That kind of record cannot be moved to another name.");
        }

        return new RelinkNameRecordResult(target.RecordNumber);
    }

    /// <summary>
    /// The previous and the new person's descriptors on the incident date, so the move can replace
    /// what was prefilled from the wrong person. Only a person can be a linked victim or offender.
    /// </summary>
    private async Task<(NibrsNameDescriptors? From, NibrsNameDescriptors To)> NibrsDescriptorsAsync(
        Incident incident, Guid fromNameId, Name target, bool allowInfantCodes, CancellationToken cancellationToken)
    {
        if (target.NameType != NameTypes.Person)
            throw new DomainException("name.link.person", "Only a person can be linked as a NIBRS victim or offender.");

        var incidentDate = await IncidentNibrsSupport.IncidentLocalDateAsync(_db, incident, cancellationToken);
        var to = await IncidentNibrsSupport.ReadNameAsync(_db, target.Id, incidentDate, allowInfantCodes, cancellationToken);
        NibrsNameDescriptors? from;
        try
        {
            from = await IncidentNibrsSupport.ReadNameAsync(_db, fromNameId, incidentDate, allowInfantCodes, cancellationToken);
        }
        catch (InvalidOperationException)
        {
            // The previous name is gone from the index: only blank descriptors are filled.
            from = null;
        }

        return (from, to);
    }

    private static DomainException NotFound() =>
        new("name.link.not-found", "That record was not found in your agency.");
}
