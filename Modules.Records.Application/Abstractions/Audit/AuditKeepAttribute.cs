namespace Modules.Records.Application.Abstractions.Audit;

/// <summary>
/// Marks a text property of a request whose value the audit criteria keep exactly as given: a code, a sort field, a
/// choice from a fixed list, or an id written as text. It must never hold anything a user typed freely.
/// </summary>
/// <remarks>
/// The criteria fail closed. A text property with neither this nor <see cref="AuditRedactAttribute"/> is scrubbed
/// as typed text (<see cref="AuditMask.FreeText"/>), so a nine- or ten-digit run in it is written as <c>[SSN]</c> or
/// <c>[PHONE]</c>. <c>RequestAuditCoverageTests</c> requires one of the two on every text property of a Search or List
/// request, at any depth, so each choice is made on purpose (roadmap 1.4, PR 4b).
/// </remarks>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Parameter, Inherited = true)]
public sealed class AuditKeepAttribute : Attribute;
