namespace Modules.Records.Application.Abstractions.Audit;

/// <summary>
/// Marks a text property of a request whose value is a code, a sort field, a choice from a fixed list, or an id written
/// as text: kept readable in the audit criteria, where typed text would be marked <c>[AuditRedact(AuditMask.FreeText)]</c>.
/// </summary>
/// <remarks>
/// The criteria fail closed. Every text property without <see cref="AuditRedactAttribute"/>, this one included, is
/// scrubbed of SSN- and phone-shaped runs (<see cref="AuditMask.FreeText"/>): the caller sets the value, over
/// <c>/api/v1</c> too, and the criteria are kept before validation runs, so an attribute cannot promise what it holds.
/// A real code never has such a run, so it reads as given. <c>RequestAuditCoverageTests</c> requires one of the two
/// attributes on every text property of a Search, List or Report request, at any depth, so each choice is made on
/// purpose (roadmap 1.4, PR 4b; 1.21, D30).
/// </remarks>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Parameter, Inherited = true)]
public sealed class AuditKeepAttribute : Attribute;
