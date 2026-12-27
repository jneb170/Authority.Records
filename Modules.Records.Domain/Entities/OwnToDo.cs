using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Exceptions;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// A line on a user's own to-do list on the home page (roadmap 4.4). Nobody else reads it, it belongs to no record, and it is meant
/// to be short-lived: ticked off, it is deleted at the next daily pass, and left alone it is deleted after the agency's days. The
/// text can name a person all the same, so a court order that removes records counts the lists as not cleared
/// (<c>CourtOrderStoreCatalog</c>).
/// </summary>
public sealed class OwnToDo : IMultiTenant, IAgencyOwned
{
    /// <summary>Long enough for a reminder, too short for a report.</summary>
    public const int TextMaxLength = 200;

    /// <summary>The most open to-dos a user may have in an agency.</summary>
    public const int MaxOpen = 50;

    /// <summary>The most ticked-off ones kept until the daily pass; the one ticked longest ago goes first.</summary>
    public const int MaxTicked = 50;

    public Guid Id { get; private set; }
    public Guid JurisdictionId { get; private set; }

    /// <summary>The agency the user was working in: the list is read in the active agency only.</summary>
    public Guid AgencyId { get; private set; }

    public Guid UserId { get; private set; }
    public string Text { get; private set; } = string.Empty;
    public DateTime CreatedAtUtc { get; private set; }

    /// <summary>When the user ticked it off; null while it is open.</summary>
    public DateTime? DoneAtUtc { get; private set; }

    private OwnToDo() { } // EF

    public OwnToDo(Guid jurisdictionId, Guid agencyId, Guid userId, string text, DateTime nowUtc)
    {
        text = text?.Trim() ?? string.Empty;
        if (text.Length is 0 or > TextMaxLength)
            throw new DomainException("to-do.text", $"A to-do has 1 to {TextMaxLength} characters.");
        Id             = Guid.NewGuid();
        JurisdictionId = jurisdictionId;
        AgencyId       = agencyId;
        UserId         = userId;
        Text           = text;
        CreatedAtUtc   = nowUtc;
    }
}
