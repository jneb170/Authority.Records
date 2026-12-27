using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Configurations;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Charges.SearchEntries;

/// <summary>
/// Adds a shorthand of the agency's own: words its officers type, and the codes or statute sections they find (post-MVP item
/// 11). With the words of a supplied shorthand it replaces that one, and with <paramref name="IsEnabled"/> false and nothing
/// to find it only switches the supplied one off. One line per words: a second is refused, and the line is changed instead.
/// </summary>
/// <param name="Finds">Up to ten, each a state code ("22990011", Texas) or a statute code and section ("PC 30.04").</param>
[RequiresPermission(Permissions.AdminCharges)]
[Audited(AuditKind.Admin)]
public sealed record AddChargeShorthandCommand(string Words, IReadOnlyList<string>? Finds, bool IsEnabled = true) : IRequest<Guid>;

/// <summary>Changes what one of the agency's shorthand lines finds, or switches it on or off. Its words stay: another word is another line.</summary>
[RequiresPermission(Permissions.AdminCharges)]
[Audited(AuditKind.Admin, Subject = AuditSubjects.ChargeSearchEntry, SubjectKey = nameof(EntryId))]
public sealed record UpdateChargeShorthandCommand(Guid EntryId, IReadOnlyList<string>? Finds, bool IsEnabled) : IRequest;

/// <summary>
/// Removes one of the agency's lines: a shorthand of its own is gone, a supplied one it changed or switched off is back as
/// supplied, and a charge it moved up returns to its place by use and the starting order.
/// </summary>
[RequiresPermission(Permissions.AdminCharges)]
[Audited(AuditKind.Admin, Subject = AuditSubjects.ChargeSearchEntry, SubjectKey = nameof(EntryId))]
public sealed record RemoveChargeSearchEntryCommand(Guid EntryId) : IRequest;

/// <summary>What a shorthand's meaning must be, wherever it comes from: the screen, the API or a configuration file.</summary>
internal static class ChargeShorthandRules
{
    public const string WordsMessage = "Enter the words officers type, at most 60 characters.";

    public static bool ValidWords(string? words) =>
        ChargeShorthand.Normalize(words).Length > 0 && (words ?? string.Empty).Trim().Length <= ChargeShorthand.MaxWordsLength;

    /// <summary>The first thing wrong with <paramref name="finds"/>, or null. Every state's agencies read it: no statute of one state in it.</summary>
    public static string? Problem(IReadOnlyList<string>? finds, bool isEnabled)
    {
        var list = finds ?? [];
        if (list.Count > ChargeShorthand.MaxFinds)
            return $"A shorthand finds at most {ChargeShorthand.MaxFinds} codes or sections.";
        if (isEnabled && list.Count == 0)
            return "Enter what the words find: a statute code and its section as your charges cite it, or a code from the state's charge list where it has one.";
        foreach (var find in list)
        {
            if (!ChargeTarget.TryParse(find, out _))
                return $"\"{Shown(find)}\" is not a statute code and its section, or a code from the state's charge list where it has one.";
        }
        return null;
    }

    /// <summary>The targets of <paramref name="finds"/>. A state code is taken only where the state publishes a code list.</summary>
    public static IReadOnlyList<ChargeTarget> Targets(IReadOnlyList<string>? finds, StateProfile state)
    {
        var targets = new List<ChargeTarget>();
        foreach (var find in finds ?? [])
        {
            if (!ChargeTarget.TryParse(find, out var target))
                throw new InvalidOperationException($"\"{Shown(find)}\" is not a statute code and section or a state code.");
            if (target.IsStateCode && !state.HasDpsOffenseCodeList)
                throw new InvalidOperationException(
                    $"{state.Name} publishes no list of offense codes here: name the charge by its statute code and section.");
            targets.Add(target);
        }
        return targets;
    }

    private static string Shown(string? find) => (find ?? string.Empty).Trim() is { Length: > 40 } text ? text[..40] + "…" : (find ?? string.Empty).Trim();
}

public sealed class AddChargeShorthandCommandValidator : AbstractValidator<AddChargeShorthandCommand>
{
    public AddChargeShorthandCommandValidator()
    {
        RuleFor(c => c.Words).Must(ChargeShorthandRules.ValidWords).WithMessage(ChargeShorthandRules.WordsMessage);
        RuleFor(c => c.Finds).Custom((finds, context) =>
        {
            if (ChargeShorthandRules.Problem(finds, context.InstanceToValidate.IsEnabled) is { } problem)
                context.AddFailure(nameof(AddChargeShorthandCommand.Finds), problem);
        });
    }
}

public sealed class UpdateChargeShorthandCommandValidator : AbstractValidator<UpdateChargeShorthandCommand>
{
    public UpdateChargeShorthandCommandValidator()
    {
        RuleFor(c => c.EntryId).NotEmpty();
        RuleFor(c => c.Finds).Custom((finds, context) =>
        {
            if (ChargeShorthandRules.Problem(finds, context.InstanceToValidate.IsEnabled) is { } problem)
                context.AddFailure(nameof(UpdateChargeShorthandCommand.Finds), problem);
        });
    }
}

public sealed class RemoveChargeSearchEntryCommandValidator : AbstractValidator<RemoveChargeSearchEntryCommand>
{
    public RemoveChargeSearchEntryCommandValidator() => RuleFor(c => c.EntryId).NotEmpty();
}

