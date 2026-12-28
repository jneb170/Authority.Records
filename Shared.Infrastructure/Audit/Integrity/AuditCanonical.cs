using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Modules.Records.Application.ReadModels;

namespace Shared.Infrastructure.Audit.Integrity;

/// <summary>
/// The canonical form, version 1, that every audit digest and MAC is computed over (roadmap 1.4 PR 5,
/// <c>Documents/specs/1.4-complete-audit.md</c>, "Integrity"). Each value is written with its field's name, a type tag,
/// whether it is null, and its length, so no two different rows can encode to the same bytes, and a column added later
/// is never covered silently: it needs a version 2 with its own label.
/// </summary>
/// <remarks>
/// Text is UTF-8 as stored; an id is lower-case <c>D</c> format; a time is Unix milliseconds (the row's time is cut to
/// the millisecond before it is MAC'd, so every provider stores exactly that); a number is invariant decimal. Each
/// purpose starts with its own label, so a MAC of one kind can never be passed off as another.
/// </remarks>
internal static class AuditCanonical
{
    public const string ContentLabel = "authority-records/audit/content/v1";
    public const string RowLabel = "authority-records/audit/row/v1";
    public const string ChainLabel = "authority-records/audit/chain/v1";
    public const string HeadLabel = "authority-records/audit/head/v1";
    public const string EpochLabel = "authority-records/audit/epoch/v1";
    public const string VerificationLabel = "authority-records/audit/verification/v1";
    public const string BreakLabel = "authority-records/audit/break/v1";
    public const string CheckpointLabel = "authority-records/audit/checkpoint/v1";
    public const string RetentionLabel = "authority-records/audit/retention/v1";
    public const string BreakScopeLabel = "authority-records/audit/break-scope/v1";
    public const string AlertLabel = "authority-records/audit/alert/v1";
    public const string EntryFingerprintLabel = "authority-records/audit/entry-fingerprint/v1";
    public const string VerifierRunLabel = "authority-records/audit/verifier-run/v1";
    public const string KeyCheckLabel = "authority-records/audit/key-check/v1";
    public const string IdentifierTokenLabel = "authority-records/audit/identifier-token/v1";

    /// <summary>An evidence custody event's canonical form, format version 1 (roadmap 1.11, D21; <c>CustodyDigest</c>).</summary>
    public const string CustodyEventLabel = "authority-records/evidence/custody-event/v1";

    /// <summary>The same, format version 2: with the review day and the method of destruction.</summary>
    public const string CustodyEventLabelV2 = "authority-records/evidence/custody-event/v2";

    /// <summary>The same, format version 3: with what whoever carried a disposition out attested.</summary>
    public const string CustodyEventLabelV3 = "authority-records/evidence/custody-event/v3";

    /// <summary>The same, format version 4: with whom the item went back to, who took it and what they showed.</summary>
    public const string CustodyEventLabelV4 = "authority-records/evidence/custody-event/v4";

    /// <summary>The content fields: what 1.20 may later replace by a tombstone backed by a row in the records chain.</summary>
    public static byte[] Content(AuditLogReadModel row, IReadOnlyList<AuditEntrySubjectReadModel> subjects)
    {
        var w = new Writer(ContentLabel);
        w.Text("RecordType", row.RecordType);
        w.Id("AggregateId", row.AggregateId);
        w.Number("RecordNumber", row.RecordNumber);
        w.Id("RestrictedRecordId", row.RestrictedRecordId);
        w.Text("Message", row.Message);
        w.Text("Payload", row.Payload);
        w.Number("Subjects", subjects.Count);
        foreach (var subject in subjects.OrderBy(s => s.Ordinal))
        {
            w.Number("Ordinal", subject.Ordinal);
            w.Text("SubjectRecordType", subject.RecordType);
            w.Id("SubjectRecordId", subject.RecordId);
            w.Number("SubjectRecordNumber", subject.RecordNumber);
        }
        return w.ToArray();
    }

    /// <summary>Every other column of the row, and the digest of its content, for the row MAC.</summary>
    public static byte[] Row(AuditLogReadModel row, string contentDigest, Guid keyId)
    {
        var w = new Writer(RowLabel);
        w.Id("Id", row.Id);
        w.Id("EventId", row.EventId);
        w.Text("EventType", row.EventType);
        w.Text("Severity", row.Severity);
        w.Time("OccurredOnUtc", row.OccurredOnUtc);
        w.Id("JurisdictionId", row.JurisdictionId);
        w.Id("AgencyId", row.AgencyId);
        w.Number("AggregateVersion", row.AggregateVersion);
        w.Text("ActionType", row.ActionType);
        w.Text("Category", row.Category);
        w.Text("Outcome", row.Outcome);
        w.Text("Source", row.Source);
        w.Id("UserId", row.UserId);
        w.Text("UserDisplayName", row.UserDisplayName);
        w.Text("ClientAddress", row.ClientAddress);
        w.Text("SessionId", row.SessionId);
        w.Id("CorrelationId", row.CorrelationId);
        w.Text("RequestName", row.RequestName);
        w.Number("DurationMs", row.DurationMs);
        w.Number("ResponseBytes", row.ResponseBytes);
        w.Number("SubjectCount", row.SubjectCount);
        w.Text("ContentDigest", contentDigest);
        w.Id("RowMacKeyId", keyId);
        return w.ToArray();
    }

