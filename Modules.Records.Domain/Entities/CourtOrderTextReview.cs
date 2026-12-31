using System.Security.Cryptography;
using System.Text;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// What a person decided about one text of a record that stays (roadmap 1.20 PR 5a, D23). It is a decision, not an edit: the text
/// is changed only when the order is carried out, and only while it is the text that was read (<see cref="TextDigest"/>). It holds
/// no text. A decision made against another scope counts for nothing, and all of an order's go when it is carried out: the journal
/// then says what was done.
/// </summary>
public sealed class CourtOrderTextReview
{
    /// <summary>The text's own id on this order (<see cref="IdOf"/>), so one text has one decision.</summary>
    public Guid Id { get; private set; }

    public Guid OrderId { get; private set; }

    /// <summary>The scope line whose record the text may speak of.</summary>
    public Guid LineId { get; private set; }

    /// <summary>The table, the row and the column of the text.</summary>
    public string Store { get; private set; } = string.Empty;

    public Guid RowId { get; private set; }
    public string Field { get; private set; } = string.Empty;

    /// <summary>
    /// The digest of the text as it was read (<see cref="CourtOrderTexts.Digest"/>), a keyed one for a text kept under the field key: a plain
    /// digest of a short text can be guessed. For <see cref="CourtOrderTexts.DeleteRequest"/> that of the request
    /// (<see cref="CourtOrderTexts.DigestOfRequest"/>).
    /// </summary>
    public string TextDigest { get; private set; } = string.Empty;

    /// <summary>New with every decision: whoever decides after somebody else says which decision they saw.</summary>
    public Guid Version { get; private set; }

    /// <summary>One of <see cref="CourtOrderTexts.Decisions"/>, or for an inspection order one of <see cref="CourtOrderTexts.InspectionDecisions"/>.</summary>
    public string Decision { get; private set; } = string.Empty;

    /// <summary>What is taken out, as <see cref="CourtOrderTexts.Write"/> writes it; empty unless the decision is about parts of the text.</summary>
    public string Spans { get; private set; } = string.Empty;

    /// <summary>The confirmed scope it was read against: a changed order or scope asks for every text again.</summary>
    public Guid ScopeVersion { get; private set; }

    public Guid ReviewedByUserId { get; private set; }
    public DateTime ReviewedAtUtc { get; private set; }

    private CourtOrderTextReview() { }

    public CourtOrderTextReview(Guid orderId, Guid lineId, string store, Guid rowId, string field)
    {
        if (orderId == Guid.Empty || lineId == Guid.Empty || rowId == Guid.Empty || string.IsNullOrWhiteSpace(store) || string.IsNullOrWhiteSpace(field))
            throw new ArgumentException("A review names its order, its line and its text.");
        Id = IdOf(orderId, store, rowId, field);
        OrderId = orderId;
        LineId = lineId;
        Store = store;
        RowId = rowId;
        Field = field;
    }

    /// <summary>The id of a text on an order, the same each time it is listed, before anybody has decided it and after.</summary>
    public static Guid IdOf(Guid orderId, string store, Guid rowId, string field) =>
        new(SHA256.HashData(Encoding.UTF8.GetBytes($"{orderId:D}|{store}|{rowId:D}|{field}")).AsSpan(0, 16));

    /// <summary>Records the decision, in place of an earlier one.</summary>
    /// <param name="digest">Of the text as it is now (<see cref="TextDigest"/>).</param>
    /// <param name="spans">For a decision that takes marks (<see cref="CourtOrderTexts.TakesMarks"/>): as <see cref="CourtOrderTexts.Normalize"/> gives them.</param>
    public void Decide(
        Guid lineId, string decision, string digest, IReadOnlyList<CourtOrderTextSpan> spans, Guid scopeVersion, Guid byUserId, DateTime nowUtc)
    {
        if (!CourtOrderTexts.Decisions.Contains(decision) && !CourtOrderTexts.InspectionDecisions.Contains(decision))
            throw new DomainException(CourtOrderTexts.InvalidCode, "Say what is to be done with the text.");
        if (CourtOrderTexts.TakesMarks(decision) == (spans.Count == 0))
            throw new DomainException(CourtOrderTexts.InvalidCode, "Mark what is to be taken out of the text.");
        ArgumentException.ThrowIfNullOrWhiteSpace(digest);
        LineId = lineId;
        Decision = decision;
        TextDigest = digest;
        Version = Guid.NewGuid();
        Spans = CourtOrderTexts.Write(spans);
        ScopeVersion = scopeVersion;
        ReviewedByUserId = byUserId;
        ReviewedAtUtc = nowUtc;
    }

    /// <summary>
    /// Beside a seal, a decision that put one text's record on the order opened the scope again (B8), and so does what is decided of the own fields of a name
    /// on it (B7). Neither says anything of another text, so the decisions made against the scope as it was stand against the new one. Any other change of
    /// the scope asks for every text again.
    /// </summary>
    public void CarryTo(Guid from, Guid scopeVersion)
    {
        if (ScopeVersion == from && CourtOrderTexts.AnswersBesideSeal(Decision))
            ScopeVersion = scopeVersion;
    }

    /// <summary>Whether the decision still holds: made against this scope, about the text (or the request) with this digest.</summary>
    public bool Answers(Guid scopeVersion, string digest) =>
        ScopeVersion == scopeVersion && string.Equals(TextDigest, digest, StringComparison.Ordinal);
}
