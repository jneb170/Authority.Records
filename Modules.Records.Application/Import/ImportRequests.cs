using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common;
using Modules.Records.Application.Import.Intake;
using Modules.Records.Application.Import.Staging;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities.Import;

namespace Modules.Records.Application.Import;

// Legacy import, slice 1 (roadmap 3.2, Documents/specs/3.2-legacy-import.md): projects, extracts, staging their
// files, flag exclusion rules, column profiles and reading staged rows. Every request of the area is refused for the public
// demo's accounts (IRefusedForDemoAccounts): the demo never takes a visitor's file.

// ---------------------------------------------------------------------------------------------------------------------
// What the requests answer
// ---------------------------------------------------------------------------------------------------------------------

/// <param name="Version">What a change expects back, so it does not overwrite someone else's.</param>
public sealed record ImportProjectDto(
    Guid Id, string Name, string LegacySystem, string? Description, string Status, long Version, DateTime CreatedAtUtc);

public sealed record ImportExclusionRuleDto(
    Guid Id, string SourceTable, string Column, string Match, IReadOnlyList<string> Values, string Reason);

/// <summary>How an extract holds one source table, and how its staged rows compare with what the source reported.</summary>
public sealed record ImportExtractTableDto(string SourceTable, string Kind, long? ReportedRowCount, long StagedRowCount);

/// <summary>What was read from the legacy system at one time. <see cref="AsOfUtc"/> orders extracts, not the upload order.</summary>
public sealed record ImportExtractDto(
    Guid Id, Guid ProjectId, string Label, DateTime AsOfUtc, string Status, long Version, IReadOnlyList<ImportExtractTableDto> Tables);

/// <summary>A staged extract file: how it was read, its hash and its counts. Never its content.</summary>
public sealed record ImportFileDto(
    Guid Id,
    Guid ProjectId,
    Guid ExtractId,
    string SourceTable,
    string FileName,
    string Status,
    string Delimiter,
    string DeclaredEncoding,
    string? EncodingRead,
    IReadOnlyList<string> Headers,
    long SizeBytes,
    string? Sha256,
    long RowCount,
    long ExcludedRowCount,
    long MalformedRowCount,
    long BlankLineCount,
    string? FailureCode,
    string? FailureMessage,
    DateTime? StagedAtUtc,
    DateTime CreatedAtUtc,
    Guid CreatedByUserId)
{
    internal static ImportFileDto From(ImportSourceFile f) => new(
        f.Id, f.ProjectId, f.ExtractId, f.SourceTable, f.FileName, f.Status, f.Delimiter, f.DeclaredEncoding, f.EncodingRead,
        f.Headers, f.SizeBytes, f.Sha256, f.RowCount, f.ExcludedRowCount, f.MalformedRowCount, f.BlankLineCount,
        f.FailureCode, f.FailureMessage, f.StagedAtUtc, f.CreatedAt, f.CreatedBy);
}

public sealed record ImportProjectDetailDto(
    ImportProjectDto Project,
    IReadOnlyList<ImportExclusionRuleDto> ExclusionRules,
    IReadOnlyList<ImportExtractDto> Extracts,
    IReadOnlyList<ImportFileDto> Files);

/// <summary>
/// One column's profile. <see cref="ValueCounts"/> holds what staged rows say, so it is null for a caller without
/// <see cref="Permissions.ImportStagedData"/>; for one who holds it, it is empty unless the column repeats a few values
/// (a code column).
/// </summary>
public sealed record ImportColumnProfileDto(
    int Ordinal,
    string Header,
    long NonBlankCount,
    int DistinctCount,
    bool DistinctCountCapped,
    int MinLength,
    int MaxLength,
    long DateLikeCount,
    long SsnLikeCount,
    IReadOnlyList<ImportValueCount>? ValueCounts);

public sealed record ImportFileProfileDto(ImportFileDto File, IReadOnlyList<ImportColumnProfileDto> Columns);

/// <summary>A staged row as the file had it. <see cref="Values"/> is null for a row with no content (excluded or emptied).</summary>
public sealed record ImportStagedRowDto(
    long RowNumber,
    long LineNumber,
    IReadOnlyList<string>? Values,
    string? ExclusionReason,
    bool Malformed,
    bool ControlCharactersRemoved,
    bool IrregularQuoting);

