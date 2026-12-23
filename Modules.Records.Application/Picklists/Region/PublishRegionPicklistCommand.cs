using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Configurations.Commands;
using Modules.Records.Application.Configurations.Region;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Picklists.Region;

/// <summary>
/// Publishes a picklist of the region (roadmap 3.11, D31): keeps <paramref name="Items"/>, in their order, as the region's
/// list, then copies it into each active agency's own list, one save an agency (<see cref="CopyRegionPicklistCommand"/>). An
/// agency whose list could not be saved is named in the answer and stays marked on the region's page; publishing the same
/// list again finishes it and changes nothing elsewhere.
/// </summary>
/// <param name="Items">The whole list. An item published before may be switched off but not left out.</param>
/// <param name="Locked">Said each time, never assumed, as a region's setting's lock is.</param>
/// <param name="Edition">The <see cref="RegionPicklistDto.Edition"/> the list was edited from: refused when it has moved on.</param>
[RequiresPermission(Permissions.JurisdictionSettings)]
[Audited(AuditKind.Admin)]
public sealed record PublishRegionPicklistCommand(
    string PicklistType,
    // The change row names each item that changed, from and to.
    [property: AuditRedact(AuditMask.Omit)] IReadOnlyList<RegionPicklistEntry> Items,
    bool? Locked,
    int? Edition) : IRequest<RegionPicklistPublishedDto>;

/// <param name="Edition">The list's edition now.</param>
/// <param name="CopiedTo">The agencies whose list changed.</param>
/// <param name="NotCopiedTo">The agencies whose list could not be saved, for publishing again.</param>
public sealed record RegionPicklistPublishedDto(int Edition, IReadOnlyList<string> CopiedTo, IReadOnlyList<string> NotCopiedTo);

/// <summary>
/// Stops publishing a picklist (roadmap 3.11, D31): its lock is lifted, each agency gets back what the lock had put aside and
/// keeps every item it has, and a new agency starts from the product's defaults again. The region's list is kept for
/// publishing it again. Asked again, it finishes the agencies whose list could not be saved.
/// </summary>
[RequiresPermission(Permissions.JurisdictionSettings)]
[Audited(AuditKind.Admin)]
public sealed record WithdrawRegionPicklistCommand(string PicklistType, int? Edition) : IRequest<RegionPicklistPublishedDto>;

public sealed class PublishRegionPicklistValidator : AbstractValidator<PublishRegionPicklistCommand>
{
    public PublishRegionPicklistValidator()
    {
        RuleFor(x => x.PicklistType).IsPublishable();
        RuleFor(x => x.Items).AreAList();
        RuleFor(x => x.Locked).NotNull().WithMessage("Say whether the list is locked.");
        RuleFor(x => x.Edition).NotNull().WithMessage("Say which edition of the list was changed.");
    }
}

public sealed class WithdrawRegionPicklistValidator : AbstractValidator<WithdrawRegionPicklistCommand>
{
    public WithdrawRegionPicklistValidator()
    {
        RuleFor(x => x.PicklistType).IsPublishable();
        RuleFor(x => x.Edition).NotNull().WithMessage("Say which edition of the list is withdrawn.");
    }
}

/// <summary>What the region's picklist requests share about the lists and items they take.</summary>
internal static class RegionPicklistRules
{
    /// <summary>More than any list the product starts with, and few enough to copy into each agency in one save.</summary>
    public const int MaxItems = 500;

    public static IRuleBuilderOptions<T, string> IsPublishable<T>(this IRuleBuilder<T, string> rule) =>
        rule.Must(type => type is not null && RegionPicklists.Publishable.Contains(type))
            .WithMessage((_, type) => Domain.Common.PicklistTypes.All.Contains(type ?? "")
                ? $"{PicklistAdminMetadata.GetDisplayName(type!)} is an official code table, which no region changes."
                : $"{type} is not a picklist.");

