using Modules.Records.Domain.Common;

namespace Modules.Records.UI.ViewModels;

public sealed class CreateCitationViewModel
{
    public string Description { get; set; } = string.Empty;
    public DateTime IssueDate { get; set; } = DateTime.Today;

    /// <summary>Only the date of issue is known (#134): recorded as an explicit state, not as midnight.</summary>
    public bool IssueTimeUnknown { get; set; }

    /// <summary>The user's answer when the time happened twice as the clocks went back (#134).</summary>
    public AmbiguousTimeChoice? IssueDateChoice { get; set; }
    public string CitationNum { get; set; } = string.Empty;
    public string? ErrorMessage { get; set; }

    public void Reset()
    {
        Description = string.Empty;
        IssueDate = DateTime.Today;
        IssueTimeUnknown = false;
        IssueDateChoice = null;
        CitationNum = string.Empty;
        ErrorMessage = null;
    }
}