public sealed record ImportStagedRowsPage(
    Guid FileId, IReadOnlyList<string> Headers, long FromRow, long TotalRows, IReadOnlyList<ImportStagedRowDto> Rows);

/// <param name="RowsEmptied">Staged rows the rules matched and emptied just now.</param>
public sealed record ImportExclusionRulesResult(long Version, long RowsEmptied);

// ---------------------------------------------------------------------------------------------------------------------
// Requests
// ---------------------------------------------------------------------------------------------------------------------

/// <summary>The marker every request of the area carries; see <see cref="IRefusedForDemoAccounts"/>.</summary>
public interface IImportRequest : IRefusedForDemoAccounts
{
    string IRefusedForDemoAccounts.DemoRefusal => "The demo does not load legacy data. Importing an agency's records is switched off here.";
}

/// <summary>The agency's import projects, newest first.</summary>
[RequiresPermission(Permissions.ImportPrepare)]
[Audited(AuditKind.Admin)]
public sealed record GetImportProjectsQuery : IRequest<IReadOnlyList<ImportProjectDto>>, IImportRequest;

/// <summary>One project with its exclusion rules and files.</summary>
[RequiresPermission(Permissions.ImportPrepare)]
[Audited(AuditKind.Admin)]
public sealed record GetImportProjectQuery(Guid Id) : IRequest<ImportProjectDetailDto>, IImportRequest;

/// <summary>Starts the conversion of one legacy system. <paramref name="LegacySystem"/> is the name its keys are filed under and cannot change later.</summary>
[RequiresPermission(Permissions.ImportPrepare)]
[Audited(AuditKind.Admin)]
public sealed record CreateImportProjectCommand(string Name, string LegacySystem, string? Description) : IRequest<ImportProjectDto>, IImportRequest;

[RequiresPermission(Permissions.ImportPrepare)]
[Audited(AuditKind.Admin)]
public sealed record UpdateImportProjectCommand(Guid Id, long ExpectedVersion, string Name, string? Description) : IRequest<ImportProjectDto>, IImportRequest;

/// <summary>One flag rule. <paramref name="Values"/> are values of the legacy system's own flag, never a record number or a name.</summary>
public sealed record ImportExclusionRuleInput(
    string Column, string Match, [property: AuditRedact(AuditMask.Omit)] IReadOnlyList<string>? Values, string Reason);

/// <summary>
/// Replaces the exclusion rules of one source table and applies them to what is already staged (decision D6): a
/// matching row's content is emptied for good. Refused when a staged file of the table lacks a rule's column, since
/// the rule could not be applied to it.
/// </summary>
[RequiresPermission(Permissions.ImportPrepare)]
[Audited(AuditKind.Admin)]
public sealed record SetImportExclusionRulesCommand(
    Guid ProjectId, long ExpectedVersion, string SourceTable, IReadOnlyList<ImportExclusionRuleInput> Rules)
    : IRequest<ImportExclusionRulesResult>, IImportRequest;

/// <summary>Starts an extract: what was read from the legacy system at <paramref name="AsOfUtc"/>.</summary>
[RequiresPermission(Permissions.ImportPrepare)]
[Audited(AuditKind.Admin)]
public sealed record CreateImportExtractCommand(Guid ProjectId, string Label, DateTime AsOfUtc) : IRequest<ImportExtractDto>, IImportRequest;

/// <summary>
/// Marks an extract complete: its last file is in. <paramref name="ReportedRowCounts"/> are the row counts the source
/// reported per table, where known, to compare with what was staged.
/// </summary>
[RequiresPermission(Permissions.ImportPrepare)]
[Audited(AuditKind.Admin)]
public sealed record CompleteImportExtractCommand(
    Guid ExtractId, long ExpectedVersion, IReadOnlyDictionary<string, long>? ReportedRowCounts = null)
    : IRequest<ImportExtractDto>, IImportRequest;

/// <summary>Opens a completed extract again, to add or remove a file.</summary>
[RequiresPermission(Permissions.ImportPrepare)]
[Audited(AuditKind.Admin)]
public sealed record ReopenImportExtractCommand(Guid ExtractId, long ExpectedVersion) : IRequest<ImportExtractDto>, IImportRequest;

