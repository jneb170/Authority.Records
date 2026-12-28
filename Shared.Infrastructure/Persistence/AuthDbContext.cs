using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Shared.Infrastructure.Audit.Integrity;
using Shared.Infrastructure.DemoVisits;
using AgencyEntity = Shared.Infrastructure.Identity.Agency;
using JurisdictionEntity = Shared.Infrastructure.Identity.Jurisdiction;
using UserAgencyEntity = Shared.Infrastructure.Identity.ApplicationUserAgency;

namespace Shared.Infrastructure.Persistence;

public class AuthDbContext : IdentityDbContext<Identity.ApplicationUser, IdentityRole, string>
{
    public AuthDbContext(DbContextOptions<AuthDbContext> options)
        : base(options) { }

    public DbSet<JurisdictionEntity> Jurisdictions => Set<JurisdictionEntity>();
    public DbSet<AgencyEntity> Agencies => Set<AgencyEntity>();
    public DbSet<UserAgencyEntity> UserAgencies => Set<UserAgencyEntity>();

    /// <summary>The roles people hold in an agency for dates (roadmap 1.3R, R11), beside their standing roles.</summary>
    public DbSet<Identity.RoleAssignment> RoleAssignments => Set<Identity.RoleAssignment>();

    /// <summary>Who is an agency's own personnel and who is not (roadmap 1.3R, R27).</summary>
    public DbSet<Identity.UserAgencyAttributes> UserAgencyAttributes => Set<Identity.UserAgencyAttributes>();

    // Roadmap 1.4 PR 5 (D7): the audit trail's keys and chain heads, kept apart from the records database it protects.
    public DbSet<AuditKey> AuditKeys => Set<AuditKey>();
    public DbSet<AuditEpoch> AuditEpochs => Set<AuditEpoch>();
    public DbSet<AuditChainHead> AuditChainHeads => Set<AuditChainHead>();
    public DbSet<AuditChainVerification> AuditChainVerifications => Set<AuditChainVerification>();
    public DbSet<AuditChainBreak> AuditChainBreaks => Set<AuditChainBreak>();
    // Roadmap 1.4 PR 5d: how far retention removed each access chain's start, and the retention each is kept under.
    public DbSet<AuditChainCheckpoint> AuditChainCheckpoints => Set<AuditChainCheckpoint>();
    public DbSet<AuditRetentionState> AuditRetentionStates => Set<AuditRetentionState>();
    public DbSet<AuditAlert> AuditAlerts => Set<AuditAlert>();
    public DbSet<AuditVerifierRun> AuditVerifierRuns => Set<AuditVerifierRun>();

    // Roadmap 1.5 (D1): the server's record of each signed-in session, keyed by the sid its cookie carries.
    public DbSet<Identity.UserSession> UserSessions => Set<Identity.UserSession>();

    // Roadmap 1.6 D13 (c), built by 1G.0 PR 2 (D30): the field key ring, apart from the records database whose values it protects.
    public DbSet<Security.FieldKey> FieldKeys => Set<Security.FieldKey>();

    // Roadmap 1.20 PR 4b (3.3 D29): which rows each carried-out order removed, kept apart from the database they went from.
    public DbSet<CourtOrderRegister.CourtOrderJournalEntry> CourtOrderJournalEntries => Set<CourtOrderRegister.CourtOrderJournalEntry>();

    /// <summary>The maintenance notice for every agency (roadmap 1.6, D32): one row at most.</summary>
    public DbSet<Identity.InstallationNotice> InstallationNotices => Set<Identity.InstallationNotice>();

    /// <summary>Who has tried the public demo (roadmap 0.1): here, because a reset of the demo empties the records database.</summary>
    public DbSet<RecordedDemoVisit> DemoVisits => Set<RecordedDemoVisit>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        builder.HasDefaultSchema("auth");

