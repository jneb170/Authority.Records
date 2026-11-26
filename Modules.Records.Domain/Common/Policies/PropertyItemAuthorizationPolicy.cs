using Modules.Records.Domain.Entities;

namespace Modules.Records.Domain.Common.Policies;

/// <summary>
/// A property item is a master index record with no lifecycle (always Draft), so the default rules
/// apply: it may be saved without the lock while nobody else holds one.
/// </summary>
public sealed class PropertyItemAuthorizationPolicy : DefaultAuthorizationPolicy<PropertyItem>
{
}