/// <summary>
/// Stages one file of an extract: its rows go into staging as they are, except those an exclusion rule matches, whose
/// content is never written. The file's bytes are read as a stream and kept nowhere (decision D4). Answers the file
/// with its counts, or with why it could not be read.
/// </summary>
/// <param name="Kind">One of <see cref="ImportTableKinds"/>: how the extract holds this table. Every file of the table in the extract says the same.</param>
/// <param name="Delimiter">Comma, tab, pipe or semicolon.</param>
/// <param name="Encoding">One of <see cref="ImportEncodings.All"/>.</param>
[RequiresPermission(Permissions.ImportPrepare)]
[Audited(AuditKind.Admin)]
public sealed record StageImportFileCommand(
    Guid ExtractId,
    string SourceTable,
    string FileName,
    [property: AuditRedact(AuditMask.Omit)] Stream Content,
    string Kind = ImportTableKinds.Full,
    char Delimiter = ',',
    string Encoding = ImportEncodings.Utf8) : IRequest<ImportFileDto>, IImportRequest, IExemptFromDemoWriteSizeLimit;

/// <summary>Takes a file out of its project and deletes its staged rows and profile. Its hash and counts remain.</summary>
[RequiresPermission(Permissions.ImportPrepare)]
[Audited(AuditKind.Admin)]
public sealed record RemoveImportFileCommand(Guid FileId) : IRequest, IImportRequest;

/// <summary>A file with the profile of each of its columns: counts for anyone preparing the conversion, values only with <see cref="Permissions.ImportStagedData"/>.</summary>
[RequiresPermission(Permissions.ImportPrepare)]
[Audited(AuditKind.Admin)]
public sealed record GetImportFileProfileQuery(Guid FileId) : IRequest<ImportFileProfileDto>, IImportRequest;

/// <summary>
/// A page of a file's staged rows: the legacy system's raw records. Needs the restricted-access permission, and its
/// audit row names the file and the rows read (<paramref name="FromRow"/>, <paramref name="PageSize"/>).
/// </summary>
[RequiresPermission(Permissions.ImportStagedData)]
[Audited(AuditKind.View, Subject = AuditSubjects.ImportFile, SubjectKey = nameof(FileId))]
public sealed record GetImportStagedRowsQuery(Guid FileId, long FromRow = 1, int PageSize = 50)
    : IRequest<ImportStagedRowsPage>, IImportRequest
{
    public const int MaxPageSize = 200;
}

// ---------------------------------------------------------------------------------------------------------------------
// Validation
// ---------------------------------------------------------------------------------------------------------------------

public sealed class CreateImportProjectValidator : AbstractValidator<CreateImportProjectCommand>
{
    public CreateImportProjectValidator()
    {
        RuleFor(c => c.Name).NotEmpty().MaximumLength(ImportProject.NameMaxLength);
        RuleFor(c => c.LegacySystem).NotEmpty().MaximumLength(ImportProject.LegacySystemMaxLength);
        RuleFor(c => c.Description).MaximumLength(ImportProject.DescriptionMaxLength);
    }
}

public sealed class UpdateImportProjectValidator : AbstractValidator<UpdateImportProjectCommand>
{
    public UpdateImportProjectValidator()
    {
        RuleFor(c => c.Name).NotEmpty().MaximumLength(ImportProject.NameMaxLength);
        RuleFor(c => c.Description).MaximumLength(ImportProject.DescriptionMaxLength);
    }
}

public sealed class SetImportExclusionRulesValidator : AbstractValidator<SetImportExclusionRulesCommand>
{
    public SetImportExclusionRulesValidator()
    {
        RuleFor(c => c.SourceTable).NotEmpty().MaximumLength(ImportProject.SourceTableMaxLength);
        RuleFor(c => c.Rules).NotNull();
        RuleForEach(c => c.Rules).ChildRules(rule =>
        {
            rule.RuleFor(r => r.Column).NotEmpty().MaximumLength(ImportExclusionRule.ColumnMaxLength);
            rule.RuleFor(r => r.Match).Must(m => ImportExclusionMatches.All.Contains(m))
                .WithMessage("Choose how the rule reads its column.");
            rule.RuleFor(r => r.Reason).Must(r => ImportExclusionReasons.All.Contains(r))
                .WithMessage("Choose why the rows are excluded.");
        });
    }
}

