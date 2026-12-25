using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Records.Application.Reports.Facts;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Areas;

namespace Shared.Infrastructure.Persistence.Configurations;

// The report fact tables (roadmap 1.21, D33 to D35). Each is keyed by its grain and indexed on (agency, local date) and
// (agency, code, local date), the shapes every report filters by. The lengths follow the columns each value comes from.

internal static class ReportFactColumnLengths
{
    public const int Status = 30;
    public const int Code = 10;
    public const int Zip = 10;
    public const int City = 100;
    public const int CrimeAgainst = 20;
    public const int OfficerKey = 60;
    public const int Disposition = 50;
    public const int Screening = 20;
    public const int FilingStatus = 20;

    /// <summary>A value copied from the charge catalog (its crime-against, NIBRS code and level columns are 50 long).</summary>
    public const int ChargeText = 50;

    /// <summary>A few NIBRS codes, space-separated: an offense's weapons (three at most) or criminal activities (three).</summary>
    public const int CodeList = 20;

    public static void IncidentColumns<T>(EntityTypeBuilder<T> builder) where T : IncidentFactColumns
    {
        builder.Property(x => x.Status).HasMaxLength(Status).IsRequired();
        builder.Property(x => x.AreaZip).HasMaxLength(Zip);
        builder.Property(x => x.AreaCity).HasMaxLength(City);
        builder.Property(x => x.HundredBlock).HasMaxLength(Modules.Records.Domain.Common.HundredBlock.MaxLength);
        builder.Property(x => x.ExceptionalClearance).HasMaxLength(1);
        builder.HasIndex(x => new { x.AgencyId, x.OccurredDate });
        builder.HasIndex(x => new { x.AgencyId, x.EnteredDate });
    }

    public static void ArrestColumns<T>(EntityTypeBuilder<T> builder) where T : ArrestFactColumns
    {
        builder.Property(x => x.Status).HasMaxLength(Status).IsRequired();
        builder.Property(x => x.ArrestType).HasMaxLength(Code);
        builder.Property(x => x.NibrsArrestOffenseCode).HasMaxLength(Code);
        builder.Property(x => x.MostSeriousLevel).HasMaxLength(ChargeText);
        builder.Property(x => x.MostSeriousNibrsCode).HasMaxLength(ChargeText);
        builder.Property(x => x.AgeBand).HasMaxLength(ReportAgeBands.MaxLength).IsRequired();
        builder.Property(x => x.Sex).HasMaxLength(Code);
        builder.Property(x => x.Race).HasMaxLength(Code);
        builder.Property(x => x.Ethnicity).HasMaxLength(Code);
        builder.Property(x => x.AreaZip).HasMaxLength(Zip);
        builder.Property(x => x.AreaCity).HasMaxLength(City);
        builder.Property(x => x.HundredBlock).HasMaxLength(Modules.Records.Domain.Common.HundredBlock.MaxLength);
        builder.HasIndex(x => new { x.AgencyId, x.ArrestDate });
    }

    public static void CitationColumns<T>(EntityTypeBuilder<T> builder) where T : CitationFactColumns
    {
        builder.Property(x => x.Status).HasMaxLength(Status).IsRequired();
        builder.Property(x => x.OfficerKey).HasMaxLength(OfficerKey);
        builder.Property(x => x.AgeBand).HasMaxLength(ReportAgeBands.MaxLength).IsRequired();
        builder.Property(x => x.Sex).HasMaxLength(Code);
        builder.Property(x => x.Race).HasMaxLength(Code);
        builder.Property(x => x.Ethnicity).HasMaxLength(Code);
        builder.Property(x => x.AreaZip).HasMaxLength(Zip);
        builder.Property(x => x.AreaCity).HasMaxLength(City);
        builder.Property(x => x.HundredBlock).HasMaxLength(Modules.Records.Domain.Common.HundredBlock.MaxLength);
        builder.HasIndex(x => new { x.AgencyId, x.IssueDate });
    }
}

internal sealed class IncidentFactConfiguration : IEntityTypeConfiguration<IncidentFact>
{
    public void Configure(EntityTypeBuilder<IncidentFact> builder)
    {
        builder.ToTable("IncidentFacts");
        builder.HasKey(x => x.IncidentId);
        builder.Property(x => x.IncidentId).ValueGeneratedNever();
        ReportFactColumnLengths.IncidentColumns(builder);
        builder.Property(x => x.ReviewStatus).HasMaxLength(ReviewStatuses.MaxLength).IsRequired();
        builder.HasIndex(x => new { x.AgencyId, x.ApprovedDate });
    }
}

