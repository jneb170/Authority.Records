namespace Modules.Records.Application.Abstractions.Audit;

/// <summary>
/// Marks a type that only groups the values of a request (a report's reference, a builder definition): its properties
/// are written into the audit criteria at the depth of the property that holds it, so its own nesting costs no level of
/// the criteria's depth (<c>AuditCriteria</c> walks three).
/// </summary>
/// <remarks>
/// A builder run keeps every filter on its audit row (roadmap 1.21, D30; the spec's Review, PR 2 item 13): a filter sits
/// in a list of a definition, which a drill-down holds in a report reference, one level too deep for the criteria
/// otherwise. Nothing else changes: the JSON keeps the nesting, every property is redacted or kept by its own attributes,
/// and the 4,000-character and 50-item bounds still apply.
/// </remarks>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class AuditContainerAttribute : Attribute;