public sealed class CreateImportExtractValidator : AbstractValidator<CreateImportExtractCommand>
{
    public CreateImportExtractValidator()
    {
        RuleFor(c => c.Label).NotEmpty().MaximumLength(ImportExtract.LabelMaxLength);
        RuleFor(c => c.AsOfUtc).NotEmpty().WithMessage("Say when the legacy system was read.");
    }
}

public sealed class StageImportFileValidator : AbstractValidator<StageImportFileCommand>
{
    public StageImportFileValidator()
    {
        RuleFor(c => c.SourceTable).NotEmpty().MaximumLength(ImportProject.SourceTableMaxLength);
        RuleFor(c => c.FileName).NotEmpty().MaximumLength(ImportSourceFile.FileNameMaxLength);
        RuleFor(c => c.Content).NotNull().WithMessage("Choose a file.");
        RuleFor(c => c.Kind).Must(k => ImportTableKinds.All.Contains(k))
            .WithMessage("Say whether the extract holds the table in full or as a delta.");
        RuleFor(c => c.Delimiter).Must(d => DelimitedTextFormat.AllowedDelimiters.Contains(d))
            .WithMessage("The delimiter is a comma, tab, pipe or semicolon.");
        RuleFor(c => c.Encoding).Must(e => ImportEncodings.All.Contains(e))
            .WithMessage("The encoding is UTF-8, Windows-1252 or UTF-16.");
    }
}

public sealed class GetImportStagedRowsValidator : AbstractValidator<GetImportStagedRowsQuery>
{
    public GetImportStagedRowsValidator()
    {
        RuleFor(q => q.FromRow).GreaterThan(0);
        RuleFor(q => q.PageSize).InclusiveBetween(1, GetImportStagedRowsQuery.MaxPageSize);
    }
}

// ---------------------------------------------------------------------------------------------------------------------
// Shared by the handlers
// ---------------------------------------------------------------------------------------------------------------------

/// <summary>Who sees the agency's import projects and files (roadmap 3.2): see <see cref="RecordAccess.CanReadImport"/>.</summary>
public static class ImportVisibility
{
    public static IQueryable<ImportProject> WhereVisibleTo(this IQueryable<ImportProject> query, RecordAccess access)
        => access.CanReadImport && access.AgencyId != Guid.Empty
            ? query.Where(x => x.AgencyId == access.AgencyId)
            : query.Where(_ => false);

    public static IQueryable<ImportExtract> WhereVisibleTo(this IQueryable<ImportExtract> query, RecordAccess access)
        => access.CanReadImport && access.AgencyId != Guid.Empty
            ? query.Where(x => x.AgencyId == access.AgencyId)
            : query.Where(_ => false);

    public static IQueryable<ImportSourceFile> WhereVisibleTo(this IQueryable<ImportSourceFile> query, RecordAccess access)
        => access.CanReadImport && access.AgencyId != Guid.Empty
            ? query.Where(x => x.AgencyId == access.AgencyId)
            : query.Where(_ => false);
}

internal static class ImportRules
{
    public const string ProjectNotFound = "Import project not found.";
    public const string FileNotFound = "Import file not found.";
    public const string ExtractNotFound = "Import extract not found.";
    public const string ChangedMeanwhile = "Someone else changed this project at the same time. Reload it and try again.";

    public static Guid RequireAgency(ITenantProvider tenant)
    {
        var agencyId = tenant.GetAgencyId();
        return agencyId == Guid.Empty ? throw new UnauthorizedAccessException("A legacy import needs an agency.") : agencyId;
    }

    public static async Task<ImportProject> FindProjectAsync(IApplicationDbContext db, Guid id, CancellationToken cancellationToken)
        => await db.ImportProjects.WhereVisibleTo(db.Access).FirstOrDefaultAsync(p => p.Id == id, cancellationToken)
           ?? throw new InvalidOperationException(ProjectNotFound);

    public static async Task<ImportSourceFile> FindFileAsync(IApplicationDbContext db, Guid id, CancellationToken cancellationToken)
        => await db.ImportSourceFiles.WhereVisibleTo(db.Access).FirstOrDefaultAsync(f => f.Id == id, cancellationToken)
           ?? throw new InvalidOperationException(FileNotFound);

    public static async Task<ImportExtract> FindExtractAsync(IApplicationDbContext db, Guid id, CancellationToken cancellationToken)
        => await db.ImportExtracts.WhereVisibleTo(db.Access).FirstOrDefaultAsync(e => e.Id == id, cancellationToken)
           ?? throw new InvalidOperationException(ExtractNotFound);

