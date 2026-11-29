using System.Text.Json;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Matching;

namespace Modules.Records.Application.PropertyItems.Commands.CreatePropertyItem;

public sealed class CreatePropertyItemHandler : IRequestHandler<CreatePropertyItemCommand, CreatePropertyItemResult>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly ICaseAssigneeDirectory _directory;
    private readonly ICurrentUserContext _currentUser;

    public CreatePropertyItemHandler(
        IApplicationDbContext dbContext, ITenantProvider tenantProvider, ICaseAssigneeDirectory directory, ICurrentUserContext currentUser)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
        _directory = directory;
        _currentUser = currentUser;
    }

    public async Task<CreatePropertyItemResult> Handle(CreatePropertyItemCommand request, CancellationToken cancellationToken)
    {
        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        var agencyId = _tenantProvider.GetAgencyId();

        var details = request.Details.ToDetails();
        await PropertyItemRules.EnsureNcicCodesAsync(_dbContext, _tenantProvider, details, existing: null, cancellationToken);
        details = await PropertyItemRules.ResolveVehicleAsync(_dbContext, _tenantProvider, _currentUser, details, existing: null, cancellationToken);

        // The aggregate normalises and checks the entry; build it before matching so the probe is
        // exactly what would be stored. It is not added to the context until the check passes.
        var item = new PropertyItem(jurisdictionId, agencyId, details);
        await PropertyItemRules.EnsureVehicleKeepsItemConsistentAsync(
            _dbContext, _tenantProvider, _currentUser, item.VehicleId, item.IsIdentifiable, item.AgencyId,
            linkOrSharingChanges: true, cancellationToken);

        var scored = await new PropertyMatchFinder(_dbContext).FindForItemAsync(item, excludeItemId: null, cancellationToken);
        var overridden = await CheckForDuplicatesAsync(request, scored, agencyId, cancellationToken);

        _dbContext.PropertyItems.Add(item);
        if (overridden.Count > 0)
            AddDuplicateOverrideAudit(item, overridden, request.NotDuplicateReason, jurisdictionId);

        await _dbContext.SaveChangesAsync(cancellationToken);

        return new CreatePropertyItemResult(
            item.Id,
            item.RecordNumber,
            await PropertyStolenNotices.WithNoticesAsync(_dbContext, _directory,
                scored.Take(PropertyMatchFinder.MaxCandidatesReturned).Select(PropertyMatchFinder.ToDto),
                _tenantProvider.GetAgencyId(), cancellationToken));
    }

    /// <summary>
    /// D9: under Confirm or RequireReason, a strong or very strong candidate the user has not
    /// reviewed stops the create; so does a missing reason under RequireReason. Under Advise nothing
    /// stops it, but creating past a strong candidate is audited all the same. A candidate that has
    /// appeared since the user looked (another user's entry) is shown before anything is created.
    /// Returns the strong candidates created past, for the audit entry.
    /// </summary>
    private async Task<IReadOnlyList<PropertyMatchCandidateDto>> CheckForDuplicatesAsync(
        CreatePropertyItemCommand request,
        IReadOnlyList<ScoredPropertyCandidate> scored,
        Guid agencyId,
        CancellationToken cancellationToken)
    {
        var gated = scored
            .Where(s => s.Result.Strength >= MatchStrength.Strong)
            .Take(PropertyMatchFinder.MaxCandidatesReturned)
            .Select(PropertyMatchFinder.ToDto)
            .ToList();
        if (gated.Count == 0)
            return [];

        var setting = await _dbContext.AgencyConfigurations
            .AsNoTracking()
            .Where(c => c.AgencyId == agencyId && c.Key == ConfigurationKeys.PropertyDuplicateMatch)
            .Select(c => c.Value)
            .FirstOrDefaultAsync(cancellationToken);
        var mode = PropertyDuplicateMatchModes.Resolve(setting);
        if (mode == PropertyDuplicateMatchModes.Advise)
            return gated; // created at once, and audited as created past these matches

        // The candidates shown to stop the create carry the D10 notice, as every cross-reference does.
        gated = await PropertyStolenNotices.WithNoticesAsync(_dbContext, _directory, gated, agencyId, cancellationToken);
        var reasonRequired = mode == PropertyDuplicateMatchModes.RequireReason;
        var reviewed = request.ReviewedMatchItemIds ?? [];
        if (gated.Any(m => !reviewed.Contains(m.PropertyItemId)))
            throw new PossibleDuplicatePropertyException(gated, reasonRequired, reasonMissing: false);

        if (reasonRequired && string.IsNullOrWhiteSpace(request.NotDuplicateReason))
            throw new PossibleDuplicatePropertyException(gated, reasonRequired, reasonMissing: true);

        return gated;
    }

    /// <summary>
    /// Records that an item was created although the user was shown strong candidates: which ones, on
    /// what evidence (codes only, never a number) and the reason given. A shared record's history, so
    /// no agency on the row, as for names (an item that cannot be told apart never matches).
    /// </summary>
    private void AddDuplicateOverrideAudit(
        PropertyItem item, IReadOnlyList<PropertyMatchCandidateDto> matches, string? reason, Guid jurisdictionId)
    {
        var userId = _tenantProvider.GetUserId();
        _dbContext.AuditLogReadModels.Add(AuditLogReadModel.Create(
            id: Guid.NewGuid(),
            eventId: Guid.NewGuid(),
            eventType: PropertyDuplicateOverrideAudit.EventType,
            severity: "Information",
            occurredOnUtc: DateTime.UtcNow,
            jurisdictionId: jurisdictionId,
            aggregateId: item.Id,
            aggregateVersion: item.Version,
            recordType: "PropertyItem",
            actionType: PropertyDuplicateOverrideAudit.ActionType,
            userId: userId == Guid.Empty ? null : userId,
            message: PropertyDuplicateOverrideAudit.Message,
            payload: JsonSerializer.Serialize(new
            {
                PropertyItemId = item.Id,
                Matches = matches.Select(m => new
                {
                    m.PropertyItemId,
                    m.RecordNumber,
                    Evidence = m.Evidence.Select(e => e.Code).ToList()
                }).ToList(),
                Reason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim()
            }),
            agencyId: null));
    }
}

/// <summary>Audit log values for a property item created past strong candidates.</summary>
public static class PropertyDuplicateOverrideAudit
{
    public const string EventType = "PropertyItemCreatedDespiteMatches";
    public const string ActionType = "CreatedDespiteMatches";
    public const string Message =
        "Property item created after the user confirmed it is not the same as the existing items it matched.";
}
