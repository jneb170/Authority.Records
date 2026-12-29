using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Infrastructure.IntegrationTests.Suggestions.ImagePr22;

// The model of the release that brought the rules per kind (roadmap 1G.0 PR 22), as it stood at its merge commit 3b9188fc, for the
// tables a later release writes while that image may be put back by a rollback: connections, their rules and the suggestions. A
// frozen copy (Documents/specs/1G.0-automatic-acceptance.md, "From image to image"): the names, the conversions and the three
// readers that decide what that image accepts are that commit's, so a row it cannot read, or reads as leave to accept, fails here
// as it would there. Do not change it, and do not replace it with the current model.
//
// Copied from, at 3b9188fc: InterfaceSuggestion.cs and InterfaceConnection.cs (the enums), InterfaceKinds.cs
// (InterfaceDestinationKind), InterfaceConnection.Accepting.cs (AcceptanceIsStopped), InterfaceConnectionAcceptance.cs (PositionOf,
// IsOn, the checkbox's kinds), InterfaceSuggestionConfigurations.cs (NameOrStandIn and which column has it),
// InterfaceConnectionConfigurations.cs, and EngineAnswer.RuleAsync (ImagePr22Db.AcceptsAsync).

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

public sealed class ImagePr22Db(DbContextOptions<ImagePr22Db> options) : DbContext(options)
{
    public DbSet<Suggestion> Suggestions => Set<Suggestion>();
    public DbSet<Connection> Connections => Set<Connection>();
    public DbSet<Rule> Rules => Set<Rule>();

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