    public static void EnsureVersion(Modules.Records.Domain.Common.Primitives.AggregateRoot aggregate, long expectedVersion)
    {
        if (aggregate.Version != expectedVersion)
            throw new InvalidOperationException(ChangedMeanwhile);
    }

    public static ImportExtractDto ToDto(ImportExtract e, IEnumerable<ImportSourceFile> files)
    {
        var staged = files.Where(f => f.ExtractId == e.Id && f.Status == ImportFileStatuses.Staged).ToList();
        return new ImportExtractDto(e.Id, e.ProjectId, e.Label, e.AsOfUtc, e.Status, e.Version,
            e.Tables.OrderBy(t => t.SourceTable, StringComparer.OrdinalIgnoreCase)
                .Select(t => new ImportExtractTableDto(
                    t.SourceTable, t.Kind, t.ReportedRowCount,
                    staged.Where(f => ImportFileStager.SameTable(f.SourceTable, t.SourceTable)).Sum(f => f.RowCount)))
                .ToList());
    }

    public static ImportProjectDto ToDto(ImportProject p)
        => new(p.Id, p.Name, p.LegacySystem, p.Description, p.Status, p.Version, p.CreatedAt);

    public static ImportExclusionRuleDto ToDto(ImportExclusionRule r)
        => new(r.Id, r.SourceTable, r.Column, r.Match, r.Values, r.Reason);
}

// ---------------------------------------------------------------------------------------------------------------------
// Handlers
// ---------------------------------------------------------------------------------------------------------------------

public sealed class GetImportProjectsHandler(IApplicationDbContext db)
    : IRequestHandler<GetImportProjectsQuery, IReadOnlyList<ImportProjectDto>>
{
    public async Task<IReadOnlyList<ImportProjectDto>> Handle(GetImportProjectsQuery request, CancellationToken cancellationToken)
    {
        var projects = await db.ImportProjects.AsNoTracking().WhereVisibleTo(db.Access)
            .OrderByDescending(p => p.CreatedAt)
            .ToListAsync(cancellationToken);
        return projects.Select(ImportRules.ToDto).ToList();
    }
}

public sealed class GetImportProjectHandler(IApplicationDbContext db)
    : IRequestHandler<GetImportProjectQuery, ImportProjectDetailDto>
{
    public async Task<ImportProjectDetailDto> Handle(GetImportProjectQuery request, CancellationToken cancellationToken)
    {
        var project = await db.ImportProjects.AsNoTracking().WhereVisibleTo(db.Access)
                          .FirstOrDefaultAsync(p => p.Id == request.Id, cancellationToken)
                      ?? throw new InvalidOperationException(ImportRules.ProjectNotFound);
        var files = await db.ImportSourceFiles.AsNoTracking().WhereVisibleTo(db.Access)
            .Where(f => f.ProjectId == project.Id)
            .OrderBy(f => f.SourceTable).ThenBy(f => f.CreatedAt)
            .ToListAsync(cancellationToken);

        var extracts = await db.ImportExtracts.AsNoTracking().WhereVisibleTo(db.Access)
            .Where(e => e.ProjectId == project.Id)
            .OrderBy(e => e.AsOfUtc)
            .ToListAsync(cancellationToken);

        return new ImportProjectDetailDto(
            ImportRules.ToDto(project),
            project.ExclusionRules.OrderBy(r => r.SourceTable, StringComparer.OrdinalIgnoreCase).ThenBy(r => r.Column, StringComparer.OrdinalIgnoreCase)
                .Select(ImportRules.ToDto).ToList(),
            extracts.Select(e => ImportRules.ToDto(e, files)).ToList(),
            files.Select(ImportFileDto.From).ToList());
    }
}

