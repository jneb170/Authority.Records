using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Narratives.Templates;

/// <summary>
/// An agency narrative template as its administrators see it (roadmap 2.4). <c>Text</c> is plain text an administrator
/// typed: a client shows it as text, never as markup.
/// </summary>
public sealed record NarrativeTemplateDto(
    Guid Id, string Name, IReadOnlyList<string> OffenseCodes, string Text, bool IsActive, DateTime LastChangedUtc);

/// <summary>A template as a writer is offered it: active only, with the codes it matched on.</summary>
public sealed record NarrativeTemplateChoiceDto(Guid Id, string Name, IReadOnlyList<string> OffenseCodes, string Text);

/// <summary>
/// Adds a template (no <paramref name="Id"/>) or changes one. The agency is the caller's own, so a template of another
/// agency is not found. The text is typed by an administrator and never written to an audit row (AuditMask.Omit): the trail keeps the name, scrubbed as typed text, and the kind of change.
/// </summary>
[RequiresPermission(Permissions.AdminPicklists)]
[Audited(AuditKind.Admin)]
public sealed record SaveNarrativeTemplateCommand(
    Guid? Id,
    [property: AuditRedact(AuditMask.FreeText)] string Name,
    [property: AuditKeep] IReadOnlyList<string> OffenseCodes,
    [property: AuditRedact(AuditMask.Omit)] string Text) : IRequest<NarrativeTemplateDto>;

public sealed class SaveNarrativeTemplateCommandValidator : AbstractValidator<SaveNarrativeTemplateCommand>
{
    private static readonly HashSet<string> IncidentCodes =
        Modules.Records.Domain.Common.Nibrs.NibrsOffenseFields.IncidentOffenses.Select(o => o.Code).ToHashSet(StringComparer.Ordinal);

    public SaveNarrativeTemplateCommandValidator()
    {
        RuleFor(c => c.Id).NotEqual(Guid.Empty).When(c => c.Id is not null);
        RuleFor(c => c.Name).NotEmpty().MaximumLength(NarrativeTemplates.NameMaxLength);
        RuleFor(c => c.Text).NotEmpty().MaximumLength(NarrativeTemplates.TextMaxLength);
        RuleFor(c => c.OffenseCodes).NotNull()
            .Must(c => c is null || c.Count <= NarrativeTemplates.MaxCodes)
            .WithMessage($"List at most {NarrativeTemplates.MaxCodes} offense codes.");
        RuleFor(c => c.OffenseCodes).Custom((codes, context) =>
        {
            if (codes is null)
                return;
            // The codes an incident report can carry (Group A, not federal-only): a template keyed to any other is never offered.
            var bad = codes.Where(c => string.IsNullOrWhiteSpace(c) || !IncidentCodes.Contains(c.Trim().ToUpperInvariant())).ToList();
            if (bad.Count > 0)
                context.AddFailure(nameof(SaveNarrativeTemplateCommand.OffenseCodes), $"Not NIBRS offense codes of an incident report: {string.Join(", ", bad)}.");
        });
    }
}

/// <summary>Switches a template off (no longer offered to writers) or on again. Templates are not deleted.</summary>
[RequiresPermission(Permissions.AdminPicklists)]
[Audited(AuditKind.Admin)]
public sealed record SetNarrativeTemplateActiveCommand(Guid Id, bool IsActive) : IRequest<NarrativeTemplateDto>;

public sealed class SetNarrativeTemplateActiveCommandValidator : AbstractValidator<SetNarrativeTemplateActiveCommand>
{
    public SetNarrativeTemplateActiveCommandValidator() => RuleFor(c => c.Id).NotEmpty();
}

/// <summary>Every template of the agency, off ones too, for its administrators. A reference read: it holds no record.</summary>
[RequiresPermission(Permissions.AdminPicklists)]
[Audited(AuditKind.Reference)]
public sealed record GetNarrativeTemplatesQuery : IRequest<IReadOnlyList<NarrativeTemplateDto>>;

/// <summary>
/// The templates a writer is offered for a report whose offense codes are <paramref name="OffenseCodes"/>: the agency's
/// active templates for none in particular, and those that list one of the codes. Matched against the codes sent, so
/// the answer names no record.
/// </summary>
[RequiresPermission(Permissions.PicklistRead)]
[Audited(AuditKind.Reference)]
public sealed record GetNarrativeTemplatesForReportQuery(
    [property: AuditKeep] IReadOnlyList<string> OffenseCodes) : IRequest<IReadOnlyList<NarrativeTemplateChoiceDto>>;

