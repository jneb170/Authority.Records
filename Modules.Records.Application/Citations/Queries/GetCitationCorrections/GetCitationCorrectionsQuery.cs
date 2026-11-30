using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Citations.Queries.GetCitationCorrections;

/// <summary>
/// The changes saved to an issued citation (its corrections, the owner's decision of 30 November 2026): who, when and
/// why, newest first. Part of the citation, so it is read with the citation's own permission and visibility: null when
/// the reader cannot see the citation, as <c>GetCitationByIdQuery</c> answers.
/// </summary>
[RequiresPermission(Permissions.CitationRead)]
[Audited(AuditKind.View, Subject = AuditSubjects.Citation, SubjectKey = nameof(CitationId))]
public sealed record GetCitationCorrectionsQuery(Guid CitationId) : IRequest<IReadOnlyList<CitationCorrectionDto>?>;

/// <summary>One change saved to an issued citation.</summary>
/// <param name="UserName">The user's name in the jurisdiction; null when it cannot be shown (never their e-mail address).</param>
/// <param name="Reason">Why it was changed, as typed; null when the agency let it go without one.</param>
public sealed record CitationCorrectionDto(
    Guid CorrectionId,
    Guid UserId,
    string? UserName,
    DateTime CorrectedAtUtc,
    string? Reason);

public sealed class GetCitationCorrectionsValidator : AbstractValidator<GetCitationCorrectionsQuery>
{
    public GetCitationCorrectionsValidator() => RuleFor(x => x.CitationId).NotEmpty();
}

public sealed class GetCitationCorrectionsHandler(IApplicationDbContext db, IUserLookupService users)
    : IRequestHandler<GetCitationCorrectionsQuery, IReadOnlyList<CitationCorrectionDto>?>
{
    public async Task<IReadOnlyList<CitationCorrectionDto>?> Handle(GetCitationCorrectionsQuery request, CancellationToken cancellationToken)
    {
        // The citation as GetCitationById finds it (roadmap 1.3): another agency's, a restricted one the reader may not
        // see or a deleted one is not found, and neither is its history.
        var citation = await db.CitationReadModels.AsNoTracking()
            .WhereVisibleTo(db.Access)
            .Where(c => c.Id == request.CitationId)
            .Select(c => new { c.Id, c.JurisdictionId })
            .FirstOrDefaultAsync(cancellationToken);
        if (citation is null)
            return null;

        // Found above, so a deleted citation shown to a reader who may see deleted ones (D30) keeps its history too.
        var corrections = await db.Citations.AsNoTracking()
            .IgnoreQueryFilters([QueryFilterNames.SoftDelete])
            .Where(c => c.Id == citation.Id)
            .SelectMany(c => c.Corrections)
            .OrderByDescending(x => x.CorrectedAtUtc)
            .Select(x => new { x.Id, x.UserId, x.CorrectedAtUtc, x.Reason })
            .ToListAsync(cancellationToken);
        if (corrections.Count == 0)
            return [];

        // Names only, of users in the jurisdiction: never the e-mail address a user without a name falls back to.
        var names = await users.GetNamesInJurisdictionAsync(corrections.Select(x => x.UserId).Distinct(), citation.JurisdictionId, cancellationToken);
        return corrections
            .Select(x => new CitationCorrectionDto(x.Id, x.UserId, names.TryGetValue(x.UserId, out var name) ? name : null, x.CorrectedAtUtc, x.Reason))
            .ToList();
    }
}