public sealed class CreateImportProjectHandler(IApplicationDbContext db, ITenantProvider tenant)
    : IRequestHandler<CreateImportProjectCommand, ImportProjectDto>
{
    public async Task<ImportProjectDto> Handle(CreateImportProjectCommand request, CancellationToken cancellationToken)
    {
        var agencyId = ImportRules.RequireAgency(tenant);
        var legacySystem = request.LegacySystem.Trim();
        var lowered = legacySystem.ToLowerInvariant();

        // The legacy system's name is the namespace of its keys: one project per agency and system, whatever the case.
        var taken = await db.ImportProjects.AsNoTracking()
            .AnyAsync(p => p.AgencyId == agencyId && p.LegacySystem.ToLower() == lowered, cancellationToken);
        if (taken)
            throw new DomainException("import.project.legacy-system-taken",
                $"This agency already has an import project for the legacy system \"{legacySystem}\".");

        var project = ImportProject.Create(tenant.GetJurisdictionId(), agencyId, request.Name, legacySystem, request.Description);
        db.ImportProjects.Add(project);
        await db.SaveChangesAsync(cancellationToken);
        return ImportRules.ToDto(project);
    }
}

public sealed class UpdateImportProjectHandler(IApplicationDbContext db)
    : IRequestHandler<UpdateImportProjectCommand, ImportProjectDto>
{
    public async Task<ImportProjectDto> Handle(UpdateImportProjectCommand request, CancellationToken cancellationToken)
    {
        var project = await ImportRules.FindProjectAsync(db, request.Id, cancellationToken);
        ImportRules.EnsureVersion(project, request.ExpectedVersion);
        project.UpdateDetails(request.Name, request.Description);
        await SaveOrConflictAsync(db, cancellationToken);
        return ImportRules.ToDto(project);
    }

    internal static async Task SaveOrConflictAsync(IApplicationDbContext db, CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            throw new InvalidOperationException(ImportRules.ChangedMeanwhile, ex);
        }
    }
}

public sealed class SetImportExclusionRulesHandler(IApplicationDbContext db, IOptions<ImportOptions> options)
    : IRequestHandler<SetImportExclusionRulesCommand, ImportExclusionRulesResult>
{
    public async Task<ImportExclusionRulesResult> Handle(SetImportExclusionRulesCommand request, CancellationToken cancellationToken)
    {
        var project = await ImportRules.FindProjectAsync(db, request.ProjectId, cancellationToken);
        ImportRules.EnsureVersion(project, request.ExpectedVersion);

        var table = request.SourceTable.Trim();
        var specs = request.Rules
            .Select(r => new ImportExclusionRuleSpec(table, r.Column, r.Match, r.Values, r.Reason))
            .ToList();

        // A rule that cannot be applied to a file already staged is refused before anything changes: the rows it
        // exists to keep out would stay.
        var files = (await db.ImportSourceFiles.WhereVisibleTo(db.Access)
                .Where(f => f.ProjectId == project.Id && f.Status != ImportFileStatuses.Removed && f.Status != ImportFileStatuses.Failed)
                .ToListAsync(cancellationToken))
            .Where(f => ImportFileStager.SameTable(f.SourceTable, table))
            .ToList();
        if (files.Any(f => f.Status == ImportFileStatuses.Staging))
            throw new DomainException("import.exclusion.staging",
                "A file of this source table is being staged. Set the rules when it has finished.");
        foreach (var file in files)
        {
            var missing = specs.FirstOrDefault(s => ImportFileStager.IndexOf(file.Headers, s.Column.Trim()) < 0);
            if (missing is not null)
                throw new DomainException("import.exclusion.column",
                    $"The staged file \"{file.FileName}\" has no column \"{missing.Column.Trim()}\". Remove the file or change the rule.");
        }

        project.SetExclusionRules(table, specs);
        await UpdateImportProjectHandler.SaveOrConflictAsync(db, cancellationToken);

        // Apply the rules to everything staged for the table, in whichever extract.
        var emptier = new StagedRowEmptier(db, options.Value);
        long emptied = 0;
        var rules = project.ExclusionRulesFor(table);
        foreach (var file in files)
            emptied += await emptier.ApplyRulesAsync(file, rules, cancellationToken);

        return new ImportExclusionRulesResult(project.Version, emptied);
    }
}

