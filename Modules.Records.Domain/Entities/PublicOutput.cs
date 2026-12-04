using System.Security.Cryptography;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Domain.Entities;

/// <summary>A preparer's decision about a row held on a media blotter (roadmap 1.21, D39(c)): who decided what, and when.</summary>
public sealed class PreparedPublicOutputDecision
{
    public Guid Id { get; private set; }
    public Guid PreparedOutputId { get; private set; }

    /// <summary>
    /// One of <see cref="PublicOutputs.Decisions"/>: a person's age confirmed (<see cref="Key"/> names the person), or a held
    /// row left out (<see cref="Key"/> names the row).
    /// </summary>
    public string Decision { get; private set; } = string.Empty;

    public string Key { get; private set; } = string.Empty;
    public Guid ByUserId { get; private set; }
    public DateTime AtUtc { get; private set; }

    private PreparedPublicOutputDecision() { } // EF

    internal PreparedPublicOutputDecision(Guid preparedOutputId, string decision, string key, Guid byUserId, DateTime atUtc)
    {
        Id = Guid.NewGuid();
        PreparedOutputId = preparedOutputId;
        Decision = decision;
        Key = key;
        ByUserId = byUserId;
        AtUtc = atUtc;
    }
}

/// <summary>
/// A media blotter or a table of public statistics prepared for issue (roadmap 1.21, <c>Documents/specs/1.21-reports.md</c>,
/// D40). It holds what will print, as the application composed it from the allow-list (<see cref="ContentJson"/>), the
/// fingerprint of that content, the preparer and the decisions about held rows. Issuing it rebuilds the output and refuses
/// when the rebuild's fingerprint differs or a held row is undecided; with the agency's default separation, nobody who
/// prepared it or decided a held row may issue it. It is never edited: preparing again makes a new one.
/// </summary>
public sealed class PreparedPublicOutput : AggregateRoot, IMultiTenant, IAgencyOwned, IContentVersioned
{
    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }

    /// <summary>One of <see cref="PublicOutputs.Kinds"/>.</summary>
    public string Kind { get; private set; } = string.Empty;

    /// <summary>A blotter's agency-local date; null for statistics.</summary>
    public DateOnly? BlotterDate { get; private set; }

    /// <summary>A statistics table's key in the fixed catalogue (D41); null for a blotter.</summary>
    public string? Table { get; private set; }

    /// <summary>A statistics table's period (<see cref="PublicOutputs.Periods"/>); null for a blotter.</summary>
    public string? Period { get; private set; }

    public DateOnly? PeriodStart { get; private set; }
    public DateOnly? PeriodEnd { get; private set; }

    /// <summary>What will print, composed by the application from the allow-list, as JSON. Never typed text about a person.</summary>
    public string ContentJson { get; private set; } = string.Empty;

    /// <summary>The SHA-256 of the included content only (1.19 D20), hex.</summary>
    public string Fingerprint { get; private set; } = string.Empty;

    /// <summary>The blotter's rows, or the table's figures, that will print.</summary>
    public int RowCount { get; private set; }

    /// <summary>Held rows (D39(c)) not yet decided when it was prepared: it cannot be issued while any is.</summary>
    public int HeldCount { get; private set; }

    public Guid PreparedByUserId { get; private set; }
    public DateTime PreparedAtUtc { get; private set; }

    /// <summary>One of <see cref="PublicOutputs.Statuses"/>.</summary>
    public string Status { get; private set; } = PublicOutputs.Prepared;

    /// <summary>The issued output, once issued.</summary>
    public Guid? IssuedOutputId { get; private set; }

    /// <inheritdoc />
    public Guid ContentVersion { get; private set; }

    private readonly List<PreparedPublicOutputDecision> _decisions = [];
    public IReadOnlyList<PreparedPublicOutputDecision> Decisions => _decisions.AsReadOnly();

    public bool IsIssued => Status == PublicOutputs.Issued;

    private PreparedPublicOutput() { } // EF Core materialization: must not raise events.

    /// <summary>A media blotter for one agency-local date (D38), with the preparer's decisions about held rows (D39(c)).</summary>
    public static PreparedPublicOutput PrepareBlotter(
        Guid jurisdictionId, Guid agencyId, DateOnly date, string contentJson, string fingerprint, int rowCount, int heldCount,
        IReadOnlyCollection<(string Decision, string Key)> decisions, Guid byUserId, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(decisions);
        var output = New(jurisdictionId, agencyId, PublicOutputs.MediaBlotter, contentJson, fingerprint, rowCount, heldCount, byUserId, nowUtc);
        output.BlotterDate = date;
        if (decisions.Count > PublicOutputs.MaxDecisions)
            throw new DomainException("public-output.decisions", $"At most {PublicOutputs.MaxDecisions} decisions can be recorded at once.");
        foreach (var (decision, key) in decisions.DistinctBy(d => (d.Decision, d.Key)))
        {
            if (!PublicOutputs.Decisions.Contains(decision))
                throw new DomainException("public-output.decision", $"'{decision}' is not a decision about a held row.");
            if (string.IsNullOrWhiteSpace(key) || key.Length > PublicOutputs.KeyMaxLength)
                throw new DomainException("public-output.decision", "A decision names the person or the row it is about.");
            output._decisions.Add(new PreparedPublicOutputDecision(output.Id, decision, key, byUserId, nowUtc));
        }
        output.Raise();
        return output;
    }

    /// <summary>A table of public statistics for one complete calendar period (D41).</summary>
    public static PreparedPublicOutput PrepareStatistics(
        Guid jurisdictionId, Guid agencyId, string table, string period, DateOnly periodStart, DateOnly periodEnd, string contentJson,
        string fingerprint, int cellCount, Guid byUserId, DateTime nowUtc)
    {
        if (string.IsNullOrWhiteSpace(table) || table.Length > PublicOutputs.TableMaxLength)
            throw new ArgumentException("A public table is named by its key.", nameof(table));
        if (!PublicOutputs.IsCalendarPeriod(period, periodStart, periodEnd))
            throw new DomainException("public-output.period", "Public statistics are issued only for a whole calendar month, quarter or year.");
        var output = New(jurisdictionId, agencyId, PublicOutputs.PublicStatistics, contentJson, fingerprint, cellCount, heldCount: 0, byUserId, nowUtc);
        output.Table = table;
        output.Period = period;
        output.PeriodStart = periodStart;
        output.PeriodEnd = periodEnd;
        output.Raise();
        return output;
    }

    private static PreparedPublicOutput New(
        Guid jurisdictionId, Guid agencyId, string kind, string contentJson, string fingerprint, int rowCount, int heldCount,
        Guid byUserId, DateTime nowUtc)
    {
        if (jurisdictionId == Guid.Empty) throw new ArgumentException("A public output belongs to a jurisdiction.", nameof(jurisdictionId));
        if (agencyId == Guid.Empty) throw new ArgumentException("A public output belongs to an agency.", nameof(agencyId));
        if (byUserId == Guid.Empty) throw new ArgumentException("A public output is prepared by a user.", nameof(byUserId));
        if (string.IsNullOrEmpty(contentJson)) throw new ArgumentException("A public output holds what it prints.", nameof(contentJson));
        if (fingerprint is not { Length: PublicOutputs.Sha256Length })
            throw new ArgumentException("A fingerprint is a hex SHA-256.", nameof(fingerprint));
        if (rowCount < 0) throw new ArgumentOutOfRangeException(nameof(rowCount));
        if (heldCount < 0) throw new ArgumentOutOfRangeException(nameof(heldCount));
        return new PreparedPublicOutput
        {
            Id = Guid.NewGuid(),
            JurisdictionId = jurisdictionId,
            AgencyId = agencyId,
            Kind = kind,
            ContentJson = contentJson,
            Fingerprint = fingerprint,
            RowCount = rowCount,
            HeldCount = heldCount,
            PreparedByUserId = byUserId,
            PreparedAtUtc = nowUtc,
            ContentVersion = Guid.NewGuid(),
        };
    }

    /// <summary>True when <paramref name="userId"/> prepared the output or decided one of its held rows (D40).</summary>
    public bool WasPreparedOrDecidedBy(Guid userId) => PreparedByUserId == userId || _decisions.Any(d => d.ByUserId == userId);

    /// <summary>The people whose ages the preparer confirmed (D39(c)).</summary>
    public IReadOnlySet<string> ConfirmedAges => _decisions.Where(d => d.Decision == PublicOutputs.AgeConfirmed).Select(d => d.Key).ToHashSet(StringComparer.Ordinal);

    /// <summary>The held rows the preparer left out (D39(c)).</summary>
    public IReadOnlySet<string> LeftOutRows => _decisions.Where(d => d.Decision == PublicOutputs.LeftOut).Select(d => d.Key).ToHashSet(StringComparer.Ordinal);

    /// <summary>Refuses an issue made against an output the issuer did not read: it is never changed, so only an issue moves it.</summary>
    public void EnsureVersion(Guid? expected)
    {
        if (expected is { } version && version != ContentVersion)
            throw new RecordVersionConflictException("prepared output");
    }

    /// <summary>
    /// Refuses to issue (D40) when it was issued already, a held row is undecided (<c>public-output-held-rows</c>), or the
    /// output built again now differs from what was prepared (<c>public-output-changed</c>).
    /// </summary>
    public void EnsureIssuable(string rebuiltFingerprint, int undecidedHeldRows)
    {
        if (IsIssued)
            throw new DomainException("public-output.issued", "This output was already issued. Prepare it again to issue a correction.");
        if (undecidedHeldRows > 0)
            throw new DomainException(PublicOutputCodes.HeldRows,
                "A row is held because a person's age is unknown. Prepare the output again, confirming that person's age or leaving the row out.");
        if (!string.Equals(rebuiltFingerprint, Fingerprint, StringComparison.Ordinal))
            throw new DomainException(PublicOutputCodes.Changed,
                "The records or the agency's settings changed since this output was prepared. Prepare it again and have it read before it is issued.");
    }

    /// <summary>Marks it issued, once the issued output is stored with its file (called by the issue command).</summary>
    public void MarkIssued(Guid issuedOutputId)
    {
        if (IsIssued)
            throw new DomainException("public-output.issued", "This output was already issued.");
        Status = PublicOutputs.Issued;
        IssuedOutputId = issuedOutputId;
        MarkContentChanged();
    }

    /// <inheritdoc />
    public void MarkContentChanged() => ContentVersion = Guid.NewGuid();

    /// <inheritdoc />
    public bool IsSavedSeparately(string column) => false;

    private void Raise() => AddDomainEvent(new PublicOutputPreparedDomainEvent(
        Id, Kind, BlotterDate, Table, Period, PeriodStart, RowCount, HeldCount, _decisions.Count));
}