    public static void AreAList<T>(this IRuleBuilder<T, IReadOnlyList<RegionPicklistEntry>> rule) =>
        rule.Custom((items, context) =>
        {
            if (items is null || items.Count == 0 || items.Any(i => i is null) || !items.Any(i => i.IsActive))
                context.AddFailure("The list needs at least one item that is switched on.");
            else if (items.Count > MaxItems)
                context.AddFailure($"The list can have at most {MaxItems} items.");
            else if (items.FirstOrDefault(i => string.IsNullOrWhiteSpace(i.Value) || i.Value.Length > PicklistItemRules.ValueMaxLength || i.Value != i.Value.Trim()) is not null)
                context.AddFailure($"Each item needs a code of at most {PicklistItemRules.ValueMaxLength} characters, with no space before or after it.");
            else if (items.FirstOrDefault(i => string.IsNullOrWhiteSpace(i.Label) || i.Label.Length > PicklistItemRules.LabelMaxLength || i.Label != i.Label.Trim()) is { } badLabel)
                context.AddFailure($"The item {badLabel.Value} needs a label of at most {PicklistItemRules.LabelMaxLength} characters, with no space before or after it.");
            else if (items.GroupBy(i => i.Value, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1) is { } twice)
                context.AddFailure($"The code {twice.Key} is in the list twice.");
        });
}

public sealed class PublishRegionPicklistHandler(
    IApplicationDbContext db, ITenantProvider tenant, IAgencyDirectory directory, IAuditIdentifierTokenizer tokenizer, ISender sender,
    ILogger<PublishRegionPicklistHandler> logger) : IRequestHandler<PublishRegionPicklistCommand, RegionPicklistPublishedDto>
{
    public async Task<RegionPicklistPublishedDto> Handle(PublishRegionPicklistCommand request, CancellationToken cancellationToken)
    {
        var jurisdictionId = RegionSettingWrites.RegionOf(tenant);
        var list = await RegionPicklistWrites.LoadAsync(db, jurisdictionId, request.PicklistType, request.Edition, cancellationToken);
        // One it had stopped publishing is compared with the list as it last was, which the row then gives the old values of.
        var (before, again) = (RegionList.LastOf(list), list is { IsDeleted: true });
        if (list is null)
            db.JurisdictionPicklists.Add(list = new JurisdictionPicklist(jurisdictionId, request.PicklistType));

        if (list.Publish(request.Items, request.Locked == true, tenant.GetUserId(), DateTime.UtcNow))
        {
            var own = await RegionPicklistWrites.OwnChoicesAsync(db, list, directory, cancellationToken);
            db.AuditLogReadModels.Add(RegionPicklistWrites.ChangeRow(list, before, RegionList.Of(list), own, tenant, tokenizer, again));
            await RegionPicklistWrites.SaveAsync(db, list, cancellationToken);
        }
        return await RegionPicklistWrites.CopyToAgenciesAsync(db, list, tenant, directory, sender, logger);
    }
}

public sealed class WithdrawRegionPicklistHandler(
    IApplicationDbContext db, ITenantProvider tenant, IAgencyDirectory directory, IAuditIdentifierTokenizer tokenizer, ISender sender,
    ILogger<WithdrawRegionPicklistHandler> logger) : IRequestHandler<WithdrawRegionPicklistCommand, RegionPicklistPublishedDto>
{
    public async Task<RegionPicklistPublishedDto> Handle(WithdrawRegionPicklistCommand request, CancellationToken cancellationToken)
    {
        var jurisdictionId = RegionSettingWrites.RegionOf(tenant);
        if (await RegionPicklistWrites.LoadAsync(db, jurisdictionId, request.PicklistType, request.Edition, cancellationToken) is not { } list)
            return new RegionPicklistPublishedDto(0, [], []);

        if (!list.IsDeleted)
        {
            var before = RegionList.Of(list);
            list.SoftDelete(tenant.GetUserId());
            var own = await RegionPicklistWrites.OwnChoicesAsync(db, list, directory, cancellationToken);
            db.AuditLogReadModels.Add(RegionPicklistWrites.ChangeRow(list, before, RegionList.None, own, tenant, tokenizer));
            await RegionPicklistWrites.SaveAsync(db, list, cancellationToken);
        }
        return await RegionPicklistWrites.CopyToAgenciesAsync(db, list, tenant, directory, sender, logger);
    }
}

