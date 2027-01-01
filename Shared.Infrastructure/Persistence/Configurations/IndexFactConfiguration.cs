using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Records.Domain.Common.History;

namespace Shared.Infrastructure.Persistence.Configurations;

/// <summary>
/// The past values of index records (roadmap 1.29, D2 and D23). It has no foreign key: a fact names a record of one of four tables, or of one of three
/// for its report, and the store catalog of court orders is what takes it along with them.
/// </summary>
internal sealed class IndexFactConfiguration : IEntityTypeConfiguration<IndexFact>
{
    public void Configure(EntityTypeBuilder<IndexFact> builder)
    {
        builder.ToTable("IndexFacts");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Ignore(x => x.Source);
        builder.Ignore(x => x.AlsoSource);

        builder.Property(x => x.SubjectType).HasMaxLength(IndexFact.SubjectTypeMaxLength).IsRequired();
        builder.Property(x => x.Field).HasMaxLength(IndexFact.FieldMaxLength).IsRequired();
        builder.Property(x => x.DateBasis).HasMaxLength(IndexFact.CodeMaxLength).IsRequired();
        builder.Property(x => x.DateAsWritten).HasMaxLength(IndexFact.DateAsWrittenMaxLength);
        builder.Property(x => x.Kind).HasMaxLength(IndexFact.CodeMaxLength).IsRequired();
        builder.Property(x => x.KindSaidBy).HasMaxLength(IndexFact.CodeMaxLength).IsRequired();
        builder.Property(x => x.SourceOwnerType).HasMaxLength(IndexFact.SubjectTypeMaxLength);
        builder.Property(x => x.AlsoSourceOwnerType).HasMaxLength(IndexFact.SubjectTypeMaxLength);
        builder.Property(x => x.Origin).HasMaxLength(IndexFact.CodeMaxLength).IsRequired();
        builder.Property(x => x.ImportRowKey).HasMaxLength(IndexFact.ImportRowKeyMaxLength);
        builder.Property(x => x.InErrorReason).HasMaxLength(IndexFact.ReasonMaxLength);

        // One record's history, and the facts a report gave, which an order looks for.
        builder.HasIndex(x => new { x.SubjectId, x.Field });
        builder.HasIndex(x => x.SourceOwnerId).HasFilter("\"SourceOwnerId\" IS NOT NULL");
        // The rest are in few facts, so each index holds those alone.
        builder.HasIndex(x => x.AlsoSourceOwnerId).HasFilter("\"AlsoSourceOwnerId\" IS NOT NULL");
        builder.HasIndex(x => new { x.ItemId, x.Field }).HasFilter("\"ItemId\" IS NOT NULL");
        builder.HasIndex(x => x.MergeId).HasFilter("\"MergeId\" IS NOT NULL");
        builder.HasIndex(x => x.ProposalId).HasFilter("\"ProposalId\" IS NOT NULL");
        builder.HasIndex(x => x.RefersToNameId).HasFilter("\"RefersToNameId\" IS NOT NULL");
        builder.HasIndex(x => x.CorrectsFactId).HasFilter("\"CorrectsFactId\" IS NOT NULL");
        builder.HasIndex(x => x.ClosedByOrderLineId).HasFilter("\"ClosedByOrderLineId\" IS NOT NULL");
        // An old system's row loaded twice is one fact (D24).
        builder.HasIndex(x => new { x.ImportProjectId, x.ImportRowKey, x.SubjectId, x.Field }).IsUnique()
            .HasFilter("\"ImportProjectId\" IS NOT NULL");
    }
}

internal sealed class IndexFactStateConfiguration : IEntityTypeConfiguration<IndexFactState>
{
    public void Configure(EntityTypeBuilder<IndexFactState> builder)
    {
        builder.ToTable("IndexFactState");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
    }
}