/// <summary>The problem codes a public output refuses with (D40, the spec's "API Changes").</summary>
public static class PublicOutputCodes
{
    /// <summary>The records changed since the output was prepared (409).</summary>
    public const string Changed = "public-output-changed";

    /// <summary>A held row is undecided (422).</summary>
    public const string HeldRows = "public-output-held-rows";

    /// <summary>The preparer, or someone who decided a held row, may not issue it under the agency's separation (422).</summary>
    public const string Separation = "reports.separation";

    /// <summary>
    /// The table's period is still being blottered: a record it counts can still reach a media blotter (422; the owner's ruling
    /// of 4 December, public statistics only for a period whose blotters have all closed).
    /// </summary>
    public const string PeriodOpen = "public-output-period-open";
}

/// <summary>A record an issued blotter holds (D40): a <c>Sent</c> store, so a court order's list of copies that left finds it.</summary>
public sealed class IssuedPublicOutputRecord
{
    public Guid Id { get; private set; }
    public Guid IssuedOutputId { get; private set; }

    /// <summary>"Incident" or "Arrest".</summary>
    public string RecordType { get; private set; } = string.Empty;

    public Guid RecordId { get; private set; }

    private IssuedPublicOutputRecord() { } // EF

    internal IssuedPublicOutputRecord(Guid issuedOutputId, string recordType, Guid recordId)
    {
        Id = Guid.NewGuid();
        IssuedOutputId = issuedOutputId;
        RecordType = recordType;
        RecordId = recordId;
    }
}