        // Roadmap 1.5 PR 6b (D14): the forced change's reason. Nullable, no default, so the previous image runs on the new schema.
        builder.Entity<Identity.ApplicationUser>(e =>
        {
            e.Property(u => u.PasswordChangeRequired).HasMaxLength(Identity.PasswordChangeReasons.MaxLength);

            // Roadmap 1.5 PR 5a (D12): the last authenticator code used. Left out of every save: Identity saves an account with
            // all its columns as it read them, so one read before a code was used would put the old step back and let the code
            // be used again. RecordsAuthenticatorTokenProvider alone writes it, by a conditional update.
            NeverSaved(e.Property(u => u.LastAuthenticatorStep).Metadata);

            // Roadmap 1.5 PR 6b (D14): when, and against which list, the password was last looked up. PasswordRecheck alone writes them.
            NeverSaved(e.Property(u => u.PasswordListCheckedUtc).Metadata);
            NeverSaved(e.Property(u => u.PasswordListVersion).HasMaxLength(Identity.PasswordRecheck.ListVersionMaxLength).Metadata);

            static void NeverSaved(IMutableProperty property)
            {
                property.SetBeforeSaveBehavior(PropertySaveBehavior.Ignore);
                property.SetAfterSaveBehavior(PropertySaveBehavior.Ignore);
            }
        });

        builder.Entity<JurisdictionEntity>(e =>
        {
            e.ToTable("Jurisdictions");
            e.HasKey(j => j.Id);
            e.Property(j => j.Name).IsRequired().HasMaxLength(200);
            e.Property(j => j.State).HasMaxLength(100);
            e.Property(j => j.Code).HasMaxLength(50);
        });

        builder.Entity<AgencyEntity>(e =>
        {
            e.ToTable("Agencies");
            e.HasKey(a => a.Id);
            e.Property(a => a.Name).IsRequired().HasMaxLength(200);
            e.Property(a => a.Code).HasMaxLength(50);
        });

        builder.Entity<UserAgencyEntity>(e =>
        {
            e.ToTable("UserAgencies");
            e.HasKey(ua => new { ua.UserId, ua.AgencyId });
        });

        builder.Entity<Identity.RoleAssignment>(e =>
        {
            e.ToTable("RoleAssignments");
            e.HasKey(a => a.Id);
            e.Property(a => a.Id).ValueGeneratedNever();
            e.Property(a => a.UserId).IsRequired();
            e.Property(a => a.RoleKey).IsRequired().HasMaxLength(Modules.Records.Domain.Entities.AgencyRole.KeyMaxLength);
            e.Property(a => a.Version).IsConcurrencyToken();
            e.Ignore(a => a.Note);
            e.Ignore(a => a.IsWithdrawn);
            // No foreign key to the account: the history stays when it is deleted (R29 ends what was open), and the audit log names it.
            e.HasIndex(a => new { a.UserId, a.AgencyId });
            e.HasIndex(a => new { a.AgencyId, a.RoleKey });
        });

        builder.Entity<Identity.UserAgencyAttributes>(e =>
        {
            e.ToTable("UserAgencyAttributes");
            e.HasKey(a => new { a.UserId, a.AgencyId });
            // Its own concurrency token: the audit row of a change names what the marker was, so that must be what it replaces.
            e.Property(a => a.Affiliation).HasConversion<string>().HasMaxLength(16).IsConcurrencyToken();
        });