public sealed class CreateImportExtractHandler(IApplicationDbContext db)
    : IRequestHandler<CreateImportExtractCommand, ImportExtractDto>
{
    public async Task<ImportExtractDto> Handle(CreateImportExtractCommand request, CancellationToken cancellationToken)
    {
        var project = await ImportRules.FindProjectAsync(db, request.ProjectId, cancellationToken);
        var asOf = DateTime.SpecifyKind(request.AsOfUtc, DateTimeKind.Utc);
        var label = request.Label.Trim();
        var lowered = label.ToLowerInvariant();

        // Extracts are ordered by when the source was read, so two cannot share the moment; and a label names one.
        var others = await db.ImportExtracts.AsNoTracking().WhereVisibleTo(db.Access)
            .Where(e => e.ProjectId == project.Id && (e.AsOfUtc == asOf || e.Label.ToLower() == lowered))
            .Select(e => new { e.Label, e.AsOfUtc })
            .ToListAsync(cancellationToken);
        if (others.Any(o => string.Equals(o.Label, label, StringComparison.OrdinalIgnoreCase)))
            throw new DomainException("import.extract.label-taken", $"This project already has an extract called \"{label}\".");
        if (others.Count > 0)
            throw new DomainException("import.extract.as-of-taken",
                "This project already has an extract read at that moment. Extracts are ordered by when the source was read.");

        var extract = ImportExtract.Create(project, label, asOf, DateTime.UtcNow);
        db.ImportExtracts.Add(extract);
        await db.SaveChangesAsync(cancellationToken);
        return ImportRules.ToDto(extract, []);
    }
}

public sealed class CompleteImportExtractHandler(IApplicationDbContext db, IOptions<ImportOptions> options)
    : IRequestHandler<CompleteImportExtractCommand, ImportExtractDto>
{
    public async Task<ImportExtractDto> Handle(CompleteImportExtractCommand request, CancellationToken cancellationToken)
    {
        var extract = await ImportRules.FindExtractAsync(db, request.ExtractId, cancellationToken);
        ImportRules.EnsureVersion(extract, request.ExpectedVersion);

        var files = await db.ImportSourceFiles.AsNoTracking().WhereVisibleTo(db.Access)
            .Where(f => f.ExtractId == extract.Id)
            .ToListAsync(cancellationToken);
        var now = DateTime.UtcNow;
        if (files.Any(f => f.Status == ImportFileStatuses.Staging && !f.IsAbandoned(now, options.Value.StagingAbandonedAfter)))
            throw new DomainException("import.extract.staging", "A file of this extract is still being staged.");
        if (files.FirstOrDefault(f => f.Status == ImportFileStatuses.Staging) is { } abandoned)
            throw new DomainException("import.extract.unfinished",
                $"The file \"{abandoned.FileName}\" was never staged in full. Remove it, and send it again if it belongs in the extract.");

        var stagedTables = files.Where(f => f.Status == ImportFileStatuses.Staged).Select(f => f.SourceTable).ToList();
        extract.Complete(stagedTables, request.ReportedRowCounts, now);
        await UpdateImportProjectHandler.SaveOrConflictAsync(db, cancellationToken);
        return ImportRules.ToDto(extract, files);
    }
}

public sealed class ReopenImportExtractHandler(IApplicationDbContext db)
    : IRequestHandler<ReopenImportExtractCommand, ImportExtractDto>
{
    public async Task<ImportExtractDto> Handle(ReopenImportExtractCommand request, CancellationToken cancellationToken)
    {
        var extract = await ImportRules.FindExtractAsync(db, request.ExtractId, cancellationToken);
        ImportRules.EnsureVersion(extract, request.ExpectedVersion);
        extract.Reopen();
        await UpdateImportProjectHandler.SaveOrConflictAsync(db, cancellationToken);
        var files = await db.ImportSourceFiles.AsNoTracking().WhereVisibleTo(db.Access)
            .Where(f => f.ExtractId == extract.Id)
            .ToListAsync(cancellationToken);
        return ImportRules.ToDto(extract, files);
    }
}

public sealed class StageImportFileHandler(IApplicationDbContext db, IOptions<ImportOptions> options)
    : IRequestHandler<StageImportFileCommand, ImportFileDto>
{
    public async Task<ImportFileDto> Handle(StageImportFileCommand request, CancellationToken cancellationToken)
    {
        var extract = await ImportRules.FindExtractAsync(db, request.ExtractId, cancellationToken);
        var project = await ImportRules.FindProjectAsync(db, extract.ProjectId, cancellationToken);
        var stager = new ImportFileStager(db, options.Value, TimeProvider.System);
        var file = await stager.StageAsync(
            project,
            extract,
            new StageFileRequest(request.SourceTable, request.FileName, request.Kind, request.Content, request.Delimiter, request.Encoding),
            cancellationToken);
        return ImportFileDto.From(file);
    }
}

