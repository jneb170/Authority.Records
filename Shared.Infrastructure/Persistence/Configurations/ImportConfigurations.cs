using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Records.Domain.Entities.Import;

namespace Shared.Infrastructure.Persistence.Configurations;

/// <summary>Legacy import projects (roadmap 3.2): one per legacy system of an agency.</summary>
public sealed class ImportProjectConfiguration : IEntityTypeConfiguration<ImportProject>
{
    public void Configure(EntityTypeBuilder<ImportProject> builder)
    {
        builder.ToTable("ImportProjects");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();

        builder.Property(x => x.Name).HasMaxLength(ImportProject.NameMaxLength).IsRequired();
        builder.Property(x => x.LegacySystem).HasMaxLength(ImportProject.LegacySystemMaxLength).IsRequired();
        builder.Property(x => x.Description).HasMaxLength(ImportProject.DescriptionMaxLength);
        builder.Property(x => x.Status).HasMaxLength(20).IsRequired();

        // The legacy system's name is the namespace of its keys. The create handler refuses a second project for the
        // same system, whatever the case; the index is not unique because a later slice lets a closed project be
        // followed by a new one for the same system.
        builder.HasIndex(x => new { x.AgencyId, x.LegacySystem });

        builder.OwnsMany(x => x.ExclusionRules, r =>
        {
            r.ToTable("ImportExclusionRules");
            r.WithOwner().HasForeignKey(x => x.ProjectId);
            r.HasKey(x => x.Id);
            r.Property(x => x.Id).ValueGeneratedNever();
            r.Property(x => x.SourceTable).HasMaxLength(ImportProject.SourceTableMaxLength).IsRequired();
            r.Property(x => x.Column).HasMaxLength(ImportExclusionRule.ColumnMaxLength).IsRequired();
            r.Property(x => x.Match).HasMaxLength(20).IsRequired();
            r.Property(x => x.ValuesJson).HasMaxLength(ImportExclusionRule.ValuesJsonMaxLength).IsRequired();
            r.Property(x => x.Reason).HasMaxLength(20).IsRequired();
            r.Ignore(x => x.Values);
        });
        builder.Navigation(x => x.ExclusionRules).UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.Property(x => x.RowVersion)
               .IsConcurrencyToken()
               .ValueGeneratedNever();
    }
}

/// <summary>Extracts: what was read from the legacy system at one time, and how each holds its source tables.</summary>
public sealed class ImportExtractConfiguration : IEntityTypeConfiguration<ImportExtract>
{
    public void Configure(EntityTypeBuilder<ImportExtract> builder)
    {
        builder.ToTable("ImportExtracts");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();

        builder.Property(x => x.Label).HasMaxLength(ImportExtract.LabelMaxLength).IsRequired();
        builder.Property(x => x.Status).HasMaxLength(20).IsRequired();

        builder.HasOne<ImportProject>().WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Restrict);
        // A project's extracts in the order the source was read.
        builder.HasIndex(x => new { x.ProjectId, x.AsOfUtc });

        builder.OwnsMany(x => x.Tables, t =>
        {
            t.ToTable("ImportExtractTables");
            t.WithOwner().HasForeignKey(x => x.ExtractId);
            t.HasKey(x => x.Id);
            t.Property(x => x.Id).ValueGeneratedNever();
            t.Property(x => x.SourceTable).HasMaxLength(ImportProject.SourceTableMaxLength).IsRequired();
            t.Property(x => x.Kind).HasMaxLength(20).IsRequired();
        });
        builder.Navigation(x => x.Tables).UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.Property(x => x.RowVersion)
               .IsConcurrencyToken()
               .ValueGeneratedNever();
    }
}

/// <summary>Staged extract files: how each was read, its hash and its counts. The bytes are not kept (decision D4).</summary>
public sealed class ImportSourceFileConfiguration : IEntityTypeConfiguration<ImportSourceFile>
{
    public void Configure(EntityTypeBuilder<ImportSourceFile> builder)
    {
        builder.ToTable("ImportSourceFiles");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();

        builder.Property(x => x.SourceTable).HasMaxLength(ImportProject.SourceTableMaxLength).IsRequired();
        builder.Property(x => x.FileName).HasMaxLength(ImportSourceFile.FileNameMaxLength).IsRequired();
        builder.Property(x => x.Delimiter).HasMaxLength(1).IsRequired();
        builder.Property(x => x.DeclaredEncoding).HasMaxLength(ImportSourceFile.EncodingMaxLength).IsRequired();
        builder.Property(x => x.EncodingRead).HasMaxLength(ImportSourceFile.EncodingMaxLength);
        builder.Property(x => x.HeadersJson).IsRequired();
        builder.Property(x => x.Sha256).HasMaxLength(ImportSourceFile.Sha256Length);
        builder.Property(x => x.Status).HasMaxLength(20).IsRequired();
        builder.Property(x => x.FailureCode).HasMaxLength(ImportSourceFile.FailureCodeMaxLength);
        builder.Property(x => x.FailureMessage).HasMaxLength(ImportSourceFile.FailureMessageMaxLength);
        builder.Ignore(x => x.Headers);

        builder.HasOne<ImportProject>().WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<ImportExtract>().WithMany().HasForeignKey(x => x.ExtractId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(x => x.ExtractId);
        // A project's files by table, and the duplicate check by hash.
        builder.HasIndex(x => new { x.ProjectId, x.SourceTable, x.Status });
        builder.HasIndex(x => new { x.ProjectId, x.Sha256 });

        builder.Property(x => x.RowVersion)
               .IsConcurrencyToken()
               .ValueGeneratedNever();
    }
}

/// <summary>
/// Staged rows, verbatim (decision D5). The values are a JSON array held as text, the same on PostgreSQL and on the
/// tests' SQLite. The key is the file and the row's number in it, so rows are read back in file order without an
/// index of their own.
/// </summary>
public sealed class ImportStagedRowConfiguration : IEntityTypeConfiguration<ImportStagedRow>
{
    public void Configure(EntityTypeBuilder<ImportStagedRow> builder)
    {
        builder.ToTable("ImportStagedRows");
        builder.HasKey(x => new { x.FileId, x.RowNumber });
        builder.Property(x => x.RowNumber).ValueGeneratedNever();

        builder.Property(x => x.RowHash).HasMaxLength(ImportStagedRow.RowHashLength);
        builder.Property(x => x.ExclusionReason).HasMaxLength(20);
        builder.Ignore(x => x.Values);
        builder.Ignore(x => x.IsExcluded);

        builder.HasOne<ImportSourceFile>().WithMany().HasForeignKey(x => x.FileId).OnDelete(DeleteBehavior.Cascade);
    }
}

/// <summary>Column profiles of staged files, one row per column.</summary>
public sealed class ImportColumnProfileConfiguration : IEntityTypeConfiguration<ImportColumnProfile>
{
    public void Configure(EntityTypeBuilder<ImportColumnProfile> builder)
    {
        builder.ToTable("ImportColumnProfiles");
        builder.HasKey(x => new { x.FileId, x.Ordinal });
        builder.Property(x => x.Ordinal).ValueGeneratedNever();

        builder.Property(x => x.Header).HasMaxLength(ImportColumnProfile.HeaderMaxLength).IsRequired();
        builder.Ignore(x => x.ValueCounts);

        builder.HasOne<ImportSourceFile>().WithMany().HasForeignKey(x => x.FileId).OnDelete(DeleteBehavior.Cascade);
    }
}
