using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Application.Common;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Narratives.Commands.UpdateNarrativeContent;

public sealed class UpdateNarrativeContentHandler : IRequestHandler<UpdateNarrativeContentCommand>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly ICurrentUserContext _currentUser;
    private readonly IModificationContext _modificationContext;

    public UpdateNarrativeContentHandler(
        IApplicationDbContext dbContext,
        ITenantProvider tenantProvider,
        IModificationContext modificationContext,
        ICurrentUserContext currentUser)
    {
        _dbContext           = dbContext;
        _tenantProvider      = tenantProvider;
        _modificationContext = modificationContext;
        _currentUser         = currentUser;
    }

    public async Task Handle(UpdateNarrativeContentCommand request, CancellationToken cancellationToken)
    {
        var narrative = await _dbContext.Narratives
            .FirstOrDefaultAsync(n =>
                n.Id == request.NarrativeId &&
                n.JurisdictionId == _tenantProvider.GetJurisdictionId(),
                cancellationToken)
            ?? throw new InvalidOperationException("Narrative record not found.");

        await AgencyRecordAccess.EnsureCanAccessNarrativeAsync(_dbContext, narrative.Id, cancellationToken);
        await IncidentNarrativeGuard.EnsureCanChangeAsync(
            _dbContext, _currentUser, _tenantProvider.GetUserId(), narrative.Id, narrative.CreatedBy, NarrativeChange.Edit, cancellationToken);

        // A title or text shown with a pseudonym victim's details replaced is kept as stored, or refused if changed (roadmap 1.27).
        var incidents = await ScreenPseudonyms.IncidentsOfNarrativeAsync(_dbContext, narrative.Id, cancellationToken);
        var title = await ScreenPseudonyms.TextToSaveAsync(
            _dbContext, _currentUser, incidents, narrative.Title, request.Title, nameof(request.Title), cancellationToken) ?? request.Title;
        var content = await ScreenPseudonyms.TextToSaveAsync(
            _dbContext, _currentUser, incidents, narrative.Content, request.Content, nameof(request.Content), cancellationToken) ?? request.Content;

        var kindChanges = request.ChangeKind && request.KindId != narrative.KindId;
        if (kindChanges)
        {
            // The save sends the text. A caller who was shown it with a victim's details replaced sent that copy back, and may no
            // more change its kind than its words.
            if (!string.Equals(title, request.Title, StringComparison.Ordinal) || !string.Equals(content, request.Content, StringComparison.Ordinal))
                throw new FluentValidation.ValidationException([new FluentValidation.Results.ValidationFailure(
                    nameof(request.KindId), PseudonymScreens.TextWithheldMessage) { ErrorCode = PseudonymScreens.TextWithheldCode }]);
            await NarrativeKindChoice.EnsureOfferedAsync(
                _dbContext, await NarrativeKindChoice.AgenciesOfNarrativeAsync(_dbContext, narrative.Id, cancellationToken),
                request.KindId, narrative.KindId, nameof(request.KindId), cancellationToken);
        }

        narrative.UpdateContent(title, content, _modificationContext);
        if (kindChanges)
        {
            var labels = await NarrativeKindChoice.LabelsAsync(_dbContext, [narrative.KindId, request.KindId], cancellationToken);
            narrative.SetKind(
                request.KindId,
                narrative.KindId is { } was ? labels.GetValueOrDefault(was) : null,
                request.KindId is { } now ? labels.GetValueOrDefault(now) : null,
                _modificationContext);
        }

        // 1.25 PR 5: a save made against an older version is refused, once the lock has been checked.
        narrative.EnsureVersion(request.ExpectedVersion, "narrative");

        await _dbContext.SaveChangesAsync(cancellationToken);
    }
}
