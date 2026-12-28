using System.Text.Json;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Settings;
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

        // The aggregate normalises and checks the entry; it is built before matching so the probe is
        // exactly what would be stored. It is not added to the context until the check passes.
        var item = await PropertyCreateGate.ProbeAsync(_dbContext, _tenantProvider, _currentUser, request.Details, cancellationToken);
        await PropertyItemRules.EnsureVehicleKeepsItemConsistentAsync(
            _dbContext, _tenantProvider, _currentUser, item.VehicleId, item.IsIdentifiable, item.AgencyId,
            linkOrSharingChanges: true, cancellationToken);

        var scored = await new PropertyMatchFinder(_dbContext).FindForItemAsync(item, excludeItemId: null, cancellationToken);
        var overridden = await PropertyCreateGate.CheckAsync(_dbContext, _directory, request, scored, agencyId, cancellationToken);

        _dbContext.PropertyItems.Add(item);
        if (overridden.Count > 0)
            _dbContext.AuditLogReadModels.Add(PropertyDuplicateOverrideAudit.Row(
                item.Id, item.Version, overridden.Select(m => new PropertyDuplicateOverrideAudit.Other(m.PropertyItemId, m.RecordNumber, m.Evidence.Select(e => e.Code).ToList())).ToList(),
                request.NotDuplicateReason, jurisdictionId, _tenantProvider.GetUserId()));

        await _dbContext.SaveChangesAsync(cancellationToken);

        return new CreatePropertyItemResult(
            item.Id,
            item.RecordNumber,
            await PropertyStolenNotices.WithNoticesAsync(_dbContext, _directory,
                scored.Take(PropertyMatchFinder.MaxCandidatesReturned).Select(PropertyMatchFinder.ToDto),
                _tenantProvider.GetAgencyId(), cancellationToken));
    }
}

/// <summary>Audit log values for a property item created past strong candidates.</summary>
public static class PropertyDuplicateOverrideAudit
{
    public const string EventType = "PropertyItemCreatedDespiteMatches";
    public const string ActionType = "CreatedDespiteMatches";
    public const string Message =
        "Property item created after the user confirmed it is not the same as the existing items it matched.";

    /// <summary>An item the new one was created past: its record, and the evidence as codes, never a number.</summary>
    internal sealed record Other(Guid PropertyItemId, long RecordNumber, IReadOnlyList<string> Evidence);

    /// <summary>
    /// Records that an item was created although the user was shown strong candidates: which ones, on
    /// what evidence (codes only, never a number) and the reason given. A shared record's history, so
    /// no agency on the row, as for names (an item that cannot be told apart never matches).
    /// </summary>
    internal static AuditLogReadModel Row(
        Guid itemId, long itemVersion, IReadOnlyList<Other> matches, string? reason, Guid jurisdictionId, Guid userId) =>
        AuditLogReadModel.Create(
            id: Guid.NewGuid(),
            eventId: Guid.NewGuid(),
            eventType: EventType,
            severity: "Information",
            occurredOnUtc: DateTime.UtcNow,
            jurisdictionId: jurisdictionId,
            aggregateId: itemId,
            aggregateVersion: itemVersion,
            recordType: "PropertyItem",
            actionType: ActionType,
            userId: userId == Guid.Empty ? null : userId,
            message: Message,
            payload: JsonSerializer.Serialize(new
            {
                PropertyItemId = itemId,
                Matches = matches.Select(m => new { m.PropertyItemId, m.RecordNumber, m.Evidence }).ToList(),
                Reason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim()
            }),
            agencyId: null);
}

/// <summary>
/// The steps of a property item's create that decide whether it may be made, apart from the handler so the save of a whole new
/// report (roadmap 4.13, entry by type, E21) asks the same question before anything is saved.
/// </summary>
internal static class PropertyCreateGate
{
    /// <summary>The item as the create would store it, checked and normalised; it is added to no context.</summary>
    /// <param name="resolveVehicle">Whether the vehicle the item names is looked up, as the create looks it up.</param>
    public static async Task<PropertyItem> ProbeAsync(
        IApplicationDbContext db, ITenantProvider tenantProvider, ICurrentUserContext currentUser, PropertyItemDetailsInput input,
        CancellationToken cancellationToken, bool resolveVehicle = true)
    {
        var details = input.ToDetails();
        await PropertyItemRules.EnsureNcicCodesAsync(db, tenantProvider, details, existing: null, cancellationToken);
        // Left out only for a vehicle the caller's own request is about to make, which no context holds yet.
        if (resolveVehicle)
            details = await PropertyItemRules.ResolveVehicleAsync(db, tenantProvider, currentUser, details, existing: null, cancellationToken);
        return new PropertyItem(tenantProvider.GetJurisdictionId(), tenantProvider.GetAgencyId(), details);
    }

    /// <summary>The agency's <c>PropertyDuplicateMatch</c> setting: Advise, Confirm or RequireReason.</summary>
    public static async Task<string> ModeAsync(IApplicationDbContext db, Guid agencyId, CancellationToken cancellationToken) =>
        (await AgencySettings.ReadAsync(db, agencyId, cancellationToken)).Effective(ConfigurationKeys.PropertyDuplicateMatch);

    /// <summary>
    /// D9: under Confirm or RequireReason, a strong or very strong candidate the user has not
    /// reviewed stops the create; so does a missing reason under RequireReason. Under Advise nothing
    /// stops it, but creating past a strong candidate is audited all the same. A candidate that has
    /// appeared since the user looked (another user's entry) is shown before anything is created.
    /// Returns the strong candidates created past, for the audit entry.
    /// </summary>
    public static async Task<IReadOnlyList<PropertyMatchCandidateDto>> CheckAsync(
        IApplicationDbContext db,
        ICaseAssigneeDirectory directory,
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

        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        var mode = settings.Effective(ConfigurationKeys.PropertyDuplicateMatch);
        if (mode == PropertyDuplicateMatchModes.Advise)
            return gated; // created at once, and audited as created past these matches

        // The candidates shown to stop the create carry the D10 notice, as every cross-reference does.
        gated = await PropertyStolenNotices.WithNoticesAsync(db, directory, gated, agencyId, cancellationToken);
        var reasonRequired = mode == PropertyDuplicateMatchModes.RequireReason;
        var reviewed = request.ReviewedMatchItemIds ?? [];
        if (gated.Any(m => !reviewed.Contains(m.PropertyItemId)))
            throw new PossibleDuplicatePropertyException(gated, reasonRequired, reasonMissing: false);

        if (reasonRequired && string.IsNullOrWhiteSpace(request.NotDuplicateReason))
            throw new PossibleDuplicatePropertyException(gated, reasonRequired, reasonMissing: true);

        return gated;
    }
}
