using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;

namespace Modules.Records.Application.Release.Pseudonyms;

/// <summary>
/// The names sent for a location would fit, but not beside one of its names that is hidden from whoever sent them. The caller is told what anyone is
/// who sends too many. The audit row keeps this type, since no other location refuses such a list: the log leaves the row out for a reader who may not
/// know which location hides a name (<c>AuditLogNameRows.WithoutThoseOnlyAProtectedNameGets</c>).
/// </summary>
public sealed class HiddenPlaceNamesException() : DomainException("location.place-name", LocationRules.TooManyNames);