internal sealed class OffenseFactConfiguration : IEntityTypeConfiguration<OffenseFact>
{
    public void Configure(EntityTypeBuilder<OffenseFact> builder)
    {
        builder.ToTable("OffenseFacts");
        builder.HasKey(x => new { x.IncidentId, x.OffenseCode });
        ReportFactColumnLengths.IncidentColumns(builder);
        builder.Property(x => x.OffenseCode).HasMaxLength(ReportFactColumnLengths.Code).IsRequired();
        builder.Property(x => x.FbiCategory).HasMaxLength(NibrsOffenseGroups.MaxLength).IsRequired();
        builder.Property(x => x.CrimeAgainst).HasMaxLength(ReportFactColumnLengths.CrimeAgainst).IsRequired();
        builder.Property(x => x.LocationType).HasMaxLength(ReportFactColumnLengths.Code);
        builder.Property(x => x.MethodOfEntry).HasMaxLength(ReportFactColumnLengths.Code);
        builder.Property(x => x.Weapons).HasMaxLength(ReportFactColumnLengths.CodeList);
        builder.Property(x => x.CriminalActivities).HasMaxLength(ReportFactColumnLengths.CodeList);
        builder.HasIndex(x => new { x.AgencyId, x.OffenseCode, x.OccurredDate });
    }
}

internal sealed class VictimFactConfiguration : IEntityTypeConfiguration<VictimFact>
{
    public void Configure(EntityTypeBuilder<VictimFact> builder)
    {
        builder.ToTable("VictimFacts");
        builder.HasKey(x => new { x.VictimId, x.OffenseCode });
        ReportFactColumnLengths.IncidentColumns(builder);
        builder.Property(x => x.OffenseCode).HasMaxLength(ReportFactColumnLengths.Code).IsRequired();
        builder.Property(x => x.FbiCategory).HasMaxLength(NibrsOffenseGroups.MaxLength).IsRequired();
        builder.Property(x => x.CrimeAgainst).HasMaxLength(ReportFactColumnLengths.CrimeAgainst).IsRequired();
        builder.Property(x => x.VictimType).HasMaxLength(ReportFactColumnLengths.Code).IsRequired();
        builder.Property(x => x.AgeBand).HasMaxLength(ReportAgeBands.MaxLength).IsRequired();
        builder.Property(x => x.Sex).HasMaxLength(ReportFactColumnLengths.Code);
        builder.Property(x => x.Race).HasMaxLength(ReportFactColumnLengths.Code);
        builder.Property(x => x.Ethnicity).HasMaxLength(ReportFactColumnLengths.Code);
        builder.Property(x => x.ResidentStatus).HasMaxLength(ReportFactColumnLengths.Code);
        builder.Property(x => x.RelationshipCategory).HasMaxLength(ReportRelationshipCategories.MaxLength).IsRequired();
        builder.HasIndex(x => x.IncidentId);
        builder.HasIndex(x => new { x.AgencyId, x.OffenseCode, x.OccurredDate });
    }
}

internal sealed class ArrestFactConfiguration : IEntityTypeConfiguration<ArrestFact>
{
    public void Configure(EntityTypeBuilder<ArrestFact> builder)
    {
        builder.ToTable("ArrestFacts");
        builder.HasKey(x => x.ArrestId);
        builder.Property(x => x.ArrestId).ValueGeneratedNever();
        ReportFactColumnLengths.ArrestColumns(builder);
        builder.HasIndex(x => new { x.AgencyId, x.NibrsArrestOffenseCode, x.ArrestDate });
    }
}

internal sealed class ArrestChargeFactConfiguration : IEntityTypeConfiguration<ArrestChargeFact>
{
    public void Configure(EntityTypeBuilder<ArrestChargeFact> builder)
    {
        builder.ToTable("ArrestChargeFacts");
        builder.HasKey(x => new { x.ArrestId, x.ChargeId });
        ReportFactColumnLengths.ArrestColumns(builder);
        builder.Property(x => x.Level).HasMaxLength(ReportFactColumnLengths.ChargeText);
        builder.Property(x => x.NibrsCode).HasMaxLength(ReportFactColumnLengths.ChargeText);
        builder.Property(x => x.FbiCategory).HasMaxLength(NibrsOffenseGroups.MaxLength);
        builder.Property(x => x.CrimeAgainst).HasMaxLength(ReportFactColumnLengths.ChargeText);
        builder.Property(x => x.DpsOffenseCode).HasMaxLength(Charge.DpsOffenseCodeLength);
        builder.HasIndex(x => new { x.AgencyId, x.NibrsCode, x.ArrestDate });
        builder.HasIndex(x => x.ChargeId);
    }
}

internal sealed class CitationFactConfiguration : IEntityTypeConfiguration<CitationFact>
{
    public void Configure(EntityTypeBuilder<CitationFact> builder)
    {
        builder.ToTable("CitationFacts");
        builder.HasKey(x => x.CitationId);
        builder.Property(x => x.CitationId).ValueGeneratedNever();
        ReportFactColumnLengths.CitationColumns(builder);
        builder.HasIndex(x => new { x.AgencyId, x.OfficerKey, x.IssueDate });
    }
}