/// <summary>
/// A figure an issued statistics table holds (D40, D43): its row and column, its value and whether it was suppressed. Kept so
/// a later issue that overlaps it suppresses every cell that would give a suppressed value back. Holds no record.
/// </summary>
public sealed class IssuedPublicOutputCell
{
    public Guid Id { get; private set; }
    public Guid IssuedOutputId { get; private set; }
    public string RowKey { get; private set; } = string.Empty;
    public string ColumnKey { get; private set; } = string.Empty;
    public int Value { get; private set; }
    public bool Suppressed { get; private set; }

    private IssuedPublicOutputCell() { } // EF

    internal IssuedPublicOutputCell(Guid issuedOutputId, string rowKey, string columnKey, int value, bool suppressed)
    {
        Id = Guid.NewGuid();
        IssuedOutputId = issuedOutputId;
        RowKey = rowKey;
        ColumnKey = columnKey;
        Value = value;
        Suppressed = suppressed;
    }
}

/// <summary>
/// A media blotter or a table of public statistics as it left the agency (roadmap 1.21, D40): the prepared output it came
/// from, who prepared and who issued it, its output number and the SHA-256 of its stored file, the earlier issue it
/// replaces, and for a blotter the records it holds, for statistics every figure. An issued output cannot be recalled and is
/// never changed: a correction is a new issue that replaces it.
/// </summary>
public sealed class IssuedPublicOutput : AggregateRoot, IMultiTenant, IAgencyOwned
{
    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }
    public string Kind { get; private set; } = string.Empty;
    public DateOnly? BlotterDate { get; private set; }
    public string? Table { get; private set; }
    public string? Period { get; private set; }
    public DateOnly? PeriodStart { get; private set; }
    public DateOnly? PeriodEnd { get; private set; }

    public Guid PreparedOutputId { get; private set; }
    public string Fingerprint { get; private set; } = string.Empty;

    /// <summary>The SHA-256 of the stored file, hex (1.19 D21).</summary>
    public string Sha256 { get; private set; } = string.Empty;

    /// <summary>The blotter's rows or the table's figures.</summary>
    public int RowCount { get; private set; }

    /// <summary>The output log's row, and the number printed on every page.</summary>
    public Guid OutputId { get; private set; }

    public string OutputNumber { get; private set; } = string.Empty;

    /// <summary>The earlier issue of the same blotter date, or of the same table and period, that this one corrects.</summary>
    public Guid? ReplacesId { get; private set; }

    public Guid PreparedByUserId { get; private set; }
    public Guid IssuedByUserId { get; private set; }
    public DateTime IssuedAtUtc { get; private set; }

    private readonly List<IssuedPublicOutputRecord> _records = [];
    public IReadOnlyList<IssuedPublicOutputRecord> Records => _records.AsReadOnly();

    private readonly List<IssuedPublicOutputCell> _cells = [];
    public IReadOnlyList<IssuedPublicOutputCell> Cells => _cells.AsReadOnly();

    private IssuedPublicOutput() { } // EF Core materialization: must not raise events.

    /// <summary>
    /// Issues <paramref name="prepared"/> (D40), which the caller has checked with <see cref="PreparedPublicOutput.EnsureIssuable"/>
    /// and marks issued in the same save. A blotter names its records; a statistics table keeps its figures.
    /// </summary>
    public static IssuedPublicOutput Issue(
        PreparedPublicOutput prepared, Guid outputId, string outputNumber, string sha256,
        IReadOnlyCollection<(string RecordType, Guid RecordId)> records,
        IReadOnlyCollection<(string RowKey, string ColumnKey, int Value, bool Suppressed)> cells,
        Guid? replacesId, Guid byUserId, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(prepared);
        ArgumentNullException.ThrowIfNull(records);
        ArgumentNullException.ThrowIfNull(cells);
        if (prepared.IsIssued)
            throw new DomainException("public-output.issued", "This output was already issued.");
        if (outputId == Guid.Empty || string.IsNullOrWhiteSpace(outputNumber))
            throw new ArgumentException("An issued output is logged under its output number.");
        if (sha256 is not { Length: PublicOutputs.Sha256Length })
            throw new ArgumentException("The file's SHA-256 is hex.", nameof(sha256));
        if (byUserId == Guid.Empty)
            throw new ArgumentException("An output is issued by a user.", nameof(byUserId));
        if (prepared.Kind == PublicOutputs.PublicStatistics && records.Count > 0)
            throw new ArgumentException("Public statistics name no record.", nameof(records));
        if (prepared.Kind == PublicOutputs.MediaBlotter && cells.Count > 0)
            throw new ArgumentException("A blotter keeps its records, not figures.", nameof(cells));

        var issued = new IssuedPublicOutput
        {
            Id = Guid.NewGuid(),
            JurisdictionId = prepared.JurisdictionId,
            AgencyId = prepared.AgencyId,
            Kind = prepared.Kind,
            BlotterDate = prepared.BlotterDate,
            Table = prepared.Table,
            Period = prepared.Period,
            PeriodStart = prepared.PeriodStart,
            PeriodEnd = prepared.PeriodEnd,
            PreparedOutputId = prepared.Id,
            Fingerprint = prepared.Fingerprint,
            Sha256 = sha256,
            RowCount = prepared.RowCount,
            OutputId = outputId,
            OutputNumber = outputNumber.Trim(),
            ReplacesId = replacesId,
            PreparedByUserId = prepared.PreparedByUserId,
            IssuedByUserId = byUserId,
            IssuedAtUtc = nowUtc,
        };
        foreach (var (recordType, recordId) in records.Distinct())
            issued._records.Add(new IssuedPublicOutputRecord(issued.Id, recordType, recordId));
        foreach (var (row, column, value, suppressed) in cells)
        {
            if (row.Length > PublicOutputs.CellKeyMaxLength || column.Length > PublicOutputs.CellKeyMaxLength)
                throw new ArgumentException("A cell's key is too long.", nameof(cells));
            issued._cells.Add(new IssuedPublicOutputCell(issued.Id, row, column, value, suppressed));
        }
        issued.AddDomainEvent(new PublicOutputIssuedDomainEvent(
            issued.Id, issued.Kind, issued.BlotterDate, issued.Table, issued.Period, issued.PeriodStart, issued.OutputNumber,
            issued._records.Count, issued._cells.Count, replacesId));
        return issued;
    }
}

