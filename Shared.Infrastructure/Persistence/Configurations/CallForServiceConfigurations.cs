using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Records.Domain.Entities.Interfaces;

namespace Shared.Infrastructure.Persistence.Configurations;

/// <summary>
/// The calls for service (roadmap 1G.0 PR 5a, D10, D11). One row per call, known by its connection and the source's key; the
/// unique index is what keeps two tries of one call's first message from adding it twice. The row's version
/// (<c>RowVersion</c>) keeps two updates from writing over each other: the later one is tried again and compared afresh.
/// </summary>
public sealed class CallForServiceConfiguration : IEntityTypeConfiguration<CallForService>
{
    public void Configure(EntityTypeBuilder<CallForService> builder)
    {
        builder.ToTable("CallsForService");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();

        builder.Property(x => x.SourceKey).HasMaxLength(CallForService.SourceKeyMaxLength).IsRequired();
        builder.Property(x => x.CallNumber).HasMaxLength(CallForService.CallNumberMaxLength).IsRequired();
        builder.Property(x => x.SourceCallId).HasMaxLength(CallForService.SourceCallIdMaxLength);
        builder.Property(x => x.DispatchReportNumber).HasMaxLength(CallForService.DispatchReportNumberMaxLength);
        builder.Property(x => x.TypeReceived).HasMaxLength(CallForService.TypeMaxLength).IsRequired();
        builder.Property(x => x.TypeReceivedKey).HasMaxLength(CallForService.TypeKeyMaxLength).IsRequired();
        builder.Property(x => x.TypeClosed).HasMaxLength(CallForService.TypeMaxLength);
        builder.Property(x => x.TypeClosedKey).HasMaxLength(CallForService.TypeKeyMaxLength);
        builder.Property(x => x.Priority).HasMaxLength(CallForService.PriorityMaxLength);
        builder.Property(x => x.Address).HasMaxLength(CallForService.AddressMaxLength);
        builder.Property(x => x.PlaceName).HasMaxLength(CallForService.PlaceNameMaxLength);
        builder.Property(x => x.City).HasMaxLength(CallForService.CityMaxLength);
        builder.Property(x => x.Units).HasMaxLength(CallForService.UnitsMaxLength);
        builder.Property(x => x.Officers).HasMaxLength(CallForService.OfficersMaxLength);
        builder.Property(x => x.Disposition).HasMaxLength(CallForService.DispositionMaxLength);
        builder.Property(x => x.ReportNeed).HasConversion<string>().HasMaxLength(CallForService.ReportNeedMaxLength).IsRequired();
        builder.Ignore(x => x.Stamp);

        builder.HasOne<InterfaceConnection>()
               .WithMany()
               .HasForeignKey(x => x.ConnectionId)
               .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(x => new { x.ConnectionId, x.SourceKey, x.SourceKeyUse })
               .IsUnique()
               .HasDatabaseName("IX_CallsForService_Connection_SourceKey_Use");
        // The list, newest first, and a day's numbers on one connection.
        builder.HasIndex(x => new { x.AgencyId, x.CallReceivedUtc });
        builder.HasIndex(x => new { x.ConnectionId, x.CallReceivedUtc });
        // The calls of one number, for each message of a call not held under its own key (CallForServiceWriter).
        builder.HasIndex(x => new { x.ConnectionId, x.CallNumber });

        builder.Property(x => x.RowVersion)
               .IsConcurrencyToken()
               .ValueGeneratedNever();
    }
}

/// <summary>A call's caller and remarks (D11), encrypted by the field protector and bound to the call: at most one row a call, deleted with it.</summary>
public sealed class CallRemarksConfiguration : IEntityTypeConfiguration<CallRemarks>
{
    public void Configure(EntityTypeBuilder<CallRemarks> builder)
    {
        builder.ToTable("CallRemarks");
        builder.HasKey(x => x.CallId);
        builder.Property(x => x.CallId).ValueGeneratedNever();
        builder.Property(x => x.Protected).IsRequired();
        builder.HasOne<CallForService>()
               .WithOne()
               .HasForeignKey<CallRemarks>(x => x.CallId)
               .OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(x => x.AgencyId);
    }
}

/// <summary>A call and a report started from it (D12). A linked call is kept as the report is, so its row refuses to go first.</summary>
public sealed class CallIncidentLinkConfiguration : IEntityTypeConfiguration<CallIncidentLink>
{
    public void Configure(EntityTypeBuilder<CallIncidentLink> builder)
    {
        builder.ToTable("CallIncidentLinks");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.HasOne<CallForService>()
               .WithMany()
               .HasForeignKey(x => x.CallId)
               .OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(x => new { x.CallId, x.IncidentId }).IsUnique();
        builder.HasIndex(x => x.IncidentId);
        builder.Property(x => x.RowVersion)
               .IsConcurrencyToken()
               .ValueGeneratedNever();
    }
}

/// <summary>The records a message names (D36): found by the record, deleted with the message.</summary>
public sealed class InterfaceMessageRecordConfiguration : IEntityTypeConfiguration<InterfaceMessageRecord>
{
    public void Configure(EntityTypeBuilder<InterfaceMessageRecord> builder)
    {
        builder.ToTable("InterfaceMessageRecords");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.RecordType).HasMaxLength(InterfaceMessageRecord.RecordTypeMaxLength).IsRequired();
        builder.HasOne<InterfaceMessage>()
               .WithMany()
               .HasForeignKey(x => x.MessageId)
               .OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(x => new { x.MessageId, x.RecordType, x.RecordId }).IsUnique();
        builder.HasIndex(x => new { x.RecordType, x.RecordId });
    }
}