/// <summary>The one path a region's picklist changes by, with the change row every agency of the region can read (D16).</summary>
internal static class RegionPicklistWrites
{
    public const string EventType = "RegionPicklistPublished";
    public const string NotCopiedEventType = "RegionPicklistNotCopied";

    /// <summary>The region's list to change, a withdrawn one included, or null when it never published one.</summary>
    public static async Task<JurisdictionPicklist?> LoadAsync(
        IApplicationDbContext db, Guid jurisdictionId, string picklistType, int? edition, CancellationToken cancellationToken)
    {
        var list = await db.JurisdictionPicklists.IgnoreQueryFilters([QueryFilterNames.SoftDelete]).Include(l => l.Items)
            .FirstOrDefaultAsync(l => l.JurisdictionId == jurisdictionId && l.PicklistType == picklistType, cancellationToken);
        return (list?.Edition ?? 0) == edition ? list : throw new DbUpdateConcurrencyException(ChangedMeanwhile);
    }

    private const string ChangedMeanwhile = "Someone else published this list since you opened it. Reload the page and make your changes again.";

    /// <summary>
    /// Two administrators publishing at once: the second's save meets the first's new row or its new version, nothing of it
    /// is kept, and the person is told so in words. Any other failure stays what it is. A request called off is called off
    /// before the save, never in it: what is saved has to be copied.
    /// </summary>
    public static async Task SaveAsync(IApplicationDbContext db, JurisdictionPicklist list, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            await db.SaveChangesAsync(CancellationToken.None);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            throw new DbUpdateConcurrencyException(ChangedMeanwhile, ex);
        }
        catch (DbUpdateException ex)
        {
            if (!await db.JurisdictionPicklists.AsNoTracking().AnyAsync(
                    l => l.JurisdictionId == list.JurisdictionId && l.PicklistType == list.PicklistType && l.Id != list.Id, cancellationToken))
                throw;
            throw new DbUpdateConcurrencyException(ChangedMeanwhile, ex);
        }
    }

    /// <summary>
    /// How many agencies' own choices the list, as it is about to be saved, puts out of use, and in how many some come back
    /// (D16): how many, never which, since every agency of the region reads the row.
    /// </summary>
    public static async Task<(int Stopped, int Resumed)> OwnChoicesAsync(
        IApplicationDbContext db, JurisdictionPicklist list, IAgencyDirectory directory, CancellationToken cancellationToken)
    {
        var agencies = await directory.ListActiveAsync(list.JurisdictionId, cancellationToken);
        var plans = await RegionPicklists.PlanAsync(
            db, list.JurisdictionId, [.. agencies.Select(a => a.Id)],
            new Dictionary<string, RegionList> { [list.PicklistType] = RegionList.Of(list) }, cancellationToken);
        return (plans.Values.Count(p => p.OwnStops), plans.Values.Count(p => p.OwnReturns));
    }

    /// <summary>
    /// Copies the list, as saved, into each active agency's own. One that can't be saved (an administrator there changed an
    /// item at the same moment) is named and passed over, whatever the reason: the others get theirs, and publishing again
    /// finishes it. Its own trail says so at once, since the region's row says the list was published to every agency. An
    /// administrator who closes the page calls none of it off: the list is the region's by now, and an agency left without it
    /// would have only the row that says it was published.
    /// </summary>
    public static async Task<RegionPicklistPublishedDto> CopyToAgenciesAsync(
        IApplicationDbContext db, JurisdictionPicklist list, ITenantProvider tenant, IAgencyDirectory directory, ISender sender, ILogger logger)
    {
        var (copied, failed) = (new List<string>(), new List<string>());
        foreach (var agency in await directory.ListActiveAsync(list.JurisdictionId, CancellationToken.None))
        {
            try
            {
                if (await sender.Send(new CopyRegionPicklistCommand(list.PicklistType, agency.Id), CancellationToken.None))
                    copied.Add(agency.Name);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "The region's {PicklistType} list was not copied to agency {AgencyId}.", list.PicklistType, agency.Id);
                failed.Add(agency.Name);
                db.AuditLogReadModels.Add(JurisdictionSettingChangeRows.Create(
                    list.JurisdictionId, list.Id, tenant,
                    eventType: NotCopiedEventType,
                    severity: "Warning",
                    message: $"The region's {PicklistAdminMetadata.GetDisplayName(list.PicklistType)} picklist could not be copied to this agency, "
                        + "whose list is as it was. The region's administrator was told, and "
                        + (list.IsDeleted ? "stopping its publication" : "publishing it") + " again finishes it.",
                    payload: new { list.PicklistType, list.Edition, Withdrawn = list.IsDeleted },
                    agencyId: agency.Id));
                await db.SaveChangesAsync(CancellationToken.None);
            }
        }
        return new RegionPicklistPublishedDto(list.Edition, copied, failed);
    }

    public static ReadModels.AuditLogReadModel ChangeRow(
        JurisdictionPicklist list, RegionList before, RegionList after, (int Stopped, int Resumed) own, ITenantProvider tenant,
        IAuditIdentifierTokenizer tokenizer, bool again = false)
    {
        string Kept(string text) => JurisdictionSettingChangeRows.Kept(text, tokenizer);
        var old = before.Items.ToDictionary(i => i.Value, StringComparer.OrdinalIgnoreCase);
        var withdrawn = after == RegionList.None;
        var added = after.Items.Where(i => !old.ContainsKey(i.Value)).ToList();
        var relabelled = after.Items.Where(i => old.GetValueOrDefault(i.Value) is { } was && was.Label != i.Label).ToList();
        var switched = after.Items.Where(i => old.GetValueOrDefault(i.Value) is { } was && was.IsActive != i.IsActive).ToList();
        var moved = after.Items.Count(i => old.GetValueOrDefault(i.Value) is { } was && was.SortOrder != i.SortOrder);

        var parts = new[]
        {
            Counted(added.Count, "added"), Counted(relabelled.Count, "relabelled"), Counted(switched.Count(i => i.IsActive), "switched on"),
            Counted(switched.Count(i => !i.IsActive), "switched off"), moved > 0 ? "the order changed" : null,
            before.Locked == after.Locked ? after.Locked ? "still locked" : null : after.Locked ? "locked" : "unlocked",
        }.OfType<string>().ToList();
        var name = PicklistAdminMetadata.GetDisplayName(list.PicklistType);
        return JurisdictionSettingChangeRows.Create(
            tenant.GetJurisdictionId(), list.Id, tenant,
            eventType: EventType,
            severity: "Warning",
            message: (withdrawn
                ? $"The region stopped publishing the {name} picklist{(before.Locked ? ", and its lock was lifted" : "")}. Each agency keeps its items."
                : $"Region picklist \"{name}\" published {(again ? "again " : "")}to the region's agencies{(parts.Count > 0 ? ": " + string.Join(", ", parts) : "")}.")
                + Agencies(own.Stopped, "put aside") + Agencies(own.Resumed, "back in use"),
            payload: new
            {
                list.PicklistType,
                list.Edition,
                Withdrawn = withdrawn,
                Again = again,
                WasLocked = before.Locked,
                after.Locked,
                Added = added.Select(i => new { i.Value, Label = Kept(i.Label), On = i.IsActive }),
                Relabelled = relabelled.Select(i => new { i.Value, From = Kept(old[i.Value].Label), To = Kept(i.Label) }),
                Switched = switched.Select(i => new { i.Value, On = i.IsActive }),
                Order = moved > 0 ? after.Items.Select(i => i.Value) : null,
                AgenciesOwnItemsStopped = own.Stopped,
                AgenciesOwnItemsResumed = own.Resumed,
            });
    }

    private static string Agencies(int agencies, string what) => agencies switch
    {
        0 => "",
        1 => $" Own items or wording {what} in one agency.",
        _ => $" Own items or wording {what} in {agencies} agencies.",
    };

    private static string? Counted(int items, string what) => items switch
    {
        0 => null,
        1 => $"1 item {what}",
        _ => $"{items} items {what}",
    };
}