public sealed class AddChargeShorthandHandler(
    IApplicationDbContext db, ITenantProvider tenant, IAuditIdentifierTokenizer tokenizer, TimeProvider? clock = null)
    : IRequestHandler<AddChargeShorthandCommand, Guid>
{
    public async Task<Guid> Handle(AddChargeShorthandCommand request, CancellationToken cancellationToken)
    {
        var agencyId = tenant.GetAgencyId();
        var state = (await AgencyStateSettings.GetAsync(db, agencyId, cancellationToken)).State;
        var targets = ChargeShorthandRules.Targets(request.Finds, state);
        var key = ChargeShorthand.Normalize(request.Words);

        var lines = await db.ChargeSearchEntries
            .Where(e => e.AgencyId == agencyId && e.Kind == ChargeSearchEntryKind.Shorthand)
            .Select(e => e.Key)
            .ToListAsync(cancellationToken);
        var alreadyThere = $"The agency already has a line for \"{request.Words.Trim()}\". Change that line instead.";
        if (lines.Contains(key, StringComparer.Ordinal))
            throw new InvalidOperationException(alreadyThere);
        if (lines.Count >= ChargeSearchEntry.MaxShorthands)
            throw new InvalidOperationException($"An agency keeps at most {ChargeSearchEntry.MaxShorthands} shorthand lines. Remove one first.");
        // Switching off is for a supplied shorthand: one of the agency's own that finds nothing is simply not added.
        if (!request.IsEnabled && targets.Count == 0 && state.ChargeSearch.Find(key) is null)
            throw new InvalidOperationException("Only a supplied shorthand can be switched off without a meaning of its own.");

        var entry = ChargeSearchEntry.Shorthand(
            tenant.GetJurisdictionId(), agencyId, request.Words, targets, request.IsEnabled, (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime);
        db.ChargeSearchEntries.Add(entry);
        db.AuditLogReadModels.Add(new ChargeSearchChangeRows(tenant, tokenizer).Added(entry));
        await ChargeSearchSaves.SaveNewAsync(db, entry, alreadyThere, cancellationToken);
        return entry.Id;
    }
}

public sealed class UpdateChargeShorthandHandler(
    IApplicationDbContext db, ITenantProvider tenant, IAuditIdentifierTokenizer tokenizer, TimeProvider? clock = null)
    : IRequestHandler<UpdateChargeShorthandCommand>
{
    public async Task Handle(UpdateChargeShorthandCommand request, CancellationToken cancellationToken)
    {
        var agencyId = tenant.GetAgencyId();
        var entry = await db.ChargeSearchEntries.FirstOrDefaultAsync(
                e => e.Id == request.EntryId && e.AgencyId == agencyId && e.Kind == ChargeSearchEntryKind.Shorthand, cancellationToken)
            ?? throw new InvalidOperationException(ChargeSearchEntries.NotFound);
        var state = (await AgencyStateSettings.GetAsync(db, agencyId, cancellationToken)).State;
        var targets = ChargeShorthandRules.Targets(request.Finds, state);
        if (!request.IsEnabled && targets.Count == 0 && state.ChargeSearch.Find(entry.Key) is null)
            throw new InvalidOperationException("Only a supplied shorthand can be switched off without a meaning of its own.");

        // Saved as it already is: nothing changed, so nothing is written of it but the request's own row.
        if (entry.IsEnabled == request.IsEnabled && entry.FindList.SequenceEqual(targets.Distinct()))
            return;

        var before = ChargeSearchChangeRows.Before.Of(entry);
        entry.SetShorthand(targets, request.IsEnabled, (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime);
        db.AuditLogReadModels.Add(new ChargeSearchChangeRows(tenant, tokenizer).Changed(entry, before));
        await db.SaveChangesAsync(cancellationToken);
    }
}

public sealed class RemoveChargeSearchEntryHandler(
    IApplicationDbContext db, ITenantProvider tenant, IAuditIdentifierTokenizer tokenizer, TimeProvider? clock = null)
    : IRequestHandler<RemoveChargeSearchEntryCommand>
{
    public async Task Handle(RemoveChargeSearchEntryCommand request, CancellationToken cancellationToken)
    {
        var agencyId = tenant.GetAgencyId();
        var entry = await db.ChargeSearchEntries.FirstOrDefaultAsync(e => e.Id == request.EntryId && e.AgencyId == agencyId, cancellationToken)
            ?? throw new InvalidOperationException(ChargeSearchEntries.NotFound);
        db.ChargeSearchEntries.Remove(entry);
        db.AuditLogReadModels.Add(new ChargeSearchChangeRows(tenant, tokenizer).Removed(entry));

        if (entry.Kind == ChargeSearchEntryKind.MovedUp)
        {
            // The charges after it close up, so places stay 1, 2, 3.
            var now = (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime;
            var later = await db.ChargeSearchEntries
                .Where(e => e.AgencyId == agencyId && e.Kind == ChargeSearchEntryKind.MovedUp && e.Place > entry.Place)
                .ToListAsync(cancellationToken);
            foreach (var other in later)
                other.MoveTo(other.Place - 1, now);
        }

        await db.SaveChangesAsync(cancellationToken);
    }
}

internal static class ChargeSearchEntries
{
    /// <summary>The refusal for another agency's line: the same as for one that does not exist.</summary>
    public const string NotFound = "Charge search line not found.";
}
