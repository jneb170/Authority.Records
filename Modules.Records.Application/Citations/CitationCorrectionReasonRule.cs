using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Citations;

/// <summary>
/// The reason a save of an issued citation carries (the owner's decision of 30 November 2026 on the write-flow audit's
/// item 8). An issued citation is the charging document the defendant holds: a change to it needs a reason while the
/// agency's <see cref="ConfigurationKeys.CitationCorrectionReason"/> setting says so (by default). A citation not yet
/// issued is edited, not corrected: its reason is not asked for (only its length is checked) and is not kept. Held by the validators of both saves of the
/// citation (<c>SaveCitationPageCommand</c>, <c>UpdateCitationDetailsCommand</c>), so neither is a way round it. A
/// validator cannot tell whether the save will change anything, so every save of an issued citation needs the reason
/// while it is required; the handlers record a correction only for one that changed something. The single-link commands
/// (a charge or an incident linked or unlinked on its own) are not saves of the citation and do not ask for it: none is
/// offered on an issued citation by a screen or the API today.
/// </summary>
internal static class CitationCorrectionReasonRule
{
    public const string RequiredMessage = "Say why you are correcting this issued citation.";

    public static readonly string TooLongMessage =
        $"The reason can't be longer than {CitationCorrectionRules.MaxReasonLength} characters.";

    /// <summary>Adds the rule for <paramref name="reason"/> on a save of the citation <paramref name="citationId"/> names.</summary>
    public static void Apply<T>(
        AbstractValidator<T> validator,
        System.Linq.Expressions.Expression<Func<T, string?>> reason,
        Func<T, Guid> citationId,
        IApplicationDbContextFactory? dbFactory)
    {
        validator.RuleFor(reason)
            // As the domain stores it, trimmed (Citation.RecordCorrection).
            .Must(r => r is null || r.Trim().Length <= CitationCorrectionRules.MaxReasonLength)
            .WithMessage(TooLongMessage)
            .MustAsync(async (cmd, r, cancellationToken) =>
                !string.IsNullOrWhiteSpace(r) || dbFactory is null || !await IsRequiredAsync(dbFactory, citationId(cmd), cancellationToken))
            .WithMessage(RequiredMessage);
    }

    /// <summary>Whether a save of this citation needs a reason: it is issued, and its agency requires one.</summary>
    public static async Task<bool> IsRequiredAsync(IApplicationDbContextFactory dbFactory, Guid citationId, CancellationToken cancellationToken)
    {
        await using var lease = dbFactory.Create();
        var db = lease.Context;
        var agencyId = await db.Citations.AsNoTracking()
            .Where(c => c.Id == citationId && c.IsIssued)
            .Select(c => (Guid?)c.AgencyId)
            .FirstOrDefaultAsync(cancellationToken);
        return agencyId is { } agency
               && await ReadModeAsync(db, agency, cancellationToken) == CitationCorrectionReasonModes.Required;
    }

    /// <summary>The agency's <see cref="ConfigurationKeys.CitationCorrectionReason"/> as the rule reads it: one of <see cref="CitationCorrectionReasonModes"/>.</summary>
    public static async Task<string> ReadModeAsync(IApplicationDbContext db, Guid agencyId, CancellationToken cancellationToken)
    {
        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        return CitationCorrectionReasonModes.FromConfigValue(settings.Effective(ConfigurationKeys.CitationCorrectionReason));
    }
}
