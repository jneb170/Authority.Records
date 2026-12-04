using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.Persistence.Configurations
{
    internal class ArrestConfiguration : IEntityTypeConfiguration<Arrest>
    {
        public void Configure(EntityTypeBuilder<Arrest> builder)
        {
            builder.HasKey(x => x.Id);

            builder.Property(x => x.RecordNumber)
                   .ValueGeneratedOnAdd()
                   .UseIdentityByDefaultColumn()
                   .HasIdentityOptions(startValue: 10000);

            builder.HasIndex(x => x.RecordNumber)
                   .IsUnique();

            builder.Property(x => x.ArrestTypeId)
                   .IsRequired(false);

            builder.Property(x => x.ArrestNum)
                   .HasMaxLength(50)
                   .IsRequired(false);

            builder.Property(x => x.NameId).IsRequired(false);
            builder.Property(x => x.PrimaryIncidentId).IsRequired(false);
            builder.Property(x => x.LocationId).IsRequired(false);

            // #134 step 2: ArrestedAt as UTC plus offset and zone, dual-written beside it.
            builder.Property(x => x.TimeZoneId).HasMaxLength(RecordTimeZone.MaxIdLength).IsRequired(false);

            // NIBRS arrestee fields (roadmap 1.2), codes only: DE 43 and DE 45 to DE 52.
            builder.Property(x => x.NibrsTypeOfArrest).HasMaxLength(1);
            builder.Property(x => x.NibrsArrestOffenseCode).HasMaxLength(3);
            builder.Property(x => x.NibrsArmedWith).HasMaxLength(16);
            builder.Property(x => x.NibrsAge).HasMaxLength(4);
            builder.Property(x => x.NibrsSex).HasMaxLength(1);
            builder.Property(x => x.NibrsRace).HasMaxLength(1);
            builder.Property(x => x.NibrsEthnicity).HasMaxLength(1);
            builder.Property(x => x.NibrsResidentStatus).HasMaxLength(1);
            builder.Property(x => x.NibrsJuvenileDisposition).HasMaxLength(1);
            builder.Ignore(x => x.NibrsArrestee);

            builder.HasIndex(x => x.NameId);
            builder.HasIndex(x => x.PrimaryIncidentId);

            builder.HasOne<Name>()
                   .WithMany()
                   .HasForeignKey(x => x.NameId)
                   .OnDelete(DeleteBehavior.Restrict);

            builder.HasOne<Incident>()
                   .WithMany()
                   .HasForeignKey(x => x.PrimaryIncidentId)
                   .OnDelete(DeleteBehavior.Restrict);
        }
    }
}