        builder.Entity<CourtOrderRegister.CourtOrderJournalEntry>(e =>
        {
            e.ToTable("CourtOrderJournalEntries");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.Disposition).IsRequired().HasMaxLength(20);
            e.Property(x => x.Content).IsRequired();
            e.Property(x => x.ContentSha256).IsRequired().HasMaxLength(64);
            e.HasIndex(x => x.OrderId);
            // The entries not yet marked complete: few, and asked for every pass of the after-commit service.
            e.HasIndex(x => x.CompletedAtUtc).HasFilter("\"CompletedAtUtc\" IS NULL");
        });

        builder.Entity<Identity.InstallationNotice>(e =>
        {
            e.ToTable("InstallationNotices", t => t.HasCheckConstraint(
                "CK_InstallationNotices_One", $"\"Id\" = {Identity.InstallationNotice.OnlyId}"));
            e.HasKey(n => n.Id);
            e.Property(n => n.Id).ValueGeneratedNever();
            e.Property(n => n.Message).IsRequired().HasMaxLength(Modules.Records.Domain.Common.ConfigurationKeys.MaxMaintenanceNoticeLength);
            e.Property(n => n.ConcurrencyStamp).IsConcurrencyToken();
        });

        builder.Entity<RecordedDemoVisit>(e =>
        {
            e.ToTable("DemoVisits");
            e.HasKey(v => v.Id);
            e.Property(v => v.Id).ValueGeneratedNever();
            e.Property(v => v.SessionId).IsRequired().HasMaxLength(Identity.UserSession.IdLength);
            e.Property(v => v.Roles).IsRequired().HasMaxLength(RecordedDemoVisit.RolesMaxLength);
            e.Property(v => v.Address).HasMaxLength(RecordedDemoVisit.AddressMaxLength);
            e.Property(v => v.City).HasMaxLength(RecordedDemoVisit.PlaceMaxLength);
            e.Property(v => v.Region).HasMaxLength(RecordedDemoVisit.PlaceMaxLength);
            e.Property(v => v.Country).HasMaxLength(RecordedDemoVisit.PlaceMaxLength);
            e.HasIndex(v => v.StartedUtc);
            e.HasIndex(v => v.SessionId);
            // The few still to be looked up, asked for every minute.
            e.HasIndex(v => v.PlaceCheckedUtc).HasFilter("\"PlaceCheckedUtc\" IS NULL");
        });

        builder.Entity<AuditKey>(e =>
        {
            e.ToTable("AuditKeys");
            e.HasKey(k => k.Id);
            e.Property(k => k.Purpose).IsRequired().HasMaxLength(16);
            e.Property(k => k.Source).IsRequired().HasMaxLength(16);
            e.Property(k => k.KeyCheck).HasMaxLength(16);
            // One current key per purpose; a second process that made one at the same moment is refused and reads it.
            e.HasIndex(k => k.Purpose).IsUnique().HasFilter("\"RetiredUtc\" IS NULL");
        });

        builder.Entity<Security.FieldKey>(e =>
        {
            e.ToTable("FieldKeys");
            e.HasKey(k => k.Id);
            e.Property(k => k.Id).ValueGeneratedNever();
            e.Property(k => k.Purpose).IsRequired().HasMaxLength(Security.FieldKey.PurposeMaxLength);
            e.Property(k => k.ProtectedKey).IsRequired();
            // One current key per purpose; a second process that made one at the same moment is refused and reads it.
            e.HasIndex(k => k.Purpose).IsUnique().HasFilter("\"RetiredUtc\" IS NULL");
        });

        builder.Entity<AuditEpoch>(e =>
        {
            e.ToTable("AuditEpochs");
            e.HasKey(x => x.Number);
            e.Property(x => x.Number).ValueGeneratedNever();
            e.Property(x => x.Reason).IsRequired().HasMaxLength(32);
            e.Property(x => x.Mac).IsRequired().HasMaxLength(64);
        });

        builder.Entity<AuditChainHead>(e =>
        {
            e.ToTable("AuditChainHeads");
            e.HasKey(x => new { x.ChainId, x.Epoch });
            e.Property(x => x.ChainId).HasMaxLength(96);
            e.Property(x => x.Hash).IsRequired().HasMaxLength(64);
            // The MAC changes with every move, so a writer that read an older head (two sealers, or the sealer catching a
            // head up) is refused rather than moving it back.
            e.Property(x => x.Mac).IsRequired().HasMaxLength(64).IsConcurrencyToken();
        });

        builder.Entity<AuditChainVerification>(e =>
        {
            e.ToTable("AuditChainVerifications");
            e.HasKey(x => new { x.ChainId, x.Epoch });
            e.Property(x => x.ChainId).HasMaxLength(96);
            e.Property(x => x.VerifiedHash).HasMaxLength(64);
            e.Property(x => x.Mac).IsRequired().HasMaxLength(64);
        });

        builder.Entity<AuditChainBreak>(e =>
        {
            e.ToTable("AuditChainBreaks");
            e.HasKey(x => x.Id);
            e.Property(x => x.ChainId).IsRequired().HasMaxLength(96);
            e.Property(x => x.Kind).IsRequired().HasMaxLength(32);
            e.Property(x => x.Detail).HasMaxLength(512);
            e.Property(x => x.AcknowledgedReason).HasMaxLength(500);
            e.Property(x => x.EntryFingerprint).HasMaxLength(64);
            // The two MACs change with every save that changes what they cover (PR 5e): the record's with an acknowledgement, the
            // scope's with a run that records the break further. Both are concurrency tokens, so neither save overwrites the
            // other's (review round 3).
            e.Property(x => x.ScopeMac).HasMaxLength(64).IsConcurrencyToken();
            e.Property(x => x.Mac).IsRequired().HasMaxLength(64).IsConcurrencyToken();
            // A break is reported once, however many runs find it again.
            e.HasIndex(x => new { x.ChainId, x.Epoch, x.Sequence, x.Kind }).IsUnique();
        });

        builder.Entity<AuditChainCheckpoint>(e =>
        {
            e.ToTable("AuditChainCheckpoints");
            // Two processes that purge the same chain at once cannot both record the same checkpoint.
            e.HasKey(x => new { x.ChainId, x.Epoch, x.PurgedThroughSequence });
            e.Property(x => x.ChainId).HasMaxLength(96);
            e.Property(x => x.HashAtSequence).IsRequired().HasMaxLength(64);
            e.Property(x => x.Mac).IsRequired().HasMaxLength(64);
        });

        builder.Entity<AuditRetentionState>(e =>
        {
            e.ToTable("AuditRetentionStates");
            e.HasKey(x => x.ChainId);
            e.Property(x => x.ChainId).HasMaxLength(96);
            // Changes with every save, so a run that read an older state is refused rather than undoing a newer one.
            e.Property(x => x.Mac).IsRequired().HasMaxLength(64).IsConcurrencyToken();
        });

        builder.Entity<AuditAlert>(e =>
        {
            e.ToTable("AuditAlerts");
            e.HasKey(x => x.Id);
            e.Property(x => x.Kind).IsRequired().HasMaxLength(32);
            e.Property(x => x.ChainId).HasMaxLength(96);
            e.Property(x => x.Detail).HasMaxLength(AuditAlert.DetailLength);
            e.Property(x => x.AcknowledgedReason).HasMaxLength(500);
            e.Property(x => x.OpenKey).HasMaxLength(AuditAlert.OpenKeyLength);
            // One open alert for each kind, log and break; acknowledged ones (a null key) are kept beside it.
            e.HasIndex(x => x.OpenKey).IsUnique();
            e.HasIndex(x => x.BreakId);
            // Changes when it is acknowledged, so a second acknowledgement that read it open is refused.
            e.Property(x => x.Mac).IsRequired().HasMaxLength(64).IsConcurrencyToken();
        });

        builder.Entity<AuditVerifierRun>(e =>
        {
            e.ToTable("AuditVerifierRuns");
            e.HasKey(x => x.Name);
            e.Property(x => x.Name).HasMaxLength(32);
            e.Property(x => x.Mac).IsRequired().HasMaxLength(64);
        });

        builder.Entity<Identity.UserSession>(e =>
        {
            e.ToTable("UserSessions");
            e.HasKey(s => s.Id);
            e.Property(s => s.Id).HasMaxLength(Identity.UserSession.IdLength);
            e.Property(s => s.UserId).IsRequired();
            e.Property(s => s.AuthenticationMethods).IsRequired().HasMaxLength(Identity.SessionMethods.MaxLength);
            e.Property(s => s.EndReason).HasMaxLength(Identity.SessionEndReasons.MaxLength);
            // The rows go with the account (D1). Deleting an account ends its sessions first from PR 8; until then a cookie
            // whose row went with its account is refused as one the server does not know.
            e.HasOne<Identity.ApplicationUser>().WithMany().HasForeignKey(s => s.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(s => s.UserId);
            // The sweeper's reads: open sessions past their limit, idle ones (PR 3a), and ended rows past 30 days.
            e.HasIndex(s => new { s.EndedUtc, s.LastActivityUtc });
        });

        // The accounts' own timestamps are DateTimeOffset, which carries its offset; the audit integrity tables' are
        // DateTime named ...Utc, UTC instants, as in AppDbContext.
        DateTimeKindConvention.Apply(builder, postgres: Database.IsNpgsql());
    }
}
