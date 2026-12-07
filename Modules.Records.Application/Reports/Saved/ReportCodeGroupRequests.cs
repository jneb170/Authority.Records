using System.Text.Json.Serialization;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Reports.Builder;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Reports.Saved;

/// <summary>What a code group lists (D26).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ReportCodeGroupKind>))]
public enum ReportCodeGroupKind
{
    /// <summary>NIBRS offense codes: an offense's or a victim's offense, or a charge's NIBRS code.</summary>
    Nibrs,

    /// <summary>Texas DPS offense codes of charges (D44): a Texas agency only.</summary>
    DpsOffense,
}

/// <summary>An agency code group as its readers see it, with <c>version</c> for the next change.</summary>
public sealed record ReportCodeGroupDto(
    Guid Id,
    string Name,
    ReportCodeGroupKind Kind,
    IReadOnlyList<string> Codes,
    Guid OwnerUserId,
    bool IsMine,
    ReportSharing Sharing,
    IReadOnlyList<Guid> SharedUnitIds,
    DateTime LastChangedUtc,
    Guid Version,
    bool MayChange,
    bool MayUnshareOrDelete);

/// <summary>The code groups a reader may use: theirs and those shared with them; the agency's others for <c>admin.config</c>.</summary>
public sealed record ReportCodeGroupsDto(
    IReadOnlyList<ReportCodeGroupDto> Mine, IReadOnlyList<ReportCodeGroupDto> SharedWithMe, IReadOnlyList<ReportCodeGroupDto> Others);

/// <summary>
/// Saves an agency code group (D26): with no <paramref name="Id"/>, a new private group of the reader's; with one, a change
/// by its owner at <paramref name="ExpectedVersion"/>. The kind is fixed when the group is made. Each code is one of its kind:
/// a NIBRS offense code, or a Texas DPS offense code for a Texas agency (D44). A group never changes a standard measure.
/// </summary>
[RequiresPermission(Permissions.ReportsBuild)]
[Audited(AuditKind.Change, Subject = AuditSubjects.ReportCodeGroup, SubjectKey = nameof(Id))]
public sealed record SaveReportCodeGroupCommand(
    Guid? Id,
    Guid? ExpectedVersion,
    [property: AuditRedact(AuditMask.FreeText)] string Name,
    ReportCodeGroupKind Kind,
    [property: AuditKeep] IReadOnlyList<string> Codes) : IRequest<ReportCodeGroupDto>;

public sealed class SaveReportCodeGroupCommandValidator : AbstractValidator<SaveReportCodeGroupCommand>
{
    public SaveReportCodeGroupCommandValidator()
    {
        RuleFor(c => c.Id).NotEqual(Guid.Empty).When(c => c.Id is not null);
        RuleFor(c => c.ExpectedVersion).NotNull().When(c => c.Id is not null).WithMessage("Send the code group's version as you read it.");
        RuleFor(c => c.Name).NotEmpty().MaximumLength(SavedReports.NameMaxLength);
        RuleFor(c => c.Kind).IsInEnum();
        RuleFor(c => c.Codes).Cascade(CascadeMode.Stop)
            .NotNull()
            .Must(c => c.Count is > 0 and <= ReportCodeGroupKinds.MaxCodes).WithMessage($"List 1 to {ReportCodeGroupKinds.MaxCodes} codes.");
        RuleFor(c => c.Codes).Custom((codes, context) =>
        {
            if (codes is null)
                return;
            var kind = context.InstanceToValidate.Kind;
            var bad = codes
                .Where(c => string.IsNullOrWhiteSpace(c) || c.Trim().Length > ReportCodeGroupKinds.CodeMaxLength
                    || !(kind == ReportCodeGroupKind.Nibrs
                        ? NibrsOffenses.IsKnown(c.Trim().ToUpperInvariant())
                        : ReportFieldDefinition.IsDpsOffenseCode(c.Trim())))
                .ToList();
            if (bad.Count > 0)
                context.AddFailure(nameof(SaveReportCodeGroupCommand.Codes), kind == ReportCodeGroupKind.Nibrs
                    ? $"Not NIBRS offense codes: {string.Join(", ", bad)}."
                    : $"Not DPS offense codes (eight digits): {string.Join(", ", bad)}.");
        });
    }
}

/// <summary>Shares a code group as a saved report is shared (D25, D26).</summary>
[RequiresPermission(Permissions.ReportsRun)]
[Audited(AuditKind.Change, Subject = AuditSubjects.ReportCodeGroup, SubjectKey = nameof(Id))]
public sealed record ShareReportCodeGroupCommand(Guid Id, Guid? ExpectedVersion, ReportSharing Sharing, IReadOnlyList<Guid> UnitIds) : IRequest<ReportCodeGroupDto>;

