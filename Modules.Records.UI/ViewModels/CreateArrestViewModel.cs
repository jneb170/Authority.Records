using Modules.Records.Domain.Common;

namespace Modules.Records.UI.ViewModels;

public sealed class CreateArrestViewModel
{
    public DateTime ArrestedAt { get; set; } = DateTime.Today;

    /// <summary>Only the date of the arrest is known (#134): recorded as an explicit state, not as midnight.</summary>
    public bool ArrestedAtTimeUnknown { get; set; }

    /// <summary>False while the date or time input is empty or unreadable: the field then holds no time to save.</summary>
    public bool ArrestedAtComplete { get; set; } = true;

    /// <summary>The user's answer when the time happened twice as the clocks went back (#134).</summary>
    public AmbiguousTimeChoice? ArrestedAtChoice { get; set; }
    public string ArrestNum { get; set; } = string.Empty;
    public string? ErrorMessage { get; set; }

    public void Reset()
    {
        ArrestedAt = DateTime.Today;
        ArrestedAtTimeUnknown = false;
        ArrestedAtComplete = true;
        ArrestedAtChoice = null;
        ArrestNum = string.Empty;
        ErrorMessage = null;
    }
}