    /// <summary>A sealed row's place in its chain, for its chain hash.</summary>
    public static byte[] Chain(
        string chainId, long sequence, string? previousHash, string? rowMac, Guid? rowMacKeyId, string? sealFlag, Guid hashKeyId)
    {
        var w = new Writer(ChainLabel);
        w.Text("ChainId", chainId);
        w.Number("ChainSequence", sequence);
        w.Text("PreviousHash", previousHash);
        w.Text("RowMac", rowMac);
        w.Id("RowMacKeyId", rowMacKeyId);
        w.Text("SealFlag", sealFlag);
        w.Id("HashKeyId", hashKeyId);
        return w.ToArray();
    }

    /// <summary>An identifier as its token is made: its kind's fixed code and its normalized value (PR 5b).</summary>
    public static byte[] IdentifierToken(string code, string normalized) =>
        new Writer(IdentifierTokenLabel).Text("Identifier", code).Text("Value", normalized).ToArray();

    public static string Sha256(byte[] canonical) => Convert.ToHexStringLower(SHA256.HashData(canonical));

    /// <summary>Equal in constant time, so how far two hex digests agree never shows in how long the check takes.</summary>
    public static bool Same(string? a, string? b) =>
        a is not null && b is not null && a.Length == b.Length
        && CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(a), Encoding.ASCII.GetBytes(b));

    /// <summary>Writes labelled, typed, length-prefixed fields.</summary>
    internal sealed class Writer
    {
        private readonly MemoryStream _bytes = new();

        public Writer(string label) => Raw(Encoding.UTF8.GetBytes(label));

        public Writer Text(string name, string? value) =>
            Field(name, (byte)'s', value is null ? null : Encoding.UTF8.GetBytes(value));

        public Writer Id(string name, Guid? value) =>
            Field(name, (byte)'g', value is null ? null : Encoding.ASCII.GetBytes(value.Value.ToString("D")));

        public Writer Number(string name, long? value) =>
            Field(name, (byte)'n', value is null ? null : Encoding.ASCII.GetBytes(value.Value.ToString(CultureInfo.InvariantCulture)));

        public Writer Time(string name, DateTime? value) =>
            Field(name, (byte)'t', value is null ? null : Encoding.ASCII.GetBytes(
                UnixMilliseconds(value.Value).ToString(CultureInfo.InvariantCulture)));

        /// <summary>
        /// A decimal at its column's <paramref name="scale"/>: rounded as PostgreSQL rounds a numeric to its scale (half away from
        /// zero) and written with exactly that many decimals, so an amount of 12.5 written and the 12.50 PostgreSQL reads back,
        /// or the 12.5 SQLite reads back, give the same bytes (roadmap 1.11, D21).
        /// </summary>
        public Writer Amount(string name, decimal? value, int scale)
        {
            if (value is null)
                return Field(name, (byte)'m', null);
            var rounded = decimal.Round(value.Value, scale, MidpointRounding.AwayFromZero);
            if (rounded == 0m)
                rounded = 0m; // never a negative zero
            return Field(name, (byte)'m', Encoding.ASCII.GetBytes(rounded.ToString("F" + scale.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture)));
        }

        /// <summary>A flag: <c>1</c> or <c>0</c>, or null.</summary>
        public Writer Flag(string name, bool? value) =>
            Field(name, (byte)'b', value is null ? null : [value.Value ? (byte)'1' : (byte)'0']);

        /// <summary>A calendar date, <c>yyyy-MM-dd</c>: no time and no zone, as the column holds it.</summary>
        public Writer Date(string name, DateOnly? value) =>
            Field(name, (byte)'d', value is null ? null : Encoding.ASCII.GetBytes(value.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));

        public byte[] ToArray() => _bytes.ToArray();

        private Writer Field(string name, byte type, byte[]? value)
        {
            Raw(Encoding.UTF8.GetBytes(name));
            _bytes.WriteByte(type);
            _bytes.WriteByte(value is null ? (byte)0 : (byte)1);
            if (value is not null)
                Raw(value);
            return this;
        }

        private void Raw(byte[] value)
        {
            Span<byte> length = stackalloc byte[4];
            BinaryPrimitives.WriteInt32BigEndian(length, value.Length);
            _bytes.Write(length);
            _bytes.Write(value);
        }
    }

    /// <summary>
    /// Milliseconds since 1970 of a UTC instant, whatever kind the provider read it back as, rounded down: a store that
    /// keeps microseconds and one that keeps ticks give the same value.
    /// </summary>
    public static long UnixMilliseconds(DateTime value)
    {
        var ticks = value.Ticks - DateTime.UnixEpoch.Ticks;
        var (quotient, remainder) = Math.DivRem(ticks, TimeSpan.TicksPerMillisecond);
        return remainder < 0 ? quotient - 1 : quotient;
    }
}
