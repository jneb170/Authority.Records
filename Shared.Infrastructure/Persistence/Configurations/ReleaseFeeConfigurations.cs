using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.Persistence.Configurations;

/// <summary>
/// What a records request costs (roadmap 3.4, post-MVP 17 PR 2): one row per estimate, final charge or deposit asked for
/// earlier unpaid amounts, numbered within its request, with its lines. Amounts are whole cents.
/// </summary>
public sealed class ReleaseFeeStatementConfiguration : IEntityTypeConfiguration<ReleaseFeeStatement>
{
    public void Configure(EntityTypeBuilder<ReleaseFeeStatement> builder)
    {
        builder.ToTable("ReleaseFeeStatements");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();

        builder.Property(x => x.Kind).HasMaxLength(20).IsRequired();
        builder.Property(x => x.Status).HasMaxLength(20).IsRequired();
        // Thirteen rates as "Code=cents": about 200 characters at the largest amounts.
        builder.Property(x => x.Rates).HasMaxLength(400).IsRequired();
        builder.Property(x => x.RulesOfState).HasMaxLength(2).IsRequired();
        builder.Property(x => x.LessCostlyWay).HasMaxLength(ReleaseFeeStatements.TextMaxLength);
        // At most ten ids of 36 characters and their commas.
        builder.Property(x => x.CombinedRequestIds).HasMaxLength(400);
        builder.Property(x => x.Reason).HasMaxLength(ReleaseFeeStatements.TextMaxLength);
        builder.Property(x => x.SentMethod).HasMaxLength(20);
        builder.Property(x => x.Answer).HasMaxLength(20);
        builder.Property(x => x.WaiverGround).HasMaxLength(30);
        builder.Property(x => x.WaiverReason).HasMaxLength(ReleaseFeeStatements.TextMaxLength);
        builder.Ignore(x => x.IsDraft);
        builder.Ignore(x => x.IsSent);
        builder.Ignore(x => x.DueCents);
        builder.Ignore(x => x.IsItemizedStatement);
        builder.Ignore(x => x.CombinedWith);

        builder.HasIndex(x => new { x.RequestId, x.Sequence }).IsUnique();
        // One estimate goes out in one letter.
        builder.HasIndex(x => x.LetterId).IsUnique().HasFilter("\"LetterId\" IS NOT NULL");

        builder.OwnsMany(x => x.Lines, l =>
        {
            l.ToTable("ReleaseFeeLines");
            l.WithOwner().HasForeignKey(x => x.StatementId);
            l.HasKey(x => x.Id);
            l.Property(x => x.Id).ValueGeneratedNever();
            l.Property(x => x.Kind).HasMaxLength(20).IsRequired();
            l.Property(x => x.Purpose).HasMaxLength(20);
            l.Property(x => x.Rule).HasMaxLength(300);
            l.Property(x => x.Note).HasMaxLength(ReleaseFees.NoteMaxLength);
        });
        builder.Navigation(x => x.Lines).UsePropertyAccessMode(PropertyAccessMode.Field);

        // Two people changing one statement at once: the second save is refused.
        builder.Property(x => x.ContentVersion).IsConcurrencyToken();
    }
}

/// <summary>Money written down on a records request: a payment, a deposit or a refund. Never changed but to reverse it.</summary>
public sealed class ReleasePaymentConfiguration : IEntityTypeConfiguration<ReleasePayment>
{
    public void Configure(EntityTypeBuilder<ReleasePayment> builder)
    {
        builder.ToTable("ReleasePayments");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();

        builder.Property(x => x.Kind).HasMaxLength(20).IsRequired();
        builder.Property(x => x.Method).HasMaxLength(20).IsRequired();
        builder.Property(x => x.ReceiptNumber).HasMaxLength(ReleasePayments.ReceiptMaxLength);
        builder.Property(x => x.PayerName).HasMaxLength(ReleasePayments.PayerMaxLength);
        builder.Property(x => x.Note).HasMaxLength(ReleaseFeeStatements.TextMaxLength);
        builder.Property(x => x.ReversalReason).HasMaxLength(ReleaseFeeStatements.TextMaxLength);
        builder.Ignore(x => x.IsReversed);
        builder.Ignore(x => x.SignedCents);

        // Two people reversing one entry at once: the second finds it reversed already.
        builder.Property(x => x.ReversedAtUtc).IsConcurrencyToken();

        builder.HasIndex(x => new { x.RequestId, x.Sequence }).IsUnique();
        // A month's payments for the finance office.
        builder.HasIndex(x => new { x.AgencyId, x.PaidOn });
    }
}
