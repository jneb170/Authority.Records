using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Infrastructure.IntegrationTests.Suggestions.ImagePr23;

// The model of the release that brought decisions, trials and the stop (roadmap 1G.0 PR 23, first part), as it stood at its merge commit e1b6679d, for the
// tables a later release writes while that image may be put back by a rollback: connections, their rules, the suggestions and the decisions. A frozen copy
// (Documents/specs/1G.0-automatic-acceptance.md, "From image to image"): the names, the conversions, and the two readers that decide what that image takes up
// and accepts are that commit's. Do not change it, and do not replace it with the current model.
//
// Copied from, at e1b6679d: InterfaceSuggestion.cs and InterfaceConnection.cs (the enums), InterfaceKinds.cs (InterfaceDestinationKind),
// InterfaceConnection.Accepting.cs (AcceptanceIsStopped), InterfaceConnectionAcceptance.cs (PositionOf, IsOn, the checkbox's kinds), InterfaceAcceptanceDecision.cs,
// InterfaceSuggestionConfigurations.cs, InterfaceConnectionConfigurations.cs, EngineAnswer.RuleAsync (ImagePr23Db.AcceptsAsync) and the due query of CallDraftWorker.cs
// (ImagePr23Db.DueAsync).

public enum InterfaceSuggestionKind
{
    Unknown = 0,
    NewReport = 1,
    ReportChange,
}

public enum InterfaceSuggestionStatus
{
    Waiting = 0,
    BeingAccepted,
    Accepted,
    Rejected,
    Undone,
    Withdrawn,
    Unknown,
}

public enum InterfaceSuggestionRejection
{
    AnotherReason = 0,
    NoReportNeeded = 1,
    AlreadyReported,
    DuplicateCall,
    OtherAgency,
    ReportStands,
    WrongInformation,
}

public enum InterfaceSuggestionRefusal
{
    AnotherReason = 0,
    NotPermitted = 1,
    Locked,
    WaitingForReview,
    NeedsAmendment,
    ChangedMeanwhile,
    NotValid,
    LimitReached,
    RuleRefused,
}

public enum InterfaceNoDraftReason
{
    OfficerNotMatched = 1,
    OfficerCannotStart,
    ReportMayExist,
    CallTooOld,
    NotMade,
    PlaceToChoose,
    ReportLocked,
    ReportInReview,
    ReportApproved,
    ReportFinished,
    ReportDiffers,
    ValueNotValid,
    DecidedBefore,
    UploaderCannotChange,
    ReportRestricted,
    CallAboutChild,
    LargeChange,
    NumberInUse,
    CorrectedOften,
    CallMayRepeat,
}

public enum InterfaceConnectionStatus
{
    Setup = 0,
    Test,
    Live,
    Paused,
    Retired,
}

public enum InterfaceDestinationKind
{
    Unspecified = 0,
    ReceivesNothing,
    OwnSystem,
    Jail,
    Prosecutor,
    StateCrimeReporting,
    StateRepository,
    Magistrate,
    MunicipalOrJusticeCourt,
    CriminalCourt,
    JuvenileJustice,
    OtherCriminalJusticeAgency,
    ChildProtectiveServices,
    StateRegistry,
    SharedIndex,
    VictimNotification,
}

public enum InterfaceAcceptancePosition
{
    Off = 0,
    Trial,
    On,
}

/// <summary>A row of <c>InterfaceSuggestions</c>: four names read with a stand-in, the older reason with the converter that fails.</summary>
public sealed class Suggestion
{
    public Guid Id { get; set; }
    public Guid ConnectionId { get; set; }
    public InterfaceSuggestionKind Kind { get; set; }
    public InterfaceSuggestionStatus Status { get; set; }
    public InterfaceSuggestionRejection? Rejection { get; set; }
    public InterfaceSuggestionRefusal? LastRefusal { get; set; }
    public InterfaceNoDraftReason? NoDraftReason { get; set; }
    public string? LeftReason { get; set; }
    public int Revision { get; set; }
    public DateTime? DraftDueUtc { get; set; }
    public DateTime? ClaimedUtc { get; set; }
    public int DraftTries { get; set; }
    public bool? AskedLive { get; set; }
}

