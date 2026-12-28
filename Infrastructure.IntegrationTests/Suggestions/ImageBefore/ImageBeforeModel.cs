using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;

namespace Infrastructure.IntegrationTests.Suggestions.ImageBefore;

// FROZEN COPY of how the release before roadmap 1G.0 PR 22 reads the engine's suggestions and source rows: the names its enums hold and
// the conversions of its entity configurations, as they stand at commit 8308f88f
// (Modules.Records.Domain/Entities/Interfaces/InterfaceSuggestion.cs and InterfaceRecordSource.cs,
// Shared.Infrastructure/Persistence/Configurations/InterfaceSuggestionConfigurations.cs).
//
// It is the image a rollback puts back on the schema and the rows this release leaves (automatic acceptance, A26). Do not change it to
// make a test pass, and do not point it at today's enums: a test that fails here says that the release before would fail on a page or in
// a worker. A later PR that adds a stored name keeps this file and proves itself against it, until a deploy has carried PR 22's tolerant
// readers (then the copy to prove against is PR 22's own model).

public enum InterfaceSuggestionKind
{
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
}

public enum InterfaceSuggestionRejection
{
    NoReportNeeded = 1,
    AlreadyReported,
    DuplicateCall,
    OtherAgency,
    ReportStands,
    WrongInformation,
}

public enum InterfaceSuggestionRefusal
{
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
}

public enum InterfaceReportField
{
    CallNumber = 1,
    ReportedOn,
    Location,
}

public sealed record InterfaceFieldChange(InterfaceReportField Field, string? Before, string? After);

/// <summary>A row of <c>InterfaceSuggestions</c>, with the columns that image reads through a conversion that fails on an unknown name.</summary>
public sealed class Suggestion
{
    public Guid Id { get; set; }
    public InterfaceSuggestionKind Kind { get; set; }
    public InterfaceSuggestionStatus Status { get; set; }
    public InterfaceSuggestionRejection? Rejection { get; set; }
    public InterfaceSuggestionRefusal? LastRefusal { get; set; }
    public InterfaceNoDraftReason? NoDraftReason { get; set; }
}

/// <summary>A row of <c>InterfaceRecordSources</c>, with its changes read as that image reads them.</summary>
public sealed class RecordSource
{
    public Guid Id { get; set; }
    public string ChangesJson { get; set; } = "[]";

    public IReadOnlyList<InterfaceFieldChange> Changes =>
        JsonSerializer.Deserialize<List<InterfaceFieldChange>>(ChangesJson, Json) ?? [];

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };
}

public sealed class ImageBeforeDb(DbContextOptions<ImageBeforeDb> options) : DbContext(options)
{
    public DbSet<Suggestion> Suggestions => Set<Suggestion>();
    public DbSet<RecordSource> Sources => Set<RecordSource>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Suggestion>(builder =>
        {
            builder.ToTable("InterfaceSuggestions");
            builder.HasKey(x => x.Id);
            builder.Property(x => x.Id).ValueGeneratedNever();
            builder.Property(x => x.Kind).HasConversion<string>().IsRequired();
            builder.Property(x => x.Status).HasConversion<string>().IsRequired();
            builder.Property(x => x.Rejection).HasConversion<string>();
            builder.Property(x => x.LastRefusal).HasConversion<string>();
            builder.Property(x => x.NoDraftReason).HasConversion<string>();
        });
        modelBuilder.Entity<RecordSource>(builder =>
        {
            builder.ToTable("InterfaceRecordSources");
            builder.HasKey(x => x.Id);
            builder.Property(x => x.Id).ValueGeneratedNever();
            builder.Property(x => x.ChangesJson).IsRequired();
            builder.Ignore(x => x.Changes);
        });
    }
}