/// <summary>
/// The file of an issued public output, stored exactly as it left the agency and never changed (D40, as 1.19 D21): a later
/// download returns these bytes, whatever the records or the settings say since. Not an aggregate, so the jurisdiction and
/// agency query filters are added by hand.
/// </summary>
public sealed class IssuedPublicOutputFile : IMultiTenant, IAgencyOwned
{
    public Guid Id { get; private set; }
    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }
    public Guid IssuedOutputId { get; private set; }
    public byte[] Content { get; private set; } = [];
    public string Sha256 { get; private set; } = string.Empty;
    public int Length { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }

    private IssuedPublicOutputFile() { } // EF Core materialization

    /// <summary>The file of <paramref name="issued"/>, written once when it is issued.</summary>
    public static IssuedPublicOutputFile For(IssuedPublicOutput issued, byte[] content, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(issued);
        ArgumentNullException.ThrowIfNull(content);
        if (content.Length == 0)
            throw new ArgumentException("An issued output's file is not empty.", nameof(content));
        var sha = HashOf(content);
        if (!string.Equals(sha, issued.Sha256, StringComparison.Ordinal))
            throw new ArgumentException("The file is not the one the issued output records.", nameof(content));
        return new IssuedPublicOutputFile
        {
            Id = Guid.NewGuid(),
            JurisdictionId = issued.JurisdictionId,
            AgencyId = issued.AgencyId,
            IssuedOutputId = issued.Id,
            Content = content.ToArray(),
            Sha256 = sha,
            Length = content.Length,
            CreatedAtUtc = nowUtc,
        };
    }

    public static string HashOf(byte[] content) => Convert.ToHexString(SHA256.HashData(content));
}