/// <summary>A row of <c>InterfaceAcceptanceDecisions</c>: every name on it is text. That image has the batch's column and never fills it.</summary>
public sealed class Decision
{
    public Guid Id { get; set; }
    public Guid ConnectionId { get; set; }
    public Guid SuggestionId { get; set; }
    public int SuggestionRevision { get; set; }
    public string Kind { get; set; } = string.Empty;
    public string Position { get; set; } = string.Empty;
    public int RuleRevision { get; set; }
    public string Outcome { get; set; } = string.Empty;
    public string? Reason { get; set; }
    public Guid? BatchId { get; set; }
    public DateTime DecidedUtc { get; set; }
    public string? PersonDid { get; set; }
    public DateTime? PersonAnsweredUtc { get; set; }
}

/// <summary>A row of <c>InterfaceConnections</c>, with what that image reads of its acceptance.</summary>
public sealed class Connection
{
    public Guid Id { get; set; }
    public Guid AgencyId { get; set; }
    public InterfaceConnectionStatus Status { get; set; }
    public InterfaceDestinationKind AgreementDestinationKind { get; set; }
    public bool AcceptsAutomatically { get; set; }
    public DateTime? AcceptanceStoppedUtc { get; set; }
    public string? AcceptanceStopReason { get; set; }

    public bool AcceptanceIsStopped => AcceptanceStoppedUtc is not null || AcceptanceStopReason is not null;
}

/// <summary>A row of <c>InterfaceConnectionAcceptances</c>: the kind and the position are text, read by name.</summary>
public sealed class Rule
{
    public static readonly IReadOnlyList<string> OfTheCheckbox = ["report-draft", "report-correction"];

    public Guid Id { get; set; }
    public Guid AgencyId { get; set; }
    public Guid ConnectionId { get; set; }
    public string Kind { get; set; } = string.Empty;
    public string Position { get; set; } = nameof(InterfaceAcceptancePosition.Off);
    public string OptionsJson { get; set; } = "{}";
    public int Revision { get; set; }

    public InterfaceAcceptancePosition PositionNow => PositionOf(Position);

    public bool IsOn => PositionNow == InterfaceAcceptancePosition.On;

    public static InterfaceAcceptancePosition PositionOf(string? stored) =>
        stored is not null && Enum.TryParse<InterfaceAcceptancePosition>(stored, ignoreCase: false, out var position)
        && Enum.IsDefined(position) && position.ToString() == stored
            ? position
            : InterfaceAcceptancePosition.Off;
}

public sealed class NameOrStandIn<TEnum>(TEnum standIn) : ValueConverter<TEnum, string>(
    value => Stored(value, standIn),
    stored => Read(stored, standIn))
    where TEnum : struct, Enum
{
    private static string Stored(TEnum value, TEnum standIn) =>
        EqualityComparer<TEnum>.Default.Equals(value, standIn) || !Enum.IsDefined(value)
            ? throw new InvalidOperationException($"{typeof(TEnum).Name}.{value} stands for a name this release does not know, and is never written.")
            : value.ToString();

    private static TEnum Read(string stored, TEnum standIn) =>
        Enum.TryParse<TEnum>(stored, ignoreCase: false, out var value) && Enum.IsDefined(value) && value.ToString() == stored
        && !EqualityComparer<TEnum>.Default.Equals(value, standIn)
            ? value
            : standIn;
}

public sealed class ImagePr23Db(DbContextOptions<ImagePr23Db> options) : DbContext(options)
{
    public DbSet<Suggestion> Suggestions => Set<Suggestion>();
    public DbSet<Connection> Connections => Set<Connection>();
    public DbSet<Rule> Rules => Set<Rule>();
    public DbSet<Decision> Decisions => Set<Decision>();

