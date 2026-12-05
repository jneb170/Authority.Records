namespace Modules.Records.Application.Abstractions.Audit;

/// <summary>
/// Declares how a MediatR request is audited (roadmap 1.4). Required on every request: <c>RequestAuditCoverageTests</c>
/// fails for a request without one, as <c>CommandAuthorizationCoverageTests</c> does for <see cref="RequiresPermissionAttribute"/>.
/// The pipeline does the recording; the request only says what it is.
/// </summary>
/// <remarks>
/// A <see cref="AuditKind.View"/> or <see cref="AuditKind.Print"/> names its record: <see cref="Subject"/> (one of
/// <see cref="AuditSubjects"/>) and <see cref="SubjectKey"/>, the name of a <see cref="Guid"/>, <see cref="long"/> or
/// <see cref="int"/> property holding the record's id or record number. A request whose record type varies implements
/// <see cref="IAuditSubjectSource"/> instead. A search's or an export's records come from its response
/// (<see cref="IAuditSubjects"/>, or items that implement <see cref="IAuditSubject"/>).
/// </remarks>
[AttributeUsage(AttributeTargets.Class, Inherited = false, AllowMultiple = false)]
public sealed class AuditedAttribute(AuditKind kind) : Attribute
{
    public AuditKind Kind { get; } = kind;

    /// <summary>The record type the request is about, one of <see cref="AuditSubjects"/>.</summary>
    public string? Subject { get; set; }

    /// <summary>The request property holding the record's id (a <see cref="Guid"/>) or record number.</summary>
    public string? SubjectKey { get; set; }

    /// <summary>
    /// True on a <see cref="AuditKind.View"/> that opens its record itself (by id or number), as opposed to a part of it
    /// (its charges, narratives, people). An open of a restricted record, and a refused attempt at one, writes an access
    /// row of its own (roadmap 1.3, D22, D28); every print and export does without being marked.
    /// </summary>
    public bool OpensRecord { get; set; }
}