public sealed class ShareReportCodeGroupCommandValidator : AbstractValidator<ShareReportCodeGroupCommand>
{
    public ShareReportCodeGroupCommandValidator()
    {
        RuleFor(c => c.Id).NotEmpty();
        RuleFor(c => c.ExpectedVersion).NotNull().WithMessage("Send the code group's version as you read it.");
        SharingRules.Add(this, c => c.Sharing, c => c.UnitIds);
    }
}

/// <summary>
/// Deletes a code group (soft). A saved report that uses it no longer runs until its owner changes it, and says so (D26).
/// Its owner, or a holder of <c>admin.config</c>.
/// </summary>
[RequiresPermission(Permissions.ReportsRun)]
[Audited(AuditKind.Change, Subject = AuditSubjects.ReportCodeGroup, SubjectKey = nameof(Id))]
public sealed record DeleteReportCodeGroupCommand(Guid Id, Guid? ExpectedVersion) : IRequest;

public sealed class DeleteReportCodeGroupCommandValidator : AbstractValidator<DeleteReportCodeGroupCommand>
{
    public DeleteReportCodeGroupCommandValidator()
    {
        RuleFor(c => c.Id).NotEmpty();
        RuleFor(c => c.ExpectedVersion).NotNull().WithMessage("Send the code group's version as you read it.");
    }
}

/// <summary>The code groups the reader may use. A list of codes holds no records: a Reference read.</summary>
[RequiresPermission(Permissions.ReportsRun)]
[Audited(AuditKind.Reference)]
public sealed record GetReportCodeGroupsQuery : IRequest<ReportCodeGroupsDto>;

/// <summary>One code group the reader may use (or, for <c>admin.config</c>, any of the agency's); else not found.</summary>
[RequiresPermission(Permissions.ReportsRun)]
[Audited(AuditKind.Reference)]
public sealed record GetReportCodeGroupQuery(Guid Id) : IRequest<ReportCodeGroupDto>;

public sealed class SaveReportCodeGroupHandler(
    IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext user, IAgencyModules modules, IUserOrganization organization)
    : IRequestHandler<SaveReportCodeGroupCommand, ReportCodeGroupDto>
{
    public async Task<ReportCodeGroupDto> Handle(SaveReportCodeGroupCommand request, CancellationToken cancellationToken)
    {
        var reader = await BuilderReader.CreateAsync(db, tenant, user, modules, organization, cancellationToken);
        reader.Require(Permissions.ReportsRun); // D27: building is checked with running.
        // D44: DPS offense codes are a Texas list; another state's agency is offered no Texas field.
        if (request.Kind == ReportCodeGroupKind.DpsOffense && !reader.State.HasDpsOffenseCodeList)
            throw new ValidationException([new FluentValidation.Results.ValidationFailure(nameof(SaveReportCodeGroupCommand.Kind),
                "DPS offense code groups are offered only to an agency whose state keeps the DPS offense code list.")]);

        ReportCodeGroup group;
        if (request.Id is { } id)
        {
            group = await CodeGroupChanges.FindAsync(db, reader, id, cancellationToken);
            if (group.OwnerUserId != reader.UserId)
                throw new UnauthorizedAccessException("Only the code group's owner changes it.");
            if (group.Kind != request.Kind.ToString())
                throw new ValidationException([new FluentValidation.Results.ValidationFailure(nameof(SaveReportCodeGroupCommand.Kind),
                    "A code group's kind is fixed when it is made.")]);
            group.EnsureVersion(request.ExpectedVersion);
            group.Update(request.Name, request.Codes);
        }
        else
        {
            group = ReportCodeGroup.Create(reader.JurisdictionId, reader.AgencyId, reader.UserId, request.Name, request.Kind.ToString(), request.Codes);
            db.ReportCodeGroups.Add(group);
        }
        await db.SaveChangesAsync(cancellationToken);
        return CodeGroupChanges.ToDto(group, reader);
    }
}

public sealed class ShareReportCodeGroupHandler(
    IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext user, IAgencyModules modules, IUserOrganization organization)
    : IRequestHandler<ShareReportCodeGroupCommand, ReportCodeGroupDto>
{
    public async Task<ReportCodeGroupDto> Handle(ShareReportCodeGroupCommand request, CancellationToken cancellationToken)
    {
        var reader = await BuilderReader.CreateAsync(db, tenant, user, modules, organization, cancellationToken);
        var group = await CodeGroupChanges.FindAsync(db, reader, request.Id, cancellationToken);
        var byOwner = SavedReportChanges.RequireShare(group.OwnerUserId, request.Sharing, reader, "code group");
        await SharingRules.EnsureAgencyUnitsAsync(db, reader.AgencyId, request.UnitIds, cancellationToken);
        group.EnsureVersion(request.ExpectedVersion);
        group.Share(request.Sharing.ToString(), request.UnitIds, byOwner);
        await db.SaveChangesAsync(cancellationToken);
        return CodeGroupChanges.ToDto(group, reader);
    }
}