internal sealed class ViolationFactConfiguration : IEntityTypeConfiguration<ViolationFact>
{
    public void Configure(EntityTypeBuilder<ViolationFact> builder)
    {
        builder.ToTable("ViolationFacts");
        builder.HasKey(x => new { x.CitationId, x.ChargeId });
        ReportFactColumnLengths.CitationColumns(builder);
        builder.Property(x => x.Level).HasMaxLength(ReportFactColumnLengths.ChargeText);
        builder.Property(x => x.NibrsCode).HasMaxLength(ReportFactColumnLengths.ChargeText);
        builder.Property(x => x.FbiCategory).HasMaxLength(NibrsOffenseGroups.MaxLength);
        builder.Property(x => x.CrimeAgainst).HasMaxLength(ReportFactColumnLengths.ChargeText);
        builder.Property(x => x.DpsOffenseCode).HasMaxLength(Charge.DpsOffenseCodeLength);
        builder.HasIndex(x => new { x.AgencyId, x.NibrsCode, x.IssueDate });
        builder.HasIndex(x => x.ChargeId);
    }
}

internal sealed class ClearanceFactConfiguration : IEntityTypeConfiguration<ClearanceFact>
{
    public void Configure(EntityTypeBuilder<ClearanceFact> builder)
    {
        builder.ToTable("ClearanceFacts");
        builder.HasKey(x => new { x.IncidentId, x.SourceId });
        builder.Property(x => x.SourceType).HasMaxLength(ReportFactRecordTypes.MaxLength).IsRequired();
        builder.HasIndex(x => x.SourceId);
        builder.HasIndex(x => new { x.AgencyId, x.ClearedDate });
    }
}

internal sealed class CaseFactConfiguration : IEntityTypeConfiguration<CaseFact>
{
    public void Configure(EntityTypeBuilder<CaseFact> builder)
    {
        builder.ToTable("CaseFacts");
        builder.HasKey(x => x.CaseId);
        builder.Property(x => x.CaseId).ValueGeneratedNever();
        builder.Property(x => x.Status).HasMaxLength(ReportFactColumnLengths.Status).IsRequired();
        builder.Property(x => x.Disposition).HasMaxLength(ReportFactColumnLengths.Disposition);
        builder.Property(x => x.ScreeningDecision).HasMaxLength(ReportFactColumnLengths.Screening);
        builder.Property(x => x.LatestFilingStatus).HasMaxLength(ReportFactColumnLengths.FilingStatus);
        builder.HasIndex(x => x.IncidentId).IsUnique();
        builder.HasIndex(x => new { x.AgencyId, x.Status });
        builder.HasIndex(x => new { x.AgencyId, x.OpenedDate });
    }
}

/// <summary>The area of each layer a record is in (roadmap 1.12, D24): a copy of its stamp, with no foreign key to the layer, as no fact has one.</summary>
internal sealed class ReportFactAreaConfiguration : IEntityTypeConfiguration<ReportFactArea>
{
    public void Configure(EntityTypeBuilder<ReportFactArea> builder)
    {
        builder.ToTable("ReportFactAreas");
        builder.HasKey(x => new { x.RecordId, x.LayerId });
        builder.Property(x => x.RecordType).HasMaxLength(ReportFactRecordTypes.MaxLength).IsRequired();
        builder.Property(x => x.AreaCode).HasMaxLength(Area.CodeMaxLength);
        builder.Property(x => x.Method).HasMaxLength(20).IsRequired();
        // A report on some of a layer's areas.
        builder.HasIndex(x => new { x.LayerId, x.AreaCode });
    }
}

internal sealed class ReportFactsQueueEntryConfiguration : IEntityTypeConfiguration<ReportFactsQueueEntry>
{
    public void Configure(EntityTypeBuilder<ReportFactsQueueEntry> builder)
    {
        builder.ToTable("ReportFactsQueue");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.RecordType).HasMaxLength(ReportFactRecordTypes.MaxLength).IsRequired();
        builder.HasIndex(x => new { x.JurisdictionId, x.AgencyId, x.QueuedAtUtc });
        builder.HasIndex(x => x.RecordId);
    }
}

internal sealed class ReportFactsStateConfiguration : IEntityTypeConfiguration<ReportFactsState>
{
    public void Configure(EntityTypeBuilder<ReportFactsState> builder)
    {
        builder.ToTable("ReportFactsState");
        builder.HasKey(x => x.AgencyId);
        builder.Property(x => x.AgencyId).ValueGeneratedNever();
        builder.HasIndex(x => x.JurisdictionId);
        builder.Ignore(x => x.FirstFillCompleted);
    }
}