public sealed class RemoveImportFileHandler(IApplicationDbContext db, ITenantProvider tenant, IOptions<ImportOptions> options)
    : IRequestHandler<RemoveImportFileCommand>
{
    public async Task Handle(RemoveImportFileCommand request, CancellationToken cancellationToken)
    {
        var file = await ImportRules.FindFileAsync(db, request.FileId, cancellationToken);
        if (file.Status == ImportFileStatuses.Removed)
            return;

        var now = DateTime.UtcNow;
        if (file.Status == ImportFileStatuses.Staging && !file.IsAbandoned(now, options.Value.StagingAbandonedAfter))
            throw new DomainException("import.file.status", "The file is still being staged. It can be removed once staging has finished or stopped.");
        if (file.Status == ImportFileStatuses.Staged)
        {
            // Rows that runs may read leave only while the extract is open; a failed or unfinished file holds none.
            var extract = await ImportRules.FindExtractAsync(db, file.ExtractId, cancellationToken);
            extract.EnsureOpen();
        }

        await db.ImportStagedRows.Where(r => r.FileId == file.Id).ExecuteDeleteAsync(cancellationToken);
        await db.ImportColumnProfiles.Where(p => p.FileId == file.Id).ExecuteDeleteAsync(cancellationToken);
        file.Remove(tenant.GetUserId(), now);
        await db.SaveChangesAsync(cancellationToken);
    }
}

public sealed class GetImportFileProfileHandler(IApplicationDbContext db, ICurrentUserContext currentUser)
    : IRequestHandler<GetImportFileProfileQuery, ImportFileProfileDto>
{
    public async Task<ImportFileProfileDto> Handle(GetImportFileProfileQuery request, CancellationToken cancellationToken)
    {
        var file = await db.ImportSourceFiles.AsNoTracking().WhereVisibleTo(db.Access)
                       .FirstOrDefaultAsync(f => f.Id == request.FileId, cancellationToken)
                   ?? throw new InvalidOperationException(ImportRules.FileNotFound);
        var columns = await db.ImportColumnProfiles.AsNoTracking()
            .Where(p => p.FileId == file.Id && p.AgencyId == file.AgencyId)
            .OrderBy(p => p.Ordinal)
            .ToListAsync(cancellationToken);

        // A value list is what staged rows say: only for someone who may read the rows (decision D25).
        var mayReadValues = currentUser.HasPermission(Permissions.ImportStagedData);
        return new ImportFileProfileDto(
            ImportFileDto.From(file),
            columns.Select(c => new ImportColumnProfileDto(
                c.Ordinal, c.Header, c.NonBlankCount, c.DistinctCount, c.DistinctCountCapped, c.MinLength, c.MaxLength,
                c.DateLikeCount, c.SsnLikeCount, mayReadValues ? c.ValueCounts : null)).ToList());
    }
}

public sealed class GetImportStagedRowsHandler(IApplicationDbContext db)
    : IRequestHandler<GetImportStagedRowsQuery, ImportStagedRowsPage>
{
    public async Task<ImportStagedRowsPage> Handle(GetImportStagedRowsQuery request, CancellationToken cancellationToken)
    {
        var file = await db.ImportSourceFiles.AsNoTracking().WhereVisibleTo(db.Access)
                       .FirstOrDefaultAsync(f => f.Id == request.FileId, cancellationToken)
                   ?? throw new InvalidOperationException(ImportRules.FileNotFound);

        var rows = await db.ImportStagedRows.AsNoTracking()
            .Where(r => r.FileId == file.Id && r.AgencyId == file.AgencyId && r.RowNumber >= request.FromRow)
            .OrderBy(r => r.RowNumber)
            .Take(request.PageSize)
            .ToListAsync(cancellationToken);

        return new ImportStagedRowsPage(
            file.Id,
            file.Headers,
            request.FromRow,
            file.RowCount,
            rows.Select(r => new ImportStagedRowDto(
                r.RowNumber,
                r.LineNumber,
                r.IsExcluded ? null : r.Values,
                r.ExclusionReason,
                r.Flags.HasFlag(ImportRowFlags.Malformed),
                r.Flags.HasFlag(ImportRowFlags.ControlCharactersRemoved),
                r.Flags.HasFlag(ImportRowFlags.IrregularQuoting))).ToList());
    }
}