    /// <summary>The suggestions that image's engine takes up at <paramref name="now"/> (its <c>CallDraftWorker.RunOnceAsync</c>, less the agencies it serves).</summary>
    public Task<List<Guid>> DueAsync(DateTime now, TimeSpan acceptTimeout)
    {
        var claimedBefore = now - acceptTimeout;
        return Suggestions.AsNoTracking()
            .Where(s => s.DraftDueUtc != null && s.DraftDueUtc <= now
                        && (s.Status == InterfaceSuggestionStatus.Waiting || (s.Status == InterfaceSuggestionStatus.BeingAccepted && s.ClaimedUtc <= claimedBefore))
                        && Connections.Any(c => c.Id == s.ConnectionId && c.Status == InterfaceConnectionStatus.Live))
            .OrderBy(s => s.DraftDueUtc).ThenBy(s => s.Id).Select(s => s.Id).ToListAsync();
    }

    /// <summary>
    /// Whether that image's engine accepts anything of <paramref name="kind"/> on the connection (its <c>EngineAnswer.RuleAsync</c>, less
    /// the options): nothing while either stop column is filled, nothing while the older column says off though both of the checkbox's
    /// kinds are on, and otherwise only under a rule whose position reads as on.
    /// </summary>
    public async Task<bool> AcceptsAsync(Guid connectionId, Guid agencyId, string kind)
    {
        var connection = await Connections.AsNoTracking()
            .Where(c => c.Id == connectionId && c.AgencyId == agencyId)
            .Select(c => new { c.AcceptanceStoppedUtc, c.AcceptanceStopReason, c.AcceptsAutomatically })
            .SingleOrDefaultAsync();
        if (connection is null || connection.AcceptanceStoppedUtc is not null || connection.AcceptanceStopReason is not null)
            return false;
        var rules = await Rules.AsNoTracking().Where(r => r.ConnectionId == connectionId && r.AgencyId == agencyId).ToListAsync();
        if (!connection.AcceptsAutomatically && Rule.OfTheCheckbox.All(key => rules.Exists(r => r.Kind == key && r.IsOn)))
            return false;
        return rules.SingleOrDefault(r => r.Kind == kind) is { IsOn: true };
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Suggestion>(builder =>
        {
            builder.ToTable("InterfaceSuggestions");
            builder.HasKey(x => x.Id);
            builder.Property(x => x.Id).ValueGeneratedNever();
            builder.Property(x => x.Kind).HasConversion(new NameOrStandIn<InterfaceSuggestionKind>(InterfaceSuggestionKind.Unknown)).IsRequired();
            builder.Property(x => x.Status).HasConversion(new NameOrStandIn<InterfaceSuggestionStatus>(InterfaceSuggestionStatus.Unknown)).IsRequired();
            builder.Property(x => x.Rejection).HasConversion(new NameOrStandIn<InterfaceSuggestionRejection>(InterfaceSuggestionRejection.AnotherReason));
            builder.Property(x => x.LastRefusal).HasConversion(new NameOrStandIn<InterfaceSuggestionRefusal>(InterfaceSuggestionRefusal.AnotherReason));
            builder.Property(x => x.NoDraftReason).HasConversion<string>();
        });
        modelBuilder.Entity<Connection>(builder =>
        {
            builder.ToTable("InterfaceConnections");
            builder.HasKey(x => x.Id);
            builder.Property(x => x.Id).ValueGeneratedNever();
            builder.Property(x => x.Status).HasConversion<string>().IsRequired();
            builder.Property(x => x.AgreementDestinationKind).HasConversion<string>().IsRequired();
            builder.Ignore(x => x.AcceptanceIsStopped);
        });
        modelBuilder.Entity<Decision>(builder =>
        {
            builder.ToTable("InterfaceAcceptanceDecisions");
            builder.HasKey(x => x.Id);
            builder.Property(x => x.Id).ValueGeneratedNever();
        });
        modelBuilder.Entity<Rule>(builder =>
        {
            builder.ToTable("InterfaceConnectionAcceptances");
            builder.HasKey(x => x.Id);
            builder.Property(x => x.Id).ValueGeneratedNever();
            builder.Ignore(x => x.PositionNow);
            builder.Ignore(x => x.IsOn);
        });
    }
}