public sealed class DeleteReportCodeGroupHandler(
    IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext user, IAgencyModules modules, IUserOrganization organization)
    : IRequestHandler<DeleteReportCodeGroupCommand>
{
    public async Task Handle(DeleteReportCodeGroupCommand request, CancellationToken cancellationToken)
    {
        var reader = await BuilderReader.CreateAsync(db, tenant, user, modules, organization, cancellationToken);
        var group = await CodeGroupChanges.FindAsync(db, reader, request.Id, cancellationToken);
        var byOwner = SavedReportChanges.RequireDelete(group.OwnerUserId, reader, "code group");
        group.EnsureVersion(request.ExpectedVersion);
        group.Delete(byOwner);
        await db.SaveChangesAsync(cancellationToken);
    }
}

public sealed class GetReportCodeGroupsHandler(
    IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext user, IAgencyModules modules, IUserOrganization organization)
    : IRequestHandler<GetReportCodeGroupsQuery, ReportCodeGroupsDto>
{
    public async Task<ReportCodeGroupsDto> Handle(GetReportCodeGroupsQuery request, CancellationToken cancellationToken)
    {
        var reader = await BuilderReader.CreateAsync(db, tenant, user, modules, organization, cancellationToken);
        var place = organization.For(reader.AgencyId, reader.UserId);
        var all = await db.ReportCodeGroups.AsNoTracking().OrderBy(g => g.Name).ToListAsync(cancellationToken);
        var mine = all.Where(g => g.OwnerUserId == reader.UserId).ToList();
        var shared = all.Where(g => g.OwnerUserId != reader.UserId && SavedReportAccess.MayUse(g.OwnerUserId, g.Sharing, g.SharedUnits, reader.UserId, place)).ToList();
        var others = reader.Holds(Permissions.AdminConfig) ? all.Except(mine).Except(shared).ToList() : [];
        return new ReportCodeGroupsDto(
            mine.Select(g => CodeGroupChanges.ToDto(g, reader)).ToList(),
            shared.Select(g => CodeGroupChanges.ToDto(g, reader)).ToList(),
            others.Select(g => CodeGroupChanges.ToDto(g, reader)).ToList());
    }
}

public sealed class GetReportCodeGroupHandler(
    IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext user, IAgencyModules modules, IUserOrganization organization)
    : IRequestHandler<GetReportCodeGroupQuery, ReportCodeGroupDto>
{
    public async Task<ReportCodeGroupDto> Handle(GetReportCodeGroupQuery request, CancellationToken cancellationToken)
    {
        var reader = await BuilderReader.CreateAsync(db, tenant, user, modules, organization, cancellationToken);
        return CodeGroupChanges.ToDto(await CodeGroupChanges.FindAsync(db, reader, request.Id, cancellationToken), reader);
    }
}

internal static class CodeGroupChanges
{
    /// <summary>The agency's code group <paramref name="id"/>, tracked, if the reader may use it or holds <c>admin.config</c>; else "Code group not found." (404).</summary>
    public static async Task<ReportCodeGroup> FindAsync(IApplicationDbContext db, BuilderReader reader, Guid id, CancellationToken cancellationToken)
    {
        var group = await db.ReportCodeGroups.FirstOrDefaultAsync(g => g.Id == id, cancellationToken);
        if (group is null || !(reader.Holds(Permissions.AdminConfig)
                               || SavedReportAccess.MayUse(group.OwnerUserId, group.Sharing, group.SharedUnits, reader.UserId, reader.Organization.For(reader.AgencyId, reader.UserId))))
            throw new InvalidOperationException("Code group not found.");
        return group;
    }

    public static ReportCodeGroupDto ToDto(ReportCodeGroup group, BuilderReader reader)
    {
        var mine = group.OwnerUserId == reader.UserId;
        return new ReportCodeGroupDto(
            group.Id, group.Name, Enum.Parse<ReportCodeGroupKind>(group.Kind), group.CodeList, group.OwnerUserId, mine,
            Enum.Parse<ReportSharing>(group.Sharing), group.SharedUnits, group.ModifiedAt ?? group.CreatedAt, group.ContentVersion,
            MayChange: mine && reader.Holds(Permissions.ReportsBuild),
            MayUnshareOrDelete: (mine && reader.Holds(Permissions.ReportsBuild)) || reader.Holds(Permissions.AdminConfig));
    }
}