public sealed class GetNarrativeTemplatesForReportQueryValidator : AbstractValidator<GetNarrativeTemplatesForReportQuery>
{
    public GetNarrativeTemplatesForReportQueryValidator()
    {
        RuleFor(q => q.OffenseCodes).NotNull().Must(c => c is null || c.Count <= 50).WithMessage("Send at most 50 offense codes.");
        RuleForEach(q => q.OffenseCodes).NotEmpty().MaximumLength(NarrativeTemplates.CodeMaxLength);
    }
}

internal static class NarrativeTemplateMapping
{
    public static NarrativeTemplateDto ToDto(NarrativeTemplate t) =>
        new(t.Id, t.Name, t.CodeList, t.Text, t.IsActive, t.ModifiedAt ?? t.CreatedAt);
}

public sealed class SaveNarrativeTemplateHandler(IApplicationDbContext db, ITenantProvider tenant)
    : IRequestHandler<SaveNarrativeTemplateCommand, NarrativeTemplateDto>
{
    public async Task<NarrativeTemplateDto> Handle(SaveNarrativeTemplateCommand request, CancellationToken cancellationToken)
    {
        NarrativeTemplate template;
        if (request.Id is { } id)
        {
            // The agency's query filter: another agency's template is not found, not refused.
            template = await db.NarrativeTemplates.FirstOrDefaultAsync(t => t.Id == id, cancellationToken)
                ?? throw new InvalidOperationException("Narrative template not found.");
            template.Update(request.Name, request.OffenseCodes, request.Text);
        }
        else
        {
            if (await db.NarrativeTemplates.CountAsync(cancellationToken) >= NarrativeTemplates.MaxPerAgency)
                throw new ValidationException([new FluentValidation.Results.ValidationFailure(nameof(SaveNarrativeTemplateCommand.Name),
                    $"An agency keeps at most {NarrativeTemplates.MaxPerAgency} narrative templates; change one of them.")]);
            template = NarrativeTemplate.Create(tenant.GetJurisdictionId(), tenant.GetAgencyId(), request.Name, request.OffenseCodes, request.Text);
            db.NarrativeTemplates.Add(template);
        }
        await db.SaveChangesAsync(cancellationToken);
        return NarrativeTemplateMapping.ToDto(template);
    }
}

public sealed class SetNarrativeTemplateActiveHandler(IApplicationDbContext db)
    : IRequestHandler<SetNarrativeTemplateActiveCommand, NarrativeTemplateDto>
{
    public async Task<NarrativeTemplateDto> Handle(SetNarrativeTemplateActiveCommand request, CancellationToken cancellationToken)
    {
        var template = await db.NarrativeTemplates.FirstOrDefaultAsync(t => t.Id == request.Id, cancellationToken)
            ?? throw new InvalidOperationException("Narrative template not found.");
        template.SetActive(request.IsActive);
        await db.SaveChangesAsync(cancellationToken);
        return NarrativeTemplateMapping.ToDto(template);
    }
}

public sealed class GetNarrativeTemplatesHandler(IApplicationDbContext db)
    : IRequestHandler<GetNarrativeTemplatesQuery, IReadOnlyList<NarrativeTemplateDto>>
{
    public async Task<IReadOnlyList<NarrativeTemplateDto>> Handle(GetNarrativeTemplatesQuery request, CancellationToken cancellationToken)
    {
        var all = await db.NarrativeTemplates.AsNoTracking().OrderBy(t => t.Name).ToListAsync(cancellationToken);
        return all.Select(NarrativeTemplateMapping.ToDto).ToList();
    }
}

public sealed class GetNarrativeTemplatesForReportHandler(IApplicationDbContext db)
    : IRequestHandler<GetNarrativeTemplatesForReportQuery, IReadOnlyList<NarrativeTemplateChoiceDto>>
{
    public async Task<IReadOnlyList<NarrativeTemplateChoiceDto>> Handle(GetNarrativeTemplatesForReportQuery request, CancellationToken cancellationToken)
    {
        var codes = request.OffenseCodes.Select(c => c.Trim().ToUpperInvariant()).ToHashSet(StringComparer.Ordinal);
        var active = await db.NarrativeTemplates.AsNoTracking().Where(t => t.IsActive).OrderBy(t => t.Name).ToListAsync(cancellationToken);
        // Matched in memory: an agency keeps at most NarrativeTemplates.MaxPerAgency, and the codes are a stored word list.
        return active
            .Where(t => t.CodeList.Count == 0 || t.CodeList.Any(codes.Contains))
            .Select(t => new NarrativeTemplateChoiceDto(t.Id, t.Name, t.CodeList, t.Text))
            .ToList();
    }
}
