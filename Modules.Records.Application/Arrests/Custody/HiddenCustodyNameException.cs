using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Arrests.Custody;

/// <summary>
/// The answer sent for a custody record would take with it the name of a protected victim that is hidden from whoever sent it: a juvenile's parent, or whom they were
/// released to. The caller gets the code of any answer that is refused. The audit row keeps this type, since the same save goes through where nobody named is
/// protected: the log leaves the row out for a reader who may not know that somebody is (<c>AuditLogNameRows.WithoutThoseOnlyAProtectedNameGets</c>).
/// </summary>
public sealed class HiddenCustodyNameException(string message) : DomainException(ArrestCustody.CodePrefix + ArrestCustodyFields.Answer, message);
